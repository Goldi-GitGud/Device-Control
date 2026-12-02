namespace DeviceControl.Core.Models;

public sealed record ConfigAction
{
    public string Id { get; init; } = string.Empty;

    public ConfigActionType Type { get; init; }

    public string? Device { get; init; }

    public string? Executable { get; init; }

    public IReadOnlyList<string>? Arguments { get; init; }

    public string? File { get; init; }
}
