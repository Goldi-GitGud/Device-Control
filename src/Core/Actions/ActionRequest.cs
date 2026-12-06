namespace DeviceControl.Core.Actions;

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
