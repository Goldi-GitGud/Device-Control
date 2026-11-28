namespace DeviceControl.Core.Actions;

/// <summary>
/// Outcome of an action request.
/// </summary>
public enum ActionStatus
{
    /// <summary>The requested change was applied and read back successfully.</summary>
    Ok = 0,

    /// <summary>Some items succeeded and some failed. Per-item results are attached to the outcome.</summary>
    Partial = 1,

    /// <summary>The action failed, timed out, was cancelled, or violated the handler contract.</summary>
    Failed = 2,
}

/// <summary>
/// Why an action did not produce a successful outcome.
/// </summary>
public enum ActionFailureKind
{
    /// <summary>The dispatcher's per-request timeout expired.</summary>
    TimedOut = 0,

    /// <summary>The caller's cancellation token, or dispatcher shutdown, cancelled the request.</summary>
    Cancelled = 1,

    /// <summary>The handler threw instead of returning a result.</summary>
    HandlerError = 2,

    /// <summary>The handler returned a result that violated the readback or partial-result contract.</summary>
    ContractViolation = 3,

    /// <summary>
    /// A request with the same action id was accepted inside the repeat-guard window.
    /// The handler was not invoked and no state changed. A result is still published to observers.
    /// </summary>
    SuppressedByRepeatGuard = 4,
}
