using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui.Theme;

public static class UiThemeApplier
{
    public static readonly Color WarningSemanticColor = Color.FromArgb(0x9A, 0x67, 0x00);

    public static readonly Color ErrorSemanticColor = Color.FromArgb(0xB4, 0x23, 0x18);

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int LvmGetHeader = 0x101F;

    private static readonly ConditionalWeakTable<Control, ControlBaselineState> BaselineStates = new();
    private static readonly ConditionalWeakTable<Control, RootThemeState> RootStates = new();
    private static readonly ConditionalWeakTable<Control, object> ColorUnmanagedControls = new();
    private static readonly ConditionalWeakTable<Control, object> FontUnmanagedControls = new();
    private static readonly ConditionalWeakTable<Control, NativeThemeState> NativeThemeStates = new();
    private static readonly ConditionalWeakTable<ListView, OwnerDrawThemeState> ListViewThemeStates = new();
    private static readonly ConditionalWeakTable<ComboBox, OwnerDrawThemeState> ComboBoxThemeStates = new();
    private static long applySequence;

    public static void Apply(Control root, UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(theme);

        if (root.IsDisposed || root.Disposing)
        {
            return;
        }

        // Capture all baselines before mutating any parent ambient BackColor/ForeColor/Font.
        CaptureTreeBaselines(root);

        var rootState = RootStates.GetValue(
            root,
            static control =>
            {
                var state = new RootThemeState();
                control.Disposed += (_, _) => state.DisposeAllFonts();
                return state;
            });
        rootState.CurrentTheme = theme;
        rootState.Sequence = Interlocked.Increment(ref applySequence);

        ApplyToSubtree(
            target: root,
            root: root,
            rootState: rootState,
            theme: theme,
            skipColor: ColorUnmanagedControls.TryGetValue(root, out _),
            skipFont: FontUnmanagedControls.TryGetValue(root, out _));
    }

    public static void RefreshDynamicSubtree(Control subtreeRoot)
    {
        ArgumentNullException.ThrowIfNull(subtreeRoot);

        if (subtreeRoot.IsDisposed || subtreeRoot.Disposing)
        {
            return;
        }

        if (!TryFindActiveRoot(subtreeRoot, out var root, out var rootState))
        {
            return;
        }

        CaptureTreeBaselines(subtreeRoot);

        ApplyToSubtree(
            target: subtreeRoot,
            root: root,
            rootState: rootState,
            theme: rootState.CurrentTheme,
            skipColor: IsColorUnmanaged(subtreeRoot, root),
            skipFont: IsFontUnmanaged(subtreeRoot, root));
    }

    public static void UpdateSemanticColors(Control control, Color systemBackColor, Color systemForeColor)
    {
        ArgumentNullException.ThrowIfNull(control);

        if (control.IsDisposed || control.Disposing)
        {
            return;
        }

        var baseline = BaselineStates.GetValue(control, static c => CaptureBaseline(c));
        baseline.BackColor = systemBackColor;
        baseline.ForeColor = systemForeColor;

        ApplyUpdatedSemanticColors(control, baseline, systemBackColor, systemForeColor);
    }

    public static void UpdateSemanticForeColor(Control control, Color systemForeColor)
    {
        ArgumentNullException.ThrowIfNull(control);

        if (control.IsDisposed || control.Disposing)
        {
            return;
        }

        var baseline = BaselineStates.GetValue(control, static c => CaptureBaseline(c));
        baseline.ForeColor = systemForeColor;

        ApplyUpdatedSemanticColors(control, baseline, systemBackColor: null, systemForeColor);
    }

    private static void ApplyUpdatedSemanticColors(
        Control control,
        ControlBaselineState baseline,
        Color? systemBackColor,
        Color systemForeColor)
    {
        if (TryFindActiveRoot(control, out _, out var rootState) &&
            rootState.CurrentTheme.Preset != UiThemePreset.System)
        {
            ApplyPaletteColors(
                control,
                baseline,
                ResolvePalette(rootState.CurrentTheme),
                useDarkChrome: rootState.CurrentTheme.IsDark);
            return;
        }

        if (systemBackColor.HasValue)
        {
            control.BackColor = systemBackColor.Value;
        }

        control.ForeColor = systemForeColor;
    }

    private static void ApplyToSubtree(
        Control target,
        Control root,
        RootThemeState rootState,
        UiTheme theme,
        bool skipColor,
        bool skipFont)
    {
        var rootBaseline = BaselineStates.GetValue(root, static c => CaptureBaseline(c));
        var isSystem = theme.Preset == UiThemePreset.System;
        var useDarkChrome = !isSystem && theme.IsDark;
        var palette = isSystem ? default : ResolvePalette(theme);
        var isRoot = ReferenceEquals(target, root);

        if (isRoot)
        {
            ApplyDarkTitleBar(root, useDarkChrome);
        }

        var hasCustomFont = !string.IsNullOrWhiteSpace(theme.FontFamily) || theme.FontSize.HasValue;
        var targetFontFamily = string.IsNullOrWhiteSpace(theme.FontFamily) ? null : theme.FontFamily.Trim();
        var targetBaseFontSize = theme.FontSize.HasValue
            ? Math.Clamp(theme.FontSize.Value, UiThemeColors.MinFontSize, UiThemeColors.MaxFontSize)
            : rootBaseline.FontSize;

        target.SuspendLayout();
        try
        {
            ApplyControlRecursive(
                target,
                isRoot: isRoot,
                rootBaseline.FontSize,
                rootState,
                isSystem,
                useDarkChrome,
                palette,
                hasCustomFont,
                targetFontFamily,
                targetBaseFontSize,
                skipColor: skipColor,
                skipFont: skipFont);
        }
        finally
        {
            target.ResumeLayout(performLayout: true);
        }
    }

