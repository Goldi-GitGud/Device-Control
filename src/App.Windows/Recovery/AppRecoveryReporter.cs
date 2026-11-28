using System.Text.Json;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Recovery;

/// <summary>
/// The app's half of recovery: it proves the app is alive, tells the service what it changed,
/// and asks the service to put everything back on the way out.
/// </summary>
/// <remarks>
/// <para>
/// <b>Record after the change, never instead of it.</b> The app still owns the cut (decision 7);
/// this class only reports it. A record failure does not undo the action, but it is never
/// silent: the user is told that if Device Control stops, the change may not be undone.
/// </para>
/// <para>
/// <b>Queued, retried, and replaceable.</b> A dispatcher observer must not block, so a change is
/// queued and delivered by one background loop. Retries stop as soon as the service accepts the
/// request. A newer request for the same mechanism replaces the older one, so a mic that was
/// turned off and back on is never left recorded as off.
/// </para>
/// <para>
/// <b>Clean exit is a real restore.</b> The reporter asks the service first, because the service
/// owns the undo (decision 10). When the service cannot be reached at all, it puts the
/// microphone back itself and queues a forget so the stale record cannot undo the undo; when the
/// service answers but could not finish, the record is left with the service to retry.
/// </para>
/// <para>
/// <b>No record before the first heartbeat.</b> The state file carries one owner instance id, so
/// the service can only stamp a record with the session that a heartbeat named. A record sent
/// first would inherit the id a crashed predecessor left behind, and this session's own first
/// heartbeat would then restore the change it had just made. <see cref="FlushAsync"/> therefore
/// sends a heartbeat itself when this session has not confirmed one yet.
/// </para>
/// <para>
/// <b>The service can restore while the app is alive.</b> The watchdog, a retry, or a manual
/// restore can consume the service's records between two heartbeats. A heartbeat that reports no
/// pending entries and no queued record therefore clears the matching local claims: the service
/// already put those mechanisms back, and the app must not keep claiming an undo that is gone.
/// </para>
/// </remarks>
public sealed class AppRecoveryReporter : IAsyncDisposable
{
    /// <summary>State-file mechanism key for the microphone (docs/state-schema.md).</summary>
    internal const string MicMechanism = "mic";

    /// <summary>State-file mechanism key for the Bluetooth radio (docs/state-schema.md).</summary>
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
    private readonly object gate = new();
    private readonly Dictionary<string, PendingChange> pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> locallyChanged = new(StringComparer.Ordinal);

    /// <summary>
    /// The action that undoes each locally changed mechanism. The pending request may already
    /// have reached the service, so the undo cannot rely on that queue still holding it.
    /// </summary>
    private readonly Dictionary<string, string> undoActions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim wake = new(0, int.MaxValue);
    private readonly SemaphoreSlim flushGate = new(1, 1);

    private CancellationTokenSource? stop;
    private Task? heartbeatLoop;
    private Task? recordLoop;
    private int started;
    private int disposed;
    private long nextVersion;

    private bool? serviceAvailable;
    private bool degradedNotified;
    private volatile bool heartbeatConfirmed;

    /// <summary>
    /// The pending count the last <c>recovery.pending</c> line reported, or -1 when nothing is
    /// pending. The heartbeat runs every few seconds, so logging the same pending state each time
    /// turns one muted microphone into hundreds of identical lines.
    /// </summary>
    private int loggedPendingCount = -1;

