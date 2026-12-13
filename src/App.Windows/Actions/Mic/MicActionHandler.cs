using DeviceControl.Core.Actions;
using DeviceControl.Core.Audio;
using DeviceControl.Core.Config;
using DeviceControl.Windows.Audio;

namespace DeviceControl.App.Windows.Actions.Mic;

public sealed class MicActionHandler : IActionHandler, IDisposable
{
    public const string MechanismName = "endpoint-mute";

    public const string OffActionId = "mic.off";

    public const string OnActionId = "mic.on";

    public const string ToggleActionId = "mic.toggle";

    public static readonly TimeSpan DefaultGuardInterval = TimeSpan.FromSeconds(2);

    private static readonly long GuardFailureReportIntervalTicks = TimeSpan.FromSeconds(30).Ticks;

    private readonly ICaptureEndpointSource source;
    private readonly Action<string>? diagnostics;
    private readonly TimeSpan guardInterval;
    private readonly CaptureEndpointMute mute;
    private readonly object gate = new();

    private System.Threading.Timer? guardTimer;
    private bool guardArmed;
    private string? guardTargetDevice;
    private long lastGuardFailureReportTicks;
    private int disposed;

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

    public string Mechanism => MechanismName;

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

            var normalizedTarget = ConfigActionCatalog.IsAutoDeviceTarget(context.TargetDevice)
                ? null
                : context.TargetDevice!.Trim();
            var outcome = ApplyLocked(command, normalizedTarget, cancellationToken);
            UpdateGuardLocked(outcome, normalizedTarget);
            return ValueTask.FromResult(outcome.Result);
        }
    }

    public void DisarmGuard()
    {
        lock (gate)
        {
            DisarmGuardLocked();
        }
    }

    internal void RunGuardNow() => GuardTick(null);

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
        string? targetDevice,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ICaptureEndpoint> allEndpoints;
        try
        {
            allEndpoints = source.GetActiveCaptureEndpoints();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (ActionHandlerResult.Failed(
                $"MIC {Describe(command)} (endpoint-mute) could not enumerate capture endpoints.",
                exception.GetType().Name + ": " + exception.Message), null);
        }

        try
        {
            IReadOnlyList<ICaptureEndpoint> endpoints;
            if (targetDevice is null)
            {
                endpoints = allEndpoints;
            }
            else
            {
                if (!TrySelectEndpoints(allEndpoints, targetDevice, out endpoints, out var targetError))
                {
                    return (ActionHandlerResult.Failed(
                        $"MIC {Describe(command)} (endpoint-mute): {targetError}",
                        "Verify the selected microphone is connected or reset the target to 'auto'."), null);
                }
            }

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
            foreach (var endpoint in allEndpoints)
            {
                endpoint.Dispose();
            }
        }
    }

    private static bool TrySelectEndpoints(
        IReadOnlyList<ICaptureEndpoint> candidates,
        string target,
        out IReadOnlyList<ICaptureEndpoint> selected,
        out string error)
    {
        var byId = candidates.FirstOrDefault(e =>
            string.Equals(e.Id, target, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
        {
            selected = [byId];
            error = string.Empty;
            return true;
        }

        var byName = candidates
            .Where(e => !string.IsNullOrWhiteSpace(e.DisplayName)
                && string.Equals(e.DisplayName, target, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (byName.Length == 1)
        {
            selected = byName;
            error = string.Empty;
            return true;
        }

        selected = Array.Empty<ICaptureEndpoint>();
        error = byName.Length > 1
            ? $"multiple active microphones match '{target}'; select by exact device ID."
            : $"target microphone '{target}' was not found.";
        return false;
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

    private void UpdateGuardLocked(
        (ActionHandlerResult Result, bool? TargetMuted) outcome,
        string? targetDevice)
    {
        // A failed change is not evidence that the previous state changed. Leave the guard as it
        // was: an armed guard keeps retrying, a disarmed one does not start muting by accident.
        if (outcome.Result.Status == ActionStatus.Failed || outcome.TargetMuted is not bool targetMuted)
        {
            return;
        }

        if (targetMuted)
        {
            guardTargetDevice = targetDevice;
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
        guardTargetDevice = null;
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
                if (guardTargetDevice is { } target
                    && !string.Equals(id, target, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(endpoint.DisplayName, target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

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
