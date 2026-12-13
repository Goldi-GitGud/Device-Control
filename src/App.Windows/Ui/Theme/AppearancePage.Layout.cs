using System.Diagnostics;
using System.Globalization;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Theme;

public sealed partial class AppearancePage
{
    public AppearancePage(
        ISettingsHostServices services,
        string? themePath = null,
        Func<Color, Color?>? pickColor = null,
        Func<(string? Family, float? Size), (string Family, float Size)?>? pickFont = null,
        Action<string>? openThemeFile = null,
        Func<string?, string?>? pickCurtainImage = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        ThemePath = string.IsNullOrWhiteSpace(themePath) ? AppPaths.DefaultThemePath : themePath;
        this.pickColor = pickColor ?? DefaultPickColor;
        this.pickFont = pickFont ?? DefaultPickFont;
        this.openThemeFile = openThemeFile ?? DefaultOpenThemeFile;
        this.pickCurtainImage = pickCurtainImage ?? DefaultPickCurtainImage;

        var initialLoad = UiThemeStore.LoadOrDefault(ThemePath);
        SavedTheme = initialLoad.Theme;
        CurrentTheme = initialLoad.Theme;

        headerFont = new Font(Font, FontStyle.Bold);

        SuspendLayout();

        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = SystemColors.Control;
        ForeColor = SystemColors.ControlText;
        UiFactory.EnableDoubleBuffering(this);

        var rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
        };
        rootLayout.SuspendLayout();

