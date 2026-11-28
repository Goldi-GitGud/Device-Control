using System.Drawing;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Config;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Theme;

public sealed class AppearancePageTests
{
    [Fact]
    public void Constructor_WhenThemeMissing_StartsCleanWithSystemDefault()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-init");
            var themePath = dir.PathFor("theme.json");
            var services = new FakeSettingsHostServices();

            using var page = new AppearancePage(services, themePath);

            Assert.Equal("appearance", page.PageId);
            Assert.Equal("Appearance", page.Title);
            Assert.Equal(70, page.SortOrder);
            Assert.Equal(themePath, page.ThemePath);
            Assert.Equal(UiTheme.SystemDefault, page.SavedTheme);
            Assert.Equal(UiTheme.SystemDefault, page.CurrentTheme);
            Assert.False(page.IsDirty);
        });
    }

    [Fact]
    public void PresetSwitching_FiresThemePreviewChangedAndMarksDirty()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-preset");
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(services, dir.PathFor("theme.json"));

            var previews = new List<UiTheme>();
            page.ThemePreviewChanged += previews.Add;

            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");
            presetCombo.SelectedItem = UiThemePreset.Dark;

            Assert.True(page.IsDirty);
            Assert.Equal(UiThemePreset.Dark, page.CurrentTheme.Preset);
            Assert.Equal(UiTheme.Dark, page.CurrentTheme);
            var preview = Assert.Single(previews);
            Assert.Equal(UiTheme.Dark, preview);
        });
    }

    [Fact]
    public void InvalidHexInput_FailsValidatePageAndBlocksCommitTheme()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-invalid-hex");
            var themePath = dir.PathFor("theme.json");
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(services, themePath);

            var bgBox = FindControl<TextBox>(page, "hexTextBox_Background");
            bgBox.Text = "not-a-hex";

            Assert.True(page.IsDirty);
            Assert.Equal(UiThemePreset.Custom, page.CurrentTheme.Preset);

            var errors = page.ValidatePage();
            var error = Assert.Single(errors);
            Assert.StartsWith("$.theme", error.Path, StringComparison.Ordinal);
            Assert.Equal("$.theme.background", error.Path);

            var saved = page.SaveTheme(out var errorMessage);
            Assert.False(saved);
            Assert.False(string.IsNullOrWhiteSpace(errorMessage));
            Assert.False(File.Exists(themePath));
        });
    }

    [Fact]
    public void InjectedColorAndFontPickers_UpdateCurrentThemeAndPreview()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-pickers");
            var services = new FakeSettingsHostServices();
            var pickedColor = Color.FromArgb(255, 18, 52, 86);
            (string Family, float Size)? pickedFont = ("Consolas", 13f);

            using var page = new AppearancePage(
                services,
                dir.PathFor("theme.json"),
                pickColor: _ => pickedColor,
                pickFont: _ => pickedFont);

            var previews = new List<UiTheme>();
            page.ThemePreviewChanged += previews.Add;

            var pickAccentButton = FindControl<Button>(page, "pickButton_Accent");
            pickAccentButton.PerformClick();

            Assert.True(page.IsDirty);
            Assert.Equal(UiThemePreset.Custom, page.CurrentTheme.Preset);
            Assert.Equal("#123456", page.CurrentTheme.Accent);

            var chooseFontButton = FindControl<Button>(page, "chooseFontButton");
            chooseFontButton.PerformClick();

            Assert.Equal("Consolas", page.CurrentTheme.FontFamily);
            Assert.Equal(13f, page.CurrentTheme.FontSize);
            Assert.Equal(2, previews.Count);

            var resetFontButton = FindControl<Button>(page, "resetFontButton");
            resetFontButton.PerformClick();

            Assert.Null(page.CurrentTheme.FontFamily);
            Assert.Null(page.CurrentTheme.FontSize);
            Assert.Equal(3, previews.Count);
        });
    }

    [Fact]
    public void CommitTheme_PersistsThemeJson_AndRevertOrLoadFromConfigDiscardsUnsavedEdits()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-commit-revert");
            var themePath = dir.PathFor("theme.json");
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(services, themePath);

            var previews = new List<UiTheme>();
            page.ThemePreviewChanged += previews.Add;

            // Commit Dark theme
            var committed = page.CommitTheme(UiTheme.Dark with { FontSize = 11f }, out var error);
            Assert.True(committed, error);
            Assert.Null(error);
            Assert.False(page.IsDirty);
            Assert.True(File.Exists(themePath));
            Assert.Equal(UiThemePreset.Dark, page.SavedTheme.Preset);
            Assert.Equal(11f, page.SavedTheme.FontSize);

            // Make unsaved edit to Light
            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");
            presetCombo.SelectedItem = UiThemePreset.Light;
            Assert.True(page.IsDirty);
            Assert.Equal(UiThemePreset.Light, page.CurrentTheme.Preset);

            // RevertTheme discards unsaved edits back to SavedTheme
            page.RevertTheme();
            Assert.False(page.IsDirty);
            Assert.Equal(UiThemePreset.Dark, page.CurrentTheme.Preset);
            Assert.Equal(11f, page.CurrentTheme.FontSize);

            // Edit again and verify LoadFromConfig also discards unsaved edits
            presetCombo.SelectedItem = UiThemePreset.Custom;
            Assert.True(page.IsDirty);

            var doc = ConfigLoader.Parse("{\"schemaVersion\":1}").Config!;
            page.LoadFromConfig(doc);

            Assert.False(page.IsDirty);
            Assert.Equal(UiThemePreset.Dark, page.CurrentTheme.Preset);
            Assert.Equal(11f, page.CurrentTheme.FontSize);
            Assert.Equal(page.SavedTheme, previews[^1]);
        });
    }

    [Fact]
    public void ApplyToConfig_ReturnsConfigDocumentCompletelyUnchanged()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-apply-config");
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(services, dir.PathFor("theme.json"));

            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");
            presetCombo.SelectedItem = UiThemePreset.Dark;

            var doc = ConfigLoader.Parse("{\"schemaVersion\":1,\"settings\":{\"autostart\":true}}").Config!;
            var after = page.ApplyToConfig(doc);

            Assert.Same(doc, after);
        });
    }

    [Fact]
    public void ActionButtons_ResetOpenAndReload_InvokeCallbacksAndSyncState()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-actions");
            var themePath = dir.PathFor("theme.json");
            UiThemeStore.Save(themePath, UiTheme.Dark);

            string? openedPath = null;
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(
                services,
                themePath,
                openThemeFile: path => openedPath = path);

            Assert.Equal(UiThemePreset.Dark, page.SavedTheme.Preset);
            Assert.False(page.IsDirty);

            var openButton = FindControl<Button>(page, "openThemeFileButton");
            openButton.PerformClick();
            Assert.Equal(themePath, openedPath);

            // Reset to System marks dirty until committed or reloaded
            var resetButton = FindControl<Button>(page, "resetToSystemButton");
            resetButton.PerformClick();
            Assert.True(page.IsDirty);
            Assert.Equal(UiThemePreset.System, page.CurrentTheme.Preset);

            // Update theme.json externally and click Reload theme.json
            UiThemeStore.Save(themePath, UiTheme.Light with { FontFamily = "Segoe UI", FontSize = 12f });
            var reloadButton = FindControl<Button>(page, "reloadThemeFileButton");
            reloadButton.PerformClick();

            Assert.False(page.IsDirty);
            Assert.Equal(UiThemePreset.Light, page.SavedTheme.Preset);
            Assert.Equal(UiThemePreset.Light, page.CurrentTheme.Preset);
            Assert.Equal("Segoe UI", page.CurrentTheme.FontFamily);
            Assert.Equal(12f, page.CurrentTheme.FontSize);
        });
    }

    [Fact]
    public void UiThemeApplier_OnAppearancePage_PreservesColorSwatchesAndPreviewCardColors()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-applier");
            var themePath = dir.PathFor("theme.json");
            var custom = UiTheme.Light with
            {
                Preset = UiThemePreset.Custom,
                Accent = "#FF5500",
                WarningBackground = "#123456",
            };
            UiThemeStore.Save(themePath, custom);

            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(services, themePath);

            var accentSwatch = FindControl<Panel>(page, "swatch_Accent");
            var previewWarning = FindControl<Panel>(page, "previewWarningPanel");

            UiThemeApplier.Apply(page, UiTheme.Dark);

            Assert.Equal(ColorTranslator.FromHtml("#FF5500").ToArgb(), accentSwatch.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml("#123456").ToArgb(), previewWarning.BackColor.ToArgb());
            Assert.Equal(ColorTranslator.FromHtml(UiTheme.Dark.Background).ToArgb(), page.BackColor.ToArgb());
        });
    }

    private static T FindControl<T>(Control root, string name)
        where T : Control
    {
        var found = TryFindControl<T>(root, name);
        Assert.NotNull(found);
        return found!;
    }

    private static T? TryFindControl<T>(Control root, string name)
        where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return typed;
            }

            var nested = TryFindControl<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
