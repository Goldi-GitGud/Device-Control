using System.Text.Json;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Recovery;

public sealed partial class AppRecoveryReporter : IAsyncDisposable
{
    internal const string MicMechanism = "mic";

    internal const string BluetoothMechanism = "bluetooth";

    private const string UnmutedState = "unmuted";
    private const string MutedState = "muted";
    private const string OnState = "on";
    private const string OffState = "off";

    private readonly IpcClient client;
    private readonly ILogger logger;
    private readonly AppRecoveryOptions options;
    private readonly Action<string, string>? notify;
    private readonly Func<string, bool>? localUndo;
    private readonly Func<ConfigPersistence> persistenceProvider;
    private readonly object gate = new();
    private readonly Dictionary<string, PendingChange> pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> locallyChanged = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> undoActions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim wake = new(0, int.MaxValue);
    private readonly SemaphoreSlim flushGate = new(1, 1);
    private readonly JsonElement heartbeatPayload;

    private IReadOnlyList<string> persistedFamilies = Array.Empty<string>();
    private CancellationTokenSource? stop;
    private Task? heartbeatLoop;
    private Task? recordLoop;
    private int started;
    private int disposed;
    private long nextVersion;

    private bool? serviceAvailable;
    private bool degradedNotified;
    private bool serviceHadPending;
    private long syncRequestedVersion;
    private long syncCompletedVersion;
    private volatile bool heartbeatConfirmed;

    private int loggedPendingCount = -1;