    private static bool TryFindActiveRoot(
        Control control,
        [NotNullWhen(true)] out Control? root,
        [NotNullWhen(true)] out RootThemeState? rootState)
    {
        root = null;
        rootState = null;

        for (var current = control; current is not null; current = current.Parent)
        {
            if (RootStates.TryGetValue(current, out var candidate) &&
                (rootState is null || candidate.Sequence > rootState.Sequence))
            {
                root = current;
                rootState = candidate;
            }
        }

        return rootState is not null;
    }

    private static bool IsColorUnmanaged(Control control, Control root) =>
        HasAncestorMarker(control, root, ColorUnmanagedControls);

    private static bool IsFontUnmanaged(Control control, Control root) =>
        HasAncestorMarker(control, root, FontUnmanagedControls);

    private static bool HasAncestorMarker(
        Control control,
        Control root,
        ConditionalWeakTable<Control, object> markerTable)
    {
        for (var current = control; current is not null; current = current.Parent)
        {
            if (markerTable.TryGetValue(current, out _))
            {
                return true;
            }

            if (ReferenceEquals(current, root))
            {
                break;
            }
        }

        return false;
    }

    internal static void MarkColorUnmanaged(Control control, bool includeChildren = false) =>
        MarkUnmanaged(control, includeChildren, ColorUnmanagedControls);

    internal static void MarkFontUnmanaged(Control control, bool includeChildren = false) =>
        MarkUnmanaged(control, includeChildren, FontUnmanagedControls);

    private static void MarkUnmanaged(
        Control control,
        bool includeChildren,
        ConditionalWeakTable<Control, object> markerTable)
    {
        ArgumentNullException.ThrowIfNull(control);

        markerTable.GetOrCreateValue(control);
        if (!includeChildren)
        {
            return;
        }

        foreach (Control child in control.Controls)
        {
            MarkUnmanaged(child, includeChildren: true, markerTable);
        }
    }

    private static void CaptureTreeBaselines(Control control)
    {
        if (control.IsDisposed || control.Disposing)
        {
            return;
        }

        _ = BaselineStates.GetValue(control, static c => CaptureBaseline(c));

        foreach (Control child in control.Controls)
        {
            CaptureTreeBaselines(child);
        }
    }

    private static void ApplyControlRecursive(
        Control control,
        bool isRoot,
        float rootBaselineFontSize,
        RootThemeState rootState,
        bool isSystem,
        bool useDarkChrome,
        ResolvedPalette palette,
        bool hasCustomFont,
        string? targetFontFamily,
        float targetBaseFontSize,
        bool skipColor,
        bool skipFont)
    {
        if (control.IsDisposed || control.Disposing)
        {
            return;
        }

        var baseline = BaselineStates.GetValue(control, static c => CaptureBaseline(c));
        var effectiveSkipColor = skipColor || ColorUnmanagedControls.TryGetValue(control, out _);
        var effectiveSkipFont = skipFont || FontUnmanagedControls.TryGetValue(control, out _);

        if (!effectiveSkipFont)
        {
            ApplyFont(
                control,
                isRoot,
                baseline,
                rootBaselineFontSize,
                rootState,
                hasCustomFont,
                targetFontFamily,
                targetBaseFontSize);
        }

        if (!effectiveSkipColor)
        {
            if (isSystem)
            {
                RestoreSystemColors(control, baseline);
            }
            else
            {
                ApplyPaletteColors(control, baseline, palette, useDarkChrome);
            }
        }

        foreach (Control child in control.Controls)
        {
            ApplyControlRecursive(
                child,
                isRoot: false,
                rootBaselineFontSize,
                rootState,
                isSystem,
                useDarkChrome,
                palette,
                hasCustomFont,
                targetFontFamily,
                targetBaseFontSize,
                effectiveSkipColor,
                effectiveSkipFont);
        }
    }

