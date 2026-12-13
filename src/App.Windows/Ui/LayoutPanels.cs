using System.ComponentModel;
using System.Reflection;

namespace DeviceControl.App.Windows.Ui;

internal sealed class BannerPanel : Panel;

internal static class LayoutParticipantHelper
{
    private static readonly MethodInfo? GetStateMethod =
        typeof(Control).GetMethod("GetState", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly object? VisibleStateValue = TryResolveVisibleState();

    private static object? TryResolveVisibleState()
    {
        var statesType = typeof(Control).GetNestedType("States", BindingFlags.NonPublic);
        return statesType is not null && Enum.IsDefined(statesType, "Visible")
            ? Enum.Parse(statesType, "Visible")
            : null;
    }

    internal static bool IsVisibleParticipant(Control parent, Control child)
    {
        if (parent.Visible)
        {
            return child.Visible;
        }

        if (GetStateMethod is not null && VisibleStateValue is not null)
        {
            return GetStateMethod.Invoke(child, [VisibleStateValue]) is true;
        }

        return child.Visible;
    }

    internal static Size MeasureChild(Control child, int maxWidth, int maxHeight, bool stretchWidth)
    {
        switch (child)
        {
            case BannerPanel banner when banner.Controls.Count == 1 && banner.Controls[0] is Label bannerLabel:
            {
                var border = banner.BorderStyle == BorderStyle.None ? 0 : 2;
                var availW = Math.Max(80, maxWidth);
                var labelMaxW = Math.Max(40, availW - banner.Padding.Horizontal - border);
                if (bannerLabel.MaximumSize.Width != labelMaxW || bannerLabel.MaximumSize.Height != 0)
                {
                    bannerLabel.MaximumSize = new Size(labelMaxW, 0);
                }

                var labelPref = bannerLabel.GetPreferredSize(new Size(labelMaxW, 0));
                var w = Math.Max(banner.MinimumSize.Width, availW);
                var h = Math.Max(banner.MinimumSize.Height, labelPref.Height + banner.Padding.Vertical + border);
                return new Size(w, h);
            }

            case StackPanel or RowPanel or SectionGroupBox:
            {
                var pref = child.GetPreferredSize(stretchWidth ? new Size(maxWidth, maxHeight) : Size.Empty);
                var w = stretchWidth
                    ? Math.Max(child.MinimumSize.Width, maxWidth)
                    : Math.Clamp(pref.Width, child.MinimumSize.Width, maxWidth > 0 ? Math.Max(child.MinimumSize.Width, maxWidth) : int.MaxValue);
                var h = Math.Max(child.MinimumSize.Height, pref.Height);
                return new Size(w, h);
            }

            case UserControl uc:
            {
                var pref = uc.GetPreferredSize(stretchWidth ? new Size(maxWidth, maxHeight) : Size.Empty);
                var w = stretchWidth
                    ? Math.Max(uc.MinimumSize.Width, maxWidth)
                    : Math.Max(uc.MinimumSize.Width, pref.Width);
                var h = Math.Max(uc.MinimumSize.Height, pref.Height);
                return new Size(w, h);
            }

            case Label label when label.AutoSize:
            {
                if (maxWidth > 0)
                {
                    var targetMaxW = Math.Max(40, maxWidth);
                    if (label.MaximumSize.Width != targetMaxW || label.MaximumSize.Height != 0)
                    {
                        label.MaximumSize = new Size(targetMaxW, 0);
                    }
                }

                var pref = label.GetPreferredSize(maxWidth > 0 ? new Size(maxWidth, 0) : Size.Empty);
                var w = Math.Max(label.MinimumSize.Width, pref.Width);
                if (maxWidth > 0)
                {
                    w = Math.Min(maxWidth, w);
                }

                return new Size(w, Math.Max(label.MinimumSize.Height, pref.Height));
            }

            case CheckBox or RadioButton when child.AutoSize:
            {
                if (maxWidth > 0)
                {
                    var targetMaxW = Math.Max(40, maxWidth);
                    if (child.MaximumSize.Width != targetMaxW || child.MaximumSize.Height != 0)
                    {
                        child.MaximumSize = new Size(targetMaxW, 0);
                    }
                }

                var pref = child.GetPreferredSize(maxWidth > 0 ? new Size(maxWidth, 0) : Size.Empty);
                var w = Math.Max(child.MinimumSize.Width, pref.Width);
                if (maxWidth > 0)
                {
                    w = Math.Min(maxWidth, w);
                }

                return new Size(w, Math.Max(child.MinimumSize.Height, pref.Height));
            }

            case Button button:
            {
                var pref = button.AutoSize ? button.GetPreferredSize(Size.Empty) : button.Size;
                var w = Math.Max(button.MinimumSize.Width, pref.Width);
                if (maxWidth > 0)
                {
                    w = Math.Min(maxWidth, w);
                }

                return new Size(w, Math.Max(button.MinimumSize.Height, pref.Height));
            }

            default:
            {
                int w;
                if (stretchWidth)
                {
                    w = Math.Max(child.MinimumSize.Width, maxWidth);
                }
                else
                {
                    w = child.Width > 0 ? child.Width : child.GetPreferredSize(Size.Empty).Width;
                    w = Math.Max(child.MinimumSize.Width, w);
                }

                var h = child switch
                {
                    ComboBox combo => Math.Max(child.MinimumSize.Height, Math.Max(combo.Height, combo.PreferredHeight)),
                    TextBox { Multiline: false } tb => Math.Max(tb.MinimumSize.Height, Math.Max(tb.Height, tb.PreferredHeight)),
                    StatusStrip ss => Math.Max(child.MinimumSize.Height, Math.Max(ss.Height, ss.GetPreferredSize(Size.Empty).Height)),
                    _ => Math.Max(child.MinimumSize.Height, child.Height),
                };

                return new Size(w, h);
            }
        }
    }
}

internal sealed class StackPanel : Panel
{
    private readonly Dictionary<Control, float> fillWeights = new();
    private bool isLayingOut;

