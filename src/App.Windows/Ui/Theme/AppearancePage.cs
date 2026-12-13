using System.Diagnostics;
using System.Globalization;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Theme;

public sealed partial class AppearancePage : SettingsPageBase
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
    private readonly Button shareMirrorButton;
    private readonly ComboBox shareMirrorMonitorComboBox;
    private readonly Label themePathLabel;
    private readonly Label statusLabel;

    private readonly ToolTip toolTip = new();
    private readonly Font headerFont;
    private Font? previewCustomFont;
    private Font? previewCustomBoldFont;
    private bool isSyncingUi;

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
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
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
