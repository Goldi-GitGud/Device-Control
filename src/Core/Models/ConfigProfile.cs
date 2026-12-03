namespace DeviceControl.Core.Models;

public sealed record ConfigProfile
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<ConfigProfileTarget> Includes { get; init; } = Array.Empty<ConfigProfileTarget>();
}
