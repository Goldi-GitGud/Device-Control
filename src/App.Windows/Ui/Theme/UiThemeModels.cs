using System.Globalization;
using System.Text.Json.Serialization;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Ui.Theme;

/// <summary>
/// Built-in and custom UI theme presets supported by the Windows settings shell.
/// </summary>
public enum UiThemePreset
{
    /// <summary>Follow the operating system's native WinForms colors and fonts.</summary>
    System,

    /// <summary>Modern high-contrast light palette.</summary>
    Light,

    /// <summary>Modern dark palette with native dark window chrome.</summary>
    Dark,

    /// <summary>User-customized palette based on explicit hex colors and optional font settings.</summary>
    Custom,
}

/// <summary>
/// Immutable color and typography specification for the WinForms UI theme engine.
/// </summary>
public sealed record UiTheme
{
    /// <summary>Selected theme preset.</summary>
    public UiThemePreset Preset { get; init; } = UiThemePreset.System;

    /// <summary>Window and page background color in <c>#RRGGBB</c> format.</summary>
    public string Background { get; init; } = "#F5F6F8";

    /// <summary>Elevated panel and container surface color in <c>#RRGGBB</c> format.</summary>
    public string Surface { get; init; } = "#FFFFFF";

    /// <summary>Card, button, and header surface color in <c>#RRGGBB</c> format.</summary>
    public string Card { get; init; } = "#EAEDF2";

    /// <summary>Text input and list surface color in <c>#RRGGBB</c> format.</summary>
    public string InputBackground { get; init; } = "#FFFFFF";

    /// <summary>Primary foreground text color in <c>#RRGGBB</c> format.</summary>
    public string Text { get; init; } = "#1B1E23";

    /// <summary>Secondary/muted foreground text color in <c>#RRGGBB</c> format.</summary>
    public string MutedText { get; init; } = "#5A6270";

    /// <summary>Accent fill and active highlight color in <c>#RRGGBB</c> format.</summary>
    public string Accent { get; init; } = "#0067C0";

    /// <summary>Foreground text color rendered on <see cref="Accent"/> in <c>#RRGGBB</c> format.</summary>
    public string AccentText { get; init; } = "#FFFFFF";

    /// <summary>Subtle border and divider color in <c>#RRGGBB</c> format.</summary>
    public string Border { get; init; } = "#D0D7DE";

    /// <summary>Warning/status banner background color in <c>#RRGGBB</c> format.</summary>
    public string WarningBackground { get; init; } = "#FFF4CE";

    /// <summary>Warning/status banner text color in <c>#RRGGBB</c> format.</summary>
    public string WarningText { get; init; } = "#664D03";

    /// <summary>Error banner background color in <c>#RRGGBB</c> format.</summary>
    public string ErrorBackground { get; init; } = "#FDE7E9";

    /// <summary>Error banner text color in <c>#RRGGBB</c> format.</summary>
    public string ErrorText { get; init; } = "#842029";

    /// <summary>Optional custom font family name, or <c>null</c> to keep baseline families.</summary>
    public string? FontFamily { get; init; }

    /// <summary>Optional base font size in points (<c>[8, 20]</c>), or <c>null</c> to keep baseline sizes.</summary>
    public float? FontSize { get; init; }

    /// <summary>
    /// True when the theme uses a dark palette (the <see cref="UiThemePreset.Dark"/> preset,
    /// or <see cref="UiThemePreset.Custom"/> with a dark background luminance below <c>0.45</c>).
    /// </summary>
    [JsonIgnore]
    public bool IsDark =>
        Preset == UiThemePreset.Dark ||
        (Preset == UiThemePreset.Custom &&
         UiThemeColors.TryParseHex(Background, out var backgroundColor) &&
         UiThemeColors.GetLuminance(backgroundColor) < 0.45);

    /// <summary>Built-in default theme that preserves native Windows system appearance.</summary>
    public static UiTheme SystemDefault { get; } = new()
    {
        Preset = UiThemePreset.System,
    };

    /// <summary>Built-in modern light theme preset.</summary>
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

    /// <summary>Built-in modern dark theme preset.</summary>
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

    /// <summary>Returns the built-in palette corresponding to <paramref name="preset"/>.</summary>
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

/// <summary>
/// Color parsing, formatting, normalization, and validation helpers for <see cref="UiTheme"/>.
/// </summary>
public static class UiThemeColors
{
    /// <summary>Minimum allowed custom base font size in points.</summary>
    public const float MinFontSize = 8f;

    /// <summary>Maximum allowed custom base font size in points.</summary>
    public const float MaxFontSize = 20f;

    /// <summary>
    /// Parses a <c>#RRGGBB</c> hex string into a <see cref="Color"/>.
    /// </summary>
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

    /// <summary>Formats <paramref name="color"/> as an uppercase <c>#RRGGBB</c> string.</summary>
    public static string FormatHex(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    /// <summary>Computes perceived normalized luminance in <c>[0, 1]</c> for <paramref name="color"/>.</summary>
    public static double GetLuminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    /// <summary>
    /// Returns a copy of <paramref name="theme"/> with valid hex strings normalized to uppercase
    /// <c>#RRGGBB</c> and blank <see cref="UiTheme.FontFamily"/> normalized to <c>null</c>.
    /// </summary>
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
        };
    }

    /// <summary>
    /// Validates <paramref name="theme"/> and returns readable error messages for any invalid fields.
    /// </summary>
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

    /// <summary>
    /// Validates <paramref name="theme"/> and returns field-level <see cref="ConfigError"/> items
    /// rooted under <c>$.theme</c>.
    /// </summary>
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