    public StackPanel()
    {
        DoubleBuffered = true;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Spacing { get; set; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FitChildrenToWidth { get; set; } = true;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Control? FillChild
    {
        get => fillWeights.FirstOrDefault(static kvp => kvp.Value > 0f).Key;
        set
        {
            fillWeights.Clear();
            if (value is not null)
            {
                fillWeights[value] = 1f;
            }
        }
    }

    public void SetFillWeight(Control child, float weight)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (weight <= 0f)
        {
            fillWeights.Remove(child);
        }
        else
        {
            fillWeights[child] = weight;
        }
    }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        if (e.Control is not null)
        {
            fillWeights.Remove(e.Control);
        }

        base.OnControlRemoved(e);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var pad = Padding;
        var proposedAvailW = proposedSize.Width > 0 ? Math.Max(0, proposedSize.Width - pad.Horizontal) : 0;
        return ComputeLayout(proposedAvailW, Math.Max(0, proposedSize.Height - pad.Vertical), applyBounds: false).RequiredSize;
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        if (isLayingOut)
        {
            return;
        }

        isLayingOut = true;
        try
        {
            var pad = Padding;
            var availW = Math.Max(0, ClientSize.Width - pad.Horizontal);
            var availH = Math.Max(0, ClientSize.Height - pad.Vertical);

            var result = ComputeLayout(availW, availH, applyBounds: true);

            if (AutoScroll)
            {
                var contentH = result.ContentHeight + pad.Vertical;
                if (contentH > ClientSize.Height && !VerticalScroll.Visible)
                {
                    var narrowedW = Math.Max(0, ClientSize.Width - SystemInformation.VerticalScrollBarWidth - pad.Horizontal);
                    result = ComputeLayout(narrowedW, availH, applyBounds: true);
                    contentH = result.ContentHeight + pad.Vertical;
                }

                var targetScroll = contentH > ClientSize.Height
                    ? new Size(0, contentH)
                    : Size.Empty;
                if (AutoScrollMinSize != targetScroll)
                {
                    AutoScrollMinSize = targetScroll;
                }

                var widthBefore = ClientSize.Width;
                AdjustFormScrollbars(true);
                if (ClientSize.Width != widthBefore)
                {
                    availW = Math.Max(0, ClientSize.Width - pad.Horizontal);
                    availH = Math.Max(0, ClientSize.Height - pad.Vertical);
                    result = ComputeLayout(availW, availH, applyBounds: true);
                    var finalContentH = result.ContentHeight + pad.Vertical;
                    var finalScroll = finalContentH > ClientSize.Height
                        ? new Size(0, finalContentH)
                        : Size.Empty;
                    if (AutoScrollMinSize != finalScroll)
                    {
                        AutoScrollMinSize = finalScroll;
                        AdjustFormScrollbars(true);
                    }
                }
            }
        }
        finally
        {
            isLayingOut = false;
        }
    }

