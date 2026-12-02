using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Core.Tests.Hotkeys;

public sealed class HotkeyParserTests
{
    [Theory]
    [InlineData("Ctrl+Alt+M", HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.M, "Ctrl+Alt+M", "alt+ctrl+m")]
    [InlineData("Ctrl+Alt+Shift+P", HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, HotkeyKey.P, "Ctrl+Alt+Shift+P", "alt+ctrl+p+shift")]
    [InlineData("F13", HotkeyModifiers.None, HotkeyKey.F13, "F13", "f13")]
    [InlineData("Win+Shift+F24", HotkeyModifiers.Win | HotkeyModifiers.Shift, HotkeyKey.F24, "Win+Shift+F24", "f24+shift+win")]
    [InlineData("Ctrl+Alt+Shift+Win+F24", HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win, HotkeyKey.F24, "Win+Ctrl+Alt+Shift+F24", "alt+ctrl+f24+shift+win")]
    public void TryParse_ProducesComboDisplayAndCanonical(
        string text,
        HotkeyModifiers modifiers,
        HotkeyKey key,
        string display,
        string canonical)
    {
        Assert.True(HotkeyParser.TryParse(text, out var combo, out var error), error);

        Assert.Equal(modifiers, combo.Modifiers);
        Assert.Equal(key, combo.Key);
        Assert.Equal(display, combo.Display);
        Assert.Equal(canonical, combo.Canonical);
        Assert.Equal(display, combo.ToString());
    }

    [Theory]
    [InlineData("Ctrl+Alt+M", "ctrl+alt+m")]
    [InlineData("ctrl+ALT+m", "Alt+Ctrl+M")]
    [InlineData("Alt+Ctrl+Shift+P", "shift+alt+ctrl+p")]
    [InlineData("M+Alt+Ctrl", "Ctrl+Alt+M")]
    public void Parsing_IsCaseAndOrderInsensitive(string first, string second)
    {
        Assert.Equal(HotkeyParser.Parse(first), HotkeyParser.Parse(second));
        Assert.Equal(HotkeyParser.Parse(first).Canonical, HotkeyParser.Parse(second).Canonical);
    }

    [Fact]
    public void Canonical_IsOrderAndCaseInsensitive()
    {
        // This is the key ConfigValidator uses for duplicate triggers; do not re-implement it.
        Assert.Equal(
            HotkeyParser.Parse("Ctrl+Alt+M").Canonical,
            HotkeyParser.Parse("alt+ctrl+M").Canonical);

        Assert.Equal(
            HotkeyParser.Parse("Win+Shift+F24").Canonical,
            HotkeyParser.Parse("shift+win+f24").Canonical);
    }

    [Theory]
    [InlineData("", "must not be empty")]
    [InlineData("   ", "must not be empty")]
    [InlineData("M", "must include a modifier (Ctrl, Alt, Shift or Win) or use an F13-F24 key")]
    [InlineData("5", "must include a modifier (Ctrl, Alt, Shift or Win) or use an F13-F24 key")]
    [InlineData("F1", "must include a modifier (Ctrl, Alt, Shift or Win) or use an F13-F24 key")]
    [InlineData("F12", "must include a modifier (Ctrl, Alt, Shift or Win) or use an F13-F24 key")]
    [InlineData("Ctrl", "must include a non-modifier key")]
    [InlineData("Ctrl+Alt", "must include a non-modifier key")]
    [InlineData("Ctrl+Ctrl+K", "repeats the modifier 'Ctrl'")]
    [InlineData("Alt+Ctrl+alt+K", "repeats the modifier 'Alt'")]
    [InlineData("Ctrl+Alt+M+N", "has more than one key")]
    [InlineData("Ctrl+M+M", "has more than one key")]
    [InlineData("Ctrl+Hyper+M", "unknown key name 'Hyper'")]
    [InlineData("Ctrl++M", "contains an empty key name")]
    [InlineData("Ctrl+", "contains an empty key name")]
    public void TryParse_RejectsInvalidCombosWithReadableError(string text, string expected)
    {
        Assert.False(HotkeyParser.TryParse(text, out var combo, out var error));
        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.Equal(default(HotkeyCombo), combo);
    }

