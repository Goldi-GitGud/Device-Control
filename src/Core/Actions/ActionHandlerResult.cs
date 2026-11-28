namespace DeviceControl.Core.Actions;

/// <summary>
/// One item changed by a multi-target action.
/// </summary>
public sealed record ActionItemResult
{
    /// <summary>Stable item identifier (for example an endpoint or device instance id).</summary>
    public required string ItemId { get; init; }

    /// <summary>Outcome for this item.</summary>
    public required ActionStatus Status { get; init; }

    /// <summary>The state read back for this item, if it could be read.</summary>
    public string? VerifiedState { get; init; }

    /// <summary>
    /// The state read before the change, if the handler could read it.
    /// </summary>
    /// <remarks>
    /// Recovery uses this to tell "muted a microphone that was open" apart from "found it
    /// already muted": only the first is a change the service must undo. Null means the handler
    /// did not read a prior state, not that nothing changed.
    /// </remarks>
    public string? PriorState { get; init; }

    /// <summary>Human-readable summary for this item.</summary>
    public string? Message { get; init; }

    /// <summary>Optional diagnostic detail for this item.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// Result returned by an <see cref="IActionHandler"/>.
/// </summary>
/// <remarks>
/// <see cref="VerifiedState"/> must come from reading the target after the change. It is not the
/// requested or attempted state. The dispatcher adds action id, layer, mechanism, duration, and
/// timestamp when it publishes the final <see cref="ActionResult"/>.
/// </remarks>
public sealed record ActionHandlerResult
{
    /// <summary>Outcome of this invocation.</summary>
    public required ActionStatus Status { get; init; }

    /// <summary>
    /// The state read back after the change. Required for <see cref="ActionStatus.Ok"/>.
    /// Null only when readback was impossible.
    /// </summary>
    public string? VerifiedState { get; init; }

    /// <summary>Human-readable summary suitable for a log line or tray notification.</summary>
    public string? Message { get; init; }

    /// <summary>Optional diagnostic detail (command output, error code, and so on).</summary>
    public string? Detail { get; init; }

    /// <summary>Per-item outcomes. Required when <see cref="Status"/> is <see cref="ActionStatus.Partial"/>.</summary>
    public IReadOnlyList<ActionItemResult> Items { get; init; } = Array.Empty<ActionItemResult>();

    /// <summary>Creates a successful result with the verified state read back from the target.</summary>
    public static ActionHandlerResult Ok(string verifiedState, string? message = null, string? detail = null)
        => new()
        {
            Status = ActionStatus.Ok,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
        };

    /// <summary>Creates a failed result. Include a message that names the mechanism and what failed.</summary>
    public static ActionHandlerResult Failed(string message, string? detail = null, string? verifiedState = null)
        => new()
        {
            Status = ActionStatus.Failed,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
        };

    /// <summary>Creates a partial result with one item result per changed target.</summary>
    public static ActionHandlerResult Partial(
        string verifiedState,
        IReadOnlyList<ActionItemResult> items,
        string? message = null,
        string? detail = null)
        => new()
        {
            Status = ActionStatus.Partial,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
            Items = items ?? throw new ArgumentNullException(nameof(items)),
        };

    /// <summary>
    /// Builds a result from per-item outcomes and aggregates the overall status:
    /// all ok = <see cref="ActionStatus.Ok"/>, all failed = <see cref="ActionStatus.Failed"/>,
    /// otherwise <see cref="ActionStatus.Partial"/>.
    /// </summary>
    public static ActionHandlerResult FromItems(
        string verifiedState,
        IEnumerable<ActionItemResult> items,
        string? message = null,
        string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(items);

        var list = items as IReadOnlyList<ActionItemResult> ?? items.ToArray();
        if (list.Count == 0)
        {
            throw new ArgumentException("At least one item result is required.", nameof(items));
        }

        var status = list.All(item => item.Status == ActionStatus.Ok)
            ? ActionStatus.Ok
            : list.All(item => item.Status == ActionStatus.Failed)
                ? ActionStatus.Failed
                : ActionStatus.Partial;

        return new ActionHandlerResult
        {
            Status = status,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
            Items = list,
        };
    }
}