    private (Size RequiredSize, int ContentHeight) ComputeLayout(int availW, int availH, bool applyBounds)
    {
        var pad = Padding;
        var participants = new List<Control>(Controls.Count);
        foreach (Control child in Controls)
        {
            if (LayoutParticipantHelper.IsVisibleParticipant(this, child))
            {
                participants.Add(child);
            }
        }

        if (participants.Count == 0)
        {
            return (new Size(availW + pad.Horizontal, pad.Vertical), 0);
        }

        var sizes = new Size[participants.Count];
        var totalWeight = 0f;
        var fixedHeight = 0;
        var maxChildW = 0;

        for (var i = 0; i < participants.Count; i++)
        {
            var child = participants[i];
            var m = child.Margin;
            var childAvailW = availW > 0 ? Math.Max(0, availW - m.Horizontal) : 0;
            var weight = fillWeights.TryGetValue(child, out var w) ? w : 0f;
            totalWeight += weight;

            fixedHeight += m.Vertical;
            if (i > 0)
            {
                fixedHeight += Spacing;
            }

            if (weight > 0f && applyBounds && availH > 0)
            {
                continue;
            }

            var stretch = FitChildrenToWidth && child is not (Button or CheckBox or RadioButton) && child is not Label { AutoSize: true };
            var measured = LayoutParticipantHelper.MeasureChild(child, childAvailW, 0, stretch);
            sizes[i] = measured;
            fixedHeight += measured.Height;
            maxChildW = Math.Max(maxChildW, measured.Width + m.Horizontal);
        }

        var totalContentH = fixedHeight;
        if (totalWeight > 0f && applyBounds && availH > 0)
        {
            var remainingH = Math.Max(0, availH - fixedHeight);
            var remainingWeight = totalWeight;
            totalContentH = 0;

            for (var i = 0; i < participants.Count; i++)
            {
                var child = participants[i];
                var m = child.Margin;
                var childAvailW = Math.Max(0, availW - m.Horizontal);
                if (fillWeights.TryGetValue(child, out var weight) && weight > 0f)
                {
                    var share = remainingWeight <= weight + 0.0001f
                        ? remainingH
                        : (int)Math.Round(remainingH * (weight / remainingWeight));
                    share = Math.Max(child.MinimumSize.Height, share);
                    remainingH = Math.Max(0, remainingH - share);
                    remainingWeight = Math.Max(0f, remainingWeight - weight);

                    var measured = LayoutParticipantHelper.MeasureChild(child, childAvailW, share, FitChildrenToWidth);
                    sizes[i] = new Size(measured.Width, share);
                }

                totalContentH += m.Vertical + sizes[i].Height + (i > 0 ? Spacing : 0);
                maxChildW = Math.Max(maxChildW, sizes[i].Width + m.Horizontal);
            }
        }

        if (applyBounds)
        {
            var scrollOffset = AutoScroll ? AutoScrollPosition : Point.Empty;
            var y = pad.Top + scrollOffset.Y;
            var baseX = pad.Left + scrollOffset.X;

            for (var i = 0; i < participants.Count; i++)
            {
                var child = participants[i];
                var m = child.Margin;
                if (i > 0)
                {
                    y += Spacing;
                }

                y += m.Top;
                var childW = sizes[i].Width;
                var childH = sizes[i].Height;
                child.SetBounds(baseX + m.Left, y, childW, childH);
                if (child is BannerPanel && child.Controls.Count == 1)
                {
                    child.PerformLayout();
                }

                y += childH + m.Bottom;
            }
        }

        var requiredW = applyBounds && availW > 0 ? availW + pad.Horizontal : maxChildW + pad.Horizontal;
        return (new Size(requiredW, totalContentH + pad.Vertical), totalContentH);
    }
}

internal sealed class RowPanel : Panel
{
    private readonly Dictionary<Control, float> fillWeights = new();
    private bool isLayingOut;

