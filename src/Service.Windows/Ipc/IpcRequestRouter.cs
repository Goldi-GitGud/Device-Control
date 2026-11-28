using System.Text.Json;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// Turns one decoded request into one response.
/// </summary>
/// <remarks>
/// <para>
/// <b>Defence in depth.</b> The codec already refuses a non-request, an unknown operation and
/// a contract violation, so those branches are unreachable for a frame that arrived over the
/// pipe. They stay here because the router is also the place a future caller (a test, or an
/// in-process caller) could reach without the codec, and because a silent default would be
/// worse than a typed refusal.
/// </para>
/// <para>
/// <b>Read-only is Debug, refusals are Warning.</b> A <c>status</c> probe is noise once
/// heartbeats land, so it does not go to the log at Information. Refusals do, because they
/// are the audit trail D8 asks for. State-changing operations log at Information with the
/// caller identity inside the coordinator.
/// </para>
/// <para>
/// <b>Recovery and action execution are resolved per request.</b> Worker start order is
/// alphabetical, so the IPC worker may be serving before the worker that publishes the
/// coordinator or the action executor. A request in that window is answered <c>Unavailable</c>;
/// it is never treated as a success.
/// </para>
/// </remarks>
public sealed class IpcRequestRouter
{
    private readonly ILogger _logger;
    private readonly int _serviceProcessId;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly Func<RecoveryCoordinator?> _recovery;
    private readonly Func<IActionCommandExecutor?> _actions;

    /// <summary>Creates a router.</summary>
    /// <param name="logger">The service log.</param>
    /// <param name="serviceProcessId">Process id reported by <c>status</c>.</param>
    /// <param name="startedAtUtc">UTC start time reported by <c>status</c>.</param>
    /// <param name="recovery">
    /// Resolves the recovery coordinator per request. Null uses the process-wide coordinator,
    /// which is how the production worker is composed; a test supplies its own.
    /// </param>
    /// <param name="actions">
    /// Resolves the privileged action executor per request. Null uses the process-wide executor,
    /// for the same reason as <paramref name="recovery"/>.
    /// </param>
    public IpcRequestRouter(
        ILogger logger,
        int serviceProcessId,
        DateTimeOffset startedAtUtc,
        Func<RecoveryCoordinator?>? recovery = null,
        Func<IActionCommandExecutor?>? actions = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _serviceProcessId = serviceProcessId;
        _startedAtUtc = startedAtUtc;
        _recovery = recovery ?? (static () => RecoveryServices.Current);
        _actions = actions ?? (static () => ActionServices.Current);
    }

    /// <summary>Routes one request.</summary>
    /// <param name="request">A decoded request envelope.</param>
    /// <param name="caller">The resolved pipe caller, for the log.</param>
    /// <param name="cancellationToken">Budget token supplied by the server.</param>
    public ValueTask<IpcEnvelope> RouteAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        if (request.MessageType != IpcMessageType.Request)
        {
            _logger.Warning(
                "IPC refused a " + request.MessageType + " message from " + caller.Describe() + ".",
                "ipc.request.refused");
            return ValueTask.FromResult(
                IpcMessages.Failure(request, IpcErrorCode.Malformed, "A client may only send requests."));
        }

        var operation = request.Operation;
        if (!IpcOperations.IsAllowed(operation))
        {
            _logger.Warning(
                "IPC refused an operation outside the allowlist from " + caller.Describe() + ".",
                "ipc.request.refused");
            return ValueTask.FromResult(
                IpcMessages.Failure(
                    request,
                    IpcErrorCode.UnknownOperation,
                    "The operation is not in the allowlist."));
        }

        if (!IpcOperations.IsImplemented(operation))
        {
            _logger.Info(
                "IPC " + operation + " from " + caller.Describe() + " answered unavailable.",
                "ipc.request.unavailable");
            return ValueTask.FromResult(
                IpcMessages.Failure(
                    request,
                    IpcErrorCode.Unavailable,
                    "The operation is reserved and is not implemented in this build."));
        }

