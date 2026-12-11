using System.Diagnostics;
using System.Globalization;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Theme;

public sealed class AppearancePage : SettingsPageBase
{
    private static readonly ColorFieldDescriptor[] ColorFields =
    [
        new("Background", "Background", t => t.Background, (t, v) => t with { Background = v }),
        new("Surface", "Surface", t => t.Surface, (t, v) => t with { Surface = v }),
        new("Card", "Card", t => t.Card, (t, v) => t with { Card = v }),
        new("InputBackground", "Input Background", t => t.InputBackground, (t, v) => t with { InputBackground = v }),
        new("Text", "Text", t => t.Text, (t, v) => t with { Text = v }),
        new("MutedText", "Muted Text", t => t.MutedText, (t, v) => t with { MutedText = v }),
        new("Accent", "Accent", t => t.Accent, (t, v) => t with { Accent = v }),
        new("AccentText", "Accent Text", t => t.AccentText, (t, v) => t with { AccentText = v }),
        new("Border", "Border", t => t.Border, (t, v) => t with { Border = v }),
        new("WarningBackground", "Warning Background", t => t.WarningBackground, (t, v) => t with { WarningBackground = v }),
        new("WarningText", "Warning Text", t => t.WarningText, (t, v) => t with { WarningText = v }),
        new("ErrorBackground", "Error Background", t => t.ErrorBackground, (t, v) => t with { ErrorBackground = v }),
        new("ErrorText", "Error Text", t => t.ErrorText, (t, v) => t with { ErrorText = v }),
    ];

    private readonly ISettingsHostServices services;
    private readonly Func<Color, Color?> pickColor;
    private readonly Func<(string? Family, float? Size), (string Family, float Size)?> pickFont;
    private readonly Func<string?, string?> pickCurtainImage;
    private readonly Action<string> openThemeFile;
    private readonly Action configureObs;

    private readonly ComboBox presetComboBox;
    private readonly CheckBox actionSoundCheckBox;
    private readonly Label fontSummaryLabel;
    private readonly Button chooseFontButton;
    private readonly Button resetFontButton;
    private readonly Button chooseCurtainImageButton;
    private readonly Button clearCurtainImageButton;
    private readonly ComboBox curtainScaleComboBox;
    private readonly ComboBox curtainMonitorScopeComboBox;
    private readonly CheckBox curtainVideoSoundCheckBox;
    private readonly Label curtainImageSummaryLabel;
    private readonly Dictionary<string, ColorRowControls> colorRows = new(StringComparer.Ordinal);

    private readonly Panel previewCardPanel;
    private readonly Label previewTitleLabel;
    private readonly Label previewBodyLabel;
    private readonly Label previewMutedLabel;
    private readonly Panel previewWarningPanel;
    private readonly Label previewWarningLabel;
    private readonly Panel previewErrorPanel;
    private readonly Label previewErrorLabel;
    private readonly Label previewAccentBadge;

    private readonly Button resetToSystemButton;
    private readonly Button openThemeFileButton;
    private readonly Button reloadThemeFileButton;
    private readonly Button configureObsButton;
    private readonly Button shareMirrorButton;
    private readonly ComboBox shareMirrorMonitorComboBox;
    private readonly Label themePathLabel;
    private readonly Label statusLabel;

    private readonly ToolTip toolTip = new();
    private readonly Font headerFont;
    private Font? previewCustomFont;
    private Font? previewCustomBoldFont;
    private bool isSyncingUi;

