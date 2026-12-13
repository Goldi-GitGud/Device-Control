namespace DeviceControl.Core.Models;

public sealed record ConfigDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public ConfigSettings Settings { get; init; } = new();

    public IReadOnlyList<ConfigAction> Actions { get; init; } = Array.Empty<ConfigAction>();

    public IReadOnlyList<ConfigTrigger> Triggers { get; init; } = Array.Empty<ConfigTrigger>();

    public IReadOnlyList<ConfigProfile>? Profiles { get; init; }

    public IReadOnlyList<ConfigProfile> GetProfiles() => Profiles ?? Array.Empty<ConfigProfile>();

    public IReadOnlyList<ConfigAutoProfileRule>? AutoProfiles { get; init; }

    public IReadOnlyList<ConfigAutoProfileRule> GetAutoProfiles() =>
        AutoProfiles ?? Array.Empty<ConfigAutoProfileRule>();
}
