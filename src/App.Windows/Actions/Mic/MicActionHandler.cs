using DeviceControl.Core.Actions;
using DeviceControl.Core.Audio;

namespace DeviceControl.App.Windows.Actions.Mic;

/// <summary>
/// The mic cut: mute every active capture endpoint (L1) in the user session, read the state
/// back, and keep new endpoints muted while the mic is off.
/// </summary>
/// <remarks>
/// <para>
/// <b>Mechanism.</b> <c>endpoint-mute</c>, the L1 mechanism selected for the mic (PLAN §5/§6,
/// owner decision 4). L2 all-capture device disable is deliberately not implemented: it did not
/// stop capture on the reference host and adds a permanent-lockout risk (D33).
/// </para>
/// <para>
/// <b>Every endpoint, then readback.</b> One result item is produced per active capture
/// endpoint. A change is accepted only when a readback returns the requested state; the wait is
/// bounded and allows for an endpoint that reports the new mute late
/// (<see cref="CaptureEndpointMute"/>). If an endpoint still disagrees after that wait, the
/// result is <c>Partial</c> or <c>Failed</c> with the endpoint and reason in the detail; there is
/// no silent fallback to L2 and no success claim.
/// </para>
/// <para>
/// <b>Off-state guard.</b> After a successful or partial off, a timer re-scans for newly active
/// capture endpoints and mutes them until an <c>mic.on</c> succeeds. The guard never unmutes and
/// never claims success: every failure is reported through the diagnostics sink. It runs only
/// while the app is alive; reboot and crash recovery belong to the service (M2-5).
/// </para>
/// <para>
/// <b>Why endpoint mute.</b> Mute is a property of the endpoint, not of an individual stream, so
/// an application already recording and an application that opens the microphone afterwards are
/// both silenced. That property is what the M0 functional check measured.
/// </para>
/// </remarks>
public sealed class MicActionHandler : IActionHandler, IDisposable
{
    /// <summary>The stable mechanism label reported to the dispatcher and the tray.</summary>
    public const string MechanismName = "endpoint-mute";

    /// <summary>The off action registered by <see cref="MicActionHandlerProvider"/>.</summary>
    public const string OffActionId = "mic.off";

    /// <summary>The on action registered by <see cref="MicActionHandlerProvider"/>.</summary>
    public const string OnActionId = "mic.on";

    /// <summary>The toggle action registered by <see cref="MicActionHandlerProvider"/>.</summary>
    public const string ToggleActionId = "mic.toggle";

