using System.Text.Json;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Recovery;

public sealed partial class AppRecoveryReporter
{
    private async Task RunHeartbeatAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await Task.Delay(options.HeartbeatInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async ValueTask SendHeartbeatAsync(CancellationToken cancellationToken)
    {
        try
        {
            var payload = JsonSerializer.SerializeToElement(
                new IpcHeartbeatPayload { AppInstanceId = AppInstanceId },
                IpcJson.Options);

            var result = await client
                .RequestAsync(IpcOperations.Heartbeat, payload, cancellationToken)
                .ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                ReportUnavailable(RecoveryWire.DescribeFailure(result));
                return;
            }

            heartbeatConfirmed = true;
            MarkAvailable();

            if (IpcPayload.TryRead(
                    result.Response!.Payload,
                    out IpcRecoveryStatePayload? state,
                    out var problem))
            {
                UpdatePersistedFamilies(state!.PersistedFamilies);

                if (!state.StateUsable)
                {
                    ReportDegraded(
                        "The service cannot use its recovery state file, so changes may not be undone.");
                }
                else if (state.RestorePending)
                {
                    lock (gate)
                    {
                        serviceHadPending = true;
                    }

                    // One line per pending episode: the heartbeat repeats every 10 s, and a user
                    // who leaves the microphone muted would otherwise fill the log. A changed
                    // count is worth a line because it means another change was recorded.
                    var pendingCount = state.PendingCount;
                    if (Interlocked.Exchange(ref loggedPendingCount, pendingCount) != pendingCount)
                    {
                        logger.Info(
                            "Recovery: service has " + pendingCount + " change(s) waiting to be restored.",
                            "recovery.pending");
                    }
                }
                else
                {
                    Interlocked.Exchange(ref loggedPendingCount, -1);
                    ClearLocalClaimsRestoredByService();
                }
            }
            else
            {
                logger.Warning(
                    "Recovery heartbeat answered with an unreadable body: " + problem,
                    "recovery.heartbeat_malformed");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
        catch (Exception exception)
        {
            ReportUnavailable(exception.GetType().Name + ": " + exception.Message);
        }
    }

    private async Task RunRecordsAsync(CancellationToken cancellationToken)
    {
        var delay = options.RecordRetryInterval;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await wake.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (await FlushAsync(cancellationToken).ConfigureAwait(false))
            {
                delay = options.RecordRetryInterval;
                continue;
            }

            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var next = TimeSpan.FromTicks(delay.Ticks * 2);
            delay = next > options.MaxRecordRetryInterval
                ? options.MaxRecordRetryInterval
                : next;

            // Retry without a new event: the queued change is still pending.
            wake.Release();
        }
    }

    private async ValueTask<bool> FlushAsync(CancellationToken cancellationToken)
    {
        await flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!heartbeatConfirmed)
            {
                // A record must name this session, and only a heartbeat can do that. Sending it
                // here rather than waiting for the loop avoids both a delayed real cut and a race
                // with the very first heartbeat this ordering exists to establish.
                await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
                if (!heartbeatConfirmed)
                {
                    return false;
                }
            }

            while (true)
            {
                PendingChange? item;
                lock (gate)
                {
                    item = pending.Count == 0 ? null : pending.Values.FirstOrDefault();
                }

                if (item is null)
                {
                    break;
                }

                var familyPersistence = item.RestoreRequired
                    ? ResolvePersistenceForMechanism(item.Mechanism)
                    : ConfigFamilyPersistence.Default;

                var payload = JsonSerializer.SerializeToElement(
                    new IpcRecordPayload
                    {
                        ActionId = item.ActionId,
                        Mechanism = item.Mechanism,
                        PriorState = item.PriorState,
                        RestoreRequired = item.RestoreRequired,
                        PersistOnCleanExit = familyPersistence.StayOffOnCleanExit,
                        PersistOnReboot = familyPersistence.StayOffAfterCrashOrReboot,
                    },
                    IpcJson.Options);

                var result = await client
                    .RequestAsync(IpcOperations.Record, payload, cancellationToken)
                    .ConfigureAwait(false);

                if (!result.IsSuccess)
                {
                    ReportUnavailable(RecoveryWire.DescribeFailure(result));
                    return false;
                }

                MarkAvailable();

                IpcRecoveryStatePayload? recordedState = null;
                if (IpcPayload.TryRead(
                        result.Response!.Payload,
                        out recordedState,
                        out _))
                {
                    UpdatePersistedFamilies(recordedState!.PersistedFamilies);
                }

                lock (gate)
                {
                    if (item.RestoreRequired)
                    {
                        serviceHadPending = true;
                    }
                    else if (recordedState is { RestorePending: false })
                    {
                        serviceHadPending = false;
                    }

                    if (pending.TryGetValue(item.Mechanism, out var current)
                        && current.Version == item.Version)
                    {
                        pending.Remove(item.Mechanism);
                    }
                }
            }

            while (true)
            {
                long targetSyncVersion;
                lock (gate)
                {
                    if (syncRequestedVersion <= syncCompletedVersion)
                    {
                        return true;
                    }

                    targetSyncVersion = syncRequestedVersion;
                }

                var syncPayload = JsonSerializer.SerializeToElement(
                    BuildSyncPersistencePayload(),
                    IpcJson.Options);
                var syncResult = await client
                    .RequestAsync(IpcOperations.SyncPersistence, syncPayload, cancellationToken)
                    .ConfigureAwait(false);

                if (!syncResult.IsSuccess)
                {
                    ReportUnavailable(RecoveryWire.DescribeFailure(syncResult));
                    return false;
                }

                MarkAvailable();

                if (IpcPayload.TryRead(
                        syncResult.Response!.Payload,
                        out IpcRecoveryStatePayload? syncedState,
                        out _))
                {
                    UpdatePersistedFamilies(syncedState!.PersistedFamilies);
                    lock (gate)
                    {
                        serviceHadPending = syncedState.RestorePending;
                    }
                }

                lock (gate)
                {
                    if (targetSyncVersion > syncCompletedVersion)
                    {
                        syncCompletedVersion = targetSyncVersion;
                    }
                }
            }
        }
        finally
        {
            flushGate.Release();
        }
    }

    private HashSet<string> SnapshotUnflushedRestoreRequiredMechanisms()
    {
        lock (gate)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in pending)
            {
                if (entry.Value.RestoreRequired)
                {
                    result.Add(entry.Key);
                }
            }

            return result;
        }
    }

    private async ValueTask<RecoveryRestoreOutcome> RequestRestoreAsync(
        IpcRestoreMode mode,
        IReadOnlySet<string> unflushed,
        CancellationToken cancellationToken)
    {
        var outcome = await RecoveryWire.RestoreAsync(client, mode, cancellationToken).ConfigureAwait(false);

        if (outcome.Answered)
        {
            MarkAvailable();
            if (outcome.Persisted == 0)
            {
                UpdatePersistedFamilies(Array.Empty<string>());
            }
        }

        var hasNonPersistedSkipped = outcome.Skipped > outcome.Persisted;
        var resolvedClean = (outcome.CompletedFully && !hasNonPersistedSkipped)
            || (mode == IpcRestoreMode.CleanExit
                && outcome.Answered
                && outcome.Failed == 0
                && !hasNonPersistedSkipped
                && outcome.Remaining <= outcome.Persisted);

        if (resolvedClean)
        {
            lock (gate)
            {
                if (unflushed.Count == 0)
                {
                    locallyChanged.Clear();
                    undoActions.Clear();
                }
                else
                {
                    foreach (var mechanism in locallyChanged.ToArray())
                    {
                        if (!unflushed.Contains(mechanism))
                        {
                            locallyChanged.Remove(mechanism);
                            undoActions.Remove(mechanism);
                        }
                    }
                }

                if (locallyChanged.Count == 0)
                {
                    degradedNotified = false;
                    serviceHadPending = false;
                }
            }
        }

        return outcome;
    }

    private async ValueTask<RecoveryRestoreOutcome> UndoLocallyIfNeededAsync(
        RecoveryRestoreOutcome outcome,
        bool respectCleanExitPersistence,
        bool allowFallbackWhenAnswered,
        IReadOnlySet<string>? unflushed,
        CancellationToken cancellationToken)
    {
        if (!TryUndoLocally(
                outcome,
                respectCleanExitPersistence,
                allowFallbackWhenAnswered,
                unflushed,
                out var undone))
        {
            return outcome;
        }

        // Best effort, while the client is still open: if the service stays down, the record is
        // already unreachable and the app must not hang exit on it.
        try
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The caller's budget expired; the forget stays queued.
        }

        return undone;
    }

    private bool TryUndoLocally(
        RecoveryRestoreOutcome outcome,
        bool respectCleanExitPersistence,
        bool allowFallbackWhenAnswered,
        IReadOnlySet<string>? unflushed,
        out RecoveryRestoreOutcome updated)
    {
        updated = outcome;

        if (localUndo is null)
        {
            return false;
        }

        var canUndoAllLocal = !outcome.Answered
            || (allowFallbackWhenAnswered
                && (outcome.Failed > 0 || outcome.Skipped > outcome.Persisted));

        if (!canUndoAllLocal && (unflushed is null || unflushed.Count == 0))
        {
            return false;
        }

        string[] mechanisms;
        lock (gate)
        {
            if (locallyChanged.Count == 0)
            {
                return false;
            }

            mechanisms = canUndoAllLocal
                ? locallyChanged.ToArray()
                : locallyChanged.Where(unflushed!.Contains).ToArray();
        }

        if (mechanisms.Length == 0)
        {
            return false;
        }

        var undone = new List<string>(mechanisms.Length);
        foreach (var mechanism in mechanisms)
        {
            if (respectCleanExitPersistence && ResolvePersistenceForMechanism(mechanism).StayOffOnCleanExit)
            {
                continue;
            }

            bool restored;
            try
            {
                restored = localUndo(mechanism);
            }
            catch (Exception exception)
            {
                logger.Warning(
                    "Recovery local undo for " + mechanism + " threw: "
                        + exception.GetType().Name + ": " + exception.Message,
                    "recovery.local_undo_failed");
                continue;
            }

            if (!restored)
            {
                continue;
            }

            lock (gate)
            {
                var priorState = pending.TryGetValue(mechanism, out var queued)
                    && queued.RestoreRequired
                        ? queued.PriorState
                        : mechanism == BluetoothMechanism ? OnState : UnmutedState;
                var undoActionId = undoActions.TryGetValue(mechanism, out var actionId)
                    ? actionId
                    : MicActionHandler.OnActionId;

                locallyChanged.Remove(mechanism);
                undoActions.Remove(mechanism);
                pending[mechanism] = Forget(mechanism, undoActionId, priorState) with
                {
                    Version = ++nextVersion,
                };
            }

            undone.Add(mechanism);
        }

        if (undone.Count == 0)
        {
            return false;
        }

        wake.Release();

        logger.Warning(
            "Recovery: the service could not restore " + string.Join(", ", undone)
                + "; restored locally.",
            "recovery.local_undo");

        var description = undone.Count == 1 && undone[0] == MicMechanism
            ? "The microphone was unmuted locally."
            : "Changes restored locally: " + string.Join(", ", undone) + ".";

        updated = outcome with
        {
            Restored = outcome.Answered && outcome.Failed == 0 && outcome.Skipped <= outcome.Persisted
                ? outcome.Restored + undone.Count
                : outcome.Restored,
            Message = (outcome.Message is null ? string.Empty : outcome.Message + " ")
                + description,
        };

        return true;
    }

    private async ValueTask StopLoopsAsync(CancellationToken cancellationToken)
    {
        var source = Interlocked.Exchange(ref stop, null);
        source?.Cancel();

        foreach (var loop in new[] { heartbeatLoop, recordLoop })
        {
            if (loop is null)
            {
                continue;
            }

            try
            {
                await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The caller's budget expired; the loops observe their own token.
            }
            catch (Exception exception)
            {
                logger.Warning(
                    "Recovery loop ended with an error: " + exception.GetType().Name + ": "
                        + exception.Message,
                    "recovery.loop_failed");
            }
        }

        heartbeatLoop = null;
        recordLoop = null;
        source?.Dispose();
    }

    private async ValueTask DisposeClientAsync()
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A pipe that cannot close must not block exit.
        }
    }
}
