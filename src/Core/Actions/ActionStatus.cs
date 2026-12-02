namespace DeviceControl.Core.Actions;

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
