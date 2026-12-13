using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Actions;

public sealed record ActionCommand
{
    public required string ActionId { get; init; }

    public required string Trigger { get; init; }

    public required string Caller { get; init; }

    public string? TargetDevice { get; init; }

    public bool PersistOnCleanExit { get; init; }

    public bool PersistOnReboot { get; init; }
}

public sealed record ActionCommandOutcome
{
    public required string Mechanism { get; init; }

    public required ActionHandlerResult Result { get; init; }
}

public sealed record ActionCompleted
{
    public required DateTimeOffset Timestamp { get; init; }

    public required string ActionId { get; init; }

    public required string DeviceKey { get; init; }

    public required string Trigger { get; init; }

    public required ActionLayer Layer { get; init; }

    public required TimeSpan Duration { get; init; }

    public required ActionResult Result { get; init; }
}

public interface IActionObserver
{
    void OnCompleted(ActionCompleted completed);
}

public sealed record ActionContext
{
    public required string ActionId { get; init; }

    public required string DeviceKey { get; init; }

    public required ActionLayer Layer { get; init; }

    public required string Trigger { get; init; }

    public string? TargetDevice { get; init; }
}

public sealed record ActionDispatcherOptions
{
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan L2Timeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan PanicTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan RepeatGuardWindow { get; init; } = TimeSpan.FromMilliseconds(300);

    public TimeSpan TimeoutFor(ActionLayer layer)
        => layer == ActionLayer.L2Device ? L2Timeout : DefaultTimeout;
}

public enum ActionLayer
{
    L1OperatingSystem = 0,

    L2Device = 1,

    UserSession = 2,
}

public sealed record ActionRequest
{
    public required string ActionId { get; init; }

    public required string DeviceKey { get; init; }

    public required ActionLayer Layer { get; init; }

    public required string Trigger { get; init; }

    public required IActionHandler Handler { get; init; }

    public TimeSpan? Timeout { get; init; }

    public string? TargetDevice { get; init; }
}

public sealed record ActionResult
{
    public required string ActionId { get; init; }

    public required string DeviceKey { get; init; }

    public required ActionLayer Layer { get; init; }

    public required ActionStatus Status { get; init; }

    public required string Mechanism { get; init; }

    public required TimeSpan Duration { get; init; }

    public string? VerifiedState { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }

    public IReadOnlyList<ActionItemResult> Items { get; init; } = Array.Empty<ActionItemResult>();

    public ActionFailureKind? Failure { get; init; }
}

public enum ActionStatus
{
    Ok = 0,

    Partial = 1,

    Failed = 2,
}

public enum ActionFailureKind
{
    TimedOut = 0,

    Cancelled = 1,

    HandlerError = 2,

    ContractViolation = 3,

    SuppressedByRepeatGuard = 4,
}

public interface IActionCommandExecutor
{
    bool CanExecute(string actionId);

    ValueTask<ActionCommandOutcome> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken);
}

public interface IActionHandler
{
    string Mechanism { get; }

    ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken);
}

public interface IActionHandlerProvider
{
    void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config);
}
