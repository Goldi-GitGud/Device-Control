namespace DeviceControl.Core.Logging;

public sealed record LogEntry
{
    public required DateTimeOffset Timestamp { get; init; }

    public required LogLevel Level { get; init; }

    public string? Event { get; init; }

    public string? ActionId { get; init; }

    public string? DeviceKey { get; init; }

    public string? Trigger { get; init; }

    public string? Layer { get; init; }

    public double? DurationMs { get; init; }

    public string? Result { get; init; }

    public string? Mechanism { get; init; }

    public string? Failure { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }
}
