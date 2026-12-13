using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Core.State;

namespace DeviceControl.Core.Recovery;

public sealed partial class RecoveryCoordinator
{
    public ValueTask<RestoreReport> RestoreAllAsync(
        string reason,
        CancellationToken cancellationToken) =>
        RestoreAllAsync(reason, RestoreTriggerKind.ManualForceAll, cancellationToken);

    public async ValueTask<RestoreReport> RestoreAllAsync(
        string reason,
        RestoreTriggerKind trigger,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            if (trigger == RestoreTriggerKind.CleanExit)
            {
                // Detach the client watch before the app exits normally so its exit does not look
                // like a crash while persistent entries remain intentionally disabled.
                DetachClientWatch()?.Dispose();
                lock (_viewGate)
                {
                    _cleanExitRecorded = true;
                }
            }
            else
            {
                lock (_viewGate)
                {
                    _cleanExitRecorded = false;
                }
            }

            return await RestoreCoreAsync(reason, trigger, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask TickAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized)
            {
                return;
            }

            int pending;
            int actionablePending;
            bool contacted;
            DateTimeOffset deadline;
            DateTimeOffset lastContact;
            string? refusal;
            bool processExited;
            uint? exitedProcessId;
            bool cleanExitRecorded;

            lock (_viewGate)
            {
                pending = _pendingCount;
                actionablePending = _actionablePendingCount;
                cleanExitRecorded = _cleanExitRecorded;
                refusal = _refusal;
                contacted = _contacted;
                lastContact = _lastContactUtc;
                deadline = contacted
                    ? lastContact + _options.WatchdogTimeout
                    : _startedAtUtc + _options.BootGrace;
                processExited = _watchedProcessExited;
                exitedProcessId = _exitedProcessId;
            }

            if (actionablePending == 0 && refusal is null)
            {
                if (processExited)
                {
                    DetachClientWatch()?.Dispose();
                    var pidText = exitedProcessId is { } pid ? pid.ToString() : "unknown";
                    _logger.Debug(
                        pending == 0
                            ? "Recovery: client process " + pidText + " exited with no pending changes."
                            : "Recovery: client process " + pidText + " exited keeping " + pending + " persisted entry/entries off.",
                        "recovery.client_exited_clean");
                }

                return;
            }

            var now = _options.TimeProvider.GetUtcNow();
            var retrying = _nextRestoreUtc != DateTimeOffset.MinValue;

            // A refused pass used to stop the watchdog for the rest of the service lifetime:
            // _refusal was only reset by InitializeAsync, which never runs again. A state file
            // that is briefly locked or corrupted must not disable recovery permanently, so the
            // retry interval applies to refusals as well.
            if (retrying)
            {
                if (now < _nextRestoreUtc)
                {
                    return;
                }
            }
            else if (!processExited && now < deadline)
            {
                return;
            }

            if (refusal is not null)
            {
                LogRefusalOnce(refusal);
            }

            var reason = retrying
                ? (refusal is not null ? "refusal-retry" : "retry")
                : processExited
                    ? "client-process-exited"
                    : contacted ? "watchdog-timeout" : "boot-grace-expired";

            if (retrying)
            {
                if (processExited)
                {
                    DetachClientWatch()?.Dispose();
                }

                _logger.Warning(
                    "Recovery: retrying " + actionablePending + " change(s) after "
                        + (refusal is not null ? "a refused restore." : "an incomplete restore."),
                    "recovery.retry");
            }
            else if (processExited)
            {
                DetachClientWatch()?.Dispose();
                _logger.Warning(
                    "Recovery: client process "
                        + (exitedProcessId is { } pid ? pid.ToString() : "unknown")
                        + " exited with " + actionablePending + " actionable change(s) recorded; restoring (" + reason + ").",
                    "recovery.client_exited");
            }
            else
            {
                _logger.Warning(
                    "Recovery: no heartbeat for " + now
                        .Subtract(contacted ? lastContact : _startedAtUtc)
                        .TotalSeconds.ToString("0") + "s with " + actionablePending
                        + " actionable change(s) recorded; restoring (" + reason + ").",
                    "recovery.watchdog_expired");
            }

            var trigger = cleanExitRecorded ? RestoreTriggerKind.CleanExit : RestoreTriggerKind.CrashOrReboot;
            await RestoreCoreAsync(reason, trigger, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.Error(
                    "Recovery watchdog tick failed: " + exception.GetType().Name + ": "
                        + exception.Message,
                    "recovery.tick_failed");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            bool canParkIndefinitely;
            lock (_viewGate)
            {
                canParkIndefinitely = _initialized
                    && _actionablePendingCount == 0
                    && _refusal is null
                    && !_watchedProcessExited;
            }

            if (canParkIndefinitely)
            {
                try
                {
                    await _wakeSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                continue;
            }

            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task? delayTask = null;
            Task? wakeTask = null;
            try
            {
                delayTask = Task.Delay(_options.PollInterval, _options.TimeProvider, waitCts.Token);
                wakeTask = _wakeSignal.WaitAsync(waitCts.Token);
                await Task.WhenAny(delayTask, wakeTask).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            finally
            {
                waitCts.Cancel();
                if (delayTask is not null && wakeTask is not null)
                {
                    try
                    {
                        await Task.WhenAll(delayTask, wakeTask).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
                else if (delayTask is not null)
                {
                    try
                    {
                        await delayTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }
    }

    private async ValueTask<RestoreReport> RestoreCoreAsync(
        string reason,
        RestoreTriggerKind trigger,
        CancellationToken cancellationToken)
    {
        RestoreReport report;
        try
        {
            report = await _engine.RestoreAllAsync(trigger, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Error(
                "Recovery restore (" + reason + ") failed: " + exception.GetType().Name + ": "
                    + exception.Message,
                "recovery.restore_failed");

            // The record is untouched: do not pretend the pass emptied it, and back off so a
            // permanently throwing restorer does not retry on every poll.
            lock (_viewGate)
            {
                _nextRestoreUtc = _options.TimeProvider.GetUtcNow() + _options.RetryInterval;
            }

            return RestoreReport.Refused(exception.GetType().Name + ": " + exception.Message);
        }

        if (report.IsRefused)
        {
            bool logNow;
            lock (_viewGate)
            {
                _refusal ??= report.RefusalReason;
                _nextRestoreUtc = _options.TimeProvider.GetUtcNow() + _options.RetryInterval;
                logNow = !string.Equals(_lastRefusalLog, report.RefusalReason, StringComparison.Ordinal);
            }

            if (logNow)
            {
                _logger.Error(
                    "Recovery restore was refused: " + report.RefusalReason,
                    "recovery.restore_refused");
            }

            return report;
        }

        lock (_viewGate)
        {
            _pendingCount = report.RemainingCount;
            _actionablePendingCount = report.ActionableRemainingCount;
            _persistedCount = report.PersistedCount;
            _persistedFamilies = report.PersistedFamilies as string[] ?? report.PersistedFamilies.ToArray();

            // A pass that ran proves the file can be used again; a refusal that had latched
            // must not keep the watchdog disabled after the condition has cleared.
            _refusal = null;
            _lastRefusalLog = null;
            _nextRestoreUtc = report.ActionableRemainingCount > 0
                ? _options.TimeProvider.GetUtcNow() + _options.RetryInterval
                : DateTimeOffset.MinValue;
        }

        var summary = "Recovery restore (" + reason + "): restored " + report.RestoredCount
            + ", skipped " + report.SkippedCount + ", failed " + report.FailedCount
            + ", remaining " + report.RemainingCount + ".";

        if (report.HasFailures)
        {
            _logger.Error(summary, "recovery.restore_incomplete");
        }
        else if (report.ActionableRemainingCount > 0)
        {
            _logger.Warning(summary, "recovery.restore_incomplete");
        }
        else if (report.PersistedCount > 0)
        {
            _logger.Info(
                summary + " Persisted entries kept off: " + string.Join(", ", report.PersistedFamilies) + ".",
                "recovery.persisted");
        }
        else
        {
            _logger.Info(summary, "recovery.restored");
        }

        return report;
    }
}
