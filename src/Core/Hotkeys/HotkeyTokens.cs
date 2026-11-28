namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Token vocabulary shared by the parser and the combo formatters. Tokens are exactly the
/// spellings accepted in configuration files, so the canonical string stays identical to the
/// duplicate-trigger rule in <c>ConfigValidator</c> (case-insensitive, order-insensitive,
/// lowercase, <c>+</c>-joined).
/// </summary>
internal static class HotkeyTokens
{
    internal const string ControlToken = "Ctrl";
    internal const string AltToken = "Alt";
    internal const string ShiftToken = "Shift";
    internal const string WinToken = "Win";

    private static readonly Dictionary<string, HotkeyModifiers> ModifierTokens =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [ControlToken] = HotkeyModifiers.Control,
            [AltToken] = HotkeyModifiers.Alt,
            [ShiftToken] = HotkeyModifiers.Shift,
            [WinToken] = HotkeyModifiers.Win,
        };

    private static readonly Dictionary<string, HotkeyKey> KeyTokens = BuildKeyTokens();

    private static readonly Dictionary<HotkeyKey, string> KeyNames = BuildKeyNames();

    internal static bool TryParseModifier(string token, out HotkeyModifiers modifier) =>
        ModifierTokens.TryGetValue(token, out modifier);

    internal static bool TryParseKey(string token, out HotkeyKey key) =>
        KeyTokens.TryGetValue(token, out key);

    internal static string ModifierName(HotkeyModifiers modifier) => modifier switch
    {
        HotkeyModifiers.Control => ControlToken,
        HotkeyModifiers.Alt => AltToken,
        HotkeyModifiers.Shift => ShiftToken,
        HotkeyModifiers.Win => WinToken,
        _ => modifier.ToString(),
    };

    internal static string KeyName(HotkeyKey key) =>
        KeyNames.TryGetValue(key, out var name) ? name : key.ToString();

    /// <summary>Human-readable form, for example <c>Ctrl+Alt+Shift+P</c> or <c>Win+Shift+F24</c>.</summary>
    internal static string ToDisplay(HotkeyCombo combo)
    {
        var parts = new List<string>(5);
        AppendModifiers(combo.Modifiers, parts);
        parts.Add(KeyName(combo.Key));
        return string.Join('+', parts);
    }

    /// <summary>
    /// Comparison form: lowercase tokens sorted alphabetically. This is the key the configuration
    /// validator uses for duplicate-trigger detection.
    /// </summary>
    internal static string ToCanonical(HotkeyCombo combo)
    {
        var parts = new List<string>(5);
        AppendModifiers(combo.Modifiers, parts);
        parts.Add(KeyName(combo.Key));
        parts.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join('+', parts).ToLowerInvariant();
    }

    private static void AppendModifiers(HotkeyModifiers modifiers, List<string> parts)
    {
        if ((modifiers & HotkeyModifiers.Win) != 0)
        {
            parts.Add(WinToken);
        }

        if ((modifiers & HotkeyModifiers.Control) != 0)
        {
            parts.Add(ControlToken);
        }

        if ((modifiers & HotkeyModifiers.Alt) != 0)
        {
            parts.Add(AltToken);
        }

        if ((modifiers & HotkeyModifiers.Shift) != 0)
        {
            parts.Add(ShiftToken);
        }
    }

    private static Dictionary<string, HotkeyKey> BuildKeyTokens()
    {
        var tokens = new Dictionary<string, HotkeyKey>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Enum.GetValues<HotkeyKey>())
        {
            tokens[KeyNameForKey(key)] = key;
        }

        return tokens;
    }

    private static Dictionary<HotkeyKey, string> BuildKeyNames()
    {
        var names = new Dictionary<HotkeyKey, string>();
        foreach (var key in Enum.GetValues<HotkeyKey>())
        {
            names[key] = KeyNameForKey(key);
        }

        return names;
    }

    private static string KeyNameForKey(HotkeyKey key) => key switch
    {
        >= HotkeyKey.Digit0 and <= HotkeyKey.Digit9 =>
            ((char)('0' + (key - HotkeyKey.Digit0))).ToString(),
        _ => key.ToString(),
    };
}
