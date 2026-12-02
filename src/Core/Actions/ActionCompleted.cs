namespace DeviceControl.Core.Actions;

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
