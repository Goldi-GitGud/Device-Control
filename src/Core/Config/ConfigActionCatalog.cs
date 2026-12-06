using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

public static class ConfigActionCatalog
{
    public const string AutoDevice = "auto";

    public const string PanicAll = "panic.all";

    public const string PanicRestore = "panic.restore";

    public const string ScreenOff = "screen.off";

    public const string ScreenOn = "screen.on";

    public const string ScreenToggle = "screen.toggle";

    public const string ObsPrivacyOff = "obs.privacy.off";

    public const string ObsPrivacyOn = "obs.privacy.on";

    public const string ObsPrivacyToggle = "obs.privacy.toggle";

    public const string VirtualCameraOff = "vcam.off";

    public const string VirtualCameraOn = "vcam.on";

    public const string VirtualCameraToggle = "vcam.toggle";

    public const int MaxDeviceNameLength = 512;

    public static bool IsAutoDeviceTarget(string? target) =>
        string.IsNullOrWhiteSpace(target)
        || string.Equals(target.Trim(), AutoDevice, StringComparison.OrdinalIgnoreCase);

    public const int MaxActionIdLength = 64;

    public const string ProfileActionPrefix = "profile.";

    public const int MaxProfileCount = 32;

    public const int MaxProfileNameLength = 64;

    public static IReadOnlyList<string> DeviceActionIds { get; } = Array.AsReadOnly(
        new[]
        {
            "mic.off",
            "mic.on",
            "mic.toggle",
            "camera.off",
            "camera.on",
            "camera.toggle",
            "bluetooth.off",
            "bluetooth.on",
            "bluetooth.toggle",
            "wifi.off",
            "wifi.on",
            "wifi.toggle",
            "ethernet.off",
            "ethernet.on",
            "ethernet.toggle",
        });

    public static IReadOnlyList<string> ScreenActionIds { get; } = Array.AsReadOnly(
        new[]
        {
            ScreenOff,
            ScreenOn,
            ScreenToggle,
        });

    public static IReadOnlyList<string> ObsActionIds { get; } = Array.AsReadOnly(
        new[]
        {
            ObsPrivacyOff,
            ObsPrivacyOn,
            ObsPrivacyToggle,
        });

    public static IReadOnlyList<string> VirtualCameraActionIds { get; } = Array.AsReadOnly(
        new[]
        {
            VirtualCameraOff,
            VirtualCameraOn,
            VirtualCameraToggle,
        });

    public static IReadOnlyList<string> BuiltInActionIds { get; } = Array.AsReadOnly(
        new[]
        {
            "mic.off",
            "mic.on",
            "mic.toggle",
            "camera.off",
            "camera.on",
            "camera.toggle",
            "bluetooth.off",
            "bluetooth.on",
            "bluetooth.toggle",
            "wifi.off",
            "wifi.on",
            "wifi.toggle",
            "ethernet.off",
            "ethernet.on",
            "ethernet.toggle",
            ScreenOff,
            ScreenOn,
            ScreenToggle,
            ObsPrivacyOff,
            ObsPrivacyOn,
            ObsPrivacyToggle,
            VirtualCameraOff,
            VirtualCameraOn,
            VirtualCameraToggle,
            PanicAll,
            PanicRestore,
        });

    private static readonly HashSet<string> DeviceActionIdSet = new(DeviceActionIds, StringComparer.Ordinal);
    private static readonly HashSet<string> ScreenActionIdSet = new(ScreenActionIds, StringComparer.Ordinal);
    private static readonly HashSet<string> ObsActionIdSet = new(ObsActionIds, StringComparer.Ordinal);
    private static readonly HashSet<string> VirtualCameraActionIdSet = new(VirtualCameraActionIds, StringComparer.Ordinal);
    private static readonly HashSet<string> BuiltInActionIdSet = new(BuiltInActionIds, StringComparer.Ordinal);

    public static bool IsBuiltIn(string? id) => id is not null && BuiltInActionIdSet.Contains(id);

    public static bool IsDeviceAction(string? id) => id is not null && DeviceActionIdSet.Contains(id);

    public static bool IsScreenAction(string? id) => id is not null && ScreenActionIdSet.Contains(id);

    public static bool IsObsAction(string? id) => id is not null && ObsActionIdSet.Contains(id);

    public static bool IsVirtualCameraAction(string? id) => id is not null && VirtualCameraActionIdSet.Contains(id);

    public static bool TryParseVirtualCameraVerb(string? id, out ConfigActionVerb verb)
    {
        verb = default;
        if (!IsVirtualCameraAction(id))
        {
            return false;
        }

        return id switch
        {
            VirtualCameraOff => AssignVerb(ConfigActionVerb.Off, out verb),
            VirtualCameraOn => AssignVerb(ConfigActionVerb.On, out verb),
            VirtualCameraToggle => AssignVerb(ConfigActionVerb.Toggle, out verb),
            _ => false,
        };
    }

    private static bool AssignVerb(ConfigActionVerb value, out ConfigActionVerb verb)
    {
        verb = value;
        return true;
    }