    public AppRecoveryReporter(
        ILogger logger,
        AppRecoveryOptions? options = null,
        Action<string, string>? notify = null,
        Func<string, bool>? localUndo = null,
        IpcClient? client = null,
        Func<ConfigPersistence>? persistenceProvider = null)
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.options = options ?? AppRecoveryOptions.Default;
        this.notify = notify;
        this.localUndo = localUndo;
        this.persistenceProvider = persistenceProvider ?? (static () => new ConfigPersistence());
        this.client = client ?? new IpcClient(this.options.ClientOptions, logger);
        heartbeatPayload = JsonSerializer.SerializeToElement(
            new IpcHeartbeatPayload { AppInstanceId = AppInstanceId },
            IpcJson.Options);
    }

    public Guid AppInstanceId { get; } = Guid.NewGuid();

    public bool IsStarted => Volatile.Read(ref started) != 0;

    public IReadOnlyList<string> PersistedFamilies
    {
        get
        {
            lock (gate)
            {
                return persistedFamilies;
            }
        }
    }

    public event Action<IReadOnlyList<string>>? PersistedFamiliesChanged;

    public event Action<IReadOnlyList<string>>? ServiceReconciled;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);

        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            return;
        }

        stop = new CancellationTokenSource();
        heartbeatLoop = Task.Run(() => RunHeartbeatAsync(stop.Token), CancellationToken.None);
        recordLoop = Task.Run(() => RunRecordsAsync(stop.Token), CancellationToken.None);

        logger.Info(
            "Recovery reporter started; heartbeat " + options.HeartbeatInterval.TotalSeconds + "s.",
            "recovery.reporter_started");
    }

    public void OnCompleted(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (!TryBuildChange(completed, out var change))
        {
            return;
        }

        lock (gate)
        {
            pending[change.Mechanism] = change with { Version = ++nextVersion };
            if (change.RestoreRequired)
            {
                // A new change after every earlier one was cleared is a new risk episode and may
                // be worth one fresh notification; repeating one while the same change is still
                // pending is not.
                if (locallyChanged.Count == 0)
                {
                    degradedNotified = false;
                }

                locallyChanged.Add(change.Mechanism);
                undoActions[change.Mechanism] = change.UndoActionId;
            }
            else
            {
                locallyChanged.Remove(change.Mechanism);
                undoActions.Remove(change.Mechanism);
            }
        }

        wake.Release();
    }

    public bool HasLocalChange(string mechanism)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mechanism);
        lock (gate)
        {
            return locallyChanged.Contains(mechanism);
        }
    }

    public void SyncPersistenceFromConfig()
    {
        if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref started) == 0)
        {
            return;
        }

        lock (gate)
        {
            syncRequestedVersion++;
        }

        wake.Release();
    }

    public async ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(
        CancellationToken cancellationToken)
    {
        await FlushAsync(cancellationToken).ConfigureAwait(false);
        var unflushed = SnapshotUnflushedRestoreRequiredMechanisms();
        var outcome = await RequestRestoreAsync(IpcRestoreMode.ManualForceAll, unflushed, cancellationToken)
            .ConfigureAwait(false);
        return await UndoLocallyIfNeededAsync(
                outcome,
                respectCleanExitPersistence: false,
                allowFallbackWhenAnswered: false,
                unflushed,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<RecoveryRestoreOutcome> RestoreAndStopAsync(
        CancellationToken cancellationToken)
    {
        await StopLoopsAsync(cancellationToken).ConfigureAwait(false);

        RecoveryRestoreOutcome outcome;
        try
        {
            var flushed = await FlushAsync(cancellationToken).ConfigureAwait(false);
            if (!flushed)
            {
                logger.Warning(
                    "Recovery: some changes could not be recorded before exit.",
                    "recovery.record_unconfirmed");
            }

            var unflushed = SnapshotUnflushedRestoreRequiredMechanisms();
            outcome = await RequestRestoreAsync(IpcRestoreMode.CleanExit, unflushed, cancellationToken)
                .ConfigureAwait(false);
            outcome = await UndoLocallyIfNeededAsync(
                    outcome,
                    respectCleanExitPersistence: true,
                    allowFallbackWhenAnswered: true,
                    unflushed,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = RecoveryRestoreOutcome.Unavailable(
                "Timed out waiting for the service to restore.");

            // The budget expired before the service answered, so this is the same "unreachable"
            // case as a failed request: the record is not confirmed with the service and nothing
            // else will undo it. There is no time left to deliver a forget; the local state is
            // what matters at exit.
            if (TryUndoLocally(
                    outcome,
                    respectCleanExitPersistence: true,
                    allowFallbackWhenAnswered: true,
                    unflushed: null,
                    out var undone))
            {
                outcome = undone;
            }
        }
        finally
        {
            await DisposeClientAsync().ConfigureAwait(false);
        }

        logger.Info(
            "Recovery clean exit: " + outcome.Describe(), "recovery.clean_exit");
        return outcome;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        await StopLoopsAsync(CancellationToken.None).ConfigureAwait(false);
        await DisposeClientAsync().ConfigureAwait(false);
    }

    internal static bool TryBuildChange(ActionCompleted completed, out PendingChange change)
    {
        change = default!;

        if (completed.Result.Status is not (ActionStatus.Ok or ActionStatus.Partial))
        {
            return false;
        }

        if (completed.ActionId is BluetoothActionHandler.OffActionId
            or BluetoothActionHandler.OnActionId
            or BluetoothActionHandler.ToggleActionId)
        {
            return TryBuildBluetoothChange(completed, out change);
        }

        var items = completed.Result.Items;
        var mutedSomething = items.Any(item =>
            item.Status == ActionStatus.Ok
            && string.Equals(item.PriorState, UnmutedState, StringComparison.Ordinal)
            && string.Equals(item.VerifiedState, MutedState, StringComparison.Ordinal));
        var unmutedSomething = items.Any(item =>
            item.Status == ActionStatus.Ok
            && string.Equals(item.PriorState, MutedState, StringComparison.Ordinal)
            && string.Equals(item.VerifiedState, UnmutedState, StringComparison.Ordinal));
        var anyStillMuted = items.Any(item =>
            string.Equals(item.VerifiedState, MutedState, StringComparison.Ordinal));

        switch (completed.ActionId)
        {
            case MicActionHandler.OffActionId:
                if (mutedSomething || items.Count == 0)
                {
                    change = Record(MicActionHandler.OffActionId);
                    return true;
                }

                return false;

            case MicActionHandler.ToggleActionId:
                if (mutedSomething)
                {
                    change = Record(MicActionHandler.ToggleActionId);
                    return true;
                }

                if (unmutedSomething && !anyStillMuted)
                {
                    change = Forget(MicActionHandler.ToggleActionId);
                    return true;
                }

                return false;

            case MicActionHandler.OnActionId:
                if (anyStillMuted)
                {
                    // The unmute was partial: the service must keep the record and retry.
                    return false;
                }

                change = Forget(MicActionHandler.OnActionId);
                return true;

            default:
                return false;
        }
    }

    private static bool TryBuildBluetoothChange(ActionCompleted completed, out PendingChange change)
    {
        change = default!;
        var items = completed.Result.Items;
        var turnedOff = items.Any(item =>
            item.Status == ActionStatus.Ok
            && string.Equals(item.PriorState, OnState, StringComparison.Ordinal)
            && string.Equals(item.VerifiedState, OffState, StringComparison.Ordinal));
        var turnedOn = items.Any(item =>
            item.Status == ActionStatus.Ok
            && string.Equals(item.PriorState, OffState, StringComparison.Ordinal)
            && string.Equals(item.VerifiedState, OnState, StringComparison.Ordinal));
        var anyStillOff = items.Any(item =>
            string.Equals(item.VerifiedState, OffState, StringComparison.Ordinal));

        switch (completed.ActionId)
        {
            case BluetoothActionHandler.OffActionId:
                if (turnedOff)
                {
                    change = RecordBluetooth(BluetoothActionHandler.OffActionId);
                    return true;
                }

                return false;

            case BluetoothActionHandler.ToggleActionId:
                if (turnedOff)
                {
                    change = RecordBluetooth(BluetoothActionHandler.ToggleActionId);
                    return true;
                }

                if (turnedOn && !anyStillOff)
                {
                    change = ForgetBluetooth(BluetoothActionHandler.ToggleActionId);
                    return true;
                }

                return false;

            case BluetoothActionHandler.OnActionId:
                if (anyStillOff)
                {
                    // The radio is still off: the service must keep the record and retry.
                    return false;
                }

                change = ForgetBluetooth(BluetoothActionHandler.OnActionId);
                return true;

            default:
                return false;
        }
    }

    private static PendingChange Record(string actionId) =>
        new()
        {
            Mechanism = MicMechanism,
            ActionId = actionId,
            PriorState = UnmutedState,
            RestoreRequired = true,
            UndoActionId = MicActionHandler.OnActionId,
        };

    private static PendingChange Forget(string actionId) =>
        new()
        {
            Mechanism = MicMechanism,
            ActionId = actionId,
            PriorState = UnmutedState,
            RestoreRequired = false,
            UndoActionId = MicActionHandler.OnActionId,
        };

    private static PendingChange RecordBluetooth(string actionId) =>
        new()
        {
            Mechanism = BluetoothMechanism,
            ActionId = actionId,
            PriorState = OnState,
            RestoreRequired = true,
            UndoActionId = BluetoothActionHandler.OnActionId,
        };

    private static PendingChange ForgetBluetooth(string actionId) =>
        Forget(BluetoothMechanism, BluetoothActionHandler.OnActionId, OnState) with
        {
            ActionId = actionId,
        };

    private static PendingChange Forget(string mechanism, string actionId, string priorState) =>
        new()
        {
            Mechanism = mechanism,
            ActionId = actionId,
            PriorState = priorState,
            RestoreRequired = false,
            UndoActionId = mechanism == BluetoothMechanism
                ? BluetoothActionHandler.OnActionId
                : MicActionHandler.OnActionId,
        };

    private void ClearLocalClaimsRestoredByService()
    {
        string[] clearedMechanisms;
        bool hadServicePending;
        lock (gate)
        {
            if (pending.Count != 0)
            {
                return;
            }

            hadServicePending = serviceHadPending;
            clearedMechanisms = locallyChanged.Count > 0
                ? locallyChanged.ToArray()
                : Array.Empty<string>();
            if (clearedMechanisms.Length == 0 && !hadServicePending)
            {
                return;
            }

            locallyChanged.Clear();
            undoActions.Clear();
            degradedNotified = false;
            serviceHadPending = false;
        }

        if (clearedMechanisms.Length > 0)
        {
            logger.Info(
                "Recovery: the service has nothing pending; cleared " + clearedMechanisms.Length
                    + " local claim(s) it already restored.",
                "recovery.reconciled");
        }

        try
        {
            ServiceReconciled?.Invoke(clearedMechanisms);
        }
        catch (Exception)
        {
            // A subscriber failure must not interrupt heartbeat polling.
        }
    }

    private void MarkAvailable()
    {
        if (serviceAvailable == true)
        {
            return;
        }

        serviceAvailable = true;
        logger.Info("Recovery link to the service is available.", "recovery.link_available");
    }

    private void ReportUnavailable(string message)
    {
        if (serviceAvailable != false)
        {
            serviceAvailable = false;
            logger.Warning(
                "Recovery link to the service is unavailable: " + message, "recovery.link_unavailable");
        }

        ReportDegraded(
            "The Device Control service is unavailable: " + message
                + " If Device Control stops, changes it made may not be undone.");
    }

    private void ReportDegraded(string message)
    {
        lock (gate)
        {
            if (degradedNotified || locallyChanged.Count == 0)
            {
                return;
            }

            degradedNotified = true;
        }

        logger.Warning(message, "recovery.degraded");

        try
        {
            notify?.Invoke("Device Control - recovery unavailable", message);
        }
        catch (Exception)
        {
            // A notification failure must not stop the recovery loops.
        }
    }

    private IpcSyncPersistencePayload BuildSyncPersistencePayload()
    {
        ConfigPersistence snapshot;
        try
        {
            snapshot = persistenceProvider() ?? new ConfigPersistence();
        }
        catch (Exception)
        {
            snapshot = ConfigPersistence.Default;
        }

        return new IpcSyncPersistencePayload
        {
            Mic = ToIpcFamily(snapshot.Mic),
            Camera = ToIpcFamily(snapshot.Camera),
            Bluetooth = ToIpcFamily(snapshot.Bluetooth),
            Wifi = ToIpcFamily(snapshot.Wifi),
            Ethernet = ToIpcFamily(snapshot.Ethernet),
        };
    }

    private static IpcFamilyPersistence ToIpcFamily(ConfigFamilyPersistence? persistence) =>
        new()
        {
            StayOffOnCleanExit = persistence?.StayOffOnCleanExit ?? false,
            StayOffAfterCrashOrReboot = persistence?.StayOffAfterCrashOrReboot ?? false,
        };

    private ConfigFamilyPersistence ResolvePersistenceForMechanism(string mechanism)
    {
        ConfigPersistence snapshot;
        try
        {
            snapshot = persistenceProvider() ?? new ConfigPersistence();
        }
        catch (Exception)
        {
            return ConfigFamilyPersistence.Default;
        }

        return mechanism switch
        {
            MicMechanism => snapshot.Mic ?? ConfigFamilyPersistence.Default,
            BluetoothMechanism => snapshot.Bluetooth ?? ConfigFamilyPersistence.Default,
            _ => ConfigFamilyPersistence.Default,
        };
    }

    private void UpdatePersistedFamilies(IReadOnlyList<string>? next)
    {
        var normalized = next is { Count: > 0 }
            ? next.Where(static x => !string.IsNullOrWhiteSpace(x)).ToArray()
            : Array.Empty<string>();

        lock (gate)
        {
            if (persistedFamilies.SequenceEqual(normalized, StringComparer.Ordinal))
            {
                return;
            }

            persistedFamilies = normalized;
        }

        PersistedFamiliesChanged?.Invoke(normalized);
    }

    internal sealed record PendingChange
    {
        public required string Mechanism { get; init; }

        public required string ActionId { get; init; }

        public required string PriorState { get; init; }

        public required bool RestoreRequired { get; init; }

        public required string UndoActionId { get; init; }

        public long Version { get; init; }
    }
}
