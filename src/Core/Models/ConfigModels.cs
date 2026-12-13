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

public sealed record ConfigLogging
{
    public ConfigLogLevel Level { get; init; } = ConfigLogLevel.Info;
}

public sealed record ConfigPanic
{
    public static IReadOnlyList<ConfigPanicCategory> DefaultIncludes { get; } = Array.AsReadOnly(
        new[]
        {
            ConfigPanicCategory.Mic,
            ConfigPanicCategory.Camera,
            ConfigPanicCategory.Bluetooth,
            ConfigPanicCategory.Wifi,
            ConfigPanicCategory.Ethernet,
        });

    public IReadOnlyList<ConfigPanicCategory> Includes { get; init; } = DefaultIncludes;
}

public sealed record ConfigProfile
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<ConfigProfileTarget> Includes { get; init; } = Array.Empty<ConfigProfileTarget>();
}

public sealed record ConfigSettings
{
    public ConfigLogging Logging { get; init; } = new();

    public bool Autostart { get; init; }

    public ConfigPanic Panic { get; init; } = new();

    public ConfigPersistence? Persistence { get; init; }

    public ConfigDeviceTargets? DeviceTargets { get; init; }

    public ConfigPersistence EffectivePersistence() => Persistence ?? ConfigPersistence.Default;

    public ConfigDeviceTargets EffectiveDeviceTargets() => DeviceTargets ?? ConfigDeviceTargets.Empty;
}

public sealed record ConfigTrigger
{
    public string Hotkey { get; init; } = string.Empty;

    public string Action { get; init; } = string.Empty;
}
