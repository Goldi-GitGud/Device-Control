namespace DeviceControl.Core.Actions;

/// <summary>
/// Executes exactly one selected mechanism for an action.
/// </summary>
/// <remarks>
/// <para>
/// A handler represents one mechanism (for example endpoint mute, radio off, device disable,
/// or shell execute). It must never silently fall back to a different mechanism: if the selected
/// mechanism fails, return <see cref="ActionStatus.Failed"/> with a message/detail that names the
/// mechanism. The dispatcher reports that failure as-is.
/// </para>
/// <para>
/// <b>Idempotency:</b> applying the same requested state twice is safe. A handler may verify that
/// the target is already in the requested state and return it without changing anything.
/// </para>
/// <para>
/// <b>Readback contract:</b> the handler must read the actual state after the change and return it
/// in <see cref="ActionHandlerResult.VerifiedState"/>. It must never echo the requested state or the
/// state it attempted to apply. If readback is impossible, return a failed result with a null
/// verified state. A result with <see cref="ActionStatus.Ok"/> and no verified state is converted by
/// the dispatcher to a <see cref="ActionFailureKind.ContractViolation"/> failure.
/// </para>
/// <para>
/// <b>Partial results:</b> a handler that changes several items (for example all capture endpoints)
/// returns <see cref="ActionStatus.Partial"/> with one <see cref="ActionItemResult"/> per item. The
/// dispatcher rejects a partial result without item results.
/// </para>
/// <para>
/// <b>Cancellation and concurrency:</b> observe the supplied cancellation token; the dispatcher
/// cancels it on caller cancellation, timeout, or shutdown. The same action id and device key are
/// never executed concurrently, but different device keys may execute in parallel, so handlers
/// should be thread-safe across independent targets.
/// </para>
/// </remarks>
public interface IActionHandler
{
    /// <summary>
    /// Stable human-readable mechanism label used in logs and notifications
    /// (for example <c>device-disable</c>, <c>radio</c>, <c>endpoint-mute</c>, or <c>shell-execute</c>).
    /// </summary>
    string Mechanism { get; }

    /// <summary>
    /// Applies the selected mechanism and returns the state that was read back.
    /// </summary>
    /// <param name="context">The action id, device key, layer, and trigger for this invocation.</param>
    /// <param name="cancellationToken">Cancelled on caller cancellation, timeout, or dispatcher shutdown.</param>
    /// <returns>The verified outcome. Never return a state that was not read back.</returns>
    ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken);
}