    private static void ApplyFont(
        Control control,
        bool isRoot,
        ControlBaselineState baseline,
        float rootBaselineFontSize,
        RootThemeState rootState,
        bool hasCustomFont,
        string? targetFontFamily,
        float targetBaseFontSize)
    {
        var previousOwnedFont = baseline.OwnedThemeFont;
        var previousOwnerState = baseline.OwnerRootState;

        if (!hasCustomFont)
        {
            if (previousOwnedFont is not null)
            {
                if (!isRoot && !baseline.HasExplicitFont && control.Parent is not null)
                {
                    if (ReferenceEquals(control.Font, previousOwnedFont))
                    {
                        control.ResetFont();
                    }
                }
                else if (baseline.ExplicitOriginalFont is { } originalFont && !IsFontDisposed(originalFont))
                {
                    if (!ReferenceEquals(control.Font, originalFont))
                    {
                        control.Font = originalFont;
                    }
                }
                else
                {
                    var restoredFont = CreateFontSafe(baseline.FontFamilyName, baseline.FontSize, baseline.FontStyle);
                    control.Font = restoredFont;
                    baseline.OwnedThemeFont = restoredFont;
                    baseline.OwnerRootState = rootState;
                    rootState.Track(restoredFont);
                    DisposePreviousOwnedFont(previousOwnedFont, previousOwnerState);
                    return;
                }

                ReleaseOwnedFont(baseline, previousOwnedFont, previousOwnerState);
            }

            return;
        }

        // Descendant controls that inherited their parent's font naturally inherit the parent's updated font.
        if (!isRoot && !baseline.HasExplicitFont && control.Parent is not null)
        {
            if (previousOwnedFont is not null)
            {
                // Reset to parent's font before disposing previousOwnedFont so control.Font never points to a disposed Font.
                if (ReferenceEquals(control.Font, previousOwnedFont))
                {
                    control.ResetFont();
                }

                ReleaseOwnedFont(baseline, previousOwnedFont, previousOwnerState);
            }

            return;
        }

        var family = targetFontFamily ?? baseline.FontFamilyName;
        var delta = baseline.FontSize - rootBaselineFontSize;
        var size = Math.Clamp(targetBaseFontSize + delta, 6f, 36f);
        var newFont = CreateFontSafe(family, size, baseline.FontStyle);

        if (previousOwnedFont is not null
            && !IsFontDisposed(previousOwnedFont)
            && newFont.Equals(previousOwnedFont)
            && ReferenceEquals(control.Font, previousOwnedFont))
        {
            newFont.Dispose();
            TransferOwnedFontRoot(baseline, previousOwnedFont, previousOwnerState, rootState);
            return;
        }

        control.Font = newFont;
        if (previousOwnedFont is not null
            && !IsFontDisposed(previousOwnedFont)
            && ReferenceEquals(control.Font, previousOwnedFont))
        {
            // WinForms short-circuits Control.Font when Font.Equals is true; keep previousOwnedFont alive.
            newFont.Dispose();
            TransferOwnedFontRoot(baseline, previousOwnedFont, previousOwnerState, rootState);
            return;
        }

        baseline.OwnedThemeFont = newFont;
        baseline.OwnerRootState = rootState;
        rootState.Track(newFont);

        if (previousOwnedFont is not null)
        {
            DisposePreviousOwnedFont(previousOwnedFont, previousOwnerState);
        }
    }

    private static void TransferOwnedFontRoot(
        ControlBaselineState baseline,
        Font ownedFont,
        RootThemeState? previousOwnerState,
        RootThemeState nextOwnerState)
    {
        if (ReferenceEquals(previousOwnerState, nextOwnerState))
        {
            return;
        }

        previousOwnerState?.Untrack(ownedFont);
        nextOwnerState.Track(ownedFont);
        baseline.OwnerRootState = nextOwnerState;
    }

    private static void ReleaseOwnedFont(
        ControlBaselineState baseline,
        Font ownedFont,
        RootThemeState? ownerState)
    {
        baseline.OwnedThemeFont = null;
        baseline.OwnerRootState = null;

        DisposePreviousOwnedFont(ownedFont, ownerState);
    }

    private static void DisposePreviousOwnedFont(Font ownedFont, RootThemeState? ownerState)
    {
        if (ownerState is not null)
        {
            ownerState.UntrackAndDispose(ownedFont);
        }
        else
        {
            ownedFont.Dispose();
        }
    }

    internal static Font CreateFontSafe(string familyName, float size, FontStyle style)
    {
        using var customFamily = TryCreateFontFamily(familyName);
        var family = customFamily ?? SystemFonts.MessageBoxFont?.FontFamily ?? SystemFonts.DefaultFont.FontFamily;
        var resolvedStyle = ResolveSupportedFontStyle(family, style);
        try
        {
            return new Font(family, size, resolvedStyle, GraphicsUnit.Point);
        }
        catch (ArgumentException)
        {
            var fallback = SystemFonts.MessageBoxFont?.FontFamily ?? SystemFonts.DefaultFont.FontFamily;
            return new Font(fallback, size, ResolveSupportedFontStyle(fallback, FontStyle.Regular), GraphicsUnit.Point);
        }
    }

    private static FontFamily? TryCreateFontFamily(string familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return null;
        }

