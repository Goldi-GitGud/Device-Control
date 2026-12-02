namespace DeviceControl.Core.Actions;

public sealed record ActionItemResult
{
    public required string ItemId { get; init; }

    public required ActionStatus Status { get; init; }

    public string? VerifiedState { get; init; }

    public string? PriorState { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }
}

public sealed record ActionHandlerResult
{
    public required ActionStatus Status { get; init; }

    public string? VerifiedState { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }

    public IReadOnlyList<ActionItemResult> Items { get; init; } = Array.Empty<ActionItemResult>();

    public static ActionHandlerResult Ok(string verifiedState, string? message = null, string? detail = null)
        => new()
        {
            Status = ActionStatus.Ok,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
        };

    public static ActionHandlerResult Failed(string message, string? detail = null, string? verifiedState = null)
        => new()
        {
            Status = ActionStatus.Failed,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
        };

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
