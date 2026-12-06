using System.Text.Json.Serialization;
using DeviceControl.Core.Config;

namespace DeviceControl.Core.Models;

public sealed record ConfigDeviceTargets
{
    public static ConfigDeviceTargets Empty { get; } = new();

    public string? Mic { get; init; }

    public string? Camera { get; init; }

    public string? VirtualCamera { get; init; }

    public string? Bluetooth { get; init; }

    public string? Wifi { get; init; }

    public string? Ethernet { get; init; }

    [JsonIgnore]
    public bool HasAnyTarget =>
        NormalizeSelector(Mic) is not null
        || NormalizeSelector(Camera) is not null
        || NormalizeSelector(VirtualCamera) is not null
        || NormalizeSelector(Bluetooth) is not null
        || NormalizeSelector(Wifi) is not null
        || NormalizeSelector(Ethernet) is not null;

    public string? ForFamily(ConfigDeviceKind family) =>
        family switch
        {
            ConfigDeviceKind.Microphone => NormalizeSelector(Mic),
            ConfigDeviceKind.Camera => NormalizeSelector(Camera),
            ConfigDeviceKind.Bluetooth => NormalizeSelector(Bluetooth),
            ConfigDeviceKind.Wifi => NormalizeSelector(Wifi),
            ConfigDeviceKind.Ethernet => NormalizeSelector(Ethernet),
            _ => null,
        };

    public string? ForActionId(string? actionId)
    {
        if (ConfigActionCatalog.TryParseDeviceAction(actionId, out var family, out _))
        {
            return ForFamily(family);
        }

        if (ConfigActionCatalog.IsVirtualCameraAction(actionId))
        {
            return NormalizeSelector(VirtualCamera);
        }

        return null;
    }

    public ConfigDeviceTargets WithFamily(ConfigDeviceKind family, string? selector)
    {
        var normalized = NormalizeSelector(selector);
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

    public ConfigDeviceTargets WithVirtualCamera(string? selector) =>
        this with { VirtualCamera = NormalizeSelector(selector) };

    public ConfigDeviceTargets Normalized() =>
        new()
        {
            Mic = NormalizeSelector(Mic),
            Camera = NormalizeSelector(Camera),
            VirtualCamera = NormalizeSelector(VirtualCamera),
            Bluetooth = NormalizeSelector(Bluetooth),
            Wifi = NormalizeSelector(Wifi),
            Ethernet = NormalizeSelector(Ethernet),
        };

    public static string? NormalizeSelector(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return string.Equals(trimmed, ConfigActionCatalog.AutoDevice, StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }
}
