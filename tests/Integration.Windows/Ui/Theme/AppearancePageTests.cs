using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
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

    [Fact]
    public void InjectedCurtainImagePicker_SetsScaleAndClearsToBlackScreen_AndRejectsCorruptImage()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-curtain");
            var themePath = dir.PathFor("theme.json");
            var validPngPath = dir.PathFor("stream-cover.png");
            var corruptPngPath = dir.PathFor("corrupt.png");

            using (var bitmap = new Bitmap(8, 8))
            {
                bitmap.Save(validPngPath, ImageFormat.Png);
            }

            File.WriteAllBytes(corruptPngPath, [1, 2, 3, 4]);

            string? nextPick = corruptPngPath;
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(
                services,
                themePath,
                pickCurtainImage: _ => nextPick);

            var chooseCurtainButton = FindControl<Button>(page, "chooseCurtainImageButton");
            var clearCurtainButton = FindControl<Button>(page, "clearCurtainImageButton");
            var scaleCombo = FindControl<ComboBox>(page, "curtainScaleComboBox");
            var monitorScopeCombo = FindControl<ComboBox>(page, "curtainMonitorScopeComboBox");
            var summaryLabel = FindControl<Label>(page, "curtainImageSummaryLabel");
            var statusLabel = FindControl<Label>(page, "themeStatusLabel");

            Assert.Null(page.CurrentTheme.CurtainImagePath);
            Assert.Equal(CurtainImageScaleMode.Fit, page.CurrentTheme.CurtainImageScaleMode);
            Assert.Equal(CurtainMonitorScope.AllMonitors, page.CurrentTheme.CurtainMonitorScope);
            Assert.False(clearCurtainButton.Enabled);
            Assert.Contains("Black screen", summaryLabel.Text, StringComparison.OrdinalIgnoreCase);

            // Corrupt image should leave CurrentTheme untouched and surface an error.
            chooseCurtainButton.PerformClick();
            Assert.Null(page.CurrentTheme.CurtainImagePath);
            Assert.False(page.IsDirty);
            Assert.Contains("Could not load Privacy Curtain image", statusLabel.Text, StringComparison.Ordinal);

            // Valid PNG updates theme, enables Clear, and persists across preset change + save.
            nextPick = validPngPath;
            chooseCurtainButton.PerformClick();
            Assert.True(page.IsDirty);
            Assert.Equal(validPngPath, page.CurrentTheme.CurtainImagePath);
            Assert.True(clearCurtainButton.Enabled);
            Assert.Contains("stream-cover.png", summaryLabel.Text, StringComparison.Ordinal);

            scaleCombo.SelectedItem = CurtainImageScaleMode.Stretch;
            Assert.Equal(CurtainImageScaleMode.Stretch, page.CurrentTheme.CurtainImageScaleMode);

            monitorScopeCombo.SelectedItem = CurtainMonitorScope.PrimaryOnly;
            Assert.Equal(CurtainMonitorScope.PrimaryOnly, page.CurrentTheme.CurtainMonitorScope);

            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");
            presetCombo.SelectedItem = UiThemePreset.Dark;
            Assert.Equal(validPngPath, page.CurrentTheme.CurtainImagePath);
            Assert.Equal(CurtainImageScaleMode.Stretch, page.CurrentTheme.CurtainImageScaleMode);
            Assert.Equal(CurtainMonitorScope.PrimaryOnly, page.CurrentTheme.CurtainMonitorScope);

            Assert.True(page.SaveTheme(out var saveError), saveError);
            var reloaded = UiThemeStore.LoadOrDefault(themePath);
            Assert.Equal(validPngPath, reloaded.Theme.CurtainImagePath);
            Assert.Equal(CurtainImageScaleMode.Stretch, reloaded.Theme.CurtainImageScaleMode);
            Assert.Equal(CurtainMonitorScope.PrimaryOnly, reloaded.Theme.CurtainMonitorScope);

            clearCurtainButton.PerformClick();
            Assert.True(page.IsDirty);
            Assert.Null(page.CurrentTheme.CurtainImagePath);
            Assert.Equal(CurtainImageScaleMode.Fit, page.CurrentTheme.CurtainImageScaleMode);
            Assert.False(clearCurtainButton.Enabled);
            Assert.Contains("Black screen", summaryLabel.Text, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Layout_AtDefaultSettingsFormSize_AlignsCurtainControlsCompactlyAndShowsFullLivePreview()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-layout");
            var services = new FakeSettingsHostServices();
            using var hostForm = new Form
            {
                AutoScaleMode = AutoScaleMode.Dpi,
                ShowInTaskbar = false,
                Opacity = 0,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-32000, -32000),
                ClientSize = new Size(780, 580),
            };
            hostForm.CreateControl();
            var dpiScale = Math.Max(1.0, hostForm.DeviceDpi / 96.0);
            if (dpiScale > 1.0)
            {
                hostForm.ClientSize = new Size((int)Math.Ceiling(780 * dpiScale), (int)Math.Ceiling(580 * dpiScale));
            }

            using var page = new AppearancePage(services, dir.PathFor("theme.json"));
            hostForm.Controls.Add(page);

            hostForm.Show();
            hostForm.PerformLayout();
            page.PerformLayout();

            var headerPanel = FindControl<TableLayoutPanel>(page, "headerPanel");
            var topControlsTable = FindControl<TableLayoutPanel>(page, "topControlsTable");
            var footerPanel = FindControl<TableLayoutPanel>(page, "footerPanel");
            var curtainLabel = FindControl<Label>(page, "curtainLabel");
            var chooseCurtainButton = FindControl<Button>(page, "chooseCurtainImageButton");
            var previewCard = FindControl<Panel>(page, "previewCardPanel");
            var previewAccentBadge = FindControl<Label>(page, "previewAccentBadge");

            var maxHeaderHeight = (int)Math.Ceiling(80 * dpiScale);
            var maxTopControlsHeight = (int)Math.Ceiling(145 * dpiScale);
            var maxFooterHeight = (int)Math.Ceiling(95 * dpiScale);
            var maxRowDelta = (int)Math.Ceiling(12 * dpiScale);

            Assert.True(
                headerPanel.Height <= maxHeaderHeight,
                $"Expected compact headerPanel height <= {maxHeaderHeight}, got {headerPanel.Height}.");
            Assert.True(
                topControlsTable.Height <= maxTopControlsHeight,
                $"Expected compact topControlsTable height <= {maxTopControlsHeight}, got {topControlsTable.Height}.");
            Assert.True(
                footerPanel.Height <= maxFooterHeight,
                $"Expected compact footerPanel height <= {maxFooterHeight}, got {footerPanel.Height}.");
            Assert.True(
                previewCard.ClientSize.Height >= 185,
                $"Expected generous previewCard height >= 185, got {previewCard.ClientSize.Height}.");

            var labelScreenY = curtainLabel.PointToScreen(Point.Empty).Y;
            var buttonScreenY = chooseCurtainButton.PointToScreen(Point.Empty).Y;
            Assert.True(
                Math.Abs(buttonScreenY - labelScreenY) <= maxRowDelta,
                $"Expected curtain label ({labelScreenY}) and button ({buttonScreenY}) aligned on the top row.");

            Assert.True(previewCard.AutoScroll);
            Assert.True(
                previewAccentBadge.Bottom <= previewCard.ClientSize.Height,
                $"Expected full Live Preview badge ({previewAccentBadge.Bottom}) to fit within previewCard client height ({previewCard.ClientSize.Height}).");
        });
    }

    [Fact]
    public void ConfigureObsButton_InvokesInjectedCallback()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-obs-btn");
            var services = new FakeSettingsHostServices();
            var invoked = 0;

            using var page = new AppearancePage(
                services,
                dir.PathFor("theme.json"),
                configureObs: () => invoked++);

            var button = FindControl<Button>(page, "configureObsButton");
            button.PerformClick();

            Assert.Equal(1, invoked);
        });
    }

    [Fact]
    public void InjectedCurtainVideoPicker_ValidatesAndPersistsLoopingVideo_AndRejectsInvalidHeader()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-curtain-video");
            var invalidVideoPath = dir.PathFor("corrupt.mp4");
            File.WriteAllBytes(invalidVideoPath, "not-an-mp4"u8.ToArray());

            var validVideoPath = dir.PathFor("backdrop.mp4");
            File.WriteAllBytes(
                validVideoPath,
                [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2']);

            string? nextPick = invalidVideoPath;
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(
                services,
                dir.PathFor("theme.json"),
                pickCurtainImage: _ => nextPick);

            var chooseCurtainButton = FindControl<Button>(page, "chooseCurtainImageButton");
            var clearCurtainButton = FindControl<Button>(page, "clearCurtainImageButton");
            var summaryLabel = FindControl<Label>(page, "curtainImageSummaryLabel");
            var statusLabel = FindControl<Label>(page, "themeStatusLabel");

            chooseCurtainButton.PerformClick();
            Assert.Null(page.CurrentTheme.CurtainImagePath);
            Assert.False(clearCurtainButton.Enabled);
            Assert.Contains("MP4", statusLabel.Text, StringComparison.OrdinalIgnoreCase);

            nextPick = validVideoPath;
            chooseCurtainButton.PerformClick();
            Assert.Equal(validVideoPath, page.CurrentTheme.CurtainImagePath);
            Assert.True(clearCurtainButton.Enabled);
            Assert.Contains("Video", summaryLabel.Text, StringComparison.Ordinal);
            Assert.Contains("looping video", statusLabel.Text, StringComparison.OrdinalIgnoreCase);
            Assert.True(page.IsDirty);

            Assert.True(page.SaveTheme(out var saveError), saveError);
            var reloaded = UiThemeStore.LoadOrDefault(dir.PathFor("theme.json"));
            Assert.Equal(validVideoPath, reloaded.Theme.CurtainImagePath);
        });
    }

    [Fact]
    public void ShareMirrorButtonAndMonitorCombo_PersistMonitorAndInvokeHostCallbacks()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-share-mirror");
            var themePath = dir.PathFor("theme.json");
            var services = new ShareMirrorTestHostServices();

            using var page = new AppearancePage(services, themePath);
            var mirrorButton = FindControl<Button>(page, "shareMirrorButton");
            var monitorCombo = FindControl<ComboBox>(page, "shareMirrorMonitorComboBox");
            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");

            Assert.Equal("Share Mirror", mirrorButton.Text);
            Assert.False(page.IsDirty);
            Assert.True(monitorCombo.Items.Count >= 3);

            monitorCombo.SelectedIndex = 2;
            Assert.Equal(@"\\.\DISPLAY2", page.CurrentTheme.ShareMirrorMonitorDeviceName);
            Assert.Equal(@"\\.\DISPLAY2", services.LastSetMonitor);
            Assert.True(page.IsDirty);

            mirrorButton.PerformClick();
            Assert.True(services.IsShareMirrorOpen);
            Assert.Equal(@"\\.\DISPLAY2", services.LastToggledMonitor);
            Assert.Equal("Close Mirror", mirrorButton.Text);

            presetCombo.SelectedItem = UiThemePreset.Dark;
            Assert.Equal(@"\\.\DISPLAY2", page.CurrentTheme.ShareMirrorMonitorDeviceName);

            Assert.True(page.SaveTheme(out var saveError), saveError);
            var reloaded = UiThemeStore.LoadOrDefault(themePath);
            Assert.Equal(@"\\.\DISPLAY2", reloaded.Theme.ShareMirrorMonitorDeviceName);

            mirrorButton.PerformClick();
            Assert.False(services.IsShareMirrorOpen);
            Assert.Equal("Share Mirror", mirrorButton.Text);
        });
    }

    [Fact]
    public void CurtainVideoSoundCheckBox_TogglesUpdatesSummaryPreservesAcrossPresetAndSaves()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-video-sound");
            var themePath = dir.PathFor("theme.json");
            var videoPath = dir.PathFor("loop.mp4");
            File.WriteAllBytes(
                videoPath,
                [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2']);

            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(
                services,
                themePath,
                pickCurtainImage: _ => videoPath);

            var chooseCurtainButton = FindControl<Button>(page, "chooseCurtainImageButton");
            var videoSoundCheck = FindControl<CheckBox>(page, "curtainVideoSoundCheckBox");
            var summaryLabel = FindControl<Label>(page, "curtainImageSummaryLabel");
            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");

            Assert.False(videoSoundCheck.Checked);
            Assert.False(page.CurrentTheme.CurtainVideoPlayAudio);

            chooseCurtainButton.PerformClick();
            Assert.Contains("Muted", summaryLabel.Text, StringComparison.Ordinal);

            videoSoundCheck.Checked = true;
            Assert.True(page.CurrentTheme.CurtainVideoPlayAudio);
            Assert.Contains("Sound on", summaryLabel.Text, StringComparison.Ordinal);
            Assert.True(page.IsDirty);

            presetCombo.SelectedItem = UiThemePreset.Dark;
            Assert.True(page.CurrentTheme.CurtainVideoPlayAudio);
            Assert.True(videoSoundCheck.Checked);

            Assert.True(page.SaveTheme(out var saveError), saveError);
            var reloaded = UiThemeStore.LoadOrDefault(themePath);
            Assert.True(reloaded.Theme.CurtainVideoPlayAudio);
        });
    }

    [Fact]
    public void ActionFeedbackSoundCheckbox_DefaultsEnabledAndPersistsAcrossPresetSwitchesAndSave()
    {
        StaTestRunner.Run(() =>
        {
            using var dir = new TempUiDirectory("appearance-action-sound");
            var themePath = dir.PathFor("theme.json");
            var services = new FakeSettingsHostServices();
            using var page = new AppearancePage(services, themePath);

            var soundCheck = FindControl<CheckBox>(page, "actionSoundCheckBox");
            var presetCombo = FindControl<ComboBox>(page, "presetComboBox");

            Assert.True(soundCheck.Checked);
            Assert.True(page.CurrentTheme.ActionFeedbackSound);

            soundCheck.Checked = false;
            Assert.True(page.IsDirty);
            Assert.False(page.CurrentTheme.ActionFeedbackSound);

            presetCombo.SelectedItem = UiThemePreset.Dark;
            Assert.False(page.CurrentTheme.ActionFeedbackSound);
            Assert.False(soundCheck.Checked);

            Assert.True(page.SaveTheme(out var saveError), saveError);
            var reloaded = UiThemeStore.LoadOrDefault(themePath);
            Assert.False(reloaded.Theme.ActionFeedbackSound);
        });
    }

    private sealed class ShareMirrorTestHostServices : ISettingsHostServices
    {
        private readonly FakeSettingsHostServices inner = new();

        public string ConfigPath => inner.ConfigPath;

        public string AppLogDirectory => inner.AppLogDirectory;

        public string ServiceLogDirectory => inner.ServiceLogDirectory;

        public DeviceControl.Core.Status.ActionStatusTracker StatusTracker => inner.StatusTracker;

        public DeviceControl.Core.Hotkeys.IHotkeyConflictChecker ConflictChecker => inner.ConflictChecker;

        public bool IsShareMirrorOpen { get; private set; }

        public string? LastToggledMonitor { get; private set; }

        public string? LastSetMonitor { get; private set; }

        public event Action<bool>? ShareMirrorChanged;

        public DeviceControl.Core.Config.ConfigLoadResult LoadConfig() => inner.LoadConfig();

        public DeviceControl.Core.Config.ConfigLoadResult ValidateConfig(DeviceControl.Core.Models.ConfigDocument draft) =>
            inner.ValidateConfig(draft);

        public SettingsSaveOutcome SaveAndReload(DeviceControl.Core.Models.ConfigDocument draft) =>
            inner.SaveAndReload(draft);

        public Task<DeviceControl.Core.Actions.ActionResult> RunActionAsync(
            string actionId,
            string trigger,
            CancellationToken cancellationToken) =>
            inner.RunActionAsync(actionId, trigger, cancellationToken);

        public ValueTask<DeviceControl.App.Windows.Recovery.RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken) =>
            inner.RestoreAllAsync(cancellationToken);

        public IReadOnlyList<ShareMirrorMonitorChoice> GetShareMirrorMonitors() =>
        [
            new(null, "Primary monitor (default)", true),
            new(@"\\.\DISPLAY1", "Display 1 (Primary, 1920x1080)", true),
            new(@"\\.\DISPLAY2", "Display 2 (1920x1080)", false),
        ];

        public bool ToggleShareMirror(string? monitorDeviceName = null)
        {
            LastToggledMonitor = monitorDeviceName;
            IsShareMirrorOpen = !IsShareMirrorOpen;
            ShareMirrorChanged?.Invoke(IsShareMirrorOpen);
            return IsShareMirrorOpen;
        }

        public void SetShareMirrorMonitor(string? monitorDeviceName)
        {
            LastSetMonitor = monitorDeviceName;
        }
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