    public RowPanel()
    {
        DoubleBuffered = true;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Spacing { get; set; } = 6;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Wrap { get; set; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool RightAlign { get; set; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool StretchHeight { get; set; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool VerticalCenter { get; set; } = true;

    public void SetFillWeight(Control child, float weight)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (weight <= 0f)
        {
            fillWeights.Remove(child);
        }
        else
        {
            fillWeights[child] = weight;
        }
    }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        if (e.Control is not null)
        {
            fillWeights.Remove(e.Control);
        }

        base.OnControlRemoved(e);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var pad = Padding;
        var availW = proposedSize.Width > 0 ? Math.Max(0, proposedSize.Width - pad.Horizontal) : 0;
        var availH = proposedSize.Height > 0 ? Math.Max(0, proposedSize.Height - pad.Vertical) : 0;
        return Wrap
            ? ComputeWrapped(availW, applyBounds: false)
            : ComputeSingleRow(availW, availH, applyBounds: false);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        if (isLayingOut)
        {
            return;
        }

        isLayingOut = true;
        try
        {
            var pad = Padding;
            var availW = Math.Max(0, ClientSize.Width - pad.Horizontal);
            var availH = Math.Max(0, ClientSize.Height - pad.Vertical);
            _ = Wrap
                ? ComputeWrapped(availW, applyBounds: true)
                : ComputeSingleRow(availW, availH, applyBounds: true);
        }
        finally
        {
            isLayingOut = false;
        }
    }

    private Size ComputeSingleRow(int availW, int availH, bool applyBounds)
    {
        var pad = Padding;
        var participants = GetParticipants();
        if (participants.Count == 0)
        {
            return new Size(availW + pad.Horizontal, pad.Vertical);
        }

        var sizes = new Size[participants.Count];
        var fixedUsedW = 0;
        var totalWeight = 0f;

        for (var i = 0; i < participants.Count; i++)
        {
            var child = participants[i];
            var m = child.Margin;
            fixedUsedW += m.Horizontal + (i > 0 ? Spacing : 0);

            var weight = fillWeights.TryGetValue(child, out var w) ? w : 0f;
            totalWeight += weight;
            if (weight > 0f && availW > 0)
            {
                continue;
            }

            var measureWidth = child is StackPanel or RowPanel ? 0 : availW;
            sizes[i] = LayoutParticipantHelper.MeasureChild(child, measureWidth, availH, stretchWidth: false);
            fixedUsedW += sizes[i].Width;
        }

        var rowH = StretchHeight && availH > 0 ? availH : 0;
        var totalUsedW = fixedUsedW;
        if (totalWeight > 0f && availW > 0)
        {
            var remW = Math.Max(0, availW - fixedUsedW);
            var remWeight = totalWeight;

            for (var i = 0; i < participants.Count; i++)
            {
                var child = participants[i];
                if (!fillWeights.TryGetValue(child, out var weight) || weight <= 0f)
                {
                    continue;
                }

                var colW = remWeight <= weight + 0.0001f
                    ? remW
                    : (int)Math.Round(remW * (weight / remWeight));
                colW = Math.Max(child.MinimumSize.Width, colW);
                remW = Math.Max(0, remW - colW);
                remWeight = Math.Max(0f, remWeight - weight);

                var measured = LayoutParticipantHelper.MeasureChild(child, colW, availH, stretchWidth: true);
                var h = StretchHeight && availH > 0 ? availH : measured.Height;
                sizes[i] = new Size(colW, h);
                totalUsedW += colW;
            }
        }

        for (var i = 0; i < participants.Count; i++)
        {
            rowH = Math.Max(rowH, sizes[i].Height + participants[i].Margin.Vertical);
        }

        if (applyBounds)
        {
            var startX = pad.Left;
            if (RightAlign && totalWeight == 0f && availW > totalUsedW)
            {
                startX += availW - totalUsedW;
            }

            var x = startX;
            for (var i = 0; i < participants.Count; i++)
            {
                var child = participants[i];
                var m = child.Margin;
                if (i > 0)
                {
                    x += Spacing;
                }

                x += m.Left;
                var w = sizes[i].Width;
                var h = StretchHeight && availH > 0 && child is Panel or GroupBox or ListView or CheckedListBox or DataGridView
                    ? Math.Max(0, rowH - m.Vertical)
                    : sizes[i].Height;
                var y = VerticalCenter && !StretchHeight
                    ? pad.Top + Math.Max(m.Top, (rowH - h) / 2)
                    : pad.Top + m.Top;

                child.SetBounds(x, y, w, h);
                x += w + m.Right;
            }
        }

        var requiredW = applyBounds && availW > 0 ? availW + pad.Horizontal : totalUsedW + pad.Horizontal;
        return new Size(requiredW, rowH + pad.Vertical);
    }

    private Size ComputeWrapped(int availW, bool applyBounds)
    {
        var pad = Padding;
        var participants = GetParticipants();
        if (participants.Count == 0)
        {
            return new Size(availW + pad.Horizontal, pad.Vertical);
        }

        var limitW = availW > 0 ? availW : int.MaxValue;
        var lines = new List<(List<(Control Child, Size Size)> Items, int Height)>();
        var currentLine = new List<(Control Child, Size Size)>();
        var lineX = 0;
        var lineH = 0;
        var maxLineW = 0;

        foreach (var child in participants)
        {
            var m = child.Margin;
            var maxChildW = availW > 0 ? Math.Max(40, availW - m.Horizontal) : 0;
            var measured = LayoutParticipantHelper.MeasureChild(child, maxChildW, 0, stretchWidth: false);
            var itemW = m.Horizontal + measured.Width;
            var gap = currentLine.Count > 0 ? Spacing : 0;

            if (currentLine.Count > 0 && lineX + gap + itemW > limitW)
            {
                lines.Add((currentLine, lineH));
                maxLineW = Math.Max(maxLineW, lineX);
                currentLine = new List<(Control Child, Size Size)>();
                lineX = 0;
                lineH = 0;
                gap = 0;
            }

            lineX += gap + itemW;
            lineH = Math.Max(lineH, m.Vertical + measured.Height);
            currentLine.Add((child, measured));
        }

        if (currentLine.Count > 0)
        {
            lines.Add((currentLine, lineH));
            maxLineW = Math.Max(maxLineW, lineX);
        }

        var y = pad.Top;
        var totalH = 0;
        for (var l = 0; l < lines.Count; l++)
        {
            var line = lines[l];
            if (l > 0)
            {
                y += Spacing;
                totalH += Spacing;
            }

            if (applyBounds)
            {
                var x = pad.Left;
                for (var i = 0; i < line.Items.Count; i++)
                {
                    var (child, sz) = line.Items[i];
                    var m = child.Margin;
                    if (i > 0)
                    {
                        x += Spacing;
                    }

                    x += m.Left;
                    var itemY = VerticalCenter
                        ? y + Math.Max(m.Top, (line.Height - sz.Height) / 2)
                        : y + m.Top;
                    child.SetBounds(x, itemY, sz.Width, sz.Height);
                    x += sz.Width + m.Right;
                }
            }

            y += line.Height;
            totalH += line.Height;
        }

        return new Size((availW > 0 ? availW : maxLineW) + pad.Horizontal, totalH + pad.Vertical);
    }

    private List<Control> GetParticipants()
    {
        var participants = new List<Control>(Controls.Count);
        foreach (Control child in Controls)
        {
            if (LayoutParticipantHelper.IsVisibleParticipant(this, child))
            {
                participants.Add(child);
            }
        }

        return participants;
    }
}

internal sealed class SectionGroupBox : GroupBox
{
    private bool isLayingOut;

    public SectionGroupBox()
    {
        DoubleBuffered = true;
        ForeColor = SystemColors.ControlText;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var rect = ClientRectangle;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        using (var backBrush = new SolidBrush(BackColor))
        {
            e.Graphics.FillRectangle(backBrush, rect);
        }

        const TextFormatFlags captionFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.Left | TextFormatFlags.Top;
        var textSize = string.IsNullOrEmpty(Text)
            ? new Size(0, Math.Max(Font.Height, TextRenderer.MeasureText(e.Graphics, "Ag", Font, Size.Empty, captionFlags).Height))
            : TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(Math.Max(20, rect.Width - 16), int.MaxValue), captionFlags);

        var borderTop = Math.Max(4, textSize.Height / 2);
        var borderColor = BackColor.GetBrightness() < 0.5f
            ? ControlPaint.Light(BackColor, 0.30f)
            : ControlPaint.Dark(BackColor, 0.08f);

        using (var pen = new Pen(borderColor))
        {
            e.Graphics.DrawRectangle(pen, 0, borderTop, rect.Width - 1, Math.Max(0, rect.Height - borderTop - 1));
        }

        if (!string.IsNullOrEmpty(Text))
        {
            var textRect = new Rectangle(8, 0, Math.Min(textSize.Width + 6, Math.Max(0, rect.Width - 16)), textSize.Height + 2);
            using (var captionBg = new SolidBrush(BackColor))
            {
                e.Graphics.FillRectangle(captionBg, textRect);
            }

            TextRenderer.DrawText(
                e.Graphics,
                Text,
                Font,
                textRect,
                ForeColor,
                BackColor,
                captionFlags | TextFormatFlags.EndEllipsis);
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var captionH = Math.Max(Font.Height, TextRenderer.MeasureText("Ag", Font).Height);
        var pad = Padding;
        var chromeW = pad.Horizontal + 10;
        var chromeH = captionH + pad.Vertical + 10;
        var innerAvailW = proposedSize.Width > 0 ? Math.Max(0, proposedSize.Width - chromeW) : 0;

        var innerMaxW = 0;
        var innerTotalH = 0;
        foreach (Control child in Controls)
        {
            if (!LayoutParticipantHelper.IsVisibleParticipant(this, child))
            {
                continue;
            }

            var pref = child.GetPreferredSize(new Size(innerAvailW, 0));
            innerMaxW = Math.Max(innerMaxW, pref.Width + child.Margin.Horizontal);
            innerTotalH += pref.Height + child.Margin.Vertical;
        }

        var w = proposedSize.Width > 0 ? proposedSize.Width : innerMaxW + chromeW;
        return new Size(Math.Max(MinimumSize.Width, w), Math.Max(MinimumSize.Height, innerTotalH + chromeH));
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        if (isLayingOut)
        {
            return;
        }

        isLayingOut = true;
        try
        {
            var r = DisplayRectangle;
            foreach (Control child in Controls)
            {
                if (!LayoutParticipantHelper.IsVisibleParticipant(this, child))
                {
                    continue;
                }

                var m = child.Margin;
                child.SetBounds(
                    r.X + m.Left,
                    r.Y + m.Top,
                    Math.Max(0, r.Width - m.Horizontal),
                    Math.Max(0, r.Height - m.Vertical));
            }
        }
        finally
        {
            isLayingOut = false;
        }
    }
}
