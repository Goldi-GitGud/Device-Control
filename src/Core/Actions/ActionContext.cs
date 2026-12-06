namespace DeviceControl.Core.Actions;

public sealed record ActionContext
{
    public required string ActionId { get; init; }

    public required string DeviceKey { get; init; }

    public required ActionLayer Layer { get; init; }

    public required string Trigger { get; init; }

    public string? TargetDevice { get; init; }
}
