namespace DeviceControl.Core.Actions;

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
