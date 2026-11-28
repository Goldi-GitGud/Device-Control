using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

/// <summary>
/// The frozen catalog of built-in semantic action ids and helpers for splitting
/// them into a device family plus verb.
/// <para>
/// Ids are semantic and OS-neutral. They are never derived from Windows device
/// instance ids, registry keys, or enum values.
/// </para>
/// </summary>
public static class ConfigActionCatalog
{
    /// <summary>Device picker value meaning "let the platform pick the default device".</summary>
    public const string AutoDevice = "auto";

    /// <summary>Id of the panic-all action.</summary>
    public const string PanicAll = "panic.all";

    /// <summary>Id of the panic-restore (unpanic) action.</summary>
    public const string PanicRestore = "panic.restore";

    /// <summary>Maximum length of a device name selector.</summary>
    public const int MaxDeviceNameLength = 128;

    /// <summary>Maximum length of a user-defined action id.</summary>
    public const int MaxActionIdLength = 64;

    /// <summary>Every built-in device action id, in canonical order.</summary>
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

    /// <summary>Every built-in id, including <see cref="PanicAll"/> and <see cref="PanicRestore"/>.</summary>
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
            PanicAll,
            PanicRestore,
        });

    private static readonly HashSet<string> DeviceActionIdSet = new(DeviceActionIds, StringComparer.Ordinal);
    private static readonly HashSet<string> BuiltInActionIdSet = new(BuiltInActionIds, StringComparer.Ordinal);

    /// <summary>True when <paramref name="id"/> is one of the built-in ids.</summary>
    public static bool IsBuiltIn(string? id) => id is not null && BuiltInActionIdSet.Contains(id);

    /// <summary>True when <paramref name="id"/> is a built-in device action id.</summary>
    public static bool IsDeviceAction(string? id) => id is not null && DeviceActionIdSet.Contains(id);

    /// <summary>True when <paramref name="id"/> is a built-in panic action id.</summary>
    public static bool IsPanicAction(string? id) =>
        string.Equals(id, PanicAll, StringComparison.Ordinal)
        || string.Equals(id, PanicRestore, StringComparison.Ordinal);

    /// <summary>
    /// Splits a device action id into its device family and verb.
    /// Returns false for <c>panic.all</c>, user ids, and malformed ids.
    /// </summary>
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

    /// <summary>Builds a canonical device action id, for example <c>mic.off</c>.</summary>
    public static string DeviceActionId(ConfigDeviceKind device, ConfigActionVerb verb) =>
        DeviceName(device) + "." + VerbName(verb);

    /// <summary>The <c>.off</c> action id for a panic category, for example <c>camera.off</c>.</summary>
    public static string OffActionId(ConfigPanicCategory category) =>
        DeviceActionId(ToDeviceKind(category), ConfigActionVerb.Off);

    /// <summary>Maps a panic category to its device family.</summary>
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
