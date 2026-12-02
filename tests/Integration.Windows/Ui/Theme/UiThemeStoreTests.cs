using System.Drawing;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui.Theme;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Theme;

public sealed class UiThemeStoreTests
{
    [Fact]
    public void AppPaths_DefaultThemePath_PointsToThemeJsonUnderConfigDirectory()
    {
        Assert.Equal("theme.json", AppPaths.DefaultThemeFileName);
        Assert.Equal(Path.Combine(AppPaths.ConfigDirectory, "theme.json"), AppPaths.DefaultThemePath);
    }

    [Fact]
    public void LoadOrDefault_WhenFileMissing_ReturnsSystemDefaultWithWarning()
    {
        using var dir = new TempUiDirectory("theme-missing");
        var missingPath = dir.PathFor("theme.json");

        var result = UiThemeStore.LoadOrDefault(missingPath);

        Assert.False(result.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, result.Theme);
        Assert.False(string.IsNullOrWhiteSpace(result.Warning));
    }

    [Fact]
    public void LoadOrDefault_WhenCorruptJson_FallsBackToSystemDefaultWithWarning()
    {
        using var dir = new TempUiDirectory("theme-corrupt");
        var path = dir.PathFor("theme.json");
        File.WriteAllText(path, "{ this is not valid json !!!");

        var result = UiThemeStore.LoadOrDefault(path);

        Assert.False(result.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, result.Theme);
        Assert.Contains("invalid JSON", result.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadOrDefault_WhenInvalidHexOrFontSize_FallsBackToSystemDefaultWithWarning()
    {
        using var dir = new TempUiDirectory("theme-invalid");
        var path = dir.PathFor("theme.json");
        File.WriteAllText(path, """
            {
              "preset": "Custom",
              "background": "not-hex",
              "fontSize": 42
            }
            """);

        var result = UiThemeStore.LoadOrDefault(path);

        Assert.False(result.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, result.Theme);
        Assert.NotNull(result.Warning);
        Assert.Contains("Background", result.Warning, StringComparison.Ordinal);
        Assert.Contains("Font size", result.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadOrDefault_PartialPresetJson_MergesWithPresetPalette()
    {
        using var dir = new TempUiDirectory("theme-partial");
        var path = dir.PathFor("theme.json");
        File.WriteAllText(path, """
            {
              "preset": "Dark",
              "fontSize": 11
            }
            """);

        var result = UiThemeStore.LoadOrDefault(path);

        Assert.True(result.LoadedFromFile);
        Assert.Null(result.Warning);
        Assert.Equal(UiThemePreset.Dark, result.Theme.Preset);
        Assert.Equal(UiTheme.Dark.Background, result.Theme.Background);
        Assert.Equal(UiTheme.Dark.Accent, result.Theme.Accent);
        Assert.Null(result.Theme.FontFamily);
        Assert.Equal(11f, result.Theme.FontSize);
        Assert.True(result.Theme.IsDark);
    }

    [Fact]
    public void SaveAndLoadOrDefault_CustomThemeWithFont_RoundTripsAtomicallyAndCreatesParentDir()
    {
        using var dir = new TempUiDirectory("theme-roundtrip");
        var path = Path.Combine(dir.Root, "nested", "sub", "theme.json");

        var custom = UiTheme.Dark with
        {
            Preset = UiThemePreset.Custom,
            Background = " #101216 ",
            Accent = "#ff8800",
            FontFamily = "  Consolas ",
            FontSize = 12.5f,
        };

        UiThemeStore.Save(path, custom);
        Assert.True(File.Exists(path));

        var loaded = UiThemeStore.LoadOrDefault(path);

        Assert.True(loaded.LoadedFromFile);
        Assert.Null(loaded.Warning);
        Assert.Equal(UiThemePreset.Custom, loaded.Theme.Preset);
        Assert.Equal("#101216", loaded.Theme.Background);
        Assert.Equal("#FF8800", loaded.Theme.Accent);
        Assert.Equal("Consolas", loaded.Theme.FontFamily);
        Assert.Equal(12.5f, loaded.Theme.FontSize);
        Assert.True(loaded.Theme.IsDark);
    }

    [Fact]
    public void UiThemeColors_Validate_HandlesFontSizeWithoutFamilyAndDetectsBadValues()
    {
        var sizeOnlyTheme = UiTheme.Light with { FontFamily = "   ", FontSize = 11f };
        Assert.Empty(UiThemeColors.Validate(sizeOnlyTheme));

        var badTheme = UiTheme.Light with
        {
            Background = "#12345",
            Text = "red",
            FontSize = 7.5f,
        };
        var errors = UiThemeColors.Validate(badTheme);
        Assert.Equal(3, errors.Count);

        var tooBigFont = UiTheme.Light with { FontSize = 21f };
        Assert.Single(UiThemeColors.Validate(tooBigFont));

        Assert.True(UiThemeColors.TryParseHex("#4cc2ff", out var parsed));
        Assert.Equal("#4CC2FF", UiThemeColors.FormatHex(parsed));
    }

    [Fact]
    public void UiTheme_IsDark_DetectsDarkPresetAndCustomLuminanceThreshold()
    {
        Assert.False(UiTheme.SystemDefault.IsDark);
        Assert.False(UiTheme.Light.IsDark);
        Assert.True(UiTheme.Dark.IsDark);

        var customDark = UiTheme.Light with { Preset = UiThemePreset.Custom, Background = "#14161A" };
        var customLight = UiTheme.Dark with { Preset = UiThemePreset.Custom, Background = "#F0F2F5" };

        Assert.True(customDark.IsDark);
        Assert.False(customLight.IsDark);
    }

    [Fact]
    public void LoadOrDefault_WhenFileExceedsMaxBytes_ReturnsSystemDefaultWithSizeLimitWarning()
    {
        using var dir = new TempUiDirectory("theme-oversized");
        var path = dir.PathFor("theme.json");
        var oversized = new string(' ', UiThemeStore.MaxThemeFileBytes + 1);
        File.WriteAllText(path, oversized);

        var result = UiThemeStore.LoadOrDefault(path);

        Assert.False(result.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, result.Theme);
        Assert.NotNull(result.Warning);
        Assert.Contains("size limit", result.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadOrDefault_WhenFileIsAtMaxBytes_LoadsSuccessfully()
    {
        using var dir = new TempUiDirectory("theme-at-limit");
        var path = dir.PathFor("theme.json");
        const string prefix = """{"preset":"Dark"}""";
        var padding = new string(' ', UiThemeStore.MaxThemeFileBytes - prefix.Length);
        File.WriteAllText(path, prefix + padding);

        var result = UiThemeStore.LoadOrDefault(path);

        Assert.True(result.LoadedFromFile);
        Assert.Null(result.Warning);
        Assert.Equal(UiThemePreset.Dark, result.Theme.Preset);
    }

    [Fact]
    public void SaveAndLoadOrDefault_CurtainImageAndScaleMode_RoundTripsEvenWhenImageFileMissing()
    {
        using var dir = new TempUiDirectory("theme-curtain");
        var path = dir.PathFor("theme.json");
        var missingImagePath = dir.PathFor("brb-banner.gif");

        var theme = UiTheme.Dark with
        {
            CurtainImagePath = $"  {missingImagePath}  ",
            CurtainImageScaleMode = CurtainImageScaleMode.Center,
            CurtainMonitorScope = CurtainMonitorScope.PrimaryOnly,
        };

        UiThemeStore.Save(path, theme);
        var loaded = UiThemeStore.LoadOrDefault(path);

        Assert.True(loaded.LoadedFromFile);
        Assert.Null(loaded.Warning);
        Assert.Equal(UiThemePreset.Dark, loaded.Theme.Preset);
        Assert.Equal(missingImagePath, loaded.Theme.CurtainImagePath);
        Assert.Equal(CurtainImageScaleMode.Center, loaded.Theme.CurtainImageScaleMode);
        Assert.Equal(CurtainMonitorScope.PrimaryOnly, loaded.Theme.CurtainMonitorScope);
    }

    [Fact]
    public void LoadOrDefault_UnknownCurtainScaleMode_FallsBackToSystemDefaultWithWarning()
    {
        using var dir = new TempUiDirectory("theme-curtain-bad-scale");
        var stringPath = dir.PathFor("theme-string.json");
        File.WriteAllText(stringPath, """{"preset":"Dark","curtainImageScaleMode":"Tile"}""");

        var stringLoaded = UiThemeStore.LoadOrDefault(stringPath);

        Assert.False(stringLoaded.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, stringLoaded.Theme);
        Assert.NotNull(stringLoaded.Warning);
        Assert.Contains("invalid JSON", stringLoaded.Warning, StringComparison.OrdinalIgnoreCase);

        var numericPath = dir.PathFor("theme-numeric.json");
        File.WriteAllText(numericPath, """{"preset":"Dark","curtainImageScaleMode":999}""");

        var numericLoaded = UiThemeStore.LoadOrDefault(numericPath);

        Assert.False(numericLoaded.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, numericLoaded.Theme);
        Assert.NotNull(numericLoaded.Warning);
        Assert.Contains("scale mode", numericLoaded.Warning, StringComparison.OrdinalIgnoreCase);

        var badScopePath = dir.PathFor("theme-bad-scope.json");
        File.WriteAllText(badScopePath, """{"preset":"Dark","curtainMonitorScope":999}""");

        var badScopeLoaded = UiThemeStore.LoadOrDefault(badScopePath);

        Assert.False(badScopeLoaded.LoadedFromFile);
        Assert.Equal(UiTheme.SystemDefault, badScopeLoaded.Theme);
        Assert.NotNull(badScopeLoaded.Warning);
        Assert.Contains("monitor scope", badScopeLoaded.Warning, StringComparison.OrdinalIgnoreCase);
    }
}