    public AppearancePage(
        ISettingsHostServices services,
        string? themePath = null,
        Func<Color, Color?>? pickColor = null,
        Func<(string? Family, float? Size), (string Family, float Size)?>? pickFont = null,
        Action<string>? openThemeFile = null,
        Func<string?, string?>? pickCurtainImage = null,
        Action? configureObs = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        ThemePath = string.IsNullOrWhiteSpace(themePath) ? AppPaths.DefaultThemePath : themePath;
        this.pickColor = pickColor ?? DefaultPickColor;
        this.pickFont = pickFont ?? DefaultPickFont;
        this.openThemeFile = openThemeFile ?? DefaultOpenThemeFile;
        this.pickCurtainImage = pickCurtainImage ?? DefaultPickCurtainImage;
        this.configureObs = configureObs ?? DefaultConfigureObs;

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

        configureObsButton = new Button
        {
            Name = "configureObsButton",
            Text = "OBS Scene...",
            AccessibleName = "Configure OBS Privacy Scene",
            AutoSize = true,
            MinimumSize = new Size(94, 26),
            Margin = new Padding(0, 0, 6, 4),
            TabIndex = tabIndex++,
        };
        configureObsButton.Click += OnConfigureObsClicked;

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
            "Share this mirror window in Discord/Zoom/Teams/OBS so Privacy Curtain covers only what viewers see.");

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
        actionsFlow.Controls.Add(configureObsButton);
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

    public bool CommitTheme(UiTheme theme, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(theme);

        var errors = UiThemeColors.Validate(theme);
        if (errors.Count > 0)
        {
            errorMessage = string.Join("; ", errors);
            statusLabel.Text = errorMessage;
            return false;
        }

        var normalized = UiThemeColors.Normalize(theme);

        try
        {
            UiThemeStore.Save(ThemePath, normalized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            errorMessage = $"Failed to save theme to '{ThemePath}': {ex.Message}";
            statusLabel.Text = errorMessage;
            return false;
        }

        SavedTheme = normalized;
        CurrentTheme = normalized;
        ExecuteLoad(() => SyncControlsFromTheme(normalized));
        statusLabel.Text = "Saved theme to theme.json.";
        errorMessage = null;
        ThemePreviewChanged?.Invoke(normalized);
        return true;
    }

    public bool SaveTheme(out string? errorMessage) => CommitTheme(CurrentTheme, out errorMessage);

    public void RevertTheme()
    {
        CurrentTheme = SavedTheme;
        ExecuteLoad(() => SyncControlsFromTheme(SavedTheme));
        statusLabel.Text = "Reverted unsaved theme changes.";
        ThemePreviewChanged?.Invoke(CurrentTheme);
    }

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Touching services keeps constructor dependency explicit for future host integration.
        _ = services.ConfigPath;

        var previous = CurrentTheme;
        CurrentTheme = SavedTheme;
        ExecuteLoad(() => SyncControlsFromTheme(SavedTheme));

        if (!Equals(previous, SavedTheme))
        {
            ThemePreviewChanged?.Invoke(SavedTheme);
        }
    }