        return operation switch
        {
            IpcOperations.Status => ValueTask.FromResult(Status(request, caller)),
            IpcOperations.Heartbeat => HeartbeatAsync(request, caller, cancellationToken),
            IpcOperations.Record => RecordAsync(request, caller, cancellationToken),
            IpcOperations.Restore => RestoreAsync(request, caller, cancellationToken),
            IpcOperations.Action => ActionAsync(request, caller, cancellationToken),
            _ => RefuseUnrouted(request, caller),
        };
    }

    private IpcEnvelope Status(IpcEnvelope request, PipeCallerIdentity caller)
    {
        _logger.Debug("IPC status from " + caller.Describe() + ".", "ipc.request.status");

        var payload = JsonSerializer.SerializeToElement(
            new IpcStatusPayload
            {
                ServiceProcessId = _serviceProcessId,
                StartedAtUtc = _startedAtUtc,
            },
            IpcJson.Options);

        return IpcMessages.Success(request, payload);
    }

    private async ValueTask<IpcEnvelope> HeartbeatAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        if (!IpcPayload.TryRead(request.Payload, out IpcHeartbeatPayload? payload, out var problem))
        {
            _logger.Warning(
                "IPC heartbeat from " + caller.Describe() + " was malformed: " + problem,
                "ipc.request.refused");
            return IpcMessages.Failure(request, IpcErrorCode.Malformed, problem!);
        }

        var recovery = ResolveRecovery(request, caller);
        if (recovery is null)
        {
            return RecoveryUnavailable(request);
        }

        try
        {
            var snapshot = await recovery
                .HeartbeatAsync(payload!, caller.Describe(), cancellationToken)
                .ConfigureAwait(false);
            return IpcMessages.Success(request, SerializeSnapshot(snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return InternalFailure(request, "heartbeat", caller, exception);
        }
    }

    private async ValueTask<IpcEnvelope> RecordAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        if (!IpcPayload.TryRead(request.Payload, out IpcRecordPayload? payload, out var problem))
        {
            _logger.Warning(
                "IPC record from " + caller.Describe() + " was malformed: " + problem,
                "ipc.request.refused");
            return IpcMessages.Failure(request, IpcErrorCode.Malformed, problem!);
        }

        var recovery = ResolveRecovery(request, caller);
        if (recovery is null)
        {
            return RecoveryUnavailable(request);
        }

        try
        {
            var result = await recovery
                .RecordAsync(payload!, caller.Describe(), cancellationToken)
                .ConfigureAwait(false);

            if (!result.Succeeded)
            {
                return IpcMessages.Failure(
                    request,
                    result.InvalidRequest ? IpcErrorCode.Malformed : IpcErrorCode.Internal,
                    "The change was not recorded: " + (result.Failure ?? "unknown reason"));
            }

            return IpcMessages.Success(request, SerializeSnapshot(result.Snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return InternalFailure(request, "record", caller, exception);
        }
    }

    private async ValueTask<IpcEnvelope> RestoreAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        if (request.Payload is not null)
        {
            _logger.Warning(
                "IPC restore from " + caller.Describe() + " carried an unexpected payload.",
                "ipc.request.refused");
            return IpcMessages.Failure(
                request,
                IpcErrorCode.Malformed,
                "restore takes no payload.");
        }

        var recovery = ResolveRecovery(request, caller);
        if (recovery is null)
        {
            return RecoveryUnavailable(request);
        }

        try
        {
            var report = await recovery
                .RestoreAllAsync("manual", cancellationToken)
                .ConfigureAwait(false);

            var payload = new IpcRestoreResultPayload
            {
                Restored = report.RestoredCount,
                Skipped = report.SkippedCount,
                Failed = report.FailedCount,
                Remaining = report.RemainingCount,
                StateWritten = report.StateWritten,
                RefusalReason = report.RefusalReason,
            };

            return IpcMessages.Success(
                request,
                JsonSerializer.SerializeToElement(payload, IpcJson.Options));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return InternalFailure(request, "restore", caller, exception);
        }
    }

    private async ValueTask<IpcEnvelope> ActionAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        if (!IpcPayload.TryRead(request.Payload, out IpcActionPayload? payload, out var problem))
        {
            _logger.Warning(
                "IPC action from " + caller.Describe() + " was malformed: " + problem,
                "ipc.request.refused");
            return IpcMessages.Failure(request, IpcErrorCode.Malformed, problem!);
        }

        if (!IpcActionRules.IsExecutableActionId(payload!.ActionId))
        {
            _logger.Warning(
                "IPC action from " + caller.Describe() + " named an id outside the device catalog.",
                "ipc.request.refused");
            return IpcMessages.Failure(
                request,
                IpcErrorCode.Malformed,
                "actionId must be a built-in device action id such as camera.off.");
        }

        if (!IpcActionRules.IsWellFormedTrigger(payload.Trigger))
        {
            _logger.Warning(
                "IPC action from " + caller.Describe() + " carried a trigger that is not a token.",
                "ipc.request.refused");
            return IpcMessages.Failure(
                request,
                IpcErrorCode.Malformed,
                "trigger must be a lowercase token such as hotkey.");
        }

        var executor = ResolveActions(request, caller);
        if (executor is null)
        {
            return ActionsUnavailable(request);
        }

        if (!executor.CanExecute(payload.ActionId))
        {
            // The operation exists; this build just does not own that family (mic and the
            // radios still run in the app). Unavailable is honest: nothing was attempted.
            _logger.Warning(
                "IPC action " + payload.ActionId + " from " + caller.Describe()
                    + " is not executable in this build.",
                "ipc.request.refused");
            return IpcMessages.Failure(
                request,
                IpcErrorCode.Unavailable,
                "The service does not execute " + payload.ActionId + " in this build.");
        }

        try
        {
            var outcome = await executor
                .ExecuteAsync(
                    new ActionCommand
                    {
                        ActionId = payload.ActionId,
                        Trigger = payload.Trigger,
                        Caller = caller.Describe(),
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            return IpcMessages.Success(request, SerializeActionOutcome(outcome));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return InternalFailure(request, "action", caller, exception);
        }
    }

    private IActionCommandExecutor? ResolveActions(IpcEnvelope request, PipeCallerIdentity caller)
    {
        var executor = _actions();
        if (executor is not null)
        {
            return executor;
        }

        _logger.Info(
            "IPC " + request.Operation + " from " + caller.Describe()
                + " arrived before action execution was ready.",
            "ipc.request.unavailable");
        return null;
    }

    private static IpcEnvelope ActionsUnavailable(IpcEnvelope request) =>
        IpcMessages.Failure(
            request,
            IpcErrorCode.Unavailable,
            "Action execution is still starting; retry shortly.");

    private RecoveryCoordinator? ResolveRecovery(IpcEnvelope request, PipeCallerIdentity caller)
    {
        var recovery = _recovery();
        if (recovery is not null)
        {
            return recovery;
        }

        _logger.Warning(
            "IPC " + request.Operation + " from " + caller.Describe()
                + " arrived before recovery was ready.",
            "ipc.request.unavailable");
        return null;
    }

    private static IpcEnvelope RecoveryUnavailable(IpcEnvelope request) =>
        IpcMessages.Failure(
            request,
            IpcErrorCode.Unavailable,
            "Recovery is still starting; retry shortly.");

    private IpcEnvelope InternalFailure(
        IpcEnvelope request,
        string operation,
        PipeCallerIdentity caller,
        Exception exception)
    {
        _logger.Error(
            "IPC " + operation + " from " + caller.Describe() + " failed: "
                + exception.GetType().Name + ": " + exception.Message,
            "ipc.request.failed");
        return IpcMessages.Failure(
            request,
            IpcErrorCode.Internal,
            "The service could not complete the operation.");
    }

    private static JsonElement SerializeActionOutcome(ActionCommandOutcome outcome)
    {
        var result = outcome.Result;

        return JsonSerializer.SerializeToElement(
            new IpcActionResultPayload
            {
                Status = result.Status,
                Mechanism = outcome.Mechanism,
                VerifiedState = result.VerifiedState,
                Message = result.Message,
                Detail = result.Detail,

                // PriorState is intentionally dropped: the service already recorded what it
                // changed, and the app must not open a second record for the same device.
                Items = result.Items
                    .Select(item => new IpcActionItemPayload
                    {
                        ItemId = item.ItemId,
                        Status = item.Status,
                        VerifiedState = item.VerifiedState,
                        Message = item.Message,
                        Detail = item.Detail,
                    })
                    .ToArray(),
            },
            IpcJson.Options);
    }

    private static JsonElement SerializeSnapshot(RecoverySnapshot snapshot) =>
        JsonSerializer.SerializeToElement(
            new IpcRecoveryStatePayload
            {
                RestorePending = snapshot.RestorePending,
                PendingCount = snapshot.PendingCount,
                StateUsable = snapshot.StateUsable,
            },
            IpcJson.Options);

    /// <summary>
    /// Answers an implemented operation that this build has no handler for. Unreachable for a
    /// frame that got this far in a released build, but a silent default would hide a routing
    /// mistake, so the refusal is logged like any other.
    /// </summary>
    private ValueTask<IpcEnvelope> RefuseUnrouted(IpcEnvelope request, PipeCallerIdentity caller)
    {
        _logger.Warning(
            "IPC " + request.Operation + " from " + caller.Describe() + " has no handler.",
            "ipc.request.unavailable");
        return ValueTask.FromResult(
            IpcMessages.Failure(
                request,
                IpcErrorCode.Unavailable,
                "The operation has no handler in this build."));
    }
}
