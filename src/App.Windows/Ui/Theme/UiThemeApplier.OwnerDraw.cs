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
        var visualChanged = SetBackColor(comboBox, ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground));
        visualChanged |= SetForeColor(comboBox, ResolveSemanticForeColor(baseline, palette, palette.Text));
        if (comboBox.FlatStyle != FlatStyle.Standard)
        {
            comboBox.FlatStyle = FlatStyle.Standard;
            visualChanged = true;
        }

        var state = ComboBoxThemeStates.GetOrCreateValue(comboBox);
        if (state.Palette != palette)
        {
            state.Palette = palette;
            visualChanged = true;
        }

        if (comboBox.DropDownStyle == ComboBoxStyle.DropDownList)
        {
            if (!state.Active)
            {
                state.Active = true;
                visualChanged = true;
            }

            if (!state.Hooked)
            {
                state.Hooked = true;
                comboBox.DrawItem += OnComboBoxDrawItem;
            }

            if (comboBox.DrawMode != DrawMode.OwnerDrawFixed)
            {
                comboBox.DrawMode = DrawMode.OwnerDrawFixed;
                visualChanged = true;
            }

            var targetItemHeight = Math.Max(18, comboBox.Font.Height + 4);
            if (comboBox.ItemHeight != targetItemHeight)
            {
                comboBox.ItemHeight = targetItemHeight;
                visualChanged = true;
            }
        }
        else if (state.Active)
        {
            state.Active = false;
            visualChanged = true;
        }

        ApplyNativeChrome(comboBox, useDarkChrome);
        if (visualChanged)
        {
            comboBox.Invalidate(true);
        }
    }

    private static void ApplyListViewTheme(
        ListView listView,
        ControlBaselineState baseline,
        ResolvedPalette palette,
        bool useDarkChrome)
    {
        var visualChanged = SetBackColor(listView, ResolveSemanticBackColor(baseline, palette, palette.InputBackground, palette.InputBackground));
        visualChanged |= SetForeColor(listView, ResolveSemanticForeColor(baseline, palette, palette.Text));
        if (baseline.BorderStyle == BorderStyle.Fixed3D && listView.BorderStyle != BorderStyle.FixedSingle)
        {
            listView.BorderStyle = BorderStyle.FixedSingle;
            visualChanged = true;
        }

        var state = ListViewThemeStates.GetOrCreateValue(listView);
        if (state.Palette != palette)
        {
            state.Palette = palette;
            visualChanged = true;
        }

        if (!state.Active)
        {
            state.Active = true;
            visualChanged = true;
        }

        if (!state.Hooked)
        {
            state.Hooked = true;
            listView.DrawColumnHeader += OnListViewDrawColumnHeader;
            listView.DrawItem += OnListViewDrawItem;
            listView.DrawSubItem += OnListViewDrawSubItem;
        }

        if (!listView.OwnerDraw)
        {
            listView.OwnerDraw = true;
            visualChanged = true;
        }

        ApplyNativeChrome(listView, useDarkChrome);
        if (visualChanged)
        {
            listView.Invalidate(true);
        }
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

    private static void ApplyButtonTheme(
        Button button,
        ControlBaselineState baseline,
        ResolvedPalette palette)
    {
        var visualChanged = SetBackColor(button, ResolveSemanticBackColor(baseline, palette, palette.Card, palette.Card));
        visualChanged |= SetForeColor(button, ResolveSemanticForeColor(baseline, palette, palette.Text));
        if (button.UseVisualStyleBackColor)
        {
            button.UseVisualStyleBackColor = false;
            visualChanged = true;
        }

        if (button.FlatStyle != FlatStyle.Flat)
        {
            button.FlatStyle = FlatStyle.Flat;
            visualChanged = true;
        }

        if (button.FlatAppearance.BorderSize != 1)
        {
            button.FlatAppearance.BorderSize = 1;
            visualChanged = true;
        }

        if (button.FlatAppearance.BorderColor != palette.Border)
        {
            button.FlatAppearance.BorderColor = palette.Border;
            visualChanged = true;
        }

        var state = ButtonThemeStates.GetOrCreateValue(button);
        if (state.Palette != palette)
        {
            state.Palette = palette;
            visualChanged = true;
        }

        if (!state.Active)
        {
            state.Active = true;
            visualChanged = true;
        }

        if (!state.Hooked)
        {
            state.Hooked = true;
            button.Paint += OnButtonPaint;
        }

        if (visualChanged)
        {
            button.Invalidate();
        }
    }

    private static void RestoreButtonTheme(Button button, ButtonBaseline btn)
    {
        if (ButtonThemeStates.TryGetValue(button, out var state))
        {
            state.Active = false;
        }

        button.FlatStyle = btn.FlatStyle;
        button.UseVisualStyleBackColor = btn.UseVisualStyleBackColor;
        button.FlatAppearance.BorderSize = btn.BorderSize;
        button.FlatAppearance.BorderColor = btn.BorderColor;
    }

    private static void OnButtonPaint(object? sender, PaintEventArgs e)
    {
        if (sender is not Button button
            || button.Enabled
            || button.FlatStyle != FlatStyle.Flat
            || !ButtonThemeStates.TryGetValue(button, out var state)
            || !state.Active)
        {
            return;
        }

        var palette = state.Palette;
        var rect = button.ClientRectangle;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        using (var backBrush = new SolidBrush(button.BackColor))
        {
            e.Graphics.FillRectangle(backBrush, rect);
        }

        if (button.FlatAppearance.BorderSize > 0)
        {
            using var borderPen = new Pen(button.FlatAppearance.BorderColor);
            e.Graphics.DrawRectangle(borderPen, 0, 0, rect.Width - 1, rect.Height - 1);
        }

        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        if (!button.UseMnemonic)
        {
            flags |= TextFormatFlags.NoPrefix;
        }

        TextRenderer.DrawText(
            e.Graphics,
            button.Text,
            button.Font,
            rect,
            palette.MutedText,
            button.BackColor,
            flags);
    }
}
