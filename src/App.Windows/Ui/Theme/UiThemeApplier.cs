using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui.Theme;

/// <summary>
/// Applies <see cref="UiTheme"/> palettes, typography, and Windows 10/11 dark title bars
/// across WinForms control hierarchies while preserving baseline state and avoiding GDI leaks.
/// </summary>
public static class UiThemeApplier
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    private static readonly ConditionalWeakTable<Control, ControlBaselineState> BaselineStates = new();
    private static readonly ConditionalWeakTable<Control, RootThemeState> RootStates = new();
    private static readonly ConditionalWeakTable<Control, object> ColorUnmanagedControls = new();
    private static long applySequence;

    /// <summary>
    /// Applies <paramref name="theme"/> to <paramref name="root"/> and all descendant controls.
    /// Captures original baseline properties on first application so switching back to
    /// <see cref="UiThemePreset.System"/> restores native colors, styles, and fonts cleanly.
    /// </summary>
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
            skipColor: ColorUnmanagedControls.TryGetValue(root, out _));
    }

    /// <summary>
    /// Captures baselines for newly created controls under <paramref name="subtreeRoot"/> and applies
    /// the current theme of its active themed root, tracking any owned fonts on that root.
    /// </summary>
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
            skipColor: IsColorUnmanaged(subtreeRoot, root));
    }

    /// <summary>
    /// Updates a control's baseline system background and foreground colors and immediately applies
    /// the active theme palette colors when hosted under a non-System themed root.
    /// </summary>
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

    /// <summary>
    /// Updates a control's baseline system foreground color and immediately applies
    /// the active theme palette colors when hosted under a non-System themed root.
    /// </summary>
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
            ApplyPaletteColors(control, baseline, ResolvePalette(rootState.CurrentTheme));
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
        bool skipColor)
    {
        var rootBaseline = BaselineStates.GetValue(root, static c => CaptureBaseline(c));
        var isSystem = theme.Preset == UiThemePreset.System;
        var palette = isSystem ? default : ResolvePalette(theme);
        var isRoot = ReferenceEquals(target, root);

        if (isRoot)
        {
            ApplyDarkTitleBar(root, !isSystem && theme.IsDark);
        }

        var hasCustomFont = !string.IsNullOrWhiteSpace(theme.FontFamily) || theme.FontSize.HasValue;
        var targetFontFamily = string.IsNullOrWhiteSpace(theme.FontFamily) ? null : theme.FontFamily.Trim();
        var targetBaseFontSize = theme.FontSize.HasValue
            ? Math.Clamp(theme.FontSize.Value, UiThemeColors.MinFontSize, UiThemeColors.MaxFontSize)
            : rootBaseline.Font.Size;

        target.SuspendLayout();
        try
        {
            ApplyControlRecursive(
                target,
                isRoot: isRoot,
                rootBaseline.Font.Size,
                rootState,
                isSystem,
                palette,
                hasCustomFont,
                targetFontFamily,
                targetBaseFontSize,
                skipColor: skipColor);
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

    private static bool IsColorUnmanaged(Control control, Control root)
    {
        for (var current = control; current is not null; current = current.Parent)
        {
            if (ColorUnmanagedControls.TryGetValue(current, out _))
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

    internal static void MarkColorUnmanaged(Control control, bool includeChildren = false)
    {
        ArgumentNullException.ThrowIfNull(control);

        ColorUnmanagedControls.GetOrCreateValue(control);
        if (!includeChildren)
        {
            return;
        }

        foreach (Control child in control.Controls)
        {
            MarkColorUnmanaged(child, includeChildren: true);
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
        ResolvedPalette palette,
        bool hasCustomFont,
        string? targetFontFamily,
        float targetBaseFontSize,
        bool skipColor)
    {
        if (control.IsDisposed || control.Disposing)
        {
            return;
        }

        var baseline = BaselineStates.GetValue(control, static c => CaptureBaseline(c));
        var effectiveSkipColor = skipColor || ColorUnmanagedControls.TryGetValue(control, out _);

        ApplyFont(
            control,
            isRoot,
            baseline,
            rootBaselineFontSize,
            rootState,
            hasCustomFont,
            targetFontFamily,
            targetBaseFontSize);

        if (!effectiveSkipColor)
        {
            if (isSystem)
            {
                RestoreSystemColors(control, baseline);
            }
            else
            {
                ApplyPaletteColors(control, baseline, palette);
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
                palette,
                hasCustomFont,
                targetFontFamily,
                targetBaseFontSize,
                effectiveSkipColor);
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
                if (!ReferenceEquals(control.Font, baseline.Font))
                {
                    control.Font = baseline.Font;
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
                ReleaseOwnedFont(baseline, previousOwnedFont, previousOwnerState);
            }

            return;
        }

        var family = targetFontFamily ?? baseline.Font.FontFamily.Name;
        var delta = baseline.Font.Size - rootBaselineFontSize;
        var size = Math.Clamp(targetBaseFontSize + delta, 6f, 36f);
        var newFont = CreateFontSafe(family, size, baseline.Font.Style);

        control.Font = newFont;
        baseline.OwnedThemeFont = newFont;
        baseline.OwnerRootState = rootState;
        rootState.Track(newFont);

        if (previousOwnedFont is not null)
        {
            if (previousOwnerState is not null)
            {
                previousOwnerState.UntrackAndDispose(previousOwnedFont);
            }
            else
            {
                previousOwnedFont.Dispose();
            }
        }
    }

    private static void ReleaseOwnedFont(
        ControlBaselineState baseline,
        Font ownedFont,
        RootThemeState? ownerState)
    {
        baseline.OwnedThemeFont = null;
        baseline.OwnerRootState = null;

        if (ownerState is not null)
        {
            ownerState.UntrackAndDispose(ownedFont);
        }
        else
        {
            ownedFont.Dispose();
        }
    }

    private static Font CreateFontSafe(string familyName, float size, FontStyle style)
    {
        try
        {
            return new Font(familyName, size, style);
        }
        catch (ArgumentException)
        {
            try
            {
                return new Font(familyName, size, FontStyle.Regular);
            }
            catch (ArgumentException)
            {
                return new Font(SystemFonts.DefaultFont.FontFamily, size, FontStyle.Regular);
            }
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

            case ComboBox comboBox when baseline.ComboFlatStyle.HasValue:
                comboBox.FlatStyle = baseline.ComboFlatStyle.Value;
                break;

            case TextBoxBase textBox when baseline.BorderStyle.HasValue:
                textBox.BorderStyle = baseline.BorderStyle.Value;
                break;

            case ListBox listBox when baseline.BorderStyle.HasValue:
                listBox.BorderStyle = baseline.BorderStyle.Value;
                break;

            case ListView listView when baseline.BorderStyle.HasValue:
                listView.BorderStyle = baseline.BorderStyle.Value;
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
                grid.RowHeadersDefaultCellStyle.BackColor = gridState.RowHeaderBackColor;
                grid.RowHeadersDefaultCellStyle.ForeColor = gridState.RowHeaderForeColor;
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

    private static void ApplyPaletteColors(Control control, ControlBaselineState baseline, ResolvedPalette palette)
    {
        switch (control)
        {
            case Form or UserControl or GroupBox:
                control.BackColor = ResolveSemanticBackColor(baseline, palette, palette.Background, palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                break;

            case TableLayoutPanel or FlowLayoutPanel or Panel:
                control.BackColor = ResolveSemanticBackColor(baseline, palette, palette.Background, palette.Surface);
                control.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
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
                break;

            case ComboBox comboBox:
                comboBox.BackColor = ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground);
                comboBox.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                comboBox.FlatStyle = FlatStyle.Flat;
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
                break;

            case ListView listView:
                listView.BackColor = ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground);
                listView.ForeColor = ResolveSemanticForeColor(baseline, palette, palette.Text);
                if (baseline.BorderStyle == BorderStyle.Fixed3D)
                {
                    listView.BorderStyle = BorderStyle.FixedSingle;
                }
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
                grid.RowHeadersDefaultCellStyle.BackColor = palette.Card;
                grid.RowHeadersDefaultCellStyle.ForeColor = palette.Text;
                if (baseline.BorderStyle == BorderStyle.Fixed3D)
                {
                    grid.BorderStyle = BorderStyle.FixedSingle;
                }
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
        var hasExplicitFont = control.Parent is null || !ReferenceEquals(control.Font, control.Parent.Font);

        ButtonBaseline? buttonState = control is Button button
            ? new ButtonBaseline(
                button.FlatStyle,
                button.UseVisualStyleBackColor,
                button.FlatAppearance.BorderSize,
                button.FlatAppearance.BorderColor)
            : null;

        FlatStyle? comboFlatStyle = control is ComboBox combo ? combo.FlatStyle : null;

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
                grid.RowHeadersDefaultCellStyle.BackColor,
                grid.RowHeadersDefaultCellStyle.ForeColor)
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
            control.Font,
            hasExplicitFont,
            buttonState,
            comboFlatStyle,
            borderStyle,
            gridState,
            stripItems);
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
        Color RowHeaderBackColor,
        Color RowHeaderForeColor);

    private sealed class ControlBaselineState(
        Color backColor,
        Color foreColor,
        Font font,
        bool hasExplicitFont,
        ButtonBaseline? buttonState,
        FlatStyle? comboFlatStyle,
        BorderStyle? borderStyle,
        DataGridViewBaseline? gridState,
        List<(ToolStripItem Item, Color BackColor, Color ForeColor)>? stripItems)
    {
        public Color BackColor { get; internal set; } = backColor;
        public Color ForeColor { get; internal set; } = foreColor;
        public Font Font { get; } = font;
        public bool HasExplicitFont { get; } = hasExplicitFont;
        public ButtonBaseline? ButtonState { get; } = buttonState;
        public FlatStyle? ComboFlatStyle { get; } = comboFlatStyle;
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
