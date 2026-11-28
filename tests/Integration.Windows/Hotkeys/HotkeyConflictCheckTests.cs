using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Hotkeys;

public sealed class HotkeyConflictCheckTests
{
    [Fact]
    public void Check_ReportsCleanWhenNoComboIsOwnedByAnotherApplication()
    {
        using var provider = new RawInputHotkeyProvider();

        var report = provider.Check(new[] { HotkeyParser.Parse("Ctrl+Alt+Shift+F23") });

        Assert.True(report.IsClean);
        Assert.Empty(report.Conflicts);
    }

    [Fact]
    public void Check_ReleasesEveryRegistrationBeforeReturning()
    {
        var combo = HotkeyParser.Parse("Ctrl+Alt+Shift+F22");
        using var provider = new RawInputHotkeyProvider();

        Assert.True(provider.Check(new[] { combo }).IsClean);
        Assert.True(provider.Check(new[] { combo }).IsClean);

        // If the check had reserved the combo this would throw ERROR_HOTKEY_ALREADY_REGISTERED.
        using var holder = new HotkeyRegistrationHolder(combo);
    }

    [Fact]
    public void Check_ReportsTheExactComboAndWin32ErrorForAConflict()
    {
        var combo = HotkeyParser.Parse("Ctrl+Alt+Shift+F21");
        using var holder = new HotkeyRegistrationHolder(combo);
        using var provider = new RawInputHotkeyProvider();

        var report = provider.Check(new[] { combo });

        Assert.False(report.IsClean);
        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(combo, conflict.Combo);
        Assert.Equal(1409, conflict.ErrorCode);
        Assert.Contains("Ctrl+Alt+Shift+F21", conflict.Message, StringComparison.Ordinal);
        Assert.Contains("1409", conflict.Message, StringComparison.Ordinal);
        Assert.Contains("already registered", conflict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_ReportsOnlyTheConflictingCombos()
    {
        var owned = HotkeyParser.Parse("Ctrl+Alt+Shift+F20");
        var alsoOwned = HotkeyParser.Parse("Ctrl+Alt+Shift+F19");
        var free = HotkeyParser.Parse("Ctrl+Alt+Shift+F18");

        using var first = new HotkeyRegistrationHolder(owned);
        using var second = new HotkeyRegistrationHolder(alsoOwned);
        using var provider = new RawInputHotkeyProvider();

        var report = provider.Check(new[] { owned, free, alsoOwned });

        Assert.Equal(2, report.Conflicts.Count);
        Assert.Equal(owned, report.Conflicts[0].Combo);
        Assert.Equal(alsoOwned, report.Conflicts[1].Combo);
    }

    [Fact]
    public void Check_RejectsCombosOutsideTheValidationRule()
    {
        using var provider = new RawInputHotkeyProvider();

        Assert.Throws<ArgumentException>(() =>
            provider.Check(new[] { new HotkeyCombo(HotkeyModifiers.None, HotkeyKey.F12) }));
    }

    [Fact]
    public void Check_AcceptsAnEmptySet()
    {
        using var provider = new RawInputHotkeyProvider();

        Assert.True(provider.Check(Array.Empty<HotkeyCombo>()).IsClean);
    }
}
