using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Ui.Theme;

public static partial class UiThemeApplier
{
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
}
