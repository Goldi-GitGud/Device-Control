using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Recovery;

public sealed class RecoveryCoordinator : IDeviceChangeRecorder, IDisposable
{
    private readonly StateStore _store;
    private readonly RestoreEngine _engine;
    private readonly ILogger _logger;
    private readonly RecoveryOptions _options;
    private readonly IClientProcessWatcher _processWatcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly object _viewGate = new();

    private DateTimeOffset _startedAtUtc;
    private DateTimeOffset _lastContactUtc;
    private DateTimeOffset _nextRestoreUtc = DateTimeOffset.MinValue;
    private bool _initialized;
    private bool _contacted;
    private int _pendingCount;
    private int _actionablePendingCount;
    private int _persistedCount;
    private string[] _persistedFamilies = [];
    private bool _cleanExitRecorded;
    private Guid _stateInstanceId = Guid.Empty;
    private Guid _ownerInstanceId = Guid.Empty;
    private IClientProcessWatch? _clientWatch;
    private Guid _watchedInstanceId = Guid.Empty;
    private uint? _watchedProcessId;
    private bool _watchedProcessExited;
    private uint? _exitedProcessId;
    private bool _disposed;
    private string? _refusal;
    private string? _lastRefusalLog;

    public RecoveryCoordinator(
        StateStore store,
        RestoreEngine engine,
        ILogger logger,
        RecoveryOptions? options = null,
        IClientProcessWatcher? processWatcher = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? RecoveryOptions.Default;
        _processWatcher = processWatcher ?? WindowsClientProcessWatcher.Instance;
    }

    public RecoveryOptions Options => _options;

    public RecoverySnapshot Snapshot()
    {
        lock (_viewGate)
        {
            return new RecoverySnapshot
            {
                RestorePending = _pendingCount > 0,
                PendingCount = _pendingCount,
                StateUsable = _refusal is null,
                PersistedCount = _persistedCount,
                PersistedFamilies = _persistedFamilies,
            };
        }
    }

