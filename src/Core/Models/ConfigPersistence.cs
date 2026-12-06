using System.Text.Json.Serialization;
using DeviceControl.Core.Config;

namespace DeviceControl.Core.Models;

public sealed record ConfigFamilyPersistence
{
    public static ConfigFamilyPersistence Default { get; } = new();

    public bool StayOffOnCleanExit { get; init; }

    public bool StayOffAfterCrashOrReboot { get; init; }

    [JsonIgnore]
    public bool HasAnyPersistence => StayOffOnCleanExit || StayOffAfterCrashOrReboot;
}

public sealed record ConfigPersistence
{
    public static ConfigPersistence Default { get; } = new();

    public ConfigFamilyPersistence Mic { get; init; } = ConfigFamilyPersistence.Default;

    public ConfigFamilyPersistence Camera { get; init; } = ConfigFamilyPersistence.Default;

    public ConfigFamilyPersistence Bluetooth { get; init; } = ConfigFamilyPersistence.Default;

    public ConfigFamilyPersistence Wifi { get; init; } = ConfigFamilyPersistence.Default;

    public ConfigFamilyPersistence Ethernet { get; init; } = ConfigFamilyPersistence.Default;

    [JsonIgnore]
    public bool HasAnyPersistence =>
        (Mic?.HasAnyPersistence ?? false)
        || (Camera?.HasAnyPersistence ?? false)
        || (Bluetooth?.HasAnyPersistence ?? false)
        || (Wifi?.HasAnyPersistence ?? false)
        || (Ethernet?.HasAnyPersistence ?? false);

    public ConfigFamilyPersistence ForFamily(ConfigDeviceKind family) =>
        family switch
        {
            ConfigDeviceKind.Microphone => Mic ?? ConfigFamilyPersistence.Default,
            ConfigDeviceKind.Camera => Camera ?? ConfigFamilyPersistence.Default,
            ConfigDeviceKind.Bluetooth => Bluetooth ?? ConfigFamilyPersistence.Default,
            ConfigDeviceKind.Wifi => Wifi ?? ConfigFamilyPersistence.Default,
            ConfigDeviceKind.Ethernet => Ethernet ?? ConfigFamilyPersistence.Default,
            _ => ConfigFamilyPersistence.Default,
        };

    public ConfigFamilyPersistence ForActionId(string? actionId)
    {
        if (ConfigActionCatalog.TryParseDeviceAction(actionId, out var family, out _))
        {
            return ForFamily(family);
        }

        if (ConfigActionCatalog.IsVirtualCameraAction(actionId))
        {
            return Camera ?? ConfigFamilyPersistence.Default;
        }

        return ConfigFamilyPersistence.Default;
    }

    public ConfigPersistence WithFamily(ConfigDeviceKind family, ConfigFamilyPersistence value)
    {
        var normalized = value ?? ConfigFamilyPersistence.Default;
        return family switch
        {
            ConfigDeviceKind.Microphone => this with { Mic = normalized },
            ConfigDeviceKind.Camera => this with { Camera = normalized },
            ConfigDeviceKind.Bluetooth => this with { Bluetooth = normalized },
            ConfigDeviceKind.Wifi => this with { Wifi = normalized },
            ConfigDeviceKind.Ethernet => this with { Ethernet = normalized },
            _ => this,
        };
    }

    [JsonIgnore]
    public bool HasNetworkPersistence =>
        (Wifi?.HasAnyPersistence ?? false) || (Ethernet?.HasAnyPersistence ?? false);
}