    [Fact]
    public void TryParse_RejectsOverlongInput()
    {
        var text = "Ctrl+" + new string('A', HotkeyParser.MaxHotkeyLength);

        Assert.False(HotkeyParser.TryParse(text, out _, out var error));
        Assert.Contains("at most", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_AllowsEveryFunctionKeyFromF13ToF24WithoutModifier()
    {
        for (var value = (int)HotkeyKey.F13; value <= (int)HotkeyKey.F24; value++)
        {
            var combo = new HotkeyCombo(HotkeyModifiers.None, (HotkeyKey)value);
            Assert.True(HotkeyParser.TryParse(combo.Display, out var parsed, out var error), error);
            Assert.Equal(combo, parsed);
            Assert.True(parsed.IsValid);
        }
    }

    [Fact]
    public void TryParse_RejectsBareFunctionKeysBelowF13ButAcceptsThemWithAModifier()
    {
        for (var value = (int)HotkeyKey.F1; value <= (int)HotkeyKey.F12; value++)
        {
            var bare = new HotkeyCombo(HotkeyModifiers.None, (HotkeyKey)value);
            Assert.False(HotkeyParser.TryParse(bare.Display, out _, out var error));
            Assert.Contains("F13-F24", error, StringComparison.Ordinal);

            var withModifier = new HotkeyCombo(HotkeyModifiers.Control, (HotkeyKey)value);
            Assert.True(HotkeyParser.TryParse(withModifier.Display, out var parsed, out var modifierError), modifierError);
            Assert.Equal(withModifier, parsed);
        }
    }

    [Fact]
    public void Parse_ThrowsFormatExceptionWithTheParseError()
    {
        var exception = Assert.Throws<FormatException>(() => HotkeyParser.Parse("Ctrl+Ctrl+K"));
        Assert.Contains("repeats the modifier 'Ctrl'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IsValid_RejectsDefaultAndUnknownValues()
    {
        Assert.False(HotkeyParser.IsValid(default, out var defaultError));
        Assert.NotNull(defaultError);

        var unknownModifier = new HotkeyCombo((HotkeyModifiers)(1 << 8), HotkeyKey.K);
        Assert.False(HotkeyParser.IsValid(unknownModifier, out var modifierError));
        Assert.Contains("unknown modifier", modifierError, StringComparison.Ordinal);

        var unknownKey = new HotkeyCombo(HotkeyModifiers.Control, (HotkeyKey)10_000);
        Assert.False(HotkeyParser.IsValid(unknownKey, out var keyError));
        Assert.Contains("unknown key", keyError, StringComparison.Ordinal);

        Assert.True(HotkeyParser.IsValid(HotkeyParser.Parse("Ctrl+Alt+M"), out var error));
        Assert.Null(error);
    }

    [Fact]
    public void TryParseResult_ReportsFailureInsteadOfThrowing()
    {
        var failure = HotkeyParser.TryParse("Ctrl+Ctrl+K");
        Assert.False(failure.IsSuccess);
        Assert.Contains("repeats the modifier", failure.Error, StringComparison.Ordinal);

        var success = HotkeyParser.TryParse("Ctrl+Alt+M");
        Assert.True(success.IsSuccess);
        Assert.Null(success.Error);
        Assert.Equal(HotkeyKey.M, success.Combo.Key);
    }

    [Theory]
    [InlineData("Ctrl+Alt+Num0", HotkeyKey.Num0, "Ctrl+Alt+Num0", "alt+ctrl+num0")]
    [InlineData("Ctrl+Alt+Numpad5", HotkeyKey.Num5, "Ctrl+Alt+Num5", "alt+ctrl+num5")]
    [InlineData("Ctrl+Shift+NumAdd", HotkeyKey.NumAdd, "Ctrl+Shift+NumAdd", "ctrl+numadd+shift")]
    [InlineData("Ctrl+Alt+NumpadSubtract", HotkeyKey.NumSubtract, "Ctrl+Alt+NumSubtract", "alt+ctrl+numsubtract")]
    [InlineData("Ctrl+Alt+NumMultiply", HotkeyKey.NumMultiply, "Ctrl+Alt+NumMultiply", "alt+ctrl+nummultiply")]
    [InlineData("Ctrl+Alt+NumDivide", HotkeyKey.NumDivide, "Ctrl+Alt+NumDivide", "alt+ctrl+numdivide")]
    [InlineData("Ctrl+Alt+NumDecimal", HotkeyKey.NumDecimal, "Ctrl+Alt+NumDecimal", "alt+ctrl+numdecimal")]
    public void TryParse_AcceptsNumpadKeysAndAliasesDistinctFromTopRowDigits(
        string text,
        HotkeyKey expectedKey,
        string expectedDisplay,
        string expectedCanonical)
    {
        Assert.True(HotkeyParser.TryParse(text, out var combo, out var error), error);
        Assert.Equal(expectedKey, combo.Key);
        Assert.Equal(expectedDisplay, combo.Display);
        Assert.Equal(expectedCanonical, combo.Canonical);

        // Numpad numbers must not collide with top-row digits.
        Assert.NotEqual(HotkeyParser.Parse("Ctrl+Alt+0").Canonical, HotkeyParser.Parse("Ctrl+Alt+Num0").Canonical);
    }

    [Theory]
    [InlineData("Control+Alt+M", "Ctrl")]
    [InlineData("Windows+M", "Win")]
    [InlineData("Meta+K", "Win")]
    [InlineData("Option+K", "Alt")]
    public void TryParse_IncludesSuggestedCanonicalModifierForCommonModifierAliases(string text, string expectedSuggestion)
    {
        Assert.False(HotkeyParser.TryParse(text, out _, out var error));
        Assert.Contains($"use '{expectedSuggestion}' for the modifier", error, StringComparison.Ordinal);
    }
}
