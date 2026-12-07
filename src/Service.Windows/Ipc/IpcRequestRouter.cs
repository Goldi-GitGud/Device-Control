using System.Text.Json;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Ipc;

public sealed class IpcRequestRouter
{
    private readonly ILogger _logger;
    private readonly int _serviceProcessId;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly Func<RecoveryCoordinator?> _recovery;
    private readonly Func<IActionCommandExecutor?> _actions;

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
            IpcOperations.SyncPersistence => SyncPersistenceAsync(request, caller, cancellationToken),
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
                .HeartbeatAsync(payload!, caller.Describe(), cancellationToken, caller.ProcessId)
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

    private async ValueTask<IpcEnvelope> SyncPersistenceAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        if (!IpcPayload.TryRead(request.Payload, out IpcSyncPersistencePayload? payload, out var problem))
        {
            _logger.Warning(
                "IPC syncPersistence from " + caller.Describe() + " was malformed: " + problem,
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
                .SyncPersistenceAsync(payload!, caller.Describe(), cancellationToken)
                .ConfigureAwait(false);

            if (!result.Succeeded)
            {
                return IpcMessages.Failure(
                    request,
                    result.InvalidRequest ? IpcErrorCode.Malformed : IpcErrorCode.Internal,
                    "Persistence flags were not updated: " + (result.Failure ?? "unknown reason"));
            }

            return IpcMessages.Success(request, SerializeSnapshot(result.Snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return InternalFailure(request, "syncPersistence", caller, exception);
        }
    }

    private async ValueTask<IpcEnvelope> RestoreAsync(
        IpcEnvelope request,
        PipeCallerIdentity caller,
        CancellationToken cancellationToken)
    {
        var trigger = RestoreTriggerKind.ManualForceAll;
        if (request.Payload is not null)
        {
            if (!IpcPayload.TryRead(request.Payload, out IpcRestorePayload? restorePayload, out var problem))
            {
                _logger.Warning(
                    "IPC restore from " + caller.Describe() + " was malformed: " + problem,
                    "ipc.request.refused");
                return IpcMessages.Failure(
                    request,
                    IpcErrorCode.Malformed,
                    problem!);
            }

            trigger = restorePayload!.Mode switch
            {
                IpcRestoreMode.CleanExit => RestoreTriggerKind.CleanExit,
                IpcRestoreMode.ManualForceAll => RestoreTriggerKind.ManualForceAll,
                _ => RestoreTriggerKind.ManualForceAll,
            };
        }

        var recovery = ResolveRecovery(request, caller);
        if (recovery is null)
        {
            return RecoveryUnavailable(request);
        }

        try
        {
            var reason = trigger == RestoreTriggerKind.CleanExit ? "clean-exit" : "manual";
            var report = await recovery
                .RestoreAllAsync(reason, trigger, cancellationToken)
                .ConfigureAwait(false);

            var payload = new IpcRestoreResultPayload
            {
                Restored = report.RestoredCount,
                Skipped = report.SkippedCount,
                Failed = report.FailedCount,
                Remaining = report.RemainingCount,
                StateWritten = report.StateWritten,
                RefusalReason = report.RefusalReason,
                Persisted = report.PersistedCount,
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

        if (!IpcActionRules.IsValidTargetDevice(payload.TargetDevice))
        {
            _logger.Warning(
                "IPC action from " + caller.Describe() + " carried a malformed targetDevice.",
                "ipc.request.refused");
            return IpcMessages.Failure(
                request,
                IpcErrorCode.Malformed,
                "targetDevice must be non-empty, without control characters or leading/trailing whitespace.");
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
                        TargetDevice = payload.TargetDevice,
                        PersistOnCleanExit = payload.PersistOnCleanExit,
                        PersistOnReboot = payload.PersistOnReboot,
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
                PersistedCount = snapshot.PersistedCount,
                PersistedFamilies = snapshot.PersistedFamilies,
            },
            IpcJson.Options);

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
