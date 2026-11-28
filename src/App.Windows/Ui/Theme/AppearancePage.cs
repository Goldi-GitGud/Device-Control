using System.Diagnostics;
using System.Globalization;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Theme;

/// <summary>
/// Settings page for choosing UI theme presets, customizing palette colors and fonts,
/// previewing changes live, and managing <c>theme.json</c>.
/// </summary>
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
    private readonly Action<string> openThemeFile;

    private readonly ComboBox presetComboBox;
    private readonly Label fontSummaryLabel;
    private readonly Button chooseFontButton;
    private readonly Button resetFontButton;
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
    private readonly Label themePathLabel;
    private readonly Label statusLabel;

    private readonly Font headerFont;
    private Font? previewCustomFont;
    private Font? previewCustomBoldFont;
    private bool isSyncingUi;

    /// <summary>
    /// Initializes the Appearance settings page, loading the persisted theme from
    /// <paramref name="themePath"/> or falling back to <see cref="UiTheme.SystemDefault"/>.
    /// </summary>
    public AppearancePage(
        ISettingsHostServices services,
        string? themePath = null,
        Func<Color, Color?>? pickColor = null,
        Func<(string? Family, float? Size), (string Family, float Size)?>? pickFont = null,
        Action<string>? openThemeFile = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        ThemePath = string.IsNullOrWhiteSpace(themePath) ? AppPaths.DefaultThemePath : themePath;
        this.pickColor = pickColor ?? DefaultPickColor;
        this.pickFont = pickFont ?? DefaultPickFont;
        this.openThemeFile = openThemeFile ?? DefaultOpenThemeFile;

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
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 8),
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
            Text = "Customize color theme, native dark title bar, and UI typography stored in theme.json.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            Margin = new Padding(0),
        };

        headerPanel.Controls.Add(titleLabel, 0, 0);
        headerPanel.Controls.Add(subtitleLabel, 0, 1);

        // Row 1: Preset & Font controls
        var topControlsTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(0),
        };
        topControlsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130F));
        topControlsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        topControlsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var presetLabel = new Label
        {
            Text = "Theme preset:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 8, 6),
        };

        presetComboBox = new ComboBox
        {
            Name = "presetComboBox",
            AccessibleName = "Theme preset",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 180,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 0, 6),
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

        var fontLabel = new Label
        {
            Text = "Font:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 8, 4),
        };

        var fontFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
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
            Margin = new Padding(0, 0, 8, 4),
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
            Margin = new Padding(0, 0, 10, 4),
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
            Margin = new Padding(0, 5, 0, 4),
        };

        fontFlow.Controls.Add(chooseFontButton);
        fontFlow.Controls.Add(resetFontButton);
        fontFlow.Controls.Add(fontSummaryLabel);

        topControlsTable.Controls.Add(presetLabel, 0, 0);
        topControlsTable.Controls.Add(presetComboBox, 1, 0);
        topControlsTable.Controls.Add(fontLabel, 0, 1);
        topControlsTable.Controls.Add(fontFlow, 1, 1);

        // Row 2: Two-column body (Color editor list on left, live preview card on right)
        var bodySplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(0),
        };
        bodySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60F));
        bodySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40F));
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
            Padding = new Padding(10),
            Margin = new Padding(0),
            AccessibleName = "Theme live preview",
        };

        previewCardPanel = new Panel
        {
            Name = "previewCardPanel",
            AccessibleName = "Theme preview card",
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(12),
            Margin = new Padding(0),
        };

        var previewLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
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
            Margin = new Padding(0, 0, 0, 4),
        };

        previewBodyLabel = new Label
        {
            Name = "previewBodyLabel",
            Text = "Regular body text uses Text color on Surface.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };

        previewMutedLabel = new Label
        {
            Name = "previewMutedLabel",
            Text = "Secondary helper text uses MutedText.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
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
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 5, 8, 5),
            Margin = new Padding(0, 0, 0, 6),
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
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 5, 8, 5),
            Margin = new Padding(0, 0, 0, 8),
        };
        previewErrorPanel.Controls.Add(previewErrorLabel);

        previewAccentBadge = new Label
        {
            Name = "previewAccentBadge",
            Text = "Accent Highlight",
            AutoSize = true,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8, 4, 8, 4),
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

        bodySplit.Controls.Add(colorsScrollPanel, 0, 0);
        bodySplit.Controls.Add(previewGroup, 1, 0);

        // Row 3: theme.json actions and status
        var footerPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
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
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(0),
        };

        resetToSystemButton = new Button
        {
            Name = "resetToSystemButton",
            Text = "Reset to System",
            AccessibleName = "Reset to System",
            AutoSize = true,
            MinimumSize = new Size(116, 26),
            Margin = new Padding(0, 0, 8, 4),
            TabIndex = tabIndex++,
        };
        resetToSystemButton.Click += OnResetToSystemClicked;

        openThemeFileButton = new Button
        {
            Name = "openThemeFileButton",
            Text = "Open theme.json",
            AccessibleName = "Open theme.json",
            AutoSize = true,
            MinimumSize = new Size(116, 26),
            Margin = new Padding(0, 0, 8, 4),
            TabIndex = tabIndex++,
        };
        openThemeFileButton.Click += OnOpenThemeFileClicked;

        reloadThemeFileButton = new Button
        {
            Name = "reloadThemeFileButton",
            Text = "Reload theme.json",
            AccessibleName = "Reload theme.json",
            AutoSize = true,
            MinimumSize = new Size(124, 26),
            Margin = new Padding(0, 0, 8, 4),
            TabIndex = tabIndex++,
        };
        reloadThemeFileButton.Click += OnReloadThemeFileClicked;

        actionsFlow.Controls.Add(resetToSystemButton);
        actionsFlow.Controls.Add(openThemeFileButton);
        actionsFlow.Controls.Add(reloadThemeFileButton);

        themePathLabel = new Label
        {
            Name = "themePathLabel",
            AccessibleName = "Theme file path",
            Text = $"Theme file: {ThemePath}",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
        };

        statusLabel = new Label
        {
            Name = "themeStatusLabel",
            AccessibleName = "Theme status",
            Text = initialLoad.Warning ?? "Loaded theme from theme.json.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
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

        ExecuteLoad(() => SyncControlsFromTheme(CurrentTheme));
    }

    /// <summary>Raised whenever <see cref="CurrentTheme"/> changes for live UI previewing.</summary>
    public event Action<UiTheme>? ThemePreviewChanged;

    /// <summary>Current in-memory theme (including unapplied edits).</summary>
    public UiTheme CurrentTheme { get; private set; }

    /// <summary>Last persisted or reloaded baseline theme from <see cref="ThemePath"/>.</summary>
    public UiTheme SavedTheme { get; private set; }

    /// <summary>Path to the <c>theme.json</c> file managed by this page.</summary>
    public string ThemePath { get; }

    /// <inheritdoc />
    public override string PageId => "appearance";

    /// <inheritdoc />
    public override string Title => "Appearance";

    /// <inheritdoc />
    public override int SortOrder => 70;

    /// <summary>
    /// Validates and persists <paramref name="theme"/> to <see cref="ThemePath"/>, updates
    /// <see cref="SavedTheme"/> and <see cref="CurrentTheme"/>, clears dirty state, and raises
    /// <see cref="ThemePreviewChanged"/>.
    /// </summary>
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

    /// <summary>
    /// Validates and commits <see cref="CurrentTheme"/> to <see cref="ThemePath"/>.
    /// </summary>
    public bool SaveTheme(out string? errorMessage) => CommitTheme(CurrentTheme, out errorMessage);

    /// <summary>
    /// Discards unapplied theme edits by restoring <see cref="CurrentTheme"/> to <see cref="SavedTheme"/>,
    /// refreshing controls without marking dirty, and raising <see cref="ThemePreviewChanged"/>.
    /// </summary>
    public void RevertTheme()
    {
        CurrentTheme = SavedTheme;
        ExecuteLoad(() => SyncControlsFromTheme(SavedTheme));
        statusLabel.Text = "Reverted unsaved theme changes.";
        ThemePreviewChanged?.Invoke(CurrentTheme);
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public override IReadOnlyList<ConfigError> ValidatePage() => UiThemeColors.ValidateErrors(CurrentTheme);

    /// <inheritdoc />
    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            presetComboBox.SelectedIndexChanged -= OnPresetSelectedIndexChanged;
            chooseFontButton.Click -= OnChooseFontClicked;
            resetFontButton.Click -= OnResetFontClicked;
            resetToSystemButton.Click -= OnResetToSystemClicked;
            openThemeFileButton.Click -= OnOpenThemeFileClicked;
            reloadThemeFileButton.Click -= OnReloadThemeFileClicked;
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
            };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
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
            fontSummaryLabel.Text = FormatFontSummary(theme.FontFamily, theme.FontSize);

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
            if (previewCustomFont is not null)
            {
                previewBodyLabel.ResetFont();
                previewMutedLabel.ResetFont();
                previewWarningLabel.ResetFont();
                previewErrorLabel.ResetFont();
                previewAccentBadge.ResetFont();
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

        previewBodyLabel.Font = newRegular;
        previewMutedLabel.Font = newRegular;
        previewWarningLabel.Font = newRegular;
        previewErrorLabel.Font = newRegular;
        previewAccentBadge.Font = newRegular;
        previewTitleLabel.Font = newBold;

        previewCustomFont = newRegular;
        previewCustomBoldFont = newBold;
        oldRegular?.Dispose();
        oldBold?.Dispose();
    }

    private static Font CreatePreviewFontSafe(string familyName, float size, FontStyle style)
    {
        try
        {
            return new Font(familyName, size, style);
        }
        catch (ArgumentException)
        {
            return new Font(SystemFonts.DefaultFont.FontFamily, size, FontStyle.Regular);
        }
    }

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
