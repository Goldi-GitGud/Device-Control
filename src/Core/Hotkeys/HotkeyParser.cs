using System.Diagnostics.CodeAnalysis;

namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Parses configuration hotkey strings such as <c>Ctrl+Alt+M</c>, <c>Ctrl+Alt+Shift+P</c>,
/// <c>F13</c>, or <c>Win+Shift+F24</c>. Parsing is case-insensitive and token-order-insensitive.
/// </summary>
public static class HotkeyParser
{
    /// <summary>Maximum length accepted for a hotkey string, matching the configuration validator.</summary>
    public const int MaxHotkeyLength = 64;

    private const string RuleErrorSuffix =
        "must include a modifier (Ctrl, Alt, Shift or Win) or use an F13-F24 key";

    /// <summary>Parses <paramref name="text"/>, returning false with a readable <paramref name="error"/> on failure.</summary>
    public static bool TryParse(
        string? text,
        out HotkeyCombo combo,
        [NotNullWhen(false)] out string? error)
    {
        combo = default;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "hotkey must not be empty";
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length > MaxHotkeyLength)
        {
            error = $"hotkey must be at most {MaxHotkeyLength} characters";
            return false;
        }

        if (trimmed.Any(char.IsControl))
        {
            error = "hotkey must not contain control characters";
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        HotkeyKey? key = null;

        foreach (var rawToken in trimmed.Split('+'))
        {
            var token = rawToken.Trim();
            if (token.Length == 0)
            {
                error = $"hotkey '{trimmed}' contains an empty key name";
                return false;
            }

            if (HotkeyTokens.TryParseModifier(token, out var modifier))
            {
                if ((modifiers & modifier) != 0)
                {
                    error =
                        $"hotkey '{trimmed}' repeats the modifier '{HotkeyTokens.ModifierName(modifier)}'";
                    return false;
                }

                modifiers |= modifier;
                continue;
            }

            if (HotkeyTokens.TryParseKey(token, out var parsedKey))
            {
                if (key is not null)
                {
                    error =
                        $"hotkey '{trimmed}' has more than one key ('{HotkeyTokens.KeyName(key.Value)}' and '{HotkeyTokens.KeyName(parsedKey)}')";
                    return false;
                }

                key = parsedKey;
                continue;
            }

            error = $"hotkey '{trimmed}' contains an unknown key name '{token}'";
            return false;
        }

        if (key is null)
        {
            error = $"hotkey '{trimmed}' must include a non-modifier key";
            return false;
        }

        var parsed = new HotkeyCombo(modifiers, key.Value);
        if (!IsValid(parsed, out var ruleError))
        {
            error = ruleError;
            return false;
        }

        combo = parsed;
        error = null;
        return true;
    }

    /// <summary>Parses <paramref name="text"/> and returns either the combo or an error message.</summary>
    public static HotkeyParseResult TryParse(string? text) =>
        TryParse(text, out var combo, out var error)
            ? HotkeyParseResult.Success(combo)
            : HotkeyParseResult.Failure(error);

    /// <summary>Parses <paramref name="text"/> or throws <see cref="FormatException"/> with the parse error.</summary>
    public static HotkeyCombo Parse(string text)
    {
        if (!TryParse(text, out var combo, out var error))
        {
            throw new FormatException(error);
        }

        return combo;
    }

    /// <summary>
    /// Checks the PLAN validation rule for an already-built combo.
    /// </summary>
    public static bool IsValid(HotkeyCombo combo, [NotNullWhen(false)] out string? error)
    {
        const HotkeyModifiers known =
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win;

        if ((combo.Modifiers & ~known) != 0)
        {
            error = $"hotkey '{combo.Display}' has an unknown modifier";
            return false;
        }

        if (!Enum.IsDefined(combo.Key))
        {
            error = $"hotkey '{combo.Display}' has an unknown key";
            return false;
        }

        if (!combo.IsValid)
        {
            error = $"hotkey '{combo.Display}' {RuleErrorSuffix}";
            return false;
        }

        error = null;
        return true;
    }
}