        try
        {
            return new FontFamily(familyName);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static FontStyle ResolveSupportedFontStyle(FontFamily family, FontStyle preferredStyle)
    {
        if (family.IsStyleAvailable(preferredStyle))
        {
            return preferredStyle;
        }

        foreach (var candidate in new[]
        {
            FontStyle.Regular,
            FontStyle.Bold,
            FontStyle.Italic,
            FontStyle.Bold | FontStyle.Italic,
        })
        {
            if (family.IsStyleAvailable(candidate))
            {
                return candidate;
            }
        }

        return FontStyle.Regular;
    }

    internal static bool IsFontDisposed(Font font)
    {
        try
        {
            _ = font.Height;
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or ObjectDisposedException)
        {
            return true;
        }
    }

    private static void TryReadFontMetrics(
        Font font,
        out string familyName,
        out float fontSize,
        out FontStyle fontStyle)
    {
        try
        {
            familyName = font.FontFamily.Name;
            fontSize = font.Size;
            fontStyle = font.Style;
        }
        catch (Exception ex) when (ex is ArgumentException or ObjectDisposedException)
        {
            var fallback = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
            familyName = fallback.FontFamily.Name;
            fontSize = fallback.Size;
            fontStyle = fallback.Style;
        }
    }

    private static void RestoreSystemColors(Control control, ControlBaselineState baseline)
    {
        control.BackColor = baseline.BackColor;
        control.ForeColor = baseline.ForeColor;

        switch (control)
        {
            case Button button when baseline.ButtonState is { } btn:
                button.FlatStyle = btn.FlatStyle;
                button.UseVisualStyleBackColor = btn.UseVisualStyleBackColor;
                button.FlatAppearance.BorderSize = btn.BorderSize;
                button.FlatAppearance.BorderColor = btn.BorderColor;
                break;

            case ComboBox comboBox when baseline.ComboState is { } comboState:
                if (ComboBoxThemeStates.TryGetValue(comboBox, out var comboThemeState))
                {
                    comboThemeState.Active = false;
                }

                comboBox.FlatStyle = comboState.FlatStyle;
                comboBox.DrawMode = comboState.DrawMode;
                if (comboState.ItemHeight > 0)
                {
                    comboBox.ItemHeight = comboState.ItemHeight;
                }

                ApplyNativeChrome(comboBox, useDarkChrome: false);
                comboBox.Invalidate(true);
                break;

            case TextBoxBase textBox when baseline.BorderStyle.HasValue:
                textBox.BorderStyle = baseline.BorderStyle.Value;
                ApplyNativeChrome(textBox, useDarkChrome: false);
                break;

            case TextBoxBase textBox:
                ApplyNativeChrome(textBox, useDarkChrome: false);
                break;

            case ListBox listBox when baseline.BorderStyle.HasValue:
                listBox.BorderStyle = baseline.BorderStyle.Value;
                ApplyNativeChrome(listBox, useDarkChrome: false);
                break;

            case ListBox listBox:
                ApplyNativeChrome(listBox, useDarkChrome: false);
                break;

            case ListView listView:
                if (ListViewThemeStates.TryGetValue(listView, out var listThemeState))
                {
                    listThemeState.Active = false;
                }

                listView.OwnerDraw = baseline.ListViewOwnerDraw;
                if (baseline.BorderStyle.HasValue)
                {
                    listView.BorderStyle = baseline.BorderStyle.Value;
                }

                ApplyNativeChrome(listView, useDarkChrome: false);
                listView.Invalidate(true);
                break;

            case DataGridView grid when baseline.GridState is { } gridState:
                grid.BorderStyle = gridState.BorderStyle;
                grid.BackgroundColor = gridState.BackgroundColor;
                grid.GridColor = gridState.GridColor;
                grid.EnableHeadersVisualStyles = gridState.EnableHeadersVisualStyles;
                grid.DefaultCellStyle.BackColor = gridState.DefaultCellBackColor;
                grid.DefaultCellStyle.ForeColor = gridState.DefaultCellForeColor;
                grid.DefaultCellStyle.SelectionBackColor = gridState.DefaultSelectionBackColor;
                grid.DefaultCellStyle.SelectionForeColor = gridState.DefaultSelectionForeColor;
                grid.ColumnHeadersDefaultCellStyle.BackColor = gridState.ColumnHeaderBackColor;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = gridState.ColumnHeaderForeColor;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = gridState.ColumnHeaderSelectionBackColor;
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = gridState.ColumnHeaderSelectionForeColor;
                grid.RowHeadersDefaultCellStyle.BackColor = gridState.RowHeaderBackColor;
                grid.RowHeadersDefaultCellStyle.ForeColor = gridState.RowHeaderForeColor;
                grid.RowHeadersDefaultCellStyle.SelectionBackColor = gridState.RowHeaderSelectionBackColor;
                grid.RowHeadersDefaultCellStyle.SelectionForeColor = gridState.RowHeaderSelectionForeColor;
                grid.ColumnHeadersBorderStyle = gridState.ColumnHeadersBorderStyle;
                grid.RowHeadersBorderStyle = gridState.RowHeadersBorderStyle;
                ApplyNativeChrome(grid, useDarkChrome: false);
                break;

            case Panel or UserControl or ScrollBar:
                ApplyNativeChrome(control, useDarkChrome: false);
                break;

            case StatusStrip strip when baseline.StripItems is not null:
                foreach (var (item, backColor, foreColor) in baseline.StripItems)
                {
                    item.BackColor = backColor;
                    item.ForeColor = foreColor;
                }
                break;
        }
    }

    private static void ApplyPaletteColors(
        Control control,
        ControlBaselineState baseline,
        ResolvedPalette palette,
        bool useDarkChrome)
    {
        switch (control)
        {
            case Form or GroupBox:
                control.BackColor = ResolveSemanticBackColor(baseline, palette, palette.Background, palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                break;

            case UserControl or TableLayoutPanel or FlowLayoutPanel or Panel or ScrollBar:
                if (control is ScrollBar scrollBar)
                {
                    ApplyNativeChrome(scrollBar, useDarkChrome);
                    break;
                }

                control.BackColor = ResolveSemanticBackColor(baseline, palette, palette.Background, palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                if (control is Panel or UserControl)
                {
                    ApplyNativeChrome(control, useDarkChrome);
                }
                break;

            case Label:
                control.BackColor = ResolveSemanticBackColor(
                    baseline,
                    palette,
                    control.Parent?.BackColor ?? palette.Background,
                    palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                break;

            case Button button:
                button.BackColor = ResolveSemanticBackColor(baseline, palette, palette.Card, palette.Card);
                button.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                button.UseVisualStyleBackColor = false;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = palette.Border;
                break;

            case TextBoxBase textBox:
                textBox.BackColor = ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground);
                textBox.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                if (baseline.BorderStyle == BorderStyle.Fixed3D)
                {
                    textBox.BorderStyle = BorderStyle.FixedSingle;
                }
                ApplyNativeChrome(textBox, useDarkChrome);
                break;

            case ComboBox comboBox:
                ApplyComboBoxTheme(comboBox, baseline, palette, useDarkChrome);
                break;

            case CheckBox or RadioButton:
                control.BackColor = ResolveSemanticBackColor(
                    baseline,
                    palette,
                    control.Parent?.BackColor ?? palette.Background,
                    palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                break;

            case ListBox listBox:
                listBox.BackColor = ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground);
                listBox.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                if (baseline.BorderStyle == BorderStyle.Fixed3D)
                {
                    listBox.BorderStyle = BorderStyle.FixedSingle;
                }
                ApplyNativeChrome(listBox, useDarkChrome);
                break;

            case ListView listView:
                ApplyListViewTheme(listView, baseline, palette, useDarkChrome);
                break;

            case DataGridView grid:
                grid.BackColor = palette.Surface;
                grid.ForeColor = palette.Text;
                grid.BackgroundColor = palette.Surface;
                grid.GridColor = palette.Border;
                grid.EnableHeadersVisualStyles = false;
                grid.DefaultCellStyle.BackColor = palette.InputBackground;
                grid.DefaultCellStyle.ForeColor = palette.Text;
                grid.DefaultCellStyle.SelectionBackColor = palette.Accent;
                grid.DefaultCellStyle.SelectionForeColor = palette.AccentText;
                grid.ColumnHeadersDefaultCellStyle.BackColor = palette.Card;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = palette.Text;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = palette.Card;
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = palette.Text;
                grid.RowHeadersDefaultCellStyle.BackColor = palette.Card;
                grid.RowHeadersDefaultCellStyle.ForeColor = palette.Text;
                grid.RowHeadersDefaultCellStyle.SelectionBackColor = palette.Card;
                grid.RowHeadersDefaultCellStyle.SelectionForeColor = palette.Text;
                grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
                grid.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
                if (baseline.BorderStyle == BorderStyle.Fixed3D)
                {
                    grid.BorderStyle = BorderStyle.FixedSingle;
                }
                ApplyNativeChrome(grid, useDarkChrome);
                break;

            case StatusStrip strip:
                strip.BackColor = palette.Card;
                strip.ForeColor = palette.Text;
                foreach (ToolStripItem item in strip.Items)
                {
                    item.BackColor = palette.Card;
                    item.ForeColor = palette.Text;
                }
                break;

            default:
                control.BackColor = ResolveSemanticBackColor(baseline, palette, palette.Background, palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                break;
        }
    }

    private static Color ResolveSemanticBackColor(
        ControlBaselineState baseline,
        ResolvedPalette palette,
        Color defaultColor,
        Color windowColor)
    {
        var argb = baseline.BackColor.ToArgb();
        if (argb == SystemColors.Info.ToArgb())
        {
            return palette.WarningBackground;
        }

        if (argb == SystemColors.Highlight.ToArgb())
        {
            return palette.Accent;
        }

        if (argb == SystemColors.ControlLight.ToArgb())
        {
            return palette.Card;
        }

        if (argb == SystemColors.Window.ToArgb())
        {
            return windowColor;
        }

        return defaultColor;
    }

    private static Color ResolveSemanticForeColor(
        ControlBaselineState baseline,
        ResolvedPalette palette,
        Color defaultColor)
    {
        var foreColor = baseline.ForeColor;
        var foreArgb = foreColor.ToArgb();
        var backArgb = baseline.BackColor.ToArgb();
        var controlTextArgb = SystemColors.ControlText.ToArgb();

        if (foreColor == SystemColors.GrayText ||
            (foreArgb == SystemColors.GrayText.ToArgb() && foreArgb != controlTextArgb))
        {
            return palette.MutedText;
        }

        if (foreColor == ErrorSemanticColor || foreArgb == ErrorSemanticColor.ToArgb())
        {
            return palette.ErrorText;
        }

        if (foreColor == WarningSemanticColor || foreArgb == WarningSemanticColor.ToArgb())
        {
            return palette.WarningText;
        }

        if (foreColor == SystemColors.InfoText ||
            (backArgb == SystemColors.Info.ToArgb() &&
             (foreArgb == SystemColors.InfoText.ToArgb() || foreArgb == controlTextArgb)))
        {
            return palette.WarningText;
        }

        if (foreColor == SystemColors.HighlightText ||
            (foreArgb == SystemColors.HighlightText.ToArgb() && foreArgb != controlTextArgb) ||
            (backArgb == SystemColors.Highlight.ToArgb() && foreArgb == controlTextArgb))
        {
            return palette.AccentText;
        }

        return defaultColor;
    }

    private static ResolvedPalette ResolvePalette(UiTheme theme)
    {
        var fallback = theme.IsDark ? UiTheme.Dark : UiTheme.Light;
        return new ResolvedPalette(
            ParseOrFallback(theme.Background, fallback.Background),
            ParseOrFallback(theme.Surface, fallback.Surface),
            ParseOrFallback(theme.Card, fallback.Card),
            ParseOrFallback(theme.InputBackground, fallback.InputBackground),
            ParseOrFallback(theme.Text, fallback.Text),
            ParseOrFallback(theme.MutedText, fallback.MutedText),
            ParseOrFallback(theme.Accent, fallback.Accent),
            ParseOrFallback(theme.AccentText, fallback.AccentText),
            ParseOrFallback(theme.Border, fallback.Border),
            ParseOrFallback(theme.WarningBackground, fallback.WarningBackground),
            ParseOrFallback(theme.WarningText, fallback.WarningText),
            ParseOrFallback(theme.ErrorBackground, fallback.ErrorBackground),
            ParseOrFallback(theme.ErrorText, fallback.ErrorText));
    }

    private static Color ParseOrFallback(string? hex, string fallbackHex)
    {
        if (UiThemeColors.TryParseHex(hex, out var color))
        {
            return color;
        }

        _ = UiThemeColors.TryParseHex(fallbackHex, out var fallback);
        return fallback;
    }

    private static ControlBaselineState CaptureBaseline(Control control)
    {
        bool hasExplicitFont;
        string fontFamilyName;
        float fontSize;
        FontStyle fontStyle;
        Font? explicitOriginalFont;

        if (control.Parent is { } fontParent
            && ReferenceEquals(control.Font, fontParent.Font)
            && BaselineStates.TryGetValue(fontParent, out var parentFontBaseline))
        {
            hasExplicitFont = false;
            fontFamilyName = parentFontBaseline.FontFamilyName;
            fontSize = parentFontBaseline.FontSize;
            fontStyle = parentFontBaseline.FontStyle;
            explicitOriginalFont = null;
        }
        else
        {
            hasExplicitFont = control.Parent is null || !ReferenceEquals(control.Font, control.Parent.Font);
            TryReadFontMetrics(control.Font, out fontFamilyName, out fontSize, out fontStyle);
            explicitOriginalFont = hasExplicitFont ? control.Font : null;
        }

        ButtonBaseline? buttonState = control is Button button
            ? new ButtonBaseline(
                button.FlatStyle,
                button.UseVisualStyleBackColor,
                button.FlatAppearance.BorderSize,
                button.FlatAppearance.BorderColor)
            : null;

        ComboBoxBaseline? comboState = control is ComboBox combo
            ? new ComboBoxBaseline(combo.FlatStyle, combo.DrawMode, combo.ItemHeight)
            : null;

        bool listViewOwnerDraw = control is ListView listView && listView.OwnerDraw;

        BorderStyle? borderStyle = control switch
        {
            TextBoxBase tb => tb.BorderStyle,
            ListBox lb => lb.BorderStyle,
            ListView lv => lv.BorderStyle,
            DataGridView dgv => dgv.BorderStyle,
            _ => null,
        };

        DataGridViewBaseline? gridState = control is DataGridView grid
            ? new DataGridViewBaseline(
                grid.BorderStyle,
                grid.BackgroundColor,
                grid.GridColor,
                grid.EnableHeadersVisualStyles,
                grid.DefaultCellStyle.BackColor,
                grid.DefaultCellStyle.ForeColor,
                grid.DefaultCellStyle.SelectionBackColor,
                grid.DefaultCellStyle.SelectionForeColor,
                grid.ColumnHeadersDefaultCellStyle.BackColor,
                grid.ColumnHeadersDefaultCellStyle.ForeColor,
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor,
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor,
                grid.RowHeadersDefaultCellStyle.BackColor,
                grid.RowHeadersDefaultCellStyle.ForeColor,
                grid.RowHeadersDefaultCellStyle.SelectionBackColor,
                grid.RowHeadersDefaultCellStyle.SelectionForeColor,
                grid.ColumnHeadersBorderStyle,
                grid.RowHeadersBorderStyle)
            : null;

        List<(ToolStripItem Item, Color BackColor, Color ForeColor)>? stripItems = null;
        if (control is StatusStrip strip)
        {
            stripItems = new List<(ToolStripItem, Color, Color)>(strip.Items.Count);
            foreach (ToolStripItem item in strip.Items)
            {
                stripItems.Add((item, item.BackColor, item.ForeColor));
            }
        }

        var backColor = control.BackColor;
        var foreColor = control.ForeColor;
        if (control.Parent is { } parent && BaselineStates.TryGetValue(parent, out var parentBaseline))
        {
            if (backColor.ToArgb() == parent.BackColor.ToArgb())
            {
                backColor = parentBaseline.BackColor;
            }

            if (foreColor.ToArgb() == parent.ForeColor.ToArgb())
            {
                foreColor = parentBaseline.ForeColor;
            }
        }

        return new ControlBaselineState(
            backColor,
            foreColor,
            fontFamilyName,
            fontSize,
            fontStyle,
            explicitOriginalFont,
            hasExplicitFont,
            buttonState,
            comboState,
            listViewOwnerDraw,
            borderStyle,
            gridState,
            stripItems);
    }

    private static void ApplyComboBoxTheme(
        ComboBox comboBox,
        ControlBaselineState baseline,
        ResolvedPalette palette,
        bool useDarkChrome)
    {
        comboBox.BackColor = ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground);
        comboBox.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
        comboBox.FlatStyle = FlatStyle.Standard;

        var state = ComboBoxThemeStates.GetOrCreateValue(comboBox);
        state.Palette = palette;

        if (comboBox.DropDownStyle == ComboBoxStyle.DropDownList)
        {
            state.Active = true;
            if (!state.Hooked)
            {
                state.Hooked = true;
                comboBox.DrawItem += OnComboBoxDrawItem;
            }

            comboBox.DrawMode = DrawMode.OwnerDrawFixed;
            comboBox.ItemHeight = Math.Max(18, comboBox.Font.Height + 4);
        }
        else
        {
            state.Active = false;
        }

        ApplyNativeChrome(comboBox, useDarkChrome);
        comboBox.Invalidate(true);
    }

    private static void ApplyListViewTheme(
        ListView listView,
        ControlBaselineState baseline,
        ResolvedPalette palette,
        bool useDarkChrome)
    {
        listView.BackColor = ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground);
        listView.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
        if (baseline.BorderStyle == BorderStyle.Fixed3D)
        {
            listView.BorderStyle = BorderStyle.FixedSingle;
        }

        var state = ListViewThemeStates.GetOrCreateValue(listView);
        state.Palette = palette;
        state.Active = true;

        if (!state.Hooked)
        {
            state.Hooked = true;
            listView.DrawColumnHeader += OnListViewDrawColumnHeader;
            listView.DrawItem += OnListViewDrawItem;
            listView.DrawSubItem += OnListViewDrawSubItem;
        }

        listView.OwnerDraw = true;
        ApplyNativeChrome(listView, useDarkChrome);
        listView.Invalidate(true);
    }

    private static void OnComboBoxDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox comboBox || e.Bounds.Width <= 0 || e.Bounds.Height <= 0)
        {
            return;
        }

        if (!ComboBoxThemeStates.TryGetValue(comboBox, out var state) || !state.Active)
        {
            e.DrawBackground();
            e.DrawFocusRectangle();
            return;
        }

        var palette = state.Palette;
        var isSelected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        var isDisabled = (e.State & DrawItemState.Disabled) != 0 || !comboBox.Enabled;
        var backColor = isSelected ? palette.Accent : palette.InputBackground;
        var foreColor = isSelected ? palette.AccentText : (isDisabled ? palette.MutedText : palette.Text);

        using (var backBrush = new SolidBrush(backColor))
        {
            e.Graphics.FillRectangle(backBrush, e.Bounds);
        }

        if (e.Index >= 0 && e.Index < comboBox.Items.Count)
        {
            var text = comboBox.GetItemText(comboBox.Items[e.Index]);
            var textBounds = e.Bounds.Width > 6
                ? new Rectangle(e.Bounds.X + 3, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height)
                : e.Bounds;
            TextRenderer.DrawText(
                e.Graphics,
                text,
                e.Font ?? comboBox.Font,
                textBounds,
                foreColor,
                backColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        if ((e.State & DrawItemState.Focus) != 0 && (e.State & DrawItemState.NoFocusRect) == 0)
        {
            e.DrawFocusRectangle();
        }
    }

    private static void OnListViewDrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        if (sender is not ListView listView)
        {
            return;
        }

        if (!ListViewThemeStates.TryGetValue(listView, out var state) || !state.Active)
        {
            e.DrawDefault = true;
            return;
        }

        e.DrawDefault = false;
        if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0)
        {
            return;
        }

        var palette = state.Palette;
        using (var backBrush = new SolidBrush(palette.Card))
        {
            e.Graphics.FillRectangle(backBrush, e.Bounds);
        }

        using (var borderPen = new Pen(palette.Border))
        {
            e.Graphics.DrawLine(borderPen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
            e.Graphics.DrawLine(borderPen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
        }

        var textBounds = e.Bounds.Width > 10
            ? new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height)
            : e.Bounds;
        TextRenderer.DrawText(
            e.Graphics,
            e.Header?.Text ?? string.Empty,
            e.Font ?? listView.Font,
            textBounds,
            palette.Text,
            palette.Card,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private static void OnListViewDrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        if (sender is not ListView listView)
        {
            return;
        }

        if (!ListViewThemeStates.TryGetValue(listView, out var state) || !state.Active || listView.View != View.Details)
        {
            e.DrawDefault = true;
            return;
        }

        e.DrawDefault = false;
        if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0)
        {
            return;
        }

        var palette = state.Palette;
        var backColor = e.Item.Selected ? palette.Accent : palette.InputBackground;
        using var backBrush = new SolidBrush(backColor);
        e.Graphics.FillRectangle(backBrush, e.Bounds);
    }

    private static void OnListViewDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (sender is not ListView listView)
        {
            return;
        }

        if (!ListViewThemeStates.TryGetValue(listView, out var state) || !state.Active || listView.View != View.Details)
        {
            e.DrawDefault = true;
            return;
        }

        e.DrawDefault = false;
        if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0)
        {
            return;
        }

