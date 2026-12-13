using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Actions.Screen.Graphics;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui.Theme;
using Microsoft.Win32;

namespace DeviceControl.App.Windows.Actions.Screen;

internal sealed class CurtainOverlayForm : Form
{
    private readonly PictureBox? pictureBox;
    private CurtainImageInstance? imageInstance;
    private bool allowClose;

    public CurtainOverlayForm(CurtainImageInstance? imageInstance, CurtainImageScaleMode scaleMode)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = WindowsPrivacyCurtainSurface.DefaultCurtainBackColor;
        this.imageInstance = imageInstance;

        if (imageInstance is not null)
        {
            pictureBox = new PictureBox
            {
                Dock = DockStyle.Fill,
                BackColor = WindowsPrivacyCurtainSurface.DefaultCurtainBackColor,
                TabStop = false,
                SizeMode = MapScaleMode(scaleMode),
                Image = imageInstance.Image,
            };
            Controls.Add(pictureBox);
        }
    }

    internal void AllowClosing() => allowClose = true;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WindowsPrivacyCurtainSurface.WsExTopMost
                | WindowsPrivacyCurtainSurface.WsExToolWindow
                | WindowsPrivacyCurtainSurface.WsExNoActivate;
            return cp;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Detach from PictureBox first so WinForms stops ImageAnimator before Image/stream disposal.
            if (pictureBox is not null)
            {
                pictureBox.Image = null;
            }

            imageInstance?.Dispose();
            imageInstance = null;
        }

        base.Dispose(disposing);
    }

    private static PictureBoxSizeMode MapScaleMode(CurtainImageScaleMode scaleMode) =>
        scaleMode switch
        {
            CurtainImageScaleMode.Stretch => PictureBoxSizeMode.StretchImage,
            CurtainImageScaleMode.Center => PictureBoxSizeMode.CenterImage,
            _ => PictureBoxSizeMode.Zoom,
        };
}

internal sealed class VideoCurtainOverlayForm : Form
{
    private readonly Action renderCallback;
    private D3D11SwapChainPresenter? presenter;
    private bool allowClose;

    public VideoCurtainOverlayForm(Action renderCallback)
    {
        this.renderCallback = renderCallback ?? throw new ArgumentNullException(nameof(renderCallback));
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = WindowsPrivacyCurtainSurface.DefaultCurtainBackColor;
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    internal D3D11SwapChainPresenter? Presenter => presenter;

    internal void InitializePresenter(D3D11GraphicsDevice graphicsDevice)
    {
        presenter = D3D11SwapChainPresenter.Create(
            graphicsDevice,
            Handle,
            Math.Max(1, ClientSize.Width),
            Math.Max(1, ClientSize.Height));
        _ = presenter.PresentBlack();
    }

    internal void PresentBlack()
    {
        _ = presenter?.PresentBlack();
    }

    internal void AllowClosing() => allowClose = true;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WindowsPrivacyCurtainSurface.WsExTopMost
                | WindowsPrivacyCurtainSurface.WsExToolWindow
                | WindowsPrivacyCurtainSurface.WsExNoActivate;
            return cp;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (presenter is not null && ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            _ = presenter.Resize(ClientSize.Width, ClientSize.Height);
            renderCallback();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        renderCallback();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            presenter?.Dispose();
            presenter = null;
        }

        base.Dispose(disposing);
    }
}

internal sealed class CurtainHudForm : Form
{
    private readonly int screenWidth;
    private readonly Font messageFont;
    private readonly Label messageLabel;
    private Color borderColor;
    private bool allowClose;

    public CurtainHudForm(
        Action onRestoreRequested,
        string? mediaWarning,
        bool isVideoWarning,
        int screenWidth)
    {
        this.screenWidth = screenWidth;
        var hasWarning = !string.IsNullOrWhiteSpace(mediaWarning);
        borderColor = hasWarning ? Color.FromArgb(245, 158, 11) : Color.FromArgb(20, 184, 166);
        var hudText = FormatHudText(hasWarning, isVideoWarning);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(20, 24, 30);

        var dpiScale = Math.Max(1F, DeviceDpi / 96F);
        Padding = new Padding(
            (int)Math.Round(14 * dpiScale),
            (int)Math.Round(8 * dpiScale),
            (int)Math.Round(14 * dpiScale),
            (int)Math.Round(8 * dpiScale));
        AutoSize = false;
        Cursor = Cursors.Hand;

        messageFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
        messageLabel = new Label
        {
            Text = hudText,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoEllipsis = true,
            ForeColor = Color.FromArgb(226, 232, 240),
            BackColor = Color.Transparent,
            Font = messageFont,
            Cursor = Cursors.Hand,
        };

        UpdateLayoutForText(hudText);

        DoubleClick += (_, _) => onRestoreRequested();
        messageLabel.DoubleClick += (_, _) => onRestoreRequested();
        Controls.Add(messageLabel);
    }

    internal void UpdateWarning(string? warning, bool isVideoWarning)
    {
        var hasWarning = !string.IsNullOrWhiteSpace(warning);
        borderColor = hasWarning ? Color.FromArgb(245, 158, 11) : Color.FromArgb(20, 184, 166);
        var nextText = FormatHudText(hasWarning, isVideoWarning);
        messageLabel.Text = nextText;
        UpdateLayoutForText(nextText);
        Invalidate();
    }

    private static string FormatHudText(bool hasWarning, bool isVideoWarning)
    {
        if (!hasWarning)
        {
            return "Privacy Curtain active \u2014 press hotkey (or double-click here) to restore";
        }

        return isVideoWarning
            ? "Privacy Curtain active (custom video failed \u2014 using black screen) \u2014 press hotkey or double-click to restore"
            : "Privacy Curtain active (custom image failed \u2014 using black screen) \u2014 press hotkey or double-click to restore";
    }

    private void UpdateLayoutForText(string hudText)
    {
        var dpiScale = Math.Max(1F, DeviceDpi / 96F);
        var measured = TextRenderer.MeasureText(
            hudText,
            messageFont,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var maxWidth = Math.Max(320, screenWidth - (int)Math.Round(48 * dpiScale));
        var minWidth = Math.Min(maxWidth, (int)Math.Round(360 * dpiScale));
        var desiredWidth = Math.Clamp(measured.Width + Padding.Horizontal + 12, minWidth, maxWidth);
        var desiredHeight = Math.Max((int)Math.Round(36 * dpiScale), measured.Height + Padding.Vertical + 4);
        Size = new Size(desiredWidth, desiredHeight);
    }

    internal void AllowClosing() => allowClose = true;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WindowsPrivacyCurtainSurface.WsExTopMost
                | WindowsPrivacyCurtainSurface.WsExToolWindow
                | WindowsPrivacyCurtainSurface.WsExNoActivate;
            return cp;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        using var pen = new Pen(borderColor, 1.5F);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            messageFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