        // Row 0: Header
        var headerPanel = new StackPanel
        {
            Name = "headerPanel",
            Spacing = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerPanel.SuspendLayout();

        var titleLabel = UiFactory.Label(
            "Appearance",
            font: headerFont,
            accessibleName: "Appearance");

        var subtitleLabel = UiFactory.Label(
            "Customize colors, dark title bar, typography, and Privacy Curtain in theme.json.",
            foreColor: SystemColors.GrayText);
        subtitleLabel.AutoEllipsis = true;

        headerPanel.Controls.Add(titleLabel);
        headerPanel.Controls.Add(subtitleLabel);

        // Row 1: Preset, Font & Privacy Curtain controls
        var topControlsTable = new StackPanel
        {
            Name = "topControlsTable",
            Spacing = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        topControlsTable.SuspendLayout();

        var labelColumnMin = new Size(104, 0);

        var presetRow = new RowPanel
        {
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        presetRow.SuspendLayout();

        var presetLabel = UiFactory.Label("Theme preset:");
        presetLabel.MinimumSize = labelColumnMin;

        presetComboBox = new ComboBox
        {
            Name = "presetComboBox",
            AccessibleName = "Theme preset",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 180,
            TabIndex = 0,
        };
        presetComboBox.Items.AddRange(new object[]
        {
            UiThemePreset.System,
            UiThemePreset.Light,
            UiThemePreset.Dark,
            UiThemePreset.Custom,
        });
        presetComboBox.SelectedIndexChanged += OnPresetSelectedIndexChanged;

        actionSoundCheckBox = UiFactory.CheckBox(
            "Action sound",
            "Play action confirmation sound",
            OnActionSoundCheckedChanged,
            new Padding(4, 0, 0, 0),
            name: "actionSoundCheckBox");
        actionSoundCheckBox.TabIndex = 1;
        toolTip.SetToolTip(
            actionSoundCheckBox,
            "Play a short chime when a hotkey or tray action runs (helpful inside fullscreen games).");

        presetRow.Controls.Add(presetLabel);
        presetRow.Controls.Add(presetComboBox);
        presetRow.Controls.Add(actionSoundCheckBox);

        var fontRow = new RowPanel
        {
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        fontRow.SuspendLayout();

        var fontLabel = UiFactory.Label("Font:");
        fontLabel.MinimumSize = labelColumnMin;

        chooseFontButton = UiFactory.Button("Choose Font...", "Choose Font", OnChooseFontClicked, new Size(106, 26), Padding.Empty, tabIndex: 1, name: "chooseFontButton");
        resetFontButton = UiFactory.Button("Reset Font", "Reset Font", OnResetFontClicked, new Size(90, 26), Padding.Empty, tabIndex: 2, name: "resetFontButton");
        fontSummaryLabel = UiFactory.Label(string.Empty, foreColor: SystemColors.GrayText, accessibleName: "Current font");
        fontSummaryLabel.Name = "fontSummaryLabel";
        fontSummaryLabel.AutoEllipsis = true;

        fontRow.Controls.Add(fontLabel);
        fontRow.Controls.Add(chooseFontButton);
        fontRow.Controls.Add(resetFontButton);
        fontRow.Controls.Add(fontSummaryLabel);
        fontRow.SetFillWeight(fontSummaryLabel, 1f);

        var curtainButtonsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 5,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        curtainButtonsRow.SuspendLayout();

        var curtainLabel = UiFactory.Label("Privacy curtain:");
        curtainLabel.Name = "curtainLabel";
        curtainLabel.MinimumSize = labelColumnMin;

        chooseCurtainImageButton = UiFactory.Button("Choose Media...", "Choose Privacy Curtain image", OnChooseCurtainImageClicked, new Size(100, 26), Padding.Empty, tabIndex: 3, name: "chooseCurtainImageButton");
        clearCurtainImageButton = UiFactory.Button("Black Screen", "Use default black screen", OnClearCurtainImageClicked, new Size(90, 26), Padding.Empty, tabIndex: 4, name: "clearCurtainImageButton");

        curtainScaleComboBox = new ComboBox
        {
            Name = "curtainScaleComboBox",
            AccessibleName = "Privacy Curtain scale mode",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 70,
            TabIndex = 5,
        };
        curtainScaleComboBox.Items.AddRange(new object[]
        {
            CurtainImageScaleMode.Fit,
            CurtainImageScaleMode.Stretch,
            CurtainImageScaleMode.Center,
        });
        curtainScaleComboBox.SelectedIndexChanged += OnCurtainScaleSelectedIndexChanged;

        curtainMonitorScopeComboBox = new ComboBox
        {
            Name = "curtainMonitorScopeComboBox",
            AccessibleName = "Privacy Curtain monitor scope",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 120,
            TabIndex = 6,
        };
        curtainMonitorScopeComboBox.Items.AddRange(new object[]
        {
            CurtainMonitorScope.AllMonitors,
            CurtainMonitorScope.PrimaryOnly,
        });
        curtainMonitorScopeComboBox.SelectedIndexChanged += OnCurtainMonitorScopeSelectedIndexChanged;

        curtainVideoSoundCheckBox = UiFactory.CheckBox(
            "Video sound",
            "Play Privacy Curtain video sound",
            OnCurtainVideoSoundCheckedChanged,
            new Padding(4, 0, 0, 0),
            name: "curtainVideoSoundCheckBox");
        curtainVideoSoundCheckBox.TabIndex = 7;
        toolTip.SetToolTip(
            curtainVideoSoundCheckBox,
            "Play audio from looping .mp4/.webm Privacy Curtain videos (muted when unchecked).");

        curtainButtonsRow.Controls.Add(curtainLabel);
        curtainButtonsRow.Controls.Add(chooseCurtainImageButton);
        curtainButtonsRow.Controls.Add(clearCurtainImageButton);
        curtainButtonsRow.Controls.Add(curtainScaleComboBox);
        curtainButtonsRow.Controls.Add(curtainMonitorScopeComboBox);
        curtainButtonsRow.Controls.Add(curtainVideoSoundCheckBox);

        var curtainSummarySpacer = UiFactory.Label(string.Empty);
        curtainSummarySpacer.MinimumSize = labelColumnMin;

        curtainImageSummaryLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: "Current Privacy Curtain background");
        curtainImageSummaryLabel.Name = "curtainImageSummaryLabel";
        curtainImageSummaryLabel.AutoEllipsis = true;

        var curtainSummaryRow = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        curtainSummaryRow.SuspendLayout();
        curtainSummaryRow.Controls.Add(curtainSummarySpacer);
        curtainSummaryRow.Controls.Add(curtainImageSummaryLabel);
        curtainSummaryRow.SetFillWeight(curtainImageSummaryLabel, 1f);

        topControlsTable.Controls.Add(presetRow);
        topControlsTable.Controls.Add(fontRow);
        topControlsTable.Controls.Add(curtainButtonsRow);
        topControlsTable.Controls.Add(curtainSummaryRow);

        // Row 2: Two-column body (Color editor list on left, live preview card on right)
        var bodySplit = new RowPanel
        {
            StretchHeight = true,
            MinimumSize = new Size(360, 205),
            Spacing = 10,
            Margin = new Padding(0, 2, 0, 2),
            Padding = new Padding(0),
        };
        bodySplit.SuspendLayout();

        var colorsScrollPanel = new StackPanel
        {
            AutoScroll = true,
            BorderStyle = BorderStyle.FixedSingle,
            Spacing = 4,
            Margin = new Padding(0),
            Padding = new Padding(6),
            AccessibleName = "Palette color overrides",
        };
        colorsScrollPanel.SuspendLayout();

        var colorLabelMin = new Size(118, 0);
        var tabIndex = 3;
        for (var i = 0; i < ColorFields.Length; i++)
        {
            var field = ColorFields[i];

            var colorRow = new RowPanel
            {
                Spacing = 4,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
            colorRow.SuspendLayout();

            var label = UiFactory.Label(field.Label);
            label.MinimumSize = colorLabelMin;
            label.Margin = Padding.Empty;

            var hexBox = new TextBox
            {
                Name = $"hexTextBox_{field.Key}",
                AccessibleName = $"{field.Label} hex color",
                MaxLength = 16,
                MinimumSize = new Size(66, 0),
                Margin = Padding.Empty,
                TabIndex = tabIndex++,
            };

            var swatch = new Panel
            {
                Name = $"swatch_{field.Key}",
                AccessibleName = $"{field.Label} color swatch",
                BorderStyle = BorderStyle.FixedSingle,
                Size = new Size(22, 22),
                Margin = Padding.Empty,
            };
            UiThemeApplier.MarkColorUnmanaged(swatch);

            var pickBtn = UiFactory.Button(
                "Pick...",
                $"Pick {field.Label} color",
                (_, _) => { },
                minSize: new Size(62, 24),
                margin: Padding.Empty,
                tabIndex: tabIndex++,
                name: $"pickButton_{field.Key}");
            pickBtn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            pickBtn.Tag = field.Key;

            var rowControls = new ColorRowControls(field, hexBox, swatch, pickBtn);
            colorRows[field.Key] = rowControls;

            hexBox.TextChanged += (_, _) => OnColorHexTextChanged(rowControls);
            pickBtn.Click += (_, _) => OnPickColorClicked(rowControls);

            colorRow.Controls.Add(label);
            colorRow.Controls.Add(hexBox);
            colorRow.Controls.Add(swatch);
            colorRow.Controls.Add(pickBtn);
            colorRow.SetFillWeight(hexBox, 1f);

            colorsScrollPanel.Controls.Add(colorRow);
        }

        // Live preview card
        var previewGroup = new SectionGroupBox
        {
            Text = "Live Preview",
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(0),
            AccessibleName = "Theme live preview",
        };
        previewGroup.SuspendLayout();

        previewCardPanel = new StackPanel
        {
            Name = "previewCardPanel",
            AccessibleName = "Theme preview card",
            AutoScroll = true,
            BorderStyle = BorderStyle.FixedSingle,
            Spacing = 4,
            Padding = new Padding(8),
            Margin = new Padding(0),
        };
        previewCardPanel.SuspendLayout();

        previewTitleLabel = new Label
        {
            Name = "previewTitleLabel",
            Text = "Sample Card Heading",
            Font = headerFont,
            AutoSize = true,
            Margin = new Padding(0),
        };

        previewBodyLabel = new Label
        {
            Name = "previewBodyLabel",
            Text = "Body text uses Text on Surface.",
            AutoSize = true,
            Margin = new Padding(0),
        };

        previewMutedLabel = new Label
        {
            Name = "previewMutedLabel",
            Text = "Helper text uses MutedText.",
            AutoSize = true,
            Margin = new Padding(0),
        };

        previewWarningLabel = new Label
        {
            Name = "previewWarningLabel",
            Text = "Warning banner sample",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
        };

        previewWarningPanel = new BannerPanel
        {
            Name = "previewWarningPanel",
            AutoSize = false,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0),
        };
        previewWarningPanel.Controls.Add(previewWarningLabel);

        previewErrorLabel = new Label
        {
            Name = "previewErrorLabel",
            Text = "Error banner sample",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
        };

        previewErrorPanel = new BannerPanel
        {
            Name = "previewErrorPanel",
            AutoSize = false,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0),
        };
        previewErrorPanel.Controls.Add(previewErrorLabel);

        previewAccentBadge = new Label
        {
            Name = "previewAccentBadge",
            Text = "Accent Highlight",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 2, 0, 0),
        };

        previewCardPanel.Controls.Add(previewTitleLabel);
        previewCardPanel.Controls.Add(previewBodyLabel);
        previewCardPanel.Controls.Add(previewMutedLabel);
        previewCardPanel.Controls.Add(previewWarningPanel);
        previewCardPanel.Controls.Add(previewErrorPanel);
        previewCardPanel.Controls.Add(previewAccentBadge);
        previewGroup.Controls.Add(previewCardPanel);

        UiThemeApplier.MarkColorUnmanaged(previewCardPanel, includeChildren: true);
        UiThemeApplier.MarkFontUnmanaged(previewCardPanel, includeChildren: true);

        bodySplit.Controls.Add(colorsScrollPanel);
        bodySplit.Controls.Add(previewGroup);
        bodySplit.SetFillWeight(colorsScrollPanel, 0.60f);
        bodySplit.SetFillWeight(previewGroup, 0.40f);

        // Row 3: theme.json actions and status
        var footerPanel = new StackPanel
        {
            Name = "footerPanel",
            Spacing = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        footerPanel.SuspendLayout();

        var actionsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionsRow.SuspendLayout();

        resetToSystemButton = UiFactory.Button("Reset to System", "Reset to System", OnResetToSystemClicked, new Size(112, 26), Padding.Empty, tabIndex: tabIndex++, name: "resetToSystemButton");
        openThemeFileButton = UiFactory.Button("Open theme.json", "Open theme.json", OnOpenThemeFileClicked, new Size(112, 26), Padding.Empty, tabIndex: tabIndex++, name: "openThemeFileButton");
        reloadThemeFileButton = UiFactory.Button("Reload theme.json", "Reload theme.json", OnReloadThemeFileClicked, new Size(120, 26), Padding.Empty, tabIndex: tabIndex++, name: "reloadThemeFileButton");
        shareMirrorButton = UiFactory.Button("Share Mirror", "Toggle Share Mirror window", OnShareMirrorClicked, new Size(96, 26), Padding.Empty, tabIndex: tabIndex++, name: "shareMirrorButton");
        toolTip.SetToolTip(
            shareMirrorButton,
            "Share this mirror window in Discord, Zoom, Teams, or Meet so Privacy Curtain covers only what viewers see.");

        shareMirrorMonitorComboBox = new ComboBox
        {
            Name = "shareMirrorMonitorComboBox",
            AccessibleName = "Share Mirror monitor",
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(ShareMirrorMonitorChoice.Label),
            Width = 176,
            TabIndex = tabIndex++,
        };
        shareMirrorMonitorComboBox.SelectedIndexChanged += OnShareMirrorMonitorSelectedIndexChanged;
        toolTip.SetToolTip(
            shareMirrorMonitorComboBox,
            "Choose which display the Share Mirror window captures.");

        actionsRow.Controls.Add(resetToSystemButton);
        actionsRow.Controls.Add(openThemeFileButton);
        actionsRow.Controls.Add(reloadThemeFileButton);
        actionsRow.Controls.Add(shareMirrorButton);
        actionsRow.Controls.Add(shareMirrorMonitorComboBox);

        themePathLabel = new Label
        {
            Name = "themePathLabel",
            AccessibleName = "Theme file path",
            Text = $"Theme file: {ThemePath}",
            ForeColor = SystemColors.GrayText,
            AutoSize = false,
            AutoEllipsis = true,
            Height = 18,
            Margin = new Padding(0),
        };

        statusLabel = new Label
        {
            Name = "themeStatusLabel",
            AccessibleName = "Theme status",
            Text = initialLoad.Warning ?? "Loaded theme from theme.json.",
            ForeColor = SystemColors.GrayText,
            AutoSize = false,
            AutoEllipsis = true,
            Height = 18,
            Margin = new Padding(0),
        };

        footerPanel.Controls.Add(actionsRow);
        footerPanel.Controls.Add(themePathLabel);
        footerPanel.Controls.Add(statusLabel);

        rootLayout.Controls.Add(headerPanel);
        rootLayout.Controls.Add(topControlsTable);
        rootLayout.Controls.Add(bodySplit);
        rootLayout.Controls.Add(footerPanel);
        rootLayout.FillChild = bodySplit;

        Controls.Add(rootLayout);

        UiFactory.ResumeLayoutRecursive(this, performLayout: false);

        this.services.ShareMirrorChanged += OnHostShareMirrorChanged;
        ExecuteLoad(() => SyncControlsFromTheme(CurrentTheme));
    }

    public event Action<UiTheme>? ThemePreviewChanged;

    public UiTheme CurrentTheme { get; private set; }

    public UiTheme SavedTheme { get; private set; }

    public string ThemePath { get; }

    public override string PageId => "appearance";

    public override string Title => "Appearance";

    public override int SortOrder => 70;
}
