namespace DeviceControl.Core.Hotkeys;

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

    private static readonly Dictionary<string, string> ModifierTypoHints =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Control"] = ControlToken,
            ["Ctl"] = ControlToken,
            ["Windows"] = WinToken,
            ["Meta"] = WinToken,
            ["Super"] = WinToken,
            ["Cmd"] = WinToken,
            ["Command"] = WinToken,
            ["Option"] = AltToken,
            ["Menu"] = AltToken,
        };

    private static readonly Dictionary<string, HotkeyKey> KeyTokens = BuildKeyTokens();

    private static readonly Dictionary<HotkeyKey, string> KeyNames = BuildKeyNames();

    internal static bool TryParseModifier(string token, out HotkeyModifiers modifier) =>
        ModifierTokens.TryGetValue(token, out modifier);

    internal static bool TryGetModifierTypoHint(string token, out string canonicalModifier) =>
        ModifierTypoHints.TryGetValue(token, out canonicalModifier!);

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

    internal static string ToDisplay(HotkeyCombo combo)
    {
        var parts = new List<string>(5);
        AppendModifiers(combo.Modifiers, parts);
        parts.Add(KeyName(combo.Key));
        return string.Join('+', parts);
    }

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

        for (var i = 0; i <= 9; i++)
        {
            tokens[$"Numpad{i}"] = (HotkeyKey)((int)HotkeyKey.Num0 + i);
        }

        tokens["NumpadMultiply"] = HotkeyKey.NumMultiply;
        tokens["NumpadAdd"] = HotkeyKey.NumAdd;
        tokens["NumpadSubtract"] = HotkeyKey.NumSubtract;
        tokens["NumpadDecimal"] = HotkeyKey.NumDecimal;
        tokens["NumpadDivide"] = HotkeyKey.NumDivide;

        tokens["MouseBack"] = HotkeyKey.MouseX1;
        tokens["XButton1"] = HotkeyKey.MouseX1;
        tokens["MouseForward"] = HotkeyKey.MouseX2;
        tokens["XButton2"] = HotkeyKey.MouseX2;
        tokens["MButton"] = HotkeyKey.MouseMiddle;

        tokens["GamepadView"] = HotkeyKey.GamepadBack;
        tokens["GamepadMenu"] = HotkeyKey.GamepadStart;
        tokens["GamepadLeftShoulder"] = HotkeyKey.GamepadLB;
        tokens["GamepadRightShoulder"] = HotkeyKey.GamepadRB;
        tokens["GamepadLeftStick"] = HotkeyKey.GamepadL3;
        tokens["GamepadRightStick"] = HotkeyKey.GamepadR3;
        tokens["GamepadDPadUp"] = HotkeyKey.GamepadUp;
        tokens["GamepadDPadDown"] = HotkeyKey.GamepadDown;
        tokens["GamepadDPadLeft"] = HotkeyKey.GamepadLeft;
        tokens["GamepadDPadRight"] = HotkeyKey.GamepadRight;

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
