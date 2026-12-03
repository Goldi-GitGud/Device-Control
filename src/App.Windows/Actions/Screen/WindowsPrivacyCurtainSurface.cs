using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui.Theme;
using Microsoft.Win32;

namespace DeviceControl.App.Windows.Actions.Screen;

public sealed class WindowsPrivacyCurtainSurface : IPrivacyCurtainSurface
{
    private const int WsExTopMost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private static readonly IntPtr HwndTopMost = new(-1);
    private static readonly Color DefaultCurtainBackColor = Color.FromArgb(10, 12, 16);

    private readonly Action<string> diagnostics;
    private readonly Func<PrivacyCurtainVisualOptions> visualOptionsProvider;
    private readonly object lifecycleGate = new();
    private readonly List<CurtainOverlayForm> overlayForms = new();

    private CurtainHudForm? hudForm;
    private Control? marshaller;
    private Thread? uiThread;
    private volatile string? lastImageWarning;
    private volatile bool active;
    private bool displayHooked;
    private int disposed;

    public WindowsPrivacyCurtainSurface(
        Action<string>? diagnostics = null,
        Func<PrivacyCurtainVisualOptions>? visualOptionsProvider = null)
    {
        this.diagnostics = diagnostics ?? (_ => { });
        this.visualOptionsProvider = visualOptionsProvider
            ?? (static () => PrivacyCurtainVisualOptions.LoadFromThemePath(AppPaths.DefaultThemePath));
    }

    public bool IsActive => active;

    public string? LastImageWarning => lastImageWarning;

    public event Action<bool>? ActiveChanged;

    public int ShowCurtain()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        EnsureUiThread();

        var count = 0;
        var currentMarshaller = marshaller;
        if (currentMarshaller is null)
        {
            return 0;
        }

        if (currentMarshaller.InvokeRequired)
        {
            currentMarshaller.Invoke((MethodInvoker)(() => count = ShowOnUiThread()));
        }
        else
        {
            count = ShowOnUiThread();
        }