    /// <summary>Creates the reporter over a private pipe name and options; used by tests.</summary>
    /// <param name="logger">The app log.</param>
    /// <param name="options">Timing and transport policy.</param>
    /// <param name="notify">Optional degraded-state notification sink (title, message).</param>
    /// <param name="localUndo">
    /// Optional in-session undo used when the service cannot restore. It receives the state
    /// mechanism key and returns true only when the prior state is back.
    /// </param>
    /// <param name="client">
    /// Optional IPC client to share with other privileged callers. When supplied, the reporter
    /// owns and disposes it; the service serves one connection at a time, so sharing keeps an
    /// action from waiting behind the live recovery pipe.
    /// </param>
    public AppRecoveryReporter(
        ILogger logger,
        AppRecoveryOptions? options = null,
        Action<string, string>? notify = null,
        Func<string, bool>? localUndo = null,
        IpcClient? client = null)
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.options = options ?? AppRecoveryOptions.Default;
        this.notify = notify;
        this.localUndo = localUndo;
        this.client = client ?? new IpcClient(this.options.ClientOptions, logger);
    }

    /// <summary>The app session id sent with every heartbeat.</summary>
    public Guid AppInstanceId { get; } = Guid.NewGuid();

    /// <summary>True once the heartbeat and record loops are running.</summary>
    public bool IsStarted => Volatile.Read(ref started) != 0;

    /// <summary>Starts the heartbeat and record loops. Safe to call once.</summary>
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

    /// <summary>
    /// Dispatcher observer: queues a record or a forget. Must return immediately.
    /// </summary>
    /// <param name="completed">The action outcome just published.</param>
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

    /// <summary>True when this session has a locally applied change for the mechanism.</summary>
    /// <param name="mechanism">State-file mechanism key, for example <c>mic</c>.</param>
    public bool HasLocalChange(string mechanism)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mechanism);
        lock (gate)
        {
            return locallyChanged.Contains(mechanism);
        }
    }

    /// <summary>
    /// Manual restore: delivers queued records, then asks the service to restore everything.
    /// </summary>
    /// <param name="cancellationToken">Caller budget.</param>
    public async ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(
        CancellationToken cancellationToken)
    {
        await FlushAsync(cancellationToken).ConfigureAwait(false);
        var outcome = await RequestRestoreAsync(cancellationToken).ConfigureAwait(false);
        return await UndoLocallyIfNeededAsync(outcome, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Clean exit: stop the loops, deliver what can still be delivered, and ask the service to
    /// restore everything. Safe to call once; the client is disposed afterwards.
    /// </summary>
    /// <param name="cancellationToken">Whole-shutdown budget.</param>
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

            outcome = await RequestRestoreAsync(cancellationToken).ConfigureAwait(false);
            outcome = await UndoLocallyIfNeededAsync(outcome, cancellationToken)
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
            if (TryUndoLocally(outcome, out var undone))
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

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        await StopLoopsAsync(CancellationToken.None).ConfigureAwait(false);
        await DisposeClientAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Turns a completed action into a recovery change, or null when the action changed nothing
    /// the service owns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the mic and Bluetooth device ids are understood today. The decision uses per-item
    /// readback, not the requested action: a repeat <c>mic.off</c> on an already-muted
    /// microphone changed nothing and must not record a prior "unmuted" state, because restoring
    /// it later would open a microphone the user had muted. The same rule keeps a repeat
    /// <c>bluetooth.off</c> from claiming the radio was on.
    /// </para>
    /// <para>
    /// An <c>mic.off</c> with no active endpoint still records: the off-state guard will mute a
    /// microphone that appears later, and that change belongs to this session too.
    /// </para>
    /// </remarks>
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

    /// <summary>
    /// Turns a Bluetooth action into the radio record, using the same "only a real change is a
    /// record" rule as the microphone.
    /// </summary>
    /// <remarks>
    /// The schema stores one mechanism entry per key, so the record is aggregate: <c>on</c> means
    /// "at least one radio was on before the cut". The reference host has a single radio; on a
    /// machine with several, the restorer puts every radio into that recorded state.
    /// </remarks>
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
                if (!state!.StateUsable)
                {
                    ReportDegraded(
                        "The service cannot use its recovery state file, so changes may not be undone.");
                }
                else if (state.RestorePending)
                {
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

    /// <summary>Delivers every queued change; false when one failed and stays queued.</summary>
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
                    return true;
                }

                var payload = JsonSerializer.SerializeToElement(
                    new IpcRecordPayload
                    {
                        ActionId = item.ActionId,
                        Mechanism = item.Mechanism,
                        PriorState = item.PriorState,
                        RestoreRequired = item.RestoreRequired,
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

                lock (gate)
                {
                    if (pending.TryGetValue(item.Mechanism, out var current)
                        && current.Version == item.Version)
                    {
                        pending.Remove(item.Mechanism);
                    }
                }
            }
        }
        finally
        {
            flushGate.Release();
        }
    }

    private async ValueTask<RecoveryRestoreOutcome> RequestRestoreAsync(
        CancellationToken cancellationToken)
    {
        var outcome = await RecoveryWire.RestoreAsync(client, cancellationToken).ConfigureAwait(false);

        if (outcome.Answered)
        {
            MarkAvailable();
        }

        if (outcome.CompletedFully)
        {
            lock (gate)
            {
                locallyChanged.Clear();
                undoActions.Clear();
                degradedNotified = false;
            }
        }

        return outcome;
    }

    /// <summary>
    /// Last-resort undo when the service cannot be reached: puts the mechanism back in this
    /// session and queues a forget, so a stale record cannot undo the undo later.
    /// </summary>
    /// <remarks>
    /// Only an unreachable service triggers this. When the service answered, it owns the retry
    /// and its record must stay intact; guessing which entry it restored would risk unmuting a
    /// microphone twice or clearing a record that is still needed.
    /// </remarks>
    private async ValueTask<RecoveryRestoreOutcome> UndoLocallyIfNeededAsync(
        RecoveryRestoreOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (!TryUndoLocally(outcome, out var undone))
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

    /// <summary>
    /// Puts every locally changed mechanism back in this session and queues a forget, without
    /// waiting for the link. Returns false when the outcome already answered or no undo worked.
    /// </summary>
    private bool TryUndoLocally(RecoveryRestoreOutcome outcome, out RecoveryRestoreOutcome updated)
    {
        updated = outcome;

        if (outcome.Answered || localUndo is null)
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

            mechanisms = locallyChanged.ToArray();
        }

        var undone = new List<string>(mechanisms.Length);
        foreach (var mechanism in mechanisms)
        {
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

    /// <summary>
    /// Clears local claims for changes the service already restored on its own.
    /// </summary>
    /// <remarks>
    /// The heartbeat response is authoritative only when the service reports a usable file with
    /// nothing pending and this reporter has no queued change. A queued change may simply not
    /// have reached the service yet; dropping it would lose the only copy of the undo.
    /// </remarks>
    private void ClearLocalClaimsRestoredByService()
    {
        int cleared;
        lock (gate)
        {
            if (pending.Count != 0 || locallyChanged.Count == 0)
            {
                return;
            }

            cleared = locallyChanged.Count;
            locallyChanged.Clear();
            undoActions.Clear();
            degradedNotified = false;
        }

        logger.Info(
            "Recovery: the service has nothing pending; cleared " + cleared
                + " local claim(s) it already restored.",
            "recovery.reconciled");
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

    /// <summary>One queued record or forget request for one mechanism.</summary>
    internal sealed record PendingChange
    {
        /// <summary>State-file mechanism key.</summary>
        public required string Mechanism { get; init; }

        /// <summary>Action that produced the change, for the audit log.</summary>
        public required string ActionId { get; init; }

        /// <summary>State to restore, meaningful when <see cref="RestoreRequired"/> is true.</summary>
        public required string PriorState { get; init; }

        /// <summary>True to record, false to forget.</summary>
        public required bool RestoreRequired { get; init; }

        /// <summary>
        /// The action that puts this mechanism back if the service cannot. Used by the
        /// last-resort local undo after the request may already have reached the service.
        /// </summary>
        public required string UndoActionId { get; init; }

        /// <summary>Ordering token so a newer request is not removed by an older success.</summary>
        public long Version { get; init; }
    }
}
