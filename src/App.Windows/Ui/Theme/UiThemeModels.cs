using System.Globalization;
using System.Text.Json.Serialization;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Ui.Theme;

public enum UiThemePreset
{
    System,

    Light,

    Dark,

    Custom,
}

public enum CurtainImageScaleMode
{
    Fit,

    Stretch,

    Center,
}

public enum CurtainMonitorScope
{
    AllMonitors,

    PrimaryOnly,
}

public sealed record UiTheme
{
    public UiThemePreset Preset { get; init; } = UiThemePreset.System;

    public string Background { get; init; } = "#F5F6F8";

    public string Surface { get; init; } = "#FFFFFF";

    public string Card { get; init; } = "#EAEDF2";

    public string InputBackground { get; init; } = "#FFFFFF";

    public string Text { get; init; } = "#1B1E23";

    public string MutedText { get; init; } = "#5A6270";

    public string Accent { get; init; } = "#0067C0";

    public string AccentText { get; init; } = "#FFFFFF";

    public string Border { get; init; } = "#D0D7DE";

    public string WarningBackground { get; init; } = "#FFF4CE";

    public string WarningText { get; init; } = "#664D03";

    public string ErrorBackground { get; init; } = "#FDE7E9";

    public string ErrorText { get; init; } = "#842029";

    public string? FontFamily { get; init; }

    public float? FontSize { get; init; }

    public string? CurtainImagePath { get; init; }

    public CurtainImageScaleMode CurtainImageScaleMode { get; init; } = CurtainImageScaleMode.Fit;

    public CurtainMonitorScope CurtainMonitorScope { get; init; } = CurtainMonitorScope.AllMonitors;

    public string? ShareMirrorMonitorDeviceName { get; init; }

    public bool CurtainVideoPlayAudio { get; init; } = false;

    public bool ActionFeedbackSound { get; init; } = true;

    [JsonIgnore]
    public bool IsDark =>
        Preset == UiThemePreset.Dark ||
        (Preset == UiThemePreset.Custom &&
         UiThemeColors.TryParseHex(Background, out var backgroundColor) &&
         UiThemeColors.GetLuminance(backgroundColor) < 0.45);

    public static UiTheme SystemDefault { get; } = new()
    {
        Preset = UiThemePreset.System,
    };

    public static UiTheme Light { get; } = new()
    {
        Preset = UiThemePreset.Light,
        Background = "#F5F6F8",
        Surface = "#FFFFFF",
        Card = "#EAEDF2",
        InputBackground = "#FFFFFF",
        Text = "#1B1E23",
        MutedText = "#5A6270",
        Accent = "#0067C0",
        AccentText = "#FFFFFF",
        Border = "#D0D7DE",
        WarningBackground = "#FFF4CE",
        WarningText = "#664D03",
        ErrorBackground = "#FDE7E9",
        ErrorText = "#842029",
    };

    public static UiTheme Dark { get; } = new()
    {
        Preset = UiThemePreset.Dark,
        Background = "#1C1E22",
        Surface = "#252830",
        Card = "#2D313B",
        InputBackground = "#1F2229",
        Text = "#F0F2F5",
        MutedText = "#A3AAB8",
        Accent = "#4CC2FF",
        AccentText = "#111317",
        Border = "#3E4452",
        WarningBackground = "#3D3118",
        WarningText = "#F7D774",
        ErrorBackground = "#442228",
        ErrorText = "#F8A5AE",
    };

    public static UiTheme ForPreset(UiThemePreset preset) =>
        preset switch
        {
            UiThemePreset.System => SystemDefault,
            UiThemePreset.Light => Light,
            UiThemePreset.Dark => Dark,
            UiThemePreset.Custom => Light with { Preset = UiThemePreset.Custom },
            _ => SystemDefault,
        };
}

public static class UiThemeColors
{
    public const float MinFontSize = 8f;

    public const float MaxFontSize = 20f;