        return count;
    }

    public void HideCurtain()
    {
        Control? currentMarshaller;
        lock (lifecycleGate)
        {
            if (!active && overlayForms.Count == 0 && hudForm is null)
            {
                return;
            }

            currentMarshaller = marshaller;
        }

        if (currentMarshaller is null || currentMarshaller.IsDisposed || !currentMarshaller.IsHandleCreated)
        {
            SetActiveState(false);
            return;
        }

        try
        {
            if (currentMarshaller.InvokeRequired)
            {
                currentMarshaller.Invoke((MethodInvoker)HideOnUiThread);
            }
            else
            {
                HideOnUiThread();
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            SetActiveState(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        Control? currentMarshaller;
        Thread? thread;
        lock (lifecycleGate)
        {
            currentMarshaller = marshaller;
            thread = uiThread;
            marshaller = null;
            uiThread = null;
        }

        if (currentMarshaller is not null && !currentMarshaller.IsDisposed && currentMarshaller.IsHandleCreated)
        {
            try
            {
                currentMarshaller.Invoke((MethodInvoker)(() =>
                {
                    HideOnUiThread();
                    currentMarshaller.Dispose();
                    Application.ExitThread();
                }));
            }
            catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
            {
                SetActiveState(false);
            }
        }
        else
        {
            SetActiveState(false);
        }

        if (thread is not null && thread.IsAlive && !ReferenceEquals(Thread.CurrentThread, thread))
        {
            thread.Join(TimeSpan.FromSeconds(3));
        }
    }

    private void EnsureUiThread()
    {
        lock (lifecycleGate)
        {
            if (uiThread is not null && marshaller is not null)
            {
                return;
            }

            using var ready = new ManualResetEventSlim(false);
            Control? createdMarshaller = null;
            Exception? startupError = null;

            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                }
                catch (InvalidOperationException)
                {
                    // HighDpiMode may already be set in tests or host processes.
                }

                try
                {
                    createdMarshaller = new Control();
                    _ = createdMarshaller.Handle;
                }
                catch (Exception exception)
                {
                    startupError = exception;
                    ready.Set();
                    return;
                }

                ready.Set();
                Application.Run();
            })
            {
                IsBackground = true,
                Name = "DeviceControl.PrivacyCurtainUi",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            if (startupError is not null || createdMarshaller is null)
            {
                throw new InvalidOperationException(
                    "Could not initialize Privacy Curtain STA window thread.",
                    startupError);
            }

            marshaller = createdMarshaller;
            uiThread = thread;
        }
    }

    internal static System.Windows.Forms.Screen[] SelectTargetScreens(
        System.Windows.Forms.Screen[] allScreens,
        System.Windows.Forms.Screen? primaryScreen,
        CurtainMonitorScope scope)
    {
        ArgumentNullException.ThrowIfNull(allScreens);

        if (allScreens.Length == 0)
        {
            return Array.Empty<System.Windows.Forms.Screen>();
        }

        if (scope == CurtainMonitorScope.PrimaryOnly)
        {
            return [primaryScreen ?? allScreens[0]];
        }

        return allScreens;
    }

    private int ShowOnUiThread()
    {
        lastImageWarning = null;
        var allScreens = System.Windows.Forms.Screen.AllScreens;
        var visualOptions = ReadVisualOptionsSafe();
        var screens = SelectTargetScreens(
            allScreens,
            System.Windows.Forms.Screen.PrimaryScreen,
            visualOptions.MonitorScope);
        if (screens.Length == 0)
        {
            CloseOverlaysOnUiThread();
            UnhookDisplayEvents();
            SetActiveState(false);
            return 0;
        }

        CloseOverlaysOnUiThread();
        HookDisplayEvents();

        var loadResult = PrivacyCurtainImageLoader.TryLoad(visualOptions.ImagePath, diagnostics);
        if (loadResult.ErrorMessage is not null)
        {
            lastImageWarning = loadResult.ErrorMessage;
            diagnostics($"privacy curtain using black fallback: {loadResult.ErrorMessage}");
        }

        foreach (var screen in screens)
        {
            CurtainImageInstance? imageInstance = null;
            if (loadResult.Data is not null)
            {
                try
                {
                    imageInstance = loadResult.Data.CreateIndependentInstance();
                }
                catch (Exception exception)
                {
                    lastImageWarning ??=
                        $"Privacy Curtain image could not be displayed ({exception.Message}). Fell back to black screen.";
                    diagnostics($"privacy curtain monitor image fallback to black ({exception.GetType().Name}: {exception.Message})");
                    imageInstance = null;
                }
            }

            CurtainOverlayForm? form = null;
            try
            {
                form = new CurtainOverlayForm(imageInstance, visualOptions.ScaleMode);
                imageInstance = null;
                form.Bounds = screen.Bounds;
                _ = form.Handle;
                form.Show();
                _ = SetWindowPos(
                    form.Handle,
                    HwndTopMost,
                    screen.Bounds.X,
                    screen.Bounds.Y,
                    screen.Bounds.Width,
                    screen.Bounds.Height,
                    SwpNoActivate | SwpShowWindow | SwpNoOwnerZOrder);
                overlayForms.Add(form);
                form = null;
            }
            finally
            {
                imageInstance?.Dispose();
                if (form is not null)
                {
                    form.AllowClosing();
                    form.Dispose();
                }
            }
        }

        ShowHudIfCaptureExcluded(screens, lastImageWarning);
        SetActiveState(true);
        return overlayForms.Count;
    }

    private void ShowHudIfCaptureExcluded(System.Windows.Forms.Screen[] screens, string? imageWarning)
    {
        var targetScreen = System.Windows.Forms.Screen.PrimaryScreen ?? screens[0];
        var bounds = targetScreen.Bounds;
        var hud = new CurtainHudForm(HideCurtain, imageWarning, bounds.Width);
        var x = bounds.X + Math.Max(0, (bounds.Width - hud.Width) / 2);
        var y = bounds.Y + 24;
        hud.Location = new Point(x, y);

        _ = hud.Handle;
        if (!SetWindowDisplayAffinity(hud.Handle, WdaExcludeFromCapture))
        {
            var error = Marshal.GetLastWin32Error();
            diagnostics($"privacy curtain HUD suppressed (SetWindowDisplayAffinity failed: {error})");
            hud.AllowClosing();
            hud.Dispose();
            return;
        }

        hud.Show();
        _ = SetWindowPos(
            hud.Handle,
            HwndTopMost,
            x,
            y,
            hud.Width,
            hud.Height,
            SwpNoActivate | SwpShowWindow | SwpNoOwnerZOrder);
        hudForm = hud;
    }

    private void HideOnUiThread()
    {
        lastImageWarning = null;
        UnhookDisplayEvents();
        CloseOverlaysOnUiThread();
        SetActiveState(false);
    }

    private void CloseOverlaysOnUiThread()
    {
        if (hudForm is not null)
        {
            try
            {
                hudForm.AllowClosing();
                hudForm.Close();
                hudForm.Dispose();
            }
            catch (Exception)
            {
            }

            hudForm = null;
        }

        foreach (var form in overlayForms)
        {
            try
            {
                form.AllowClosing();
                form.Close();
                form.Dispose();
            }
            catch (Exception)
            {
            }
        }

        overlayForms.Clear();
    }

    private void HookDisplayEvents()
    {
        if (displayHooked)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        displayHooked = true;
    }

    private void UnhookDisplayEvents()
    {
        if (!displayHooked)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        displayHooked = false;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        var currentMarshaller = marshaller;
        if (!active || currentMarshaller is null || currentMarshaller.IsDisposed || !currentMarshaller.IsHandleCreated)
        {
            return;
        }

        try
        {
            currentMarshaller.BeginInvoke((MethodInvoker)(() =>
            {
                if (active && Volatile.Read(ref disposed) == 0)
                {
                    _ = ShowOnUiThread();
                }
            }));
        }
        catch (Exception)
        {
        }
    }

    private void SetActiveState(bool next)
    {
        if (active == next)
        {
            return;
        }

        active = next;
        ActiveChanged?.Invoke(next);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    private PrivacyCurtainVisualOptions ReadVisualOptionsSafe()
    {
        try
        {
            return visualOptionsProvider() ?? PrivacyCurtainVisualOptions.DefaultBlack;
        }
        catch (Exception exception)
        {
            diagnostics($"privacy curtain visual options read failed; using black fallback ({exception.GetType().Name}: {exception.Message})");
            return PrivacyCurtainVisualOptions.DefaultBlack;
        }
    }

    private sealed class CurtainOverlayForm : Form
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
            BackColor = DefaultCurtainBackColor;
            this.imageInstance = imageInstance;

            if (imageInstance is not null)
            {
                pictureBox = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    BackColor = DefaultCurtainBackColor,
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
                cp.ExStyle |= WsExTopMost | WsExToolWindow | WsExNoActivate;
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

    private sealed class CurtainHudForm : Form
    {
        private readonly Font messageFont;
        private readonly Label messageLabel;
        private readonly Color borderColor;
        private bool allowClose;

        public CurtainHudForm(Action onRestoreRequested, string? imageWarning, int screenWidth)
        {
            var hasWarning = !string.IsNullOrWhiteSpace(imageWarning);
            borderColor = hasWarning ? Color.FromArgb(245, 158, 11) : Color.FromArgb(20, 184, 166);
            var hudText = hasWarning
                ? "Privacy Curtain active (custom image failed \u2014 using black screen) \u2014 press hotkey or double-click to restore"
                : "Privacy Curtain active \u2014 press hotkey (or double-click here) to restore";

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

            DoubleClick += (_, _) => onRestoreRequested();
            messageLabel.DoubleClick += (_, _) => onRestoreRequested();
            Controls.Add(messageLabel);
        }

        internal void AllowClosing() => allowClose = true;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExTopMost | WsExToolWindow | WsExNoActivate;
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
}