        var palette = state.Palette;
        var isSelected = e.Item?.Selected ?? false;
        var backColor = isSelected ? palette.Accent : palette.InputBackground;
        var foreColor = isSelected ? palette.AccentText : palette.Text;

        using (var backBrush = new SolidBrush(backColor))
        {
            e.Graphics.FillRectangle(backBrush, e.Bounds);
        }

        if (listView.GridLines)
        {
            using var gridPen = new Pen(palette.Border);
            e.Graphics.DrawLine(gridPen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
            e.Graphics.DrawLine(gridPen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
        }

        var textBounds = e.Bounds.Width > 10
            ? new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height)
            : e.Bounds;
        TextRenderer.DrawText(
            e.Graphics,
            e.SubItem?.Text ?? string.Empty,
            e.SubItem?.Font ?? e.Item?.Font ?? listView.Font,
            textBounds,
            foreColor,
            backColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private static void ApplyNativeChrome(Control control, bool useDarkChrome)
    {
        var state = NativeThemeStates.GetOrCreateValue(control);
        state.UseDarkChrome = useDarkChrome;

        if (!state.Hooked)
        {
            state.Hooked = true;
            control.HandleCreated += OnControlHandleCreatedForNativeTheme;
        }

        if (control.IsHandleCreated)
        {
            ApplyNativeChromeCore(control, useDarkChrome);
        }
    }

    private static void OnControlHandleCreatedForNativeTheme(object? sender, EventArgs e)
    {
        if (sender is Control control && NativeThemeStates.TryGetValue(control, out var state))
        {
            ApplyNativeChromeCore(control, state.UseDarkChrome);
        }
    }

    private static void ApplyNativeChromeCore(Control control, bool useDarkChrome)
    {
        if (!OperatingSystem.IsWindows() || control.IsDisposed || control.Disposing || !control.IsHandleCreated)
        {
            return;
        }

        try
        {
            var hwnd = control.Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (control is ComboBox)
            {
                _ = SetWindowTheme(hwnd, useDarkChrome ? "DarkMode_CFD" : null, null);
                return;
            }

            _ = SetWindowTheme(hwnd, useDarkChrome ? "DarkMode_Explorer" : null, null);

            if (control is ListView)
            {
                var headerHwnd = SendMessage(hwnd, LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
                if (headerHwnd != IntPtr.Zero)
                {
                    _ = SetWindowTheme(headerHwnd, useDarkChrome ? "DarkMode_ItemsView" : null, null);
                    _ = InvalidateRect(headerHwnd, IntPtr.Zero, true);
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // Safe no-op when uxtheme dark mode APIs are unavailable.
        }
    }

    private static void ApplyDarkTitleBar(Control root, bool useDarkTitleBar)
    {
        if (!OperatingSystem.IsWindows() || root is not Form form || !form.IsHandleCreated)
        {
            return;
        }

        try
        {
            var hwnd = form.Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var useDark = useDarkTitleBar ? 1 : 0;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref useDark, sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // Safe no-op when DWM is unavailable or window handle is shutting down.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(
        nint hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SetWindowTheme(
        nint hwnd,
        string? pszSubAppName,
        string? pszSubIdList);

    [DllImport("user32.dll", PreserveSig = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SendMessage(
        nint hWnd,
        int msg,
        nint wParam,
        nint lParam);

    [DllImport("user32.dll", PreserveSig = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(
        nint hWnd,
        nint lpRect,
        [MarshalAs(UnmanagedType.Bool)] bool bErase);

    private readonly record struct ResolvedPalette(
        Color Background,
        Color Surface,
        Color Card,
        Color InputBackground,
        Color Text,
        Color MutedText,
        Color Accent,
        Color AccentText,
        Color Border,
        Color WarningBackground,
        Color WarningText,
        Color ErrorBackground,
        Color ErrorText);

    private sealed record ButtonBaseline(
        FlatStyle FlatStyle,
        bool UseVisualStyleBackColor,
        int BorderSize,
        Color BorderColor);

    private sealed record ComboBoxBaseline(
        FlatStyle FlatStyle,
        DrawMode DrawMode,
        int ItemHeight);

    private sealed record DataGridViewBaseline(
        BorderStyle BorderStyle,
        Color BackgroundColor,
        Color GridColor,
        bool EnableHeadersVisualStyles,
        Color DefaultCellBackColor,
        Color DefaultCellForeColor,
        Color DefaultSelectionBackColor,
        Color DefaultSelectionForeColor,
        Color ColumnHeaderBackColor,
        Color ColumnHeaderForeColor,
        Color ColumnHeaderSelectionBackColor,
        Color ColumnHeaderSelectionForeColor,
        Color RowHeaderBackColor,
        Color RowHeaderForeColor,
        Color RowHeaderSelectionBackColor,
        Color RowHeaderSelectionForeColor,
        DataGridViewHeaderBorderStyle ColumnHeadersBorderStyle,
        DataGridViewHeaderBorderStyle RowHeadersBorderStyle);

    private sealed class NativeThemeState
    {
        public bool UseDarkChrome { get; set; }
        public bool Hooked { get; set; }
    }

    private sealed class OwnerDrawThemeState
    {
        public bool Active { get; set; }
        public bool Hooked { get; set; }
        public ResolvedPalette Palette { get; set; }
    }

    private sealed class ControlBaselineState(
        Color backColor,
        Color foreColor,
        string fontFamilyName,
        float fontSize,
        FontStyle fontStyle,
        Font? explicitOriginalFont,
        bool hasExplicitFont,
        ButtonBaseline? buttonState,
        ComboBoxBaseline? comboState,
        bool listViewOwnerDraw,
        BorderStyle? borderStyle,
        DataGridViewBaseline? gridState,
        List<(ToolStripItem Item, Color BackColor, Color ForeColor)>? stripItems)
    {
        public Color BackColor { get; internal set; } = backColor;
        public Color ForeColor { get; internal set; } = foreColor;
        public string FontFamilyName { get; } = fontFamilyName;
        public float FontSize { get; } = fontSize;
        public FontStyle FontStyle { get; } = fontStyle;
        public Font? ExplicitOriginalFont { get; } = explicitOriginalFont;
        public bool HasExplicitFont { get; } = hasExplicitFont;
        public ButtonBaseline? ButtonState { get; } = buttonState;
        public ComboBoxBaseline? ComboState { get; } = comboState;
        public bool ListViewOwnerDraw { get; } = listViewOwnerDraw;
        public BorderStyle? BorderStyle { get; } = borderStyle;
        public DataGridViewBaseline? GridState { get; } = gridState;
        public List<(ToolStripItem Item, Color BackColor, Color ForeColor)>? StripItems { get; } = stripItems;
        public Font? OwnedThemeFont { get; set; }
        public RootThemeState? OwnerRootState { get; set; }
    }

    private sealed class RootThemeState
    {
        private readonly HashSet<Font> ownedFonts = new();
        private readonly object gate = new();

        public UiTheme CurrentTheme { get; set; } = UiTheme.SystemDefault;
        public long Sequence { get; set; }

        public void Track(Font font)
        {
            lock (gate)
            {
                ownedFonts.Add(font);
            }
        }

        public void Untrack(Font font)
        {
            lock (gate)
            {
                ownedFonts.Remove(font);
            }
        }

        public void UntrackAndDispose(Font font)
        {
            lock (gate)
            {
                ownedFonts.Remove(font);
            }

            font.Dispose();
        }

        public void DisposeAllFonts()
        {
            Font[] snapshot;
            lock (gate)
            {
                if (ownedFonts.Count == 0)
                {
                    return;
                }

                snapshot = ownedFonts.ToArray();
                ownedFonts.Clear();
            }

            foreach (var font in snapshot)
            {
                font.Dispose();
            }
        }
    }
}