    public override IReadOnlyList<ConfigError> ValidatePage() => UiThemeColors.ValidateErrors(CurrentTheme);

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            services.ShareMirrorChanged -= OnHostShareMirrorChanged;
            presetComboBox.SelectedIndexChanged -= OnPresetSelectedIndexChanged;
            chooseFontButton.Click -= OnChooseFontClicked;
            resetFontButton.Click -= OnResetFontClicked;
            chooseCurtainImageButton.Click -= OnChooseCurtainImageClicked;
            clearCurtainImageButton.Click -= OnClearCurtainImageClicked;
            curtainScaleComboBox.SelectedIndexChanged -= OnCurtainScaleSelectedIndexChanged;
            curtainMonitorScopeComboBox.SelectedIndexChanged -= OnCurtainMonitorScopeSelectedIndexChanged;
            curtainVideoSoundCheckBox.CheckedChanged -= OnCurtainVideoSoundCheckedChanged;
            shareMirrorButton.Click -= OnShareMirrorClicked;
            shareMirrorMonitorComboBox.SelectedIndexChanged -= OnShareMirrorMonitorSelectedIndexChanged;
            resetToSystemButton.Click -= OnResetToSystemClicked;
            openThemeFileButton.Click -= OnOpenThemeFileClicked;
            reloadThemeFileButton.Click -= OnReloadThemeFileClicked;
            toolTip.Dispose();
        }

        base.Dispose(disposing);

        if (disposing)
        {
            headerFont.Dispose();
            previewCustomFont?.Dispose();
            previewCustomBoldFont?.Dispose();
        }
    }

    private void OnPresetSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || presetComboBox.SelectedItem is not UiThemePreset selectedPreset)
        {
            return;
        }

        var updated = selectedPreset == UiThemePreset.Custom
            ? CurrentTheme with { Preset = UiThemePreset.Custom }
            : UiTheme.ForPreset(selectedPreset) with
            {
                FontFamily = CurrentTheme.FontFamily,
                FontSize = CurrentTheme.FontSize,
                CurtainImagePath = CurrentTheme.CurtainImagePath,
                CurtainImageScaleMode = CurrentTheme.CurtainImageScaleMode,
                CurtainMonitorScope = CurrentTheme.CurtainMonitorScope,
                ShareMirrorMonitorDeviceName = CurrentTheme.ShareMirrorMonitorDeviceName,
                CurtainVideoPlayAudio = CurrentTheme.CurtainVideoPlayAudio,
                ActionFeedbackSound = CurrentTheme.ActionFeedbackSound,
            };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnChooseCurtainImageClicked(object? sender, EventArgs e)
    {
        var picked = pickCurtainImage(CurrentTheme.CurtainImagePath);
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        if (PrivacyCurtainImageLoader.IsSupportedVideoExtension(picked))
        {
            var videoCheck = PrivacyCurtainImageLoader.TryValidateVideo(picked);
            if (!videoCheck.IsValid)
            {
                statusLabel.Text = videoCheck.ErrorMessage ?? "Selected file could not be validated as a Privacy Curtain video.";
                return;
            }

            var videoTheme = CurrentTheme with
            {
                CurtainImagePath = videoCheck.NormalizedPath,
            };

            ApplyLiveUserEdit(videoTheme, raisePreviewIfValid: true);
            statusLabel.Text = "Selected looping video for Privacy Curtain (solid black remains the fallback).";
            return;
        }

        var check = PrivacyCurtainImageLoader.TryLoad(picked);
        if (!check.HasImage)
        {
            statusLabel.Text = check.ErrorMessage ?? "Selected file could not be loaded as a Privacy Curtain image.";
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainImagePath = picked.Trim(),
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
        statusLabel.Text = check.Data!.IsAnimated
            ? "Selected animated GIF for Privacy Curtain (solid black remains the fallback)."
            : "Selected custom image for Privacy Curtain (solid black remains the fallback).";
    }

    private void OnClearCurtainImageClicked(object? sender, EventArgs e)
    {
        var updated = CurrentTheme with
        {
            CurtainImagePath = null,
            CurtainImageScaleMode = CurtainImageScaleMode.Fit,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
        statusLabel.Text = "Privacy Curtain reset to default black screen.";
    }

    private void OnCurtainScaleSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || curtainScaleComboBox.SelectedItem is not CurtainImageScaleMode scaleMode)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainImageScaleMode = scaleMode,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnCurtainMonitorScopeSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || curtainMonitorScopeComboBox.SelectedItem is not CurtainMonitorScope monitorScope)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainMonitorScope = monitorScope,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnCurtainVideoSoundCheckedChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainVideoPlayAudio = curtainVideoSoundCheckBox.Checked,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnActionSoundCheckedChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            ActionFeedbackSound = actionSoundCheckBox.Checked,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnShareMirrorClicked(object? sender, EventArgs e)
    {
        var chosenMonitor = (shareMirrorMonitorComboBox.SelectedItem as ShareMirrorMonitorChoice)?.DeviceName
            ?? CurrentTheme.ShareMirrorMonitorDeviceName;

        bool nowOpen;
        try
        {
            nowOpen = services.ToggleShareMirror(chosenMonitor);
        }
        catch (Exception ex)
        {
            statusLabel.Text = "Could not toggle Share Mirror: " + ex.Message;
            return;
        }

        SyncShareMirrorButtonText();
        statusLabel.Text = nowOpen
            ? "Share Mirror opened (screen-share this window for viewer-only Privacy Curtain)."
            : "Share Mirror closed.";
    }

    private void OnShareMirrorMonitorSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || shareMirrorMonitorComboBox.SelectedItem is not ShareMirrorMonitorChoice choice)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            ShareMirrorMonitorDeviceName = choice.DeviceName,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
        services.SetShareMirrorMonitor(choice.DeviceName);
    }

    private void OnHostShareMirrorChanged(bool _)
    {
        if (IsDisposed)
        {
            return;
        }

        if (IsHandleCreated && InvokeRequired)
        {
            try
            {
                BeginInvoke((MethodInvoker)SyncShareMirrorButtonText);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
            }

            return;
        }

        SyncShareMirrorButtonText();
    }

    private void SyncShareMirrorButtonText()
    {
        shareMirrorButton.Text = services.IsShareMirrorOpen ? "Close Mirror" : "Share Mirror";
    }

    private void PopulateShareMirrorMonitors(string? savedDeviceName)
    {
        shareMirrorMonitorComboBox.BeginUpdate();
        try
        {
            shareMirrorMonitorComboBox.Items.Clear();

            var choices = services.GetShareMirrorMonitors();
            var matchedIndex = 0;
            for (var i = 0; i < choices.Count; i++)
            {
                var choice = choices[i];
                var idx = shareMirrorMonitorComboBox.Items.Add(choice);
                if (!string.IsNullOrWhiteSpace(savedDeviceName)
                    && !string.IsNullOrWhiteSpace(choice.DeviceName)
                    && string.Equals(choice.DeviceName, savedDeviceName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    matchedIndex = idx;
                }
            }

            if (matchedIndex == 0 && !string.IsNullOrWhiteSpace(savedDeviceName))
            {
                var trimmed = savedDeviceName.Trim();
                matchedIndex = shareMirrorMonitorComboBox.Items.Add(
                    new ShareMirrorMonitorChoice(trimmed, $"{trimmed} (offline)", false));
            }

            if (shareMirrorMonitorComboBox.Items.Count > 0)
            {
                shareMirrorMonitorComboBox.SelectedIndex = matchedIndex;
            }
        }
        finally
        {
            shareMirrorMonitorComboBox.EndUpdate();
        }
    }

    private void OnChooseFontClicked(object? sender, EventArgs e)
    {
        var picked = pickFont((CurrentTheme.FontFamily, CurrentTheme.FontSize));
        if (picked is null)
        {
            return;
        }

        var (family, size) = picked.Value;
        var updated = CurrentTheme with
        {
            FontFamily = string.IsNullOrWhiteSpace(family) ? null : family.Trim(),
            FontSize = size,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnResetFontClicked(object? sender, EventArgs e)
    {
        var updated = CurrentTheme with
        {
            FontFamily = null,
            FontSize = null,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnColorHexTextChanged(ColorRowControls row)
    {
        if (IsLoading || isSyncingUi)
        {
            return;
        }

        var text = row.HexTextBox.Text.Trim();
        var updated = row.Field.Setter(CurrentTheme, text) with
        {
            Preset = UiThemePreset.Custom,
        };

        CurrentTheme = updated;
        SyncPresetAndSwatchOnly(row, text);
        UpdateLivePreviewCard();
        SetDirty(true);

        if (UiThemeColors.Validate(updated).Count == 0)
        {
            statusLabel.Text = string.Empty;
            ThemePreviewChanged?.Invoke(updated);
        }
    }

    private void OnPickColorClicked(ColorRowControls row)
    {
        var initial = UiThemeColors.TryParseHex(row.Field.Getter(CurrentTheme), out var parsed)
            ? parsed
            : Color.FromArgb(255, 0, 103, 192);

        var picked = pickColor(initial);
        if (picked is null)
        {
            return;
        }

        var hex = UiThemeColors.FormatHex(picked.Value);
        var updated = row.Field.Setter(CurrentTheme, hex) with
        {
            Preset = UiThemePreset.Custom,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnResetToSystemClicked(object? sender, EventArgs e)
    {
        ApplyLiveUserEdit(UiTheme.SystemDefault, raisePreviewIfValid: true);
    }

    private void OnOpenThemeFileClicked(object? sender, EventArgs e)
    {
        openThemeFile(ThemePath);
    }

    private void OnReloadThemeFileClicked(object? sender, EventArgs e)
    {
        var loaded = UiThemeStore.LoadOrDefault(ThemePath);
        SavedTheme = loaded.Theme;
        CurrentTheme = loaded.Theme;
        ExecuteLoad(() => SyncControlsFromTheme(loaded.Theme));
        statusLabel.Text = loaded.Warning ?? "Reloaded theme from theme.json.";
        ThemePreviewChanged?.Invoke(CurrentTheme);
    }

    private void OnConfigureObsClicked(object? sender, EventArgs e)
    {
        configureObs();
    }

    private void ApplyLiveUserEdit(UiTheme updated, bool raisePreviewIfValid)
    {
        CurrentTheme = updated;
        SyncControlsFromTheme(updated);
        SetDirty(true);

        if (raisePreviewIfValid && UiThemeColors.Validate(updated).Count == 0)
        {
            statusLabel.Text = string.Empty;
            ThemePreviewChanged?.Invoke(updated);
        }
    }

    private void SyncPresetAndSwatchOnly(ColorRowControls row, string hexValue)
    {
        isSyncingUi = true;
        try
        {
            presetComboBox.SelectedItem = CurrentTheme.Preset;
            if (UiThemeColors.TryParseHex(hexValue, out var color))
            {
                row.SwatchPanel.BackColor = color;
            }
        }
        finally
        {
            isSyncingUi = false;
        }
    }

    private void SyncControlsFromTheme(UiTheme theme)
    {
        isSyncingUi = true;
        try
        {
            presetComboBox.SelectedItem = theme.Preset;
            actionSoundCheckBox.Checked = theme.ActionFeedbackSound;
            fontSummaryLabel.Text = FormatFontSummary(theme.FontFamily, theme.FontSize);
            curtainScaleComboBox.SelectedItem = theme.CurtainImageScaleMode;
            curtainMonitorScopeComboBox.SelectedItem = theme.CurtainMonitorScope;
            curtainVideoSoundCheckBox.Checked = theme.CurtainVideoPlayAudio;
            clearCurtainImageButton.Enabled = !string.IsNullOrWhiteSpace(theme.CurtainImagePath);
            curtainImageSummaryLabel.Text = FormatCurtainSummary(
                theme.CurtainImagePath,
                theme.CurtainImageScaleMode,
                theme.CurtainVideoPlayAudio);
            PopulateShareMirrorMonitors(theme.ShareMirrorMonitorDeviceName);
            SyncShareMirrorButtonText();

            foreach (var row in colorRows.Values)
            {
                var value = row.Field.Getter(theme);
                if (!string.Equals(row.HexTextBox.Text, value, StringComparison.Ordinal))
                {
                    row.HexTextBox.Text = value;
                }

                if (UiThemeColors.TryParseHex(value, out var color))
                {
                    row.SwatchPanel.BackColor = color;
                }
            }

            UpdateLivePreviewCard();
        }
        finally
        {
            isSyncingUi = false;
        }
    }

    private void UpdateLivePreviewCard()
    {
        var previewSource = CurrentTheme.Preset == UiThemePreset.System
            ? UiTheme.Light
            : CurrentTheme;

        var surface = ParseOrDefault(previewSource.Surface, Color.White);
        var card = ParseOrDefault(previewSource.Card, SystemColors.ControlLight);
        var text = ParseOrDefault(previewSource.Text, SystemColors.ControlText);
        var muted = ParseOrDefault(previewSource.MutedText, SystemColors.GrayText);
        var warnBg = ParseOrDefault(previewSource.WarningBackground, SystemColors.Info);
        var warnFg = ParseOrDefault(previewSource.WarningText, SystemColors.InfoText);
        var errBg = ParseOrDefault(previewSource.ErrorBackground, Color.MistyRose);
        var errFg = ParseOrDefault(previewSource.ErrorText, Color.DarkRed);
        var accent = ParseOrDefault(previewSource.Accent, SystemColors.Highlight);
        var accentFg = ParseOrDefault(previewSource.AccentText, SystemColors.HighlightText);

        previewCardPanel.BackColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.Window : surface;
        previewCardPanel.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.ControlText : text;

        previewTitleLabel.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.ControlText : text;
        previewBodyLabel.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.ControlText : text;
        previewMutedLabel.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.GrayText : muted;

        previewWarningPanel.BackColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.Info : warnBg;
        previewWarningLabel.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.InfoText : warnFg;

        previewErrorPanel.BackColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.ControlLight : errBg;
        previewErrorLabel.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.ControlText : errFg;

        previewAccentBadge.BackColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.Highlight : accent;
        previewAccentBadge.ForeColor = CurrentTheme.Preset == UiThemePreset.System ? SystemColors.HighlightText : accentFg;

        UpdatePreviewFonts();
        _ = card;
    }

    private void UpdatePreviewFonts()
    {
        var oldRegular = previewCustomFont;
        var oldBold = previewCustomBoldFont;

        if (string.IsNullOrWhiteSpace(CurrentTheme.FontFamily) && !CurrentTheme.FontSize.HasValue)
        {
            if (oldRegular is not null)
            {
                if (ReferenceEquals(previewBodyLabel.Font, oldRegular))
                {
                    previewBodyLabel.ResetFont();
                }

                if (ReferenceEquals(previewMutedLabel.Font, oldRegular))
                {
                    previewMutedLabel.ResetFont();
                }

                if (ReferenceEquals(previewWarningLabel.Font, oldRegular))
                {
                    previewWarningLabel.ResetFont();
                }

                if (ReferenceEquals(previewErrorLabel.Font, oldRegular))
                {
                    previewErrorLabel.ResetFont();
                }

                if (ReferenceEquals(previewAccentBadge.Font, oldRegular))
                {
                    previewAccentBadge.ResetFont();
                }

                previewTitleLabel.Font = headerFont;
            }

            previewCustomFont = null;
            previewCustomBoldFont = null;
            oldRegular?.Dispose();
            oldBold?.Dispose();
            return;
        }

        var family = string.IsNullOrWhiteSpace(CurrentTheme.FontFamily)
            ? Font.FontFamily.Name
            : CurrentTheme.FontFamily.Trim();
        var size = CurrentTheme.FontSize.HasValue
            ? Math.Clamp(CurrentTheme.FontSize.Value, UiThemeColors.MinFontSize, UiThemeColors.MaxFontSize)
            : Font.Size;

        var newRegular = CreatePreviewFontSafe(family, size, FontStyle.Regular);
        var newBold = CreatePreviewFontSafe(family, size, FontStyle.Bold);

        previewCustomFont = SwapTrackedPreviewFont(
            newRegular,
            oldRegular,
            previewBodyLabel,
            previewMutedLabel,
            previewWarningLabel,
            previewErrorLabel,
            previewAccentBadge);
        previewCustomBoldFont = SwapTrackedPreviewFont(
            newBold,
            oldBold,
            previewTitleLabel);
    }

    private static Font SwapTrackedPreviewFont(Font candidate, Font? previous, params Label[] labels)
    {
        if (previous is not null && !UiThemeApplier.IsFontDisposed(previous) && candidate.Equals(previous))
        {
            foreach (var label in labels)
            {
                if (!ReferenceEquals(label.Font, previous))
                {
                    label.Font = previous;
                }
            }

            candidate.Dispose();
            return previous;
        }

        foreach (var label in labels)
        {
            label.Font = candidate;
        }

        if (previous is not null)
        {
            var stillReferenced = false;
            foreach (var label in labels)
            {
                if (ReferenceEquals(label.Font, previous))
                {
                    stillReferenced = true;
                    break;
                }
            }

            if (stillReferenced && !UiThemeApplier.IsFontDisposed(previous))
            {
                candidate.Dispose();
                return previous;
            }

            previous.Dispose();
        }

        return candidate;
    }

    private static Font CreatePreviewFontSafe(string familyName, float size, FontStyle style) =>
        UiThemeApplier.CreateFontSafe(familyName, size, style);

    private static Color ParseOrDefault(string? hex, Color fallback) =>
        UiThemeColors.TryParseHex(hex, out var parsed) ? parsed : fallback;

    private static string FormatFontSummary(string? family, float? size)
    {
        var hasFamily = !string.IsNullOrWhiteSpace(family);
        if (!hasFamily && !size.HasValue)
        {
            return "Default (System)";
        }

        var familyText = hasFamily ? family!.Trim() : "Default family";
        return size.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{familyText}, {size.Value:0.#} pt")
            : familyText;
    }

    private static string FormatCurtainSummary(
        string? path,
        CurtainImageScaleMode scaleMode,
        bool playVideoAudio)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Black screen (default)";
        }

        var trimmed = path.Trim();
        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = trimmed;
        }

        if (!PrivacyCurtainImageLoader.IsSupportedMediaExtension(trimmed))
        {
            return $"{fileName} (unsupported \u2014 black fallback)";
        }

        if (!File.Exists(trimmed))
        {
            return $"{fileName} (missing \u2014 black fallback)";
        }

        if (PrivacyCurtainImageLoader.IsSupportedVideoExtension(trimmed))
        {
            var audioLabel = playVideoAudio ? "Sound on" : "Muted";
            return $"{fileName} (Video, {scaleMode}, {audioLabel})";
        }

        return string.Equals(Path.GetExtension(trimmed), ".gif", StringComparison.OrdinalIgnoreCase)
            ? $"{fileName} (GIF, {scaleMode})"
            : $"{fileName} ({scaleMode})";
    }

    private string? DefaultPickCurtainImage(string? currentPath)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose Privacy Curtain Image, GIF, or Video",
            Filter = "Curtain media (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.mp4;*.webm)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.mp4;*.webm|Images & GIFs (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|Videos (*.mp4;*.webm)|*.mp4;*.webm|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true,
        };

        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            try
            {
                var directory = Path.GetDirectoryName(currentPath.Trim());
                if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                {
                    dialog.InitialDirectory = directory;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
    }

    private Color? DefaultPickColor(Color initialColor)
    {
        using var dialog = new ColorDialog
        {
            Color = initialColor,
            FullOpen = true,
            AnyColor = true,
        };

        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.Color : null;
    }

    private (string Family, float Size)? DefaultPickFont((string? Family, float? Size) current)
    {
        var family = string.IsNullOrWhiteSpace(current.Family) ? Font.FontFamily.Name : current.Family.Trim();
        var size = current.Size.HasValue
            ? Math.Clamp(current.Size.Value, UiThemeColors.MinFontSize, UiThemeColors.MaxFontSize)
            : Font.Size;

        using var initialFont = CreatePreviewFontSafe(family, size, FontStyle.Regular);
        using var dialog = new FontDialog
        {
            Font = initialFont,
            MinSize = (int)UiThemeColors.MinFontSize,
            MaxSize = (int)UiThemeColors.MaxFontSize,
            FontMustExist = true,
            ShowEffects = false,
        };

        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return null;
        }

        return (dialog.Font.FontFamily.Name, dialog.Font.Size);
    }

    private void DefaultOpenThemeFile(string path)
    {
        if (!File.Exists(path))
        {
            try
            {
                UiThemeStore.Save(path, SavedTheme);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                statusLabel.Text = $"Could not create '{path}': {ex.Message}";
                return;
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not open '{path}': {ex.Message}";
        }
    }

    private void DefaultConfigureObs()
    {
        using var dialog = new ObsSettingsDialog(CurrentTheme, AppPaths.DefaultObsSettingsPath);
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            statusLabel.Text = "Saved OBS Privacy Scene settings to obs.json.";
        }
    }

    private sealed record ColorFieldDescriptor(
        string Key,
        string Label,
        Func<UiTheme, string> Getter,
        Func<UiTheme, string, UiTheme> Setter);

    private sealed record ColorRowControls(
        ColorFieldDescriptor Field,
        TextBox HexTextBox,
        Panel SwatchPanel,
        Button PickButton);
}