    public async ValueTask InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _options.TimeProvider.GetUtcNow();
            var load = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);

            lock (_viewGate)
            {
                _startedAtUtc = now;
                _initialized = true;
                _cleanExitRecorded = false;
                ApplyDocumentSummaryLocked(load.Document, cleanExitRecorded: false);
                _stateInstanceId = load.Document.AppInstanceId;
                _refusal = load.IsUsable ? null : load.Message;
            }

            if (load.Status is StateLoadStatus.UnsupportedVersion or StateLoadStatus.Unreadable)
            {
                _logger.Error(
                    "Recovery cannot use the state file and will not modify it: " + load.Message,
                    "recovery.state_refused");
                return;
            }

            if (load.Status == StateLoadStatus.Corrupt)
            {
                _logger.Error(
                    "Recovery quarantined an unreadable state file"
                        + (load.QuarantinePath is null ? "." : " to " + load.QuarantinePath + "."),
                    "recovery.state_corrupt");
            }

            _logger.Info(
                "Recovery armed: " + _pendingCount + " change(s) recorded; boot grace "
                    + _options.BootGrace.TotalSeconds + "s.",
                "recovery.initialized");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<RecoverySnapshot> HeartbeatAsync(
        IpcHeartbeatPayload payload,
        string caller,
        CancellationToken cancellationToken,
        uint? callerProcessId = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(caller);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            var now = _options.TimeProvider.GetUtcNow();
            bool newOwner;
            bool wasCleanExit;
            int actionableBefore;
            Guid recordedOwner;
            lock (_viewGate)
            {
                _lastContactUtc = now;
                _contacted = true;
                _ownerInstanceId = payload.AppInstanceId;
                newOwner = _pendingCount > 0
                    && _stateInstanceId != Guid.Empty
                    && _stateInstanceId != payload.AppInstanceId;
                wasCleanExit = _cleanExitRecorded;
                actionableBefore = _actionablePendingCount;
                recordedOwner = _stateInstanceId;
            }

            if (newOwner)
            {
                var trigger = wasCleanExit ? RestoreTriggerKind.CleanExit : RestoreTriggerKind.CrashOrReboot;
                if (actionableBefore > 0)
                {
                    _logger.Info(
                        "Recovery: app instance " + payload.AppInstanceId + " replaced " + recordedOwner
                            + " with " + PendingCountSnapshot() + " change(s) recorded; restoring before new work.",
                        "recovery.new_instance");
                }

                await RestoreCoreAsync("new-app-instance", trigger, cancellationToken).ConfigureAwait(false);

                // Whatever the restore left behind now belongs to this instance; without this,
                // every heartbeat would look like another replacement and keep restoring a
                // change the live app just made.
                lock (_viewGate)
                {
                    _cleanExitRecorded = false;
                }

                await BindOwnerAsync(payload.AppInstanceId, cancellationToken).ConfigureAwait(false);
            }
            else if (PendingCountSnapshot() > 0 && recordedOwner == Guid.Empty)
            {
                // Records made before the first heartbeat cannot name an owner. The first app
                // that claims them is the owner, so a later restart is recognised as a change.
                lock (_viewGate)
                {
                    _cleanExitRecorded = false;
                }

                await BindOwnerAsync(payload.AppInstanceId, cancellationToken).ConfigureAwait(false);
            }

            if (callerProcessId is { } processId && processId != 0)
            {
                WatchClientProcess(payload.AppInstanceId, processId);
            }

            _logger.Debug("Recovery heartbeat from " + caller + ".", "recovery.heartbeat");
            return Snapshot();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<RecoveryChangeResult> RecordAsync(
        IpcRecordPayload payload,
        string caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(caller);

        if (!StateVocabulary.IsWellFormedKey(payload.Mechanism))
        {
            return RecoveryChangeResult.Refused(
                "mechanism must be a well-formed key such as 'mic'",
                Snapshot(),
                invalidRequest: true);
        }

        if (!StateVocabulary.IsWellFormedKey(payload.PriorState))
        {
            return RecoveryChangeResult.Refused(
                "priorState must be a well-formed key such as 'unmuted'",
                Snapshot(),
                invalidRequest: true);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            var refused = (string?)null;
            var failed = (string?)null;
            var instanceId = Guid.Empty;
            StateDocument? latestDocument = null;

            var update = await _store.UpdateAsync(
                (document, token) =>
                {
                    _ = token;
                    var mechanisms = document.Mechanisms
                        .Where(entry => !string.Equals(
                            entry.Mechanism, payload.Mechanism, StringComparison.Ordinal))
                        .ToList();

                    if (payload.RestoreRequired)
                    {
                        mechanisms.Add(new StateMechanismEntry
                        {
                            Mechanism = payload.Mechanism,
                            PriorState = payload.PriorState,
                            ActionId = payload.ActionId,
                            PersistOnCleanExit = payload.PersistOnCleanExit,
                            PersistOnReboot = payload.PersistOnReboot,
                        });
                    }

                    // A record always names the instance that made it. The app sends no record
                    // before a heartbeat has named its session, so the fallback is only the id
                    // this file already carries for that same session (a service restart). An
                    // inherited crashed-predecessor id here would make this app's own first
                    // heartbeat restore the change it just recorded.
                    var owner = OwnerInstanceIdSnapshot();
                    instanceId = owner == Guid.Empty ? document.AppInstanceId : owner;

                    latestDocument = document with
                    {
                        AppInstanceId = instanceId,
                        Mechanisms = mechanisms,
                    };
                    return ValueTask.FromResult(latestDocument);
                },
                cancellationToken).ConfigureAwait(false);

            if (update.Saved is null)
            {
                refused = update.Loaded.Message ?? "the state file must not be changed";
            }
            else if (!update.Saved.Succeeded)
            {
                failed = update.Saved.Message ?? "the state file could not be written";
            }

            if (refused is not null || failed is not null)
            {
                var reason = refused ?? failed!;
                _logger.Error(
                    "Recovery refused to record " + payload.ActionId + " (" + payload.Mechanism
                        + ") from " + caller + ": " + reason,
                    "recovery.record_failed");
                return RecoveryChangeResult.Refused(reason, Snapshot());
            }

            lock (_viewGate)
            {
                _cleanExitRecorded = false;
                ApplyDocumentSummaryLocked(latestDocument ?? StateDocument.Empty, cleanExitRecorded: false);
                if (instanceId != Guid.Empty)
                {
                    _stateInstanceId = instanceId;
                }

                // A successful write proves the state file is usable again; do not leave the
                // watchdog disabled after a transient refusal.
                if (_refusal is not null)
                {
                    _refusal = null;
                    _lastRefusalLog = null;
                }

                _lastContactUtc = _options.TimeProvider.GetUtcNow();
                _contacted = true;
            }

            if (payload.RestoreRequired)
            {
                _logger.Info(
                    "Recovery recorded " + payload.Mechanism + " to restore to " + payload.PriorState
                        + " (action " + payload.ActionId + ", caller " + caller + ").",
                    "recovery.recorded");
            }
            else
            {
                _logger.Info(
                    "Recovery cleared " + payload.Mechanism + " because the app restored it (action "
                        + payload.ActionId + ", caller " + caller + ").",
                    "recovery.cleared");
            }

            return RecoveryChangeResult.Changed(Snapshot());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<RecoveryChangeResult> SyncPersistenceAsync(
        IpcSyncPersistencePayload payload,
        string caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(caller);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            if (PendingCountSnapshot() == 0)
            {
                return RecoveryChangeResult.Changed(Snapshot());
            }

            string? refused = null;
            string? failed = null;
            StateDocument? latestDocument = null;

            var update = await _store.UpdateAsync(
                (document, token) =>
                {
                    _ = token;

                    var devices = new List<StateDeviceEntry>(document.Devices.Count);
                    foreach (var entry in document.Devices)
                    {
                        var mapped = ResolvePersistence(payload, entry.DeviceClass);
                        devices.Add(mapped is null
                            ? entry
                            : entry with
                            {
                                PersistOnCleanExit = mapped.StayOffOnCleanExit,
                                PersistOnReboot = mapped.StayOffAfterCrashOrReboot,
                            });
                    }

                    var mechanisms = new List<StateMechanismEntry>(document.Mechanisms.Count);
                    foreach (var entry in document.Mechanisms)
                    {
                        var mapped = ResolvePersistence(payload, entry.Mechanism);
                        mechanisms.Add(mapped is null
                            ? entry
                            : entry with
                            {
                                PersistOnCleanExit = mapped.StayOffOnCleanExit,
                                PersistOnReboot = mapped.StayOffAfterCrashOrReboot,
                            });
                    }

                    latestDocument = document with
                    {
                        Devices = devices,
                        Mechanisms = mechanisms,
                    };
                    return ValueTask.FromResult(latestDocument);
                },
                cancellationToken).ConfigureAwait(false);

            if (update.Saved is null)
            {
                refused = update.Loaded.Message ?? "the state file must not be changed";
            }
            else if (!update.Saved.Succeeded)
            {
                failed = update.Saved.Message ?? "the state file could not be written";
            }

            if (refused is not null || failed is not null)
            {
                var reason = refused ?? failed!;
                _logger.Error(
                    "Recovery refused to sync persistence from " + caller + ": " + reason,
                    "recovery.persistence_sync_failed");
                return RecoveryChangeResult.Refused(reason, Snapshot());
            }

            lock (_viewGate)
            {
                _cleanExitRecorded = false;
                ApplyDocumentSummaryLocked(latestDocument ?? StateDocument.Empty, cleanExitRecorded: false);
                if (_refusal is not null)
                {
                    _refusal = null;
                    _lastRefusalLog = null;
                }

                _lastContactUtc = _options.TimeProvider.GetUtcNow();
                _contacted = true;
            }

            _logger.Info(
                "Recovery synced stay-off persistence flags (caller " + caller + ").",
                "recovery.persistence_synced");

            return RecoveryChangeResult.Changed(Snapshot());
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IpcFamilyPersistence? ResolvePersistence(
        IpcSyncPersistencePayload payload,
        string familyKey) =>
        RestoreEngine.NormalizeFamilyKey(familyKey) switch
        {
            StateVocabulary.Mic => payload.Mic,
            StateVocabulary.Camera => payload.Camera,
            StateVocabulary.Bluetooth => payload.Bluetooth,
            StateVocabulary.Wifi => payload.Wifi,
            StateVocabulary.Ethernet => payload.Ethernet,
            _ => null,
        };

    public async ValueTask<RecoveryChangeResult> RecordDevicesAsync(
        IReadOnlyList<StateDeviceEntry> disabled,
        IReadOnlyList<string> reenabled,
        string caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disabled);
        ArgumentNullException.ThrowIfNull(reenabled);
        ArgumentException.ThrowIfNullOrWhiteSpace(caller);

        var invalid = ValidateDeviceChanges(disabled, reenabled);
        if (invalid is not null)
        {
            return RecoveryChangeResult.Refused(invalid, Snapshot(), invalidRequest: true);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            var refused = (string?)null;
            var failed = (string?)null;
            var instanceId = Guid.Empty;
            StateDocument? latestDocument = null;

            var update = await _store.UpdateAsync(
                (document, token) =>
                {
                    _ = token;

                    var removed = new HashSet<string>(reenabled, StringComparer.OrdinalIgnoreCase);
                    var devices = document.Devices
                        .Where(entry => !removed.Contains(entry.InstanceId))
                        .ToList();

                    foreach (var entry in disabled)
                    {
                        devices.RemoveAll(existing => string.Equals(
                            existing.InstanceId,
                            entry.InstanceId,
                            StringComparison.OrdinalIgnoreCase));

                        devices.Add(entry);
                    }

                    var owner = OwnerInstanceIdSnapshot();
                    instanceId = owner == Guid.Empty ? document.AppInstanceId : owner;

                    latestDocument = document with
                    {
                        AppInstanceId = instanceId,
                        Devices = devices,
                    };
                    return ValueTask.FromResult(latestDocument);
                },
                cancellationToken).ConfigureAwait(false);

            if (update.Saved is null)
            {
                refused = update.Loaded.Message ?? "the state file must not be changed";
            }
            else if (!update.Saved.Succeeded)
            {
                failed = update.Saved.Message ?? "the state file could not be written";
            }

            if (refused is not null || failed is not null)
            {
                var reason = refused ?? failed!;
                _logger.Error(
                    "Recovery refused a device change from " + caller + " ("
                        + disabled.Count + " disabled, " + reenabled.Count + " enabled): " + reason,
                    "recovery.record_failed");

                return RecoveryChangeResult.Refused(reason, Snapshot());
            }

            int storedCount;
            lock (_viewGate)
            {
                _cleanExitRecorded = false;
                ApplyDocumentSummaryLocked(latestDocument ?? StateDocument.Empty, cleanExitRecorded: false);
                storedCount = _pendingCount;
                if (instanceId != Guid.Empty)
                {
                    _stateInstanceId = instanceId;
                }

                if (_refusal is not null)
                {
                    _refusal = null;
                    _lastRefusalLog = null;
                }

                _lastContactUtc = _options.TimeProvider.GetUtcNow();
                _contacted = true;
            }

            _logger.Info(
                "Recovery recorded " + disabled.Count + " device(s) to enable and cleared "
                    + reenabled.Count + " record(s) (caller " + caller + ", "
                    + storedCount + " entr(ies) pending).",
                "recovery.devices_recorded");

            return RecoveryChangeResult.Changed(Snapshot());
        }
        finally
        {
            _gate.Release();
        }
    }

    async ValueTask<DeviceRecordOutcome> IDeviceChangeRecorder.RecordAsync(
        DeviceChangeSet changes,
        string caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var result = await RecordDevicesAsync(
                changes.Disabled,
                changes.Reenabled,
                caller,
                cancellationToken)
            .ConfigureAwait(false);

        return result.Succeeded
            ? DeviceRecordOutcome.Stored()
            : DeviceRecordOutcome.Refused(result.Failure ?? "the state file could not be written");
    }

    private static string? ValidateDeviceChanges(
        IReadOnlyList<StateDeviceEntry> disabled,
        IReadOnlyList<string> reenabled)
    {
        const int maximumChanges = 64;
        const int maximumInstanceIdLength = 512;

        if (disabled.Count + reenabled.Count > maximumChanges)
        {
            return "too many device changes in one request";
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in disabled)
        {
            if (entry is null
                || string.IsNullOrWhiteSpace(entry.InstanceId)
                || entry.InstanceId.Length > maximumInstanceIdLength
                || !StateVocabulary.IsWellFormedKey(entry.DeviceClass))
            {
                return "a disabled device must name an instance id and a well-formed class";
            }

            if (!entry.PriorEnabled)
            {
                return "a recorded disable must have priorEnabled true";
            }

            if (!seen.Add(entry.InstanceId))
            {
                return "the same device appears more than once";
            }
        }

        foreach (var instanceId in reenabled)
        {
            if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Length > maximumInstanceIdLength)
            {
                return "an enabled device must name an instance id";
            }

            if (!seen.Add(instanceId))
            {
                return "the same device appears more than once";
            }
        }

        return null;
    }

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

    private async ValueTask BindOwnerAsync(Guid appInstanceId, CancellationToken cancellationToken)
    {
        // The in-memory view is authoritative for this service lifetime even when the file
        // cannot be written: the point is to stop treating the live app as a replacement.
        lock (_viewGate)
        {
            _stateInstanceId = appInstanceId;
        }

        StateDocument? updatedDocument = null;
        var update = await _store.UpdateAsync(
            (document, token) =>
            {
                _ = token;
                updatedDocument = document with { AppInstanceId = appInstanceId };
                return ValueTask.FromResult(updatedDocument);
            },
            cancellationToken).ConfigureAwait(false);

        if (update.Saved is not { Succeeded: true })
        {
            _logger.Warning(
                "Recovery could not bind the state file to app instance " + appInstanceId
                    + ": " + (update.Saved?.Message ?? update.Loaded.Message ?? "unknown reason"),
                "recovery.owner_unbound");
        }
        else if (updatedDocument is not null)
        {
            lock (_viewGate)
            {
                ApplyDocumentSummaryLocked(updatedDocument, _cleanExitRecorded);
            }
        }
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
        {
            throw new InvalidOperationException(
                "RecoveryCoordinator.InitializeAsync must run before requests are served.");
        }
    }

    private int PendingCountSnapshot()
    {
        lock (_viewGate)
        {
            return _pendingCount;
        }
    }

    private Guid OwnerInstanceIdSnapshot()
    {
        lock (_viewGate)
        {
            return _ownerInstanceId;
        }
    }

    private void LogRefusalOnce(string refusal)
    {
        lock (_viewGate)
        {
            if (string.Equals(_lastRefusalLog, refusal, StringComparison.Ordinal))
            {
                return;
            }

            _lastRefusalLog = refusal;
        }

        _logger.Error(
            "Recovery cannot act on the state file: " + refusal, "recovery.state_refused");
    }

    private void WatchClientProcess(Guid appInstanceId, uint processId)
    {
        IClientProcessWatch? previous = null;
        lock (_viewGate)
        {
            if (_disposed)
            {
                return;
            }

            if (_clientWatch is not null
                && !_watchedProcessExited
                && _watchedInstanceId == appInstanceId
                && _watchedProcessId == processId)
            {
                return;
            }

            previous = _clientWatch;
            _clientWatch = null;
            _watchedInstanceId = appInstanceId;
            _watchedProcessId = processId;
            _watchedProcessExited = false;
            _exitedProcessId = null;
        }

        // Wait-handle unregistration waits on callbacks, which acquire _viewGate; dispose outside the lock.
        previous?.Dispose();

        IClientProcessWatch? watch = null;
        string? watchError = null;
        try
        {
            watch = _processWatcher.TryWatch(processId, () => OnWatchedProcessExited(appInstanceId, processId));
        }
        catch (Exception exception)
        {
            watchError = exception.Message;
        }

        if (watch is null)
        {
            lock (_viewGate)
            {
                if (_watchedInstanceId == appInstanceId && _watchedProcessId == processId)
                {
                    _watchedProcessId = null;
                    _watchedProcessExited = false;
                    _exitedProcessId = null;
                }
            }

            var detail = watchError is null
                ? "Recovery could not open client process " + processId
                    + " for exit monitoring; relying on heartbeat watchdog."
                : "Recovery could not watch client process " + processId + ": " + watchError;
            _logger.Warning(detail, "recovery.process_watch_failed");
            return;
        }

        bool disposeNewWatch = false;
        lock (_viewGate)
        {
            if (_disposed || _watchedInstanceId != appInstanceId || _watchedProcessId != processId)
            {
                disposeNewWatch = true;
            }
            else
            {
                _clientWatch = watch;
            }
        }

        if (disposeNewWatch)
        {
            watch.Dispose();
            return;
        }

        _logger.Debug(
            "Recovery monitoring client process " + processId + " for exit.",
            "recovery.process_watched");
    }

    private void OnWatchedProcessExited(Guid instanceId, uint processId)
    {
        lock (_viewGate)
        {
            if (_disposed || _watchedInstanceId != instanceId || _watchedProcessId != processId)
            {
                return;
            }

            _watchedProcessExited = true;
            _exitedProcessId = processId;
        }

        try
        {
            if (_wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private IClientProcessWatch? DetachClientWatch()
    {
        lock (_viewGate)
        {
            var existing = _clientWatch;
            _clientWatch = null;
            _watchedProcessId = null;
            _watchedProcessExited = false;
            _exitedProcessId = null;
            return existing;
        }
    }

    public void Dispose()
    {
        IClientProcessWatch? watch;
        lock (_viewGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            watch = _clientWatch;
            _clientWatch = null;
            _watchedProcessId = null;
            _watchedProcessExited = false;
            _exitedProcessId = null;
        }

        watch?.Dispose();
        _wakeSignal.Dispose();
    }

    private void ApplyDocumentSummaryLocked(StateDocument document, bool cleanExitRecorded)
    {
        var total = CountEntries(document);
        var activeTrigger = cleanExitRecorded
            ? RestoreTriggerKind.CleanExit
            : RestoreTriggerKind.CrashOrReboot;
        var (actionPersistedCount, _) = RestoreEngine.SummarizePersisted(
            document.Devices,
            document.Mechanisms,
            activeTrigger);
        var (badgePersistedCount, badgePersistedFamilies) = RestoreEngine.SummarizeAnyPersistent(
            document.Devices,
            document.Mechanisms);

        _pendingCount = total;
        _actionablePendingCount = Math.Max(0, total - actionPersistedCount);
        _persistedCount = badgePersistedCount;
        _persistedFamilies = badgePersistedFamilies;
    }

    private static int CountEntries(StateDocument document) =>
        document.Devices.Count + document.Mechanisms.Count;
}

public sealed record RecoverySnapshot
{
    public required bool RestorePending { get; init; }

    public required int PendingCount { get; init; }

    public required bool StateUsable { get; init; }

    public int PersistedCount { get; init; }

    public IReadOnlyList<string> PersistedFamilies { get; init; } = [];
}

public sealed record RecoveryChangeResult
{
    public required bool Succeeded { get; init; }

    public required RecoverySnapshot Snapshot { get; init; }

    public string? Failure { get; init; }

    public bool InvalidRequest { get; init; }

    public static RecoveryChangeResult Changed(RecoverySnapshot snapshot) =>
        new() { Succeeded = true, Snapshot = snapshot };

    public static RecoveryChangeResult Refused(
        string failure,
        RecoverySnapshot snapshot,
        bool invalidRequest = false) =>
        new()
        {
            Succeeded = false,
            Snapshot = snapshot,
            Failure = failure,
            InvalidRequest = invalidRequest,
        };
}