    public static bool IsPanicAction(string? id) =>
        string.Equals(id, PanicAll, StringComparison.Ordinal)
        || string.Equals(id, PanicRestore, StringComparison.Ordinal);

    public static bool IsProfileActionId(string? id) =>
        ConfigValidationRules.IsValidActionId(id)
        && id!.StartsWith(ProfileActionPrefix, StringComparison.Ordinal)
        && id.Length > ProfileActionPrefix.Length;

    public static bool TryParseDeviceAction(string? id, out ConfigDeviceKind device, out ConfigActionVerb verb)
    {
        device = default;
        verb = default;
        if (id is null)
        {
            return false;
        }

        var dot = id.LastIndexOf('.');
        if (dot <= 0 || dot == id.Length - 1)
        {
            return false;
        }

        var deviceText = id.AsSpan(0, dot);
        var verbText = id.AsSpan(dot + 1);

        if (!TryParseDeviceKind(deviceText, out device) || !TryParseVerb(verbText, out verb))
        {
            return false;
        }

        return DeviceActionIdSet.Contains(id);
    }

    public static string DeviceActionId(ConfigDeviceKind device, ConfigActionVerb verb) =>
        DeviceName(device) + "." + VerbName(verb);

    public static string OffActionId(ConfigPanicCategory category) =>
        DeviceActionId(ToDeviceKind(category), ConfigActionVerb.Off);

    public static string OffActionId(ConfigProfileTarget target) =>
        target switch
        {
            ConfigProfileTarget.Mic => DeviceActionId(ConfigDeviceKind.Microphone, ConfigActionVerb.Off),
            ConfigProfileTarget.Camera => DeviceActionId(ConfigDeviceKind.Camera, ConfigActionVerb.Off),
            ConfigProfileTarget.VirtualCamera => VirtualCameraOff,
            ConfigProfileTarget.Bluetooth => DeviceActionId(ConfigDeviceKind.Bluetooth, ConfigActionVerb.Off),
            ConfigProfileTarget.Wifi => DeviceActionId(ConfigDeviceKind.Wifi, ConfigActionVerb.Off),
            ConfigProfileTarget.Ethernet => DeviceActionId(ConfigDeviceKind.Ethernet, ConfigActionVerb.Off),
            ConfigProfileTarget.Screen => ScreenOff,
            ConfigProfileTarget.Obs => ObsPrivacyOff,
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, "unknown profile target"),
        };

    public static ConfigDeviceKind ToDeviceKind(ConfigPanicCategory category) =>
        category switch
        {
            ConfigPanicCategory.Mic => ConfigDeviceKind.Microphone,
            ConfigPanicCategory.Camera => ConfigDeviceKind.Camera,
            ConfigPanicCategory.Bluetooth => ConfigDeviceKind.Bluetooth,
            ConfigPanicCategory.Wifi => ConfigDeviceKind.Wifi,
            ConfigPanicCategory.Ethernet => ConfigDeviceKind.Ethernet,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "unknown panic category"),
        };

    private static bool TryParseDeviceKind(ReadOnlySpan<char> text, out ConfigDeviceKind device)
    {
        if (text.SequenceEqual("mic"))
        {
            device = ConfigDeviceKind.Microphone;
            return true;
        }

        if (text.SequenceEqual("camera"))
        {
            device = ConfigDeviceKind.Camera;
            return true;
        }

        if (text.SequenceEqual("bluetooth"))
        {
            device = ConfigDeviceKind.Bluetooth;
            return true;
        }

        if (text.SequenceEqual("wifi"))
        {
            device = ConfigDeviceKind.Wifi;
            return true;
        }

        if (text.SequenceEqual("ethernet"))
        {
            device = ConfigDeviceKind.Ethernet;
            return true;
        }

        device = default;
        return false;
    }

    private static bool TryParseVerb(ReadOnlySpan<char> text, out ConfigActionVerb verb)
    {
        if (text.SequenceEqual("off"))
        {
            verb = ConfigActionVerb.Off;
            return true;
        }

        if (text.SequenceEqual("on"))
        {
            verb = ConfigActionVerb.On;
            return true;
        }

        if (text.SequenceEqual("toggle"))
        {
            verb = ConfigActionVerb.Toggle;
            return true;
        }

        verb = default;
        return false;
    }

    private static string DeviceName(ConfigDeviceKind device) =>
        device switch
        {
            ConfigDeviceKind.Microphone => "mic",
            ConfigDeviceKind.Camera => "camera",
            ConfigDeviceKind.Bluetooth => "bluetooth",
            ConfigDeviceKind.Wifi => "wifi",
            ConfigDeviceKind.Ethernet => "ethernet",
            _ => throw new ArgumentOutOfRangeException(nameof(device), device, "unknown device kind"),
        };

    private static string VerbName(ConfigActionVerb verb) =>
        verb switch
        {
            ConfigActionVerb.Off => "off",
            ConfigActionVerb.On => "on",
            ConfigActionVerb.Toggle => "toggle",
            _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "unknown action verb"),
        };
}
