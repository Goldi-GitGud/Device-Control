using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Recovery;

/// <summary>
/// The service's side of recovery: it records what the app changed, proves the app is alive,
/// and puts everything back when the app stops, crashes, or the machine reboots.
/// </summary>
/// <remarks>
/// <para>
/// <b>One owner of the decision.</b> The app reports intent (<c>record</c>) and liveness
/// (<c>heartbeat</c>); this class decides when a record becomes abandoned. Nothing the app says
/// can make the service skip a restore, and a caller that stops talking cannot keep hardware
/// changed forever.
/// </para>
/// <para>
/// <b>Restore is the existing engine.</b> Every path — clean exit, watchdog, boot grace, new app
/// instance, manual — calls <see cref="RestoreEngine.RestoreAllAsync"/>, so there is one restore
/// implementation and one set of outcome rules. Clean exit is therefore a request to restore,
/// not a second, weaker code path.
/// </para>
/// <para>
/// <b>Only the coordinator mutates its view.</b> Requests, heartbeats and the watchdog share one
/// gate, so a record that arrives while a restore is running is ordered before or after the pass
/// rather than interleaved with it. The store has its own gate for the file itself.
/// </para>
/// <para>
/// <b>An unusable state file is never overwritten.</b> A newer schema or an unreadable file makes
/// every record fail with a message and leaves restore refused; the coordinator reports the
/// condition instead of pretending the record was stored.
/// </para>
/// </remarks>
public sealed class RecoveryCoordinator : IDeviceChangeRecorder
{
    private readonly StateStore _store;
    private readonly RestoreEngine _engine;
    private readonly ILogger _logger;
    private readonly RecoveryOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _viewGate = new();

    private DateTimeOffset _startedAtUtc;
    private DateTimeOffset _lastContactUtc;
    private DateTimeOffset _nextRestoreUtc = DateTimeOffset.MinValue;
    private bool _initialized;
    private bool _contacted;
    private int _pendingCount;
    private Guid _stateInstanceId = Guid.Empty;
    private Guid _ownerInstanceId = Guid.Empty;
    private string? _refusal;
    private string? _lastRefusalLog;

    /// <summary>Creates a coordinator over one store and one restore engine.</summary>
    /// <param name="store">The state file owner.</param>
    /// <param name="engine">The restore pass shared by every recovery path.</param>
    /// <param name="logger">The service log.</param>
    /// <param name="options">Timing policy; defaults to the production values.</param>
    public RecoveryCoordinator(
        StateStore store,
        RestoreEngine engine,
        ILogger logger,
        RecoveryOptions? options = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? RecoveryOptions.Default;
    }

    /// <summary>The timing policy this coordinator runs with.</summary>
    public RecoveryOptions Options => _options;

    /// <summary>What the service currently has recorded, for the app's status display.</summary>
    public RecoverySnapshot Snapshot()
    {
        lock (_viewGate)
        {
            return new RecoverySnapshot
            {
                RestorePending = _pendingCount > 0,
                PendingCount = _pendingCount,
                StateUsable = _refusal is null,
            };
        }
    }

    /// <summary>
    /// Reads the state file once and arms the boot grace period. Called before the service
    /// reports running, so a crash immediately afterwards cannot lose the record.
    /// </summary>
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
                _pendingCount = CountEntries(load.Document);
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

