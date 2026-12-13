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

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Row 0: Header
        var headerPanel = new TableLayoutPanel
        {
            Name = "headerPanel",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(0),
        };
        headerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        headerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        headerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = "Appearance",
            Font = headerFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
            AccessibleName = "Appearance",
        };

        var subtitleLabel = new Label
        {
            Text = "Customize colors, dark title bar, typography, and Privacy Curtain in theme.json.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            AutoEllipsis = true,
            Margin = new Padding(0),
        };

        headerPanel.Controls.Add(titleLabel, 0, 0);
        headerPanel.Controls.Add(subtitleLabel, 0, 1);

        // Row 1: Preset, Font & Privacy Curtain controls
        var topControlsTable = new TableLayoutPanel
        {
            Name = "topControlsTable",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 2,
            RowCount = 3,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(0),
        };
        topControlsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 138F));
        topControlsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        topControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        topControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var presetLabel = new Label
        {
            Text = "Theme preset:",
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Margin = new Padding(0, 6, 8, 6),
        };

        var presetFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        presetComboBox = new ComboBox
        {
            Name = "presetComboBox",
            AccessibleName = "Theme preset",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 180,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 2, 10, 6),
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

        actionSoundCheckBox = new CheckBox
        {
            Name = "actionSoundCheckBox",
            Text = "Action sound",
            AccessibleName = "Play action confirmation sound",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(2, 5, 0, 6),
            TabIndex = 1,
        };
        actionSoundCheckBox.CheckedChanged += OnActionSoundCheckedChanged;
        toolTip.SetToolTip(
            actionSoundCheckBox,
            "Play a short chime when a hotkey or tray action runs (helpful inside fullscreen games).");

        presetFlow.Controls.Add(presetComboBox);
        presetFlow.Controls.Add(actionSoundCheckBox);

        var fontLabel = new Label
        {
            Text = "Font:",
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Margin = new Padding(0, 6, 8, 4),
        };

        var fontFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        chooseFontButton = new Button
        {
            Name = "chooseFontButton",
            Text = "Choose Font...",
            AccessibleName = "Choose Font",
            AutoSize = true,
            MinimumSize = new Size(106, 26),
            Margin = new Padding(0, 0, 8, 2),
            TabIndex = 1,
        };
        chooseFontButton.Click += OnChooseFontClicked;

        resetFontButton = new Button
        {
            Name = "resetFontButton",
            Text = "Reset Font",
            AccessibleName = "Reset Font",
            AutoSize = true,
            MinimumSize = new Size(90, 26),
            Margin = new Padding(0, 0, 10, 2),
            TabIndex = 2,
        };
        resetFontButton.Click += OnResetFontClicked;

        fontSummaryLabel = new Label
        {
            Name = "fontSummaryLabel",
            AccessibleName = "Current font",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 5, 0, 2),
        };

        fontFlow.Controls.Add(chooseFontButton);
        fontFlow.Controls.Add(resetFontButton);
        fontFlow.Controls.Add(fontSummaryLabel);

        var curtainLabel = new Label
        {
            Name = "curtainLabel",
            Text = "Privacy curtain:",
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Margin = new Padding(0, 6, 8, 4),
        };

        var curtainControlsTable = new TableLayoutPanel
        {
            Name = "curtainControlsTable",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        curtainControlsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        curtainControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        curtainControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var curtainButtonsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        chooseCurtainImageButton = new Button
        {
            Name = "chooseCurtainImageButton",
            Text = "Choose Media...",
            AccessibleName = "Choose Privacy Curtain image",
            AutoSize = true,
            MinimumSize = new Size(100, 26),
            Margin = new Padding(0, 0, 6, 2),
            TabIndex = 3,
        };
        chooseCurtainImageButton.Click += OnChooseCurtainImageClicked;

        clearCurtainImageButton = new Button
        {
            Name = "clearCurtainImageButton",
            Text = "Black Screen",
            AccessibleName = "Use default black screen",
            AutoSize = true,
            MinimumSize = new Size(90, 26),
            Margin = new Padding(0, 0, 6, 2),
            TabIndex = 4,
        };
        clearCurtainImageButton.Click += OnClearCurtainImageClicked;

        curtainScaleComboBox = new ComboBox
        {
            Name = "curtainScaleComboBox",
            AccessibleName = "Privacy Curtain scale mode",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 78,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 1, 6, 2),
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
            Width = 104,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 1, 0, 2),
            TabIndex = 6,
        };
        curtainMonitorScopeComboBox.Items.AddRange(new object[]
        {
            CurtainMonitorScope.AllMonitors,
            CurtainMonitorScope.PrimaryOnly,
        });
        curtainMonitorScopeComboBox.SelectedIndexChanged += OnCurtainMonitorScopeSelectedIndexChanged;

        curtainVideoSoundCheckBox = new CheckBox
        {
            Name = "curtainVideoSoundCheckBox",
            Text = "Video sound",
            AccessibleName = "Play Privacy Curtain video sound",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(8, 4, 0, 2),
            TabIndex = 7,
        };
        curtainVideoSoundCheckBox.CheckedChanged += OnCurtainVideoSoundCheckedChanged;
        toolTip.SetToolTip(
            curtainVideoSoundCheckBox,
            "Play audio from looping .mp4/.webm Privacy Curtain videos (muted when unchecked).");

        curtainImageSummaryLabel = new Label
        {
            Name = "curtainImageSummaryLabel",
            AccessibleName = "Current Privacy Curtain background",
            AutoSize = true,
            AutoEllipsis = true,
            ForeColor = SystemColors.GrayText,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 2, 0, 2),
        };

        curtainButtonsFlow.Controls.Add(chooseCurtainImageButton);
        curtainButtonsFlow.Controls.Add(clearCurtainImageButton);
        curtainButtonsFlow.Controls.Add(curtainScaleComboBox);
        curtainButtonsFlow.Controls.Add(curtainMonitorScopeComboBox);
        curtainButtonsFlow.Controls.Add(curtainVideoSoundCheckBox);

        curtainControlsTable.Controls.Add(curtainButtonsFlow, 0, 0);
        curtainControlsTable.Controls.Add(curtainImageSummaryLabel, 0, 1);

        topControlsTable.Controls.Add(presetLabel, 0, 0);
        topControlsTable.Controls.Add(presetFlow, 1, 0);
        topControlsTable.Controls.Add(fontLabel, 0, 1);
        topControlsTable.Controls.Add(fontFlow, 1, 1);
        topControlsTable.Controls.Add(curtainLabel, 0, 2);
        topControlsTable.Controls.Add(curtainControlsTable, 1, 2);

        // Row 2: Two-column body (Color editor list on left, live preview card on right)
        var bodySplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(0),
        };
        bodySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
        bodySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
        bodySplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var colorsScrollPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 10, 0),
            Padding = new Padding(8),
            AccessibleName = "Palette color overrides",
        };

        var colorsTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 4,
            RowCount = ColorFields.Length,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        colorsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        colorsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        colorsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36F));
        colorsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var tabIndex = 3;
        for (var i = 0; i < ColorFields.Length; i++)
        {
            var field = ColorFields[i];
            colorsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var label = new Label
            {
                Text = field.Label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 8, 4),
            };

            var hexBox = new TextBox
            {
                Name = $"hexTextBox_{field.Key}",
                AccessibleName = $"{field.Label} hex color",
                Dock = DockStyle.Fill,
                MaxLength = 16,
                Margin = new Padding(0, 2, 6, 4),
                TabIndex = tabIndex++,
            };

            var swatch = new Panel
            {
                Name = $"swatch_{field.Key}",
                AccessibleName = $"{field.Label} color swatch",
                BorderStyle = BorderStyle.FixedSingle,
                Size = new Size(28, 22),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 2, 6, 4),
            };
            UiThemeApplier.MarkColorUnmanaged(swatch);

            var pickBtn = new Button
            {
                Name = $"pickButton_{field.Key}",
                Text = "Pick...",
                AccessibleName = $"Pick {field.Label} color",
                AutoSize = true,
                MinimumSize = new Size(64, 24),
                Margin = new Padding(0, 1, 0, 4),
                TabIndex = tabIndex++,
                Tag = field.Key,
            };

            var rowControls = new ColorRowControls(field, hexBox, swatch, pickBtn);
            colorRows[field.Key] = rowControls;

            hexBox.TextChanged += (_, _) => OnColorHexTextChanged(rowControls);
            pickBtn.Click += (_, _) => OnPickColorClicked(rowControls);

            colorsTable.Controls.Add(label, 0, i);
            colorsTable.Controls.Add(hexBox, 1, i);
            colorsTable.Controls.Add(swatch, 2, i);
            colorsTable.Controls.Add(pickBtn, 3, i);
        }

        colorsScrollPanel.Controls.Add(colorsTable);

        // Live preview card
        var previewGroup = new GroupBox
        {
            Text = "Live Preview",
            Dock = DockStyle.Fill,
            Padding = new Padding(6, 4, 6, 6),
            Margin = new Padding(0),
            AccessibleName = "Theme live preview",
        };

        previewCardPanel = new Panel
        {
            Name = "previewCardPanel",
            AccessibleName = "Theme preview card",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8),
            Margin = new Padding(0),
        };

        var previewLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        previewLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        previewTitleLabel = new Label
        {
            Name = "previewTitleLabel",
            Text = "Sample Card Heading",
            Font = headerFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
        };

        previewBodyLabel = new Label
        {
            Name = "previewBodyLabel",
            Text = "Body text uses Text on Surface.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
        };

        previewMutedLabel = new Label
        {
            Name = "previewMutedLabel",
            Text = "Helper text uses MutedText.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };

        previewWarningLabel = new Label
        {
            Name = "previewWarningLabel",
            Text = "Warning banner sample",
            AutoSize = true,
            Margin = new Padding(0),
        };

        previewWarningPanel = new Panel
        {
            Name = "previewWarningPanel",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 0, 4),
        };
        previewWarningPanel.Controls.Add(previewWarningLabel);

        previewErrorLabel = new Label
        {
            Name = "previewErrorLabel",
            Text = "Error banner sample",
            AutoSize = true,
            Margin = new Padding(0),
        };

        previewErrorPanel = new Panel
        {
            Name = "previewErrorPanel",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 0, 4),
        };
        previewErrorPanel.Controls.Add(previewErrorLabel);

        previewAccentBadge = new Label
        {
            Name = "previewAccentBadge",
            Text = "Accent Highlight",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0),
        };

        previewLayout.Controls.Add(previewTitleLabel, 0, 0);
        previewLayout.Controls.Add(previewBodyLabel, 0, 1);
        previewLayout.Controls.Add(previewMutedLabel, 0, 2);
        previewLayout.Controls.Add(previewWarningPanel, 0, 3);
        previewLayout.Controls.Add(previewErrorPanel, 0, 4);
        previewLayout.Controls.Add(previewAccentBadge, 0, 5);
        previewCardPanel.Controls.Add(previewLayout);
        previewGroup.Controls.Add(previewCardPanel);

        UiThemeApplier.MarkColorUnmanaged(previewCardPanel, includeChildren: true);
        UiThemeApplier.MarkFontUnmanaged(previewCardPanel, includeChildren: true);

        bodySplit.Controls.Add(colorsScrollPanel, 0, 0);
        bodySplit.Controls.Add(previewGroup, 1, 0);

        // Row 3: theme.json actions and status
        var footerPanel = new TableLayoutPanel
        {
            Name = "footerPanel",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        footerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 2),
            Padding = new Padding(0),
        };

        resetToSystemButton = new Button
        {
            Name = "resetToSystemButton",
            Text = "Reset to System",
            AccessibleName = "Reset to System",
            AutoSize = true,
            MinimumSize = new Size(112, 26),
            Margin = new Padding(0, 0, 6, 4),
            TabIndex = tabIndex++,
        };
        resetToSystemButton.Click += OnResetToSystemClicked;

        openThemeFileButton = new Button
        {
            Name = "openThemeFileButton",
            Text = "Open theme.json",
            AccessibleName = "Open theme.json",
            AutoSize = true,
            MinimumSize = new Size(112, 26),
            Margin = new Padding(0, 0, 6, 4),
            TabIndex = tabIndex++,
        };
        openThemeFileButton.Click += OnOpenThemeFileClicked;

        reloadThemeFileButton = new Button
        {
            Name = "reloadThemeFileButton",
            Text = "Reload theme.json",
            AccessibleName = "Reload theme.json",
            AutoSize = true,
            MinimumSize = new Size(120, 26),
            Margin = new Padding(0, 0, 6, 4),
            TabIndex = tabIndex++,
        };
        reloadThemeFileButton.Click += OnReloadThemeFileClicked;

        shareMirrorButton = new Button
        {
            Name = "shareMirrorButton",
            Text = "Share Mirror",
            AccessibleName = "Toggle Share Mirror window",
            AutoSize = true,
            MinimumSize = new Size(96, 26),
            Margin = new Padding(0, 0, 6, 4),
            TabIndex = tabIndex++,
        };
        shareMirrorButton.Click += OnShareMirrorClicked;
        toolTip.SetToolTip(
            shareMirrorButton,
            "Share this mirror window in Discord, Zoom, Teams, or Meet so Privacy Curtain covers only what viewers see.");

        shareMirrorMonitorComboBox = new ComboBox
        {
            Name = "shareMirrorMonitorComboBox",
            AccessibleName = "Share Mirror monitor",
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(ShareMirrorMonitorChoice.Label),
            Width = 132,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 1, 0, 4),
            TabIndex = tabIndex++,
        };
        shareMirrorMonitorComboBox.SelectedIndexChanged += OnShareMirrorMonitorSelectedIndexChanged;
        toolTip.SetToolTip(
            shareMirrorMonitorComboBox,
            "Choose which display the Share Mirror window captures.");

        actionsFlow.Controls.Add(resetToSystemButton);
        actionsFlow.Controls.Add(openThemeFileButton);
        actionsFlow.Controls.Add(reloadThemeFileButton);
        actionsFlow.Controls.Add(shareMirrorButton);
        actionsFlow.Controls.Add(shareMirrorMonitorComboBox);

        themePathLabel = new Label
        {
            Name = "themePathLabel",
            AccessibleName = "Theme file path",
            Text = $"Theme file: {ThemePath}",
            ForeColor = SystemColors.GrayText,
            AutoSize = false,
            AutoEllipsis = true,
            Height = 20,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, 0, 2),
        };

        statusLabel = new Label
        {
            Name = "themeStatusLabel",
            AccessibleName = "Theme status",
            Text = initialLoad.Warning ?? "Loaded theme from theme.json.",
            ForeColor = SystemColors.GrayText,
            AutoSize = false,
            AutoEllipsis = true,
            Height = 20,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0),
        };

        footerPanel.Controls.Add(actionsFlow, 0, 0);
        footerPanel.Controls.Add(themePathLabel, 0, 1);
        footerPanel.Controls.Add(statusLabel, 0, 2);

        rootLayout.Controls.Add(headerPanel, 0, 0);
        rootLayout.Controls.Add(topControlsTable, 0, 1);
        rootLayout.Controls.Add(bodySplit, 0, 2);
        rootLayout.Controls.Add(footerPanel, 0, 3);

        Controls.Add(rootLayout);

        ResumeLayout(performLayout: true);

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