    public static bool TryParseHex(string? value, out Color color)
    {
        color = Color.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var span = value.AsSpan().Trim();
        if (span.Length != 7 || span[0] != '#')
        {
            return false;
        }

        for (var i = 1; i < span.Length; i++)
        {
            if (!char.IsAsciiHexDigit(span[i]))
            {
                return false;
            }
        }

        if (!byte.TryParse(span.Slice(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(span.Slice(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(span.Slice(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return false;
        }

        color = Color.FromArgb(255, r, g, b);
        return true;
    }

    public static string FormatHex(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    public static double GetLuminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    public static UiTheme Normalize(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        return theme with
        {
            Background = NormalizeHex(theme.Background),
            Surface = NormalizeHex(theme.Surface),
            Card = NormalizeHex(theme.Card),
            InputBackground = NormalizeHex(theme.InputBackground),
            Text = NormalizeHex(theme.Text),
            MutedText = NormalizeHex(theme.MutedText),
            Accent = NormalizeHex(theme.Accent),
            AccentText = NormalizeHex(theme.AccentText),
            Border = NormalizeHex(theme.Border),
            WarningBackground = NormalizeHex(theme.WarningBackground),
            WarningText = NormalizeHex(theme.WarningText),
            ErrorBackground = NormalizeHex(theme.ErrorBackground),
            ErrorText = NormalizeHex(theme.ErrorText),
            FontFamily = string.IsNullOrWhiteSpace(theme.FontFamily) ? null : theme.FontFamily.Trim(),
            CurtainImagePath = string.IsNullOrWhiteSpace(theme.CurtainImagePath) ? null : theme.CurtainImagePath.Trim(),
            ShareMirrorMonitorDeviceName = string.IsNullOrWhiteSpace(theme.ShareMirrorMonitorDeviceName)
                ? null
                : theme.ShareMirrorMonitorDeviceName.Trim(),
        };
    }

    public static IReadOnlyList<string> Validate(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        var errors = ValidateErrors(theme);
        if (errors.Count == 0)
        {
            return Array.Empty<string>();
        }

        var messages = new string[errors.Count];
        for (var i = 0; i < errors.Count; i++)
        {
            messages[i] = errors[i].Message;
        }

        return messages;
    }

    public static IReadOnlyList<ConfigError> ValidateErrors(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        var errors = new List<ConfigError>();

        if (!Enum.IsDefined(theme.Preset))
        {
            errors.Add(new ConfigError("$.theme.preset", $"Unknown theme preset '{theme.Preset}'."));
        }

        ValidateColor("$.theme.background", "Background", theme.Background, errors);
        ValidateColor("$.theme.surface", "Surface", theme.Surface, errors);
        ValidateColor("$.theme.card", "Card", theme.Card, errors);
        ValidateColor("$.theme.inputBackground", "InputBackground", theme.InputBackground, errors);
        ValidateColor("$.theme.text", "Text", theme.Text, errors);
        ValidateColor("$.theme.mutedText", "MutedText", theme.MutedText, errors);
        ValidateColor("$.theme.accent", "Accent", theme.Accent, errors);
        ValidateColor("$.theme.accentText", "AccentText", theme.AccentText, errors);
        ValidateColor("$.theme.border", "Border", theme.Border, errors);
        ValidateColor("$.theme.warningBackground", "WarningBackground", theme.WarningBackground, errors);
        ValidateColor("$.theme.warningText", "WarningText", theme.WarningText, errors);
        ValidateColor("$.theme.errorBackground", "ErrorBackground", theme.ErrorBackground, errors);
        ValidateColor("$.theme.errorText", "ErrorText", theme.ErrorText, errors);

        if (theme.FontSize is { } fontSize &&
            (float.IsNaN(fontSize) || float.IsInfinity(fontSize) || fontSize < MinFontSize || fontSize > MaxFontSize))
        {
            errors.Add(new ConfigError(
                "$.theme.fontSize",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Font size ({fontSize}) must be between {MinFontSize:0} and {MaxFontSize:0} points.")));
        }

        if (!Enum.IsDefined(theme.CurtainImageScaleMode))
        {
            errors.Add(new ConfigError(
                "$.theme.curtainImageScaleMode",
                $"Unknown Privacy Curtain scale mode '{theme.CurtainImageScaleMode}'."));
        }

        if (!Enum.IsDefined(theme.CurtainMonitorScope))
        {
            errors.Add(new ConfigError(
                "$.theme.curtainMonitorScope",
                $"Unknown Privacy Curtain monitor scope '{theme.CurtainMonitorScope}'."));
        }

        if (theme.CurtainImagePath is { } curtainPath)
        {
            var trimmedCurtainPath = curtainPath.Trim();
            if (trimmedCurtainPath.Length > 1024 || trimmedCurtainPath.IndexOf('\0') >= 0)
            {
                errors.Add(new ConfigError(
                    "$.theme.curtainImagePath",
                    "Privacy Curtain image path must not contain null bytes or exceed 1024 characters."));
            }
        }

        if (theme.ShareMirrorMonitorDeviceName is { } monitorDeviceName)
        {
            var trimmedMonitor = monitorDeviceName.Trim();
            if (trimmedMonitor.Length > 256 || trimmedMonitor.IndexOf('\0') >= 0)
            {
                errors.Add(new ConfigError(
                    "$.theme.shareMirrorMonitorDeviceName",
                    "Share Mirror monitor device name must not contain null bytes or exceed 256 characters."));
            }
        }

        return errors;
    }

    private static string NormalizeHex(string? value) =>
        TryParseHex(value, out var parsed) ? FormatHex(parsed) : (value?.Trim() ?? string.Empty);

    private static void ValidateColor(string path, string fieldName, string? value, List<ConfigError> errors)
    {
        if (!TryParseHex(value, out _))
        {
            var display = string.IsNullOrWhiteSpace(value) ? "<empty>" : value.Trim();
            errors.Add(new ConfigError(path, $"{fieldName} color '{display}' must be a valid #RRGGBB hex value."));
        }
    }
}
