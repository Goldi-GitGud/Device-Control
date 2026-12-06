namespace DeviceControl.Core.Models;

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