    /// <summary>
    /// How often the off-state guard re-scans for new capture endpoints. Two seconds is fast
    /// enough that a hot-plugged microphone is muted before a typical call starts, and cheap
    /// enough that the scan is not noticeable.
    /// </summary>
    public static readonly TimeSpan DefaultGuardInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Minimum gap between repeated guard failure lines. A guard that cannot mute (for example
    /// while the audio service is restarting) retries every tick; the first failure is always
    /// reported, and the rest are rate-limited so a broken endpoint cannot fill the log.
    /// </summary>
    private static readonly long GuardFailureReportIntervalTicks = TimeSpan.FromSeconds(30).Ticks;

    private readonly ICaptureEndpointSource source;
    private readonly Action<string>? diagnostics;
    private readonly TimeSpan guardInterval;
    private readonly CaptureEndpointMute mute;
    private readonly object gate = new();

    private System.Threading.Timer? guardTimer;
    private bool guardArmed;
    private long lastGuardFailureReportTicks;
    private int disposed;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="source">Endpoint source; defaults to the real Core Audio implementation.</param>
    /// <param name="diagnostics">Sink for guard messages. A guard failure is never silent.</param>
    /// <param name="guardInterval">
    /// Off-state guard period. Zero or a negative value arms the guard without a timer, which is
    /// the deterministic test path.
    /// </param>
    /// <param name="mute">
    /// Set-and-verify helper; defaults to a one-second bounded wait shared by the app and the
    /// service. Tests pass a zero-timeout instance to skip the wait.
    /// </param>
    public MicActionHandler(
        ICaptureEndpointSource? source = null,
        Action<string>? diagnostics = null,
        TimeSpan? guardInterval = null,
        CaptureEndpointMute? mute = null)
    {
        this.source = source ?? new CoreAudioCaptureEndpointSource();
        this.diagnostics = diagnostics;
        this.guardInterval = guardInterval ?? DefaultGuardInterval;
        this.mute = mute ?? CaptureEndpointMute.Default;
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <inheritdoc />
    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryParseCommand(context.ActionId, out var command))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"MIC action '{context.ActionId}' is not handled by the endpoint-mute mechanism.",
                "Only mic.off, mic.on, and mic.toggle are handled here."));
        }

        lock (gate)
        {
            // A request that waited behind the guard or another mic action may already have
            // been cancelled; do not touch the endpoints in that case.
            cancellationToken.ThrowIfCancellationRequested();

            var outcome = ApplyLocked(command, cancellationToken);
            UpdateGuardLocked(outcome);
            return ValueTask.FromResult(outcome.Result);
        }
    }

    /// <summary>
    /// Disarms the off-state capture guard without mutating any endpoint. Called before
    /// service-driven restore or app shutdown so the guard does not re-mute an unmuted mic.
    /// </summary>
    public void DisarmGuard()
    {
        lock (gate)
        {
            DisarmGuardLocked();
        }
    }

    /// <summary>
    /// Runs one guard scan immediately. Test seam: the timer path calls the same method.
    /// </summary>
    internal void RunGuardNow() => GuardTick(null);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        lock (gate)
        {
            DisarmGuardLocked();
        }
    }

    private (ActionHandlerResult Result, bool? TargetMuted) ApplyLocked(
        MicCommand command,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ICaptureEndpoint> endpoints;
        try
        {
            endpoints = source.GetActiveCaptureEndpoints();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (ActionHandlerResult.Failed(
                $"MIC {Describe(command)} (endpoint-mute) could not enumerate capture endpoints.",
                exception.GetType().Name + ": " + exception.Message), null);
        }

        try
        {
            if (endpoints.Count == 0)
            {
                // Nothing to mute is an honest no-op, not a failure: the microphone cannot be
                // heard through an endpoint that does not exist. The guard still arms for an
                // explicit off so a microphone plugged in next is muted.
                var targetForEmpty = command switch
                {
                    MicCommand.Off => true,
                    MicCommand.On => false,
                    _ => (bool?)null,
                };

                return (ActionHandlerResult.Ok(
                    "no active capture endpoints",
                    $"MIC {Describe(command)} (endpoint-mute): no active capture endpoints."),
                    targetForEmpty);
            }

            var targetMuted = command switch
            {
                MicCommand.Off => true,
                MicCommand.On => false,
                _ => guardArmed ? false : ShouldMuteForToggle(endpoints),
            };

            var items = new List<ActionItemResult>(endpoints.Count);
            foreach (var endpoint in endpoints)
            {
                cancellationToken.ThrowIfCancellationRequested();
                items.Add(ApplyToEndpoint(endpoint, targetMuted));
            }

            var failed = items.Where(item => item.Status != ActionStatus.Ok).ToArray();
            if (targetMuted && failed.Length > 0)
            {
                items = FilterInactiveFailedItems(items);
                if (items.Count == 0)
                {
                    return (ActionHandlerResult.Ok(
                        "no active capture endpoints",
                        $"MIC {Describe(command)} (endpoint-mute): no active capture endpoints."),
                        true);
                }

                failed = items.Where(item => item.Status != ActionStatus.Ok).ToArray();
            }

            var okCount = items.Count - failed.Length;
            var status = failed.Length == 0
                ? ActionStatus.Ok
                : okCount == 0
                    ? ActionStatus.Failed
                    : ActionStatus.Partial;

            var stateWord = targetMuted ? "muted" : "unmuted";
            return (new ActionHandlerResult
            {
                Status = status,
                // A failed item may still have been read, but the aggregate only claims what the
                // successful readbacks prove.
                VerifiedState = okCount == 0 ? null : $"{stateWord} {okCount}/{items.Count} endpoint(s)",
                Message = failed.Length == 0
                    ? $"MIC {DescribeTarget(targetMuted)} (endpoint-mute)"
                    : $"MIC {DescribeTarget(targetMuted)} (endpoint-mute): "
                        + $"{failed.Length} of {items.Count} endpoint(s) failed.",
                Detail = failed.Length == 0
                    ? null
                    : string.Join("; ", failed.Select(item => item.ItemId + ": " + (item.Detail ?? item.Message))),
                Items = items,
            }, targetMuted);
        }
        finally
        {
            foreach (var endpoint in endpoints)
            {
                endpoint.Dispose();
            }
        }
    }

    private List<ActionItemResult> FilterInactiveFailedItems(List<ActionItemResult> items)
    {
        IReadOnlyList<ICaptureEndpoint> rescanEndpoints;
        try
        {
            rescanEndpoints = source.GetActiveCaptureEndpoints();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics?.Invoke(
                "mic: endpoint re-scan failed: " + exception.GetType().Name + ": " + exception.Message);
            return items;
        }

        HashSet<string> stillActiveIds;
        try
        {
            stillActiveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var endpoint in rescanEndpoints)
            {
                stillActiveIds.Add(endpoint.Id);
            }
        }
        finally
        {
            foreach (var endpoint in rescanEndpoints)
            {
                endpoint.Dispose();
            }
        }

        var remainingItems = new List<ActionItemResult>(items.Count);
        foreach (var item in items)
        {
            if (item.Status == ActionStatus.Ok || stillActiveIds.Contains(item.ItemId))
            {
                remainingItems.Add(item);
                continue;
            }

            diagnostics?.Invoke($"mic: endpoint {item.ItemId} became inactive while muting; excluding from readback.");
        }

        return remainingItems;
    }

    private ActionItemResult ApplyToEndpoint(ICaptureEndpoint endpoint, bool targetMuted)
    {
        var outcome = mute.Apply(endpoint, targetMuted);

        if (!outcome.Verified)
        {
            return new ActionItemResult
            {
                ItemId = endpoint.Id,
                Status = ActionStatus.Failed,
                PriorState = outcome.PriorState is bool prior ? DescribeMuteState(prior) : null,
                VerifiedState = outcome.ReadBack is bool readBack ? DescribeMuteState(readBack) : null,
                Message = "endpoint did not reach the requested mute state",
                Detail = outcome.Failure,
            };
        }

        return new ActionItemResult
        {
            ItemId = endpoint.Id,
            Status = ActionStatus.Ok,
            PriorState = outcome.PriorState is bool verifiedPrior
                ? DescribeMuteState(verifiedPrior)
                : null,
            VerifiedState = targetMuted ? "muted" : "unmuted",
            Message = outcome.Changed
                ? (targetMuted ? "muted" : "unmuted")
                : "already " + (targetMuted ? "muted" : "unmuted"),
        };
    }

    private static string DescribeMuteState(bool muted) => muted ? "muted" : "unmuted";

    private bool ShouldMuteForToggle(IReadOnlyList<ICaptureEndpoint> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            try
            {
                if (!endpoint.IsMuted)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A state we cannot read is not a reason to leave the microphone open.
                diagnostics?.Invoke(
                    "mic toggle: could not read " + endpoint.Id + ": "
                        + exception.GetType().Name + ": " + exception.Message);
                return true;
            }
        }

        return false;
    }

    private void UpdateGuardLocked((ActionHandlerResult Result, bool? TargetMuted) outcome)
    {
        // A failed change is not evidence that the previous state changed. Leave the guard as it
        // was: an armed guard keeps retrying, a disarmed one does not start muting by accident.
        if (outcome.Result.Status == ActionStatus.Failed || outcome.TargetMuted is not bool targetMuted)
        {
            return;
        }

        if (targetMuted)
        {
            ArmGuardLocked();
        }
        else
        {
            DisarmGuardLocked();
        }
    }

    private void ArmGuardLocked()
    {
        if (guardArmed || Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        guardArmed = true;
        if (guardInterval <= TimeSpan.Zero)
        {
            return;
        }

        guardTimer = new System.Threading.Timer(GuardTick, state: null, guardInterval, guardInterval);
    }

    private void DisarmGuardLocked()
    {
        guardArmed = false;
        guardTimer?.Dispose();
        guardTimer = null;
    }

    private void GuardTick(object? state)
    {
        _ = state;

        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        lock (gate)
        {
            if (!guardArmed || Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            MuteNewEndpointsLocked();
        }
    }

    private void ReportGuardFailure(string message)
    {
        var now = DateTime.UtcNow.Ticks;
        if (now - lastGuardFailureReportTicks < GuardFailureReportIntervalTicks)
        {
            return;
        }

        lastGuardFailureReportTicks = now;
        diagnostics?.Invoke(message);
    }

    private void MuteNewEndpointsLocked()
    {
        IReadOnlyList<ICaptureEndpoint> endpoints;
        try
        {
            endpoints = source.GetActiveCaptureEndpoints();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ReportGuardFailure(
                "mic guard: endpoint scan failed: "
                    + exception.GetType().Name + ": " + exception.Message);
            return;
        }

        try
        {
            foreach (var endpoint in endpoints)
            {
                var id = endpoint.Id;
                var outcome = mute.Apply(endpoint, targetMuted: true);
                if (!outcome.Verified)
                {
                    ReportGuardFailure(
                        "mic guard: could not mute " + id + ": " + outcome.Failure);
                    continue;
                }

                if (outcome.Changed)
                {
                    diagnostics?.Invoke("mic guard: muted new active endpoint " + id);
                }
            }
        }
        finally
        {
            foreach (var endpoint in endpoints)
            {
                endpoint.Dispose();
            }
        }
    }

    private static bool TryParseCommand(string actionId, out MicCommand command)
    {
        switch (actionId)
        {
            case OffActionId:
                command = MicCommand.Off;
                return true;
            case OnActionId:
                command = MicCommand.On;
                return true;
            case ToggleActionId:
                command = MicCommand.Toggle;
                return true;
            default:
                command = MicCommand.Unknown;
                return false;
        }
    }

    private static string Describe(MicCommand command) => command switch
    {
        MicCommand.Off => "off",
        MicCommand.On => "on",
        _ => "toggle",
    };

    private static string DescribeTarget(bool muted) => muted ? "off" : "on";

    private enum MicCommand
    {
        Unknown = 0,
        Off,
        On,
        Toggle,
    }
}
