using System.Diagnostics.CodeAnalysis;

namespace DeviceControl.Core.Hotkeys;

public static class HotkeyParser
{
    public const int MaxHotkeyLength = 64;

    private const string RuleErrorSuffix =
        "must include a modifier (Ctrl, Alt, Shift or Win) or use an F13-F24 key";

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

            error = HotkeyTokens.TryGetModifierTypoHint(token, out var suggestedModifier)
                ? $"hotkey '{trimmed}' contains an unknown key name '{token}' (use '{suggestedModifier}' for the modifier)"
                : $"hotkey '{trimmed}' contains an unknown key name '{token}'";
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

    public static HotkeyParseResult TryParse(string? text) =>
        TryParse(text, out var combo, out var error)
            ? HotkeyParseResult.Success(combo)
            : HotkeyParseResult.Failure(error);

    public static HotkeyCombo Parse(string text)
    {
        if (!TryParse(text, out var combo, out var error))
        {
            throw new FormatException(error);
        }

        return combo;
    }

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
            error = combo.Kind is HotkeyTriggerKind.Gamepad or HotkeyTriggerKind.Midi
                ? $"hotkey '{combo.Display}' does not support keyboard modifiers for gamepad or MIDI triggers"
                : $"hotkey '{combo.Display}' {RuleErrorSuffix}";
            return false;
        }

        error = null;
        return true;
    }
}