    /// <summary>
    /// Handles one <c>heartbeat</c>: proves the app is alive, and restores immediately when a
    /// different app instance arrives with records left by its predecessor.
    /// </summary>
    /// <param name="payload">The app instance that is alive.</param>
    /// <param name="caller">Resolved pipe caller, for the log.</param>
    /// <param name="cancellationToken">Request budget.</param>
    public async ValueTask<RecoverySnapshot> HeartbeatAsync(
        IpcHeartbeatPayload payload,
        string caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(caller);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            var now = _options.TimeProvider.GetUtcNow();
            bool newOwner;
            Guid recordedOwner;
            lock (_viewGate)
            {
                _lastContactUtc = now;
                _contacted = true;
                _ownerInstanceId = payload.AppInstanceId;
                newOwner = _pendingCount > 0
                    && _stateInstanceId != Guid.Empty
                    && _stateInstanceId != payload.AppInstanceId;
                recordedOwner = _stateInstanceId;
            }

            if (newOwner)
            {
                _logger.Info(
                    "Recovery: app instance " + payload.AppInstanceId + " replaced " + recordedOwner
                        + " with " + PendingCountSnapshot() + " change(s) recorded; restoring before new work.",
                    "recovery.new_instance");
                await RestoreCoreAsync("new-app-instance", cancellationToken).ConfigureAwait(false);

                // Whatever the restore left behind now belongs to this instance; without this,
                // every heartbeat would look like another replacement and keep restoring a
                // change the live app just made. The watchdog retry interval owns what is left.
                await BindOwnerAsync(payload.AppInstanceId, cancellationToken).ConfigureAwait(false);
            }
            else if (PendingCountSnapshot() > 0 && recordedOwner == Guid.Empty)
            {
                // Records made before the first heartbeat cannot name an owner. The first app
                // that claims them is the owner, so a later restart is recognised as a change.
                await BindOwnerAsync(payload.AppInstanceId, cancellationToken).ConfigureAwait(false);
            }

            _logger.Debug("Recovery heartbeat from " + caller + ".", "recovery.heartbeat");
            return Snapshot();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Handles one <c>record</c>: stores or removes one mechanism entry.
    /// </summary>
    /// <param name="payload">The mechanism, prior state and whether recovery must act on it.</param>
    /// <param name="caller">Resolved pipe caller, for the audit log.</param>
    /// <param name="cancellationToken">Request budget.</param>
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

            var stored = 0;
            var refused = (string?)null;
            var failed = (string?)null;
            var instanceId = Guid.Empty;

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
                        });
                    }

                    stored = mechanisms.Count + document.Devices.Count + document.FirewallRules.Count;

                    // A record always names the instance that made it. The app sends no record
                    // before a heartbeat has named its session, so the fallback is only the id
                    // this file already carries for that same session (a service restart). An
                    // inherited crashed-predecessor id here would make this app's own first
                    // heartbeat restore the change it just recorded.
                    var owner = OwnerInstanceIdSnapshot();
                    instanceId = owner == Guid.Empty ? document.AppInstanceId : owner;

                    return ValueTask.FromResult(document with
                    {
                        AppInstanceId = instanceId,
                        Mechanisms = mechanisms,
                    });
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
                _pendingCount = stored;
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

    /// <summary>
    /// Handles one privileged action's device changes: stores the devices it disabled and clears
    /// the records for the devices it enabled.
    /// </summary>
    /// <param name="disabled">Devices disabled by the service, with their prior state.</param>
    /// <param name="reenabled">Instance ids the service enabled.</param>
    /// <param name="caller">Resolved pipe caller, for the audit log.</param>
    /// <param name="cancellationToken">Request budget.</param>
    /// <remarks>
    /// <para>
    /// <b>Both directions in one write.</b> A toggle can disable one camera and enable another;
    /// splitting that into two updates would leave a window in which the file disagrees with the
    /// hardware.
    /// </para>
    /// <para>
    /// <b>Same owner rule as <c>record</c>.</b> The entry names the live app session, so a later
    /// heartbeat does not treat the service's own change as an abandoned predecessor's.
    /// </para>
    /// </remarks>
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

            var stored = 0;
            var refused = (string?)null;
            var failed = (string?)null;
            var instanceId = Guid.Empty;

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

                    stored = devices.Count
                        + document.Mechanisms.Count
                        + document.FirewallRules.Count;

                    var owner = OwnerInstanceIdSnapshot();
                    instanceId = owner == Guid.Empty ? document.AppInstanceId : owner;

                    return ValueTask.FromResult(document with
                    {
                        AppInstanceId = instanceId,
                        Devices = devices,
                    });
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

            lock (_viewGate)
            {
                _pendingCount = stored;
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
                    + stored + " entr(ies) pending).",
                "recovery.devices_recorded");

            return RecoveryChangeResult.Changed(Snapshot());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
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

    /// <summary>
    /// Structural checks the store cannot make: a device entry must name a real node and a
    /// well-formed class, and one action cannot both disable and enable the same instance.
    /// </summary>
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

    /// <summary>
    /// Runs one restore pass for every recorded entry. Used by the manual command and by every
    /// automatic path, so there is exactly one restore implementation.
    /// </summary>
    /// <param name="reason">Stable reason for the log, for example <c>manual</c>.</param>
    /// <param name="cancellationToken">Budget for the whole pass.</param>
    public async ValueTask<RestoreReport> RestoreAllAsync(
        string reason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();
            return await RestoreCoreAsync(reason, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Evaluates the watchdog once. Exposed so a test can drive time instead of sleeping.
    /// </summary>
    /// <param name="cancellationToken">Cancellation between entries.</param>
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
            bool contacted;
            DateTimeOffset deadline;
            DateTimeOffset lastContact;
            string? refusal;

            lock (_viewGate)
            {
                pending = _pendingCount;
                refusal = _refusal;
                contacted = _contacted;
                lastContact = _lastContactUtc;
                deadline = contacted
                    ? lastContact + _options.WatchdogTimeout
                    : _startedAtUtc + _options.BootGrace;
            }

            if (pending == 0)
            {
                if (refusal is not null)
                {
                    LogRefusalOnce(refusal);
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
            else if (now < deadline)
            {
                return;
            }

            if (refusal is not null)
            {
                LogRefusalOnce(refusal);
            }

            var reason = retrying
                ? (refusal is not null ? "refusal-retry" : "retry")
                : contacted ? "watchdog-timeout" : "boot-grace-expired";

            if (retrying)
            {
                _logger.Warning(
                    "Recovery: retrying " + pending + " change(s) after "
                        + (refusal is not null ? "a refused restore." : "an incomplete restore."),
                    "recovery.retry");
            }
            else
            {
                _logger.Warning(
                    "Recovery: no heartbeat for " + now
                        .Subtract(contacted ? lastContact : _startedAtUtc)
                        .TotalSeconds.ToString("0") + "s with " + pending
                        + " change(s) recorded; restoring (" + reason + ").",
                    "recovery.watchdog_expired");
            }

            await RestoreCoreAsync(reason, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The background loop: evaluates the watchdog on the poll interval until stopped. A failure
    /// inside one tick is logged and the loop continues; recovery must not die with the first
    /// broken restorer.
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the service stops.</param>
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

            try
            {
                await Task.Delay(_options.PollInterval, _options.TimeProvider, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async ValueTask<RestoreReport> RestoreCoreAsync(
        string reason,
        CancellationToken cancellationToken)
    {
        RestoreReport report;
        try
        {
            report = await _engine.RestoreAllAsync(cancellationToken).ConfigureAwait(false);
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

            // A pass that ran proves the file can be used again; a refusal that had latched
            // must not keep the watchdog disabled after the condition has cleared.
            _refusal = null;
            _lastRefusalLog = null;
            _nextRestoreUtc = report.RemainingCount > 0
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
        else if (report.RemainingCount > 0)
        {
            _logger.Warning(summary, "recovery.restore_incomplete");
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

        var update = await _store.UpdateAsync(
            (document, token) =>
            {
                _ = token;
                return ValueTask.FromResult(document with { AppInstanceId = appInstanceId });
            },
            cancellationToken).ConfigureAwait(false);

        if (update.Saved is not { Succeeded: true })
        {
            _logger.Warning(
                "Recovery could not bind the state file to app instance " + appInstanceId
                    + ": " + (update.Saved?.Message ?? update.Loaded.Message ?? "unknown reason"),
                "recovery.owner_unbound");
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

    private static int CountEntries(StateDocument document) =>
        document.Devices.Count + document.Mechanisms.Count + document.FirewallRules.Count;
}

/// <summary>What the service currently has recorded, as the app may display it.</summary>
public sealed record RecoverySnapshot
{
    /// <summary>True when at least one entry is recorded.</summary>
    public required bool RestorePending { get; init; }

    /// <summary>Number of entries waiting to be restored.</summary>
    public required int PendingCount { get; init; }

    /// <summary>False when the state file must not be read or written by this build.</summary>
    public required bool StateUsable { get; init; }
}

/// <summary>The outcome of one <c>record</c> request.</summary>
public sealed record RecoveryChangeResult
{
    /// <summary>True when the state file now reflects the request.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>What is recorded after the request.</summary>
    public required RecoverySnapshot Snapshot { get; init; }

    /// <summary>Why the request was refused, or null.</summary>
    public string? Failure { get; init; }

    /// <summary>
    /// True when the payload itself was not acceptable (a malformed mechanism key), as opposed
    /// to a state file that could not be written. The router maps the first to
    /// <see cref="IpcErrorCode.Malformed"/> and the second to <see cref="IpcErrorCode.Internal"/>.
    /// </summary>
    public bool InvalidRequest { get; init; }

    /// <summary>The change was stored or cleared.</summary>
    public static RecoveryChangeResult Changed(RecoverySnapshot snapshot) =>
        new() { Succeeded = true, Snapshot = snapshot };

    /// <summary>The change was not stored; the caller must not assume recovery is armed.</summary>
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
