using System.Drawing.Imaging;
using DeviceControl.App.Windows.Ui.Theme;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal sealed unsafe class ShareMirrorForm : Form
{
    private static readonly EventHandler NoOpAnimateHandler = static (_, _) => { };

    private readonly Action<string> diagnostics;
    private readonly Action onToggleCurtainRequested;
    private readonly Action<string?> onMonitorSelected;
    private readonly ContextMenuStrip contextMenu;
    private readonly ToolStripMenuItem toggleCurtainItem;
    private readonly ToolStripMenuItem selectMonitorItem;

    private D3D11GraphicsDevice? graphicsDevice;
    private D3D11SwapChainPresenter? presenter;
    private WgcMonitorCapture? monitorCapture;
    private VideoCurtainPlayer? curtainVideoPlayer;
    private CurtainImageInstance? curtainImageInstance;
    private Bitmap? curtainStagingBitmap;
    private System.Windows.Forms.Timer? gifTimer;
    private nint curtainImageTexture;
    private nint curtainImageSrv;
    private int curtainImageWidth;
    private int curtainImageHeight;
    private PrivacyCurtainVisualOptions activeVisualOptions = PrivacyCurtainVisualOptions.DefaultBlack;
    private bool curtainActive;
    private string? activeMonitorDeviceName;
    private string? activeMonitorFriendlyName;
    private int captureFramePending;
    private int videoFramePending;
    private int curtainSessionToken;
    private int captureSessionToken;
    private int disposed;

    internal ShareMirrorForm(
        string? initialMonitorDeviceName,
        Action<string> diagnostics,
        Action onToggleCurtainRequested,
        Action<string?> onMonitorSelected)
    {
        this.diagnostics = diagnostics ?? (_ => { });
        this.onToggleCurtainRequested = onToggleCurtainRequested ?? throw new ArgumentNullException(nameof(onToggleCurtainRequested));
        this.onMonitorSelected = onMonitorSelected ?? throw new ArgumentNullException(nameof(onMonitorSelected));
        activeMonitorDeviceName = initialMonitorDeviceName;

        // Share Mirror must NEVER call SetWindowDisplayAffinity(..., WDA_EXCLUDEFROMCAPTURE);
        // callers screen-share this window directly in Discord/Zoom/Teams/Meet.
        Text = "Device Control \u2014 Share Mirror";
        AccessibleName = "Share Mirror window";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(960, 540);
        MinimumSize = new Size(320, 180);
        BackColor = Color.FromArgb(10, 12, 16);
        ShowInTaskbar = true;
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

        contextMenu = new ContextMenuStrip();
        toggleCurtainItem = new ToolStripMenuItem("Activate Privacy Curtain", null, (_, _) => this.onToggleCurtainRequested());
        selectMonitorItem = new ToolStripMenuItem("Select Monitor");
        var closeMirrorItem = new ToolStripMenuItem("Close Share Mirror", null, (_, _) => Close());
        contextMenu.Items.AddRange(new ToolStripItem[]
        {
            toggleCurtainItem,
            selectMonitorItem,
            new ToolStripSeparator(),
            closeMirrorItem,
        });
        contextMenu.Opening += OnContextMenuOpening;
        ContextMenuStrip = contextMenu;
    }

    internal event Action? MirrorClosed;

    internal string? ActiveMonitorDeviceName => activeMonitorDeviceName;

    internal string? LastCurtainWarning { get; private set; }

    internal bool IsCurtainActive => curtainActive;

    internal void InitializeGraphicsAndCapture()
    {
        _ = Handle;
        graphicsDevice ??= D3D11GraphicsDevice.Create();
        presenter ??= D3D11SwapChainPresenter.Create(
            graphicsDevice,
            Handle,
            Math.Max(1, ClientSize.Width),
            Math.Max(1, ClientSize.Height));
        _ = presenter.PresentBlack();

        StartCaptureForMonitor(activeMonitorDeviceName);
    }

    internal void SwitchMonitor(string? monitorDeviceName)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        activeMonitorDeviceName = monitorDeviceName;
        StartCaptureForMonitor(monitorDeviceName);
        RenderCurrentFrame();
    }

    internal void SetCurtainActive(bool active, PrivacyCurtainVisualOptions options)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        LastCurtainWarning = null;
        activeVisualOptions = options ?? PrivacyCurtainVisualOptions.DefaultBlack;
        curtainActive = active;
        _ = Interlocked.Increment(ref curtainSessionToken);
        Interlocked.Exchange(ref videoFramePending, 0);

        ClearCurtainMediaResources();
        UpdateWindowTitle();

        if (!active)
        {
            RenderCurrentFrame();
            return;
        }

        if (graphicsDevice is null)
        {
            return;
        }

        if (PrivacyCurtainImageLoader.IsSupportedVideoExtension(activeVisualOptions.ImagePath))
        {
            var validation = PrivacyCurtainImageLoader.TryValidateVideo(activeVisualOptions.ImagePath, diagnostics);
            if (validation.IsValid)
            {
                try
                {
                    var token = Volatile.Read(ref curtainSessionToken);
                    var player = new VideoCurtainPlayer(
                        graphicsDevice,
                        validation.NormalizedPath!,
                        activeVisualOptions.PlayVideoAudio,
                        diagnostics);
                    player.FrameAvailable += () => DispatchVideoFrame(token);
                    player.PlaybackFailed += msg => DispatchVideoFailure(token, msg);
                    curtainVideoPlayer = player;
                    RenderCurrentFrame();
                    return;
                }
                catch (Exception ex)
                {
                    LastCurtainWarning = $"Could not play Privacy Curtain video: {ex.Message}";
                    diagnostics($"share mirror video curtain fallback to black ({ex.GetType().Name}: {ex.Message})");
                }
            }
            else if (validation.ErrorMessage is not null)
            {
                LastCurtainWarning = validation.ErrorMessage;
            }

            RenderCurrentFrame();
            return;
        }

        var loadResult = PrivacyCurtainImageLoader.TryLoad(activeVisualOptions.ImagePath, diagnostics);
        if (loadResult.ErrorMessage is not null)
        {
            LastCurtainWarning = loadResult.ErrorMessage;
        }

        if (loadResult.Data is not null)
        {
            try
            {
                curtainImageInstance = loadResult.Data.CreateIndependentInstance();
                curtainStagingBitmap = CreateStagingBitmap(curtainImageInstance.Image);
                lock (graphicsDevice.RenderLock)
                {
                    curtainImageTexture = graphicsDevice.CreateTextureFromBitmap(curtainStagingBitmap, out curtainImageSrv);
                    curtainImageWidth = curtainStagingBitmap.Width;
                    curtainImageHeight = curtainStagingBitmap.Height;
                }

                if (loadResult.Data.IsAnimated && ImageAnimator.CanAnimate(curtainImageInstance.Image))
                {
                    ImageAnimator.Animate(curtainImageInstance.Image, NoOpAnimateHandler);
                    gifTimer = new System.Windows.Forms.Timer { Interval = 33 };
                    gifTimer.Tick += OnGifTimerTick;
                    gifTimer.Start();
                }
            }
            catch (Exception ex)
            {
                LastCurtainWarning ??= $"Privacy Curtain image could not be displayed ({ex.Message}). Fell back to black screen.";
                ClearCurtainMediaResources();
            }
        }

        RenderCurrentFrame();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (presenter is not null && ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            _ = presenter.Resize(ClientSize.Width, ClientSize.Height);
            RenderCurrentFrame();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        RenderCurrentFrame();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        MirrorClosed?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0 && disposing)
        {
            contextMenu.Opening -= OnContextMenuOpening;
            ClearCurtainMediaResources();
            StopMonitorCapture();

            presenter?.Dispose();
            presenter = null;

            graphicsDevice?.Dispose();
            graphicsDevice = null;

            contextMenu.Dispose();
        }

        base.Dispose(disposing);
    }

    private void StartCaptureForMonitor(string? monitorDeviceName)
    {
        var token = unchecked(++captureSessionToken);
        Interlocked.Exchange(ref captureFramePending, 0);
        StopMonitorCapture();

        var monitors = MonitorEnumerator.Enumerate();
        var chosen = MonitorEnumerator.ResolveMonitor(monitors, monitorDeviceName);
        if (chosen is null || graphicsDevice is null)
        {
            activeMonitorFriendlyName = null;
            UpdateWindowTitle();
            return;
        }

        activeMonitorDeviceName = chosen.DeviceName;
        activeMonitorFriendlyName = chosen.FriendlyName;
        UpdateWindowTitle();

        try
        {
            var capture = new WgcMonitorCapture(graphicsDevice, chosen.HMonitor, diagnostics);
            capture.FrameAvailable += () => DispatchCaptureFrame(token);
            capture.CaptureClosed += () => DispatchCaptureClosed(token);
            monitorCapture = capture;
        }
        catch (Exception ex)
        {
            diagnostics($"share mirror capture unavailable ({ex.GetType().Name}: {ex.Message})");
            StopMonitorCapture();
        }
    }

    private void StopMonitorCapture()
    {
        if (monitorCapture is not null)
        {
            try
            {
                monitorCapture.Dispose();
            }
            catch (Exception)
            {
            }

            monitorCapture = null;
        }
    }

    private void DispatchCaptureFrame(int token)
    {
        if (curtainActive || Volatile.Read(ref disposed) != 0 || Interlocked.Exchange(ref captureFramePending, 1) != 0)
        {
            return;
        }

        try
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke((MethodInvoker)(() =>
                {
                    Interlocked.Exchange(ref captureFramePending, 0);
                    if (Volatile.Read(ref disposed) != 0 || token != Volatile.Read(ref captureSessionToken) || curtainActive)
                    {
                        return;
                    }

                    RenderCurrentFrame();
                }));
            }
            else
            {
                Interlocked.Exchange(ref captureFramePending, 0);
            }
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref captureFramePending, 0);
        }
    }

    private void DispatchCaptureClosed(int token)
    {
        try
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke((MethodInvoker)(() =>
                {
                    if (Volatile.Read(ref disposed) == 0 && token == Volatile.Read(ref captureSessionToken))
                    {
                        StartCaptureForMonitor(activeMonitorDeviceName);
                        RenderCurrentFrame();
                    }
                }));
            }
        }
        catch (Exception)
        {
        }
    }

    private void DispatchVideoFrame(int token)
    {
        if (!curtainActive || Volatile.Read(ref disposed) != 0 || Interlocked.Exchange(ref videoFramePending, 1) != 0)
        {
            return;
        }

        try
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke((MethodInvoker)(() =>
                {
                    Interlocked.Exchange(ref videoFramePending, 0);
                    if (Volatile.Read(ref disposed) != 0 || token != Volatile.Read(ref curtainSessionToken) || !curtainActive)
                    {
                        return;
                    }

                    RenderCurrentFrame();
                }));
            }
            else
            {
                Interlocked.Exchange(ref videoFramePending, 0);
            }
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref videoFramePending, 0);
        }
    }

    private void DispatchVideoFailure(int token, string message)
    {
        try
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke((MethodInvoker)(() =>
                {
                    if (Volatile.Read(ref disposed) != 0 || token != Volatile.Read(ref curtainSessionToken))
                    {
                        return;
                    }

                    LastCurtainWarning = message;
                    ClearCurtainMediaResources();
                    RenderCurrentFrame();
                }));
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnGifTimerTick(object? sender, EventArgs e)
    {
        if (!curtainActive
            || Volatile.Read(ref disposed) != 0
            || curtainImageInstance is null
            || curtainStagingBitmap is null
            || curtainImageTexture == 0
            || graphicsDevice is null)
        {
            return;
        }

        try
        {
            ImageAnimator.UpdateFrames(curtainImageInstance.Image);
            using (var g = System.Drawing.Graphics.FromImage(curtainStagingBitmap))
            {
                g.Clear(Color.Black);
                g.DrawImage(curtainImageInstance.Image, 0, 0, curtainStagingBitmap.Width, curtainStagingBitmap.Height);
            }

            graphicsDevice.UpdateTextureFromBitmap(curtainImageTexture, curtainStagingBitmap);
            RenderCurrentFrame();
        }
        catch (Exception)
        {
        }
    }

    private void RenderCurrentFrame()
    {
        if (Volatile.Read(ref disposed) != 0 || presenter is null || graphicsDevice is null || graphicsDevice.IsDisposed)
        {
            return;
        }

        if (curtainActive)
        {
            if (curtainVideoPlayer is not null)
            {
                _ = curtainVideoPlayer.PresentTo(presenter, activeVisualOptions.ScaleMode);
                return;
            }

            if (curtainImageSrv != 0 && curtainImageWidth > 0 && curtainImageHeight > 0)
            {
                _ = presenter.PresentTexture(
                    curtainImageSrv,
                    curtainImageWidth,
                    curtainImageHeight,
                    activeVisualOptions.ScaleMode);
                return;
            }

            _ = presenter.PresentBlack();
            return;
        }

        if (monitorCapture is not null)
        {
            _ = monitorCapture.PresentTo(presenter, CurtainImageScaleMode.Fit);
            return;
        }

        _ = presenter.PresentBlack();
    }

    private void ClearCurtainMediaResources()
    {
        if (gifTimer is not null)
        {
            gifTimer.Stop();
            gifTimer.Tick -= OnGifTimerTick;
            gifTimer.Dispose();
            gifTimer = null;
        }

        if (curtainVideoPlayer is not null)
        {
            try
            {
                curtainVideoPlayer.Dispose();
            }
            catch (Exception)
            {
            }

            curtainVideoPlayer = null;
        }

        if (graphicsDevice is not null && !graphicsDevice.IsDisposed)
        {
            lock (graphicsDevice.RenderLock)
            {
                D3D11Native.SafeRelease(ref curtainImageSrv);
                D3D11Native.SafeRelease(ref curtainImageTexture);
            }
        }
        else
        {
            curtainImageSrv = 0;
            curtainImageTexture = 0;
        }

        curtainImageWidth = 0;
        curtainImageHeight = 0;

        curtainStagingBitmap?.Dispose();
        curtainStagingBitmap = null;

        if (curtainImageInstance is not null)
        {
            try
            {
                ImageAnimator.StopAnimate(curtainImageInstance.Image, NoOpAnimateHandler);
            }
            catch (Exception)
            {
            }

            curtainImageInstance.Dispose();
            curtainImageInstance = null;
        }
    }

    private static Bitmap CreateStagingBitmap(Image source)
    {
        var width = Math.Max(1, source.Width);
        var height = Math.Max(1, source.Height);
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = System.Drawing.Graphics.FromImage(bitmap);
        g.Clear(Color.Black);
        g.DrawImage(source, 0, 0, width, height);
        return bitmap;
    }

    private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        toggleCurtainItem.Text = curtainActive ? "Dismiss Privacy Curtain" : "Activate Privacy Curtain";

        foreach (ToolStripItem old in selectMonitorItem.DropDownItems)
        {
            old.Dispose();
        }

        selectMonitorItem.DropDownItems.Clear();

        var monitors = MonitorEnumerator.Enumerate();
        foreach (var monitor in monitors)
        {
            var deviceName = monitor.DeviceName;
            var item = new ToolStripMenuItem(monitor.FriendlyName)
            {
                Checked = string.Equals(activeMonitorDeviceName, deviceName, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) =>
            {
                onMonitorSelected(deviceName);
                SwitchMonitor(deviceName);
            };
            selectMonitorItem.DropDownItems.Add(item);
        }

        selectMonitorItem.Enabled = monitors.Count > 0;
    }

    private void UpdateWindowTitle()
    {
        if (curtainActive)
        {
            Text = "Device Control \u2014 Share Mirror (Privacy Curtain Active)";
        }
        else if (!string.IsNullOrWhiteSpace(activeMonitorFriendlyName))
        {
            Text = $"Device Control \u2014 Share Mirror ({activeMonitorFriendlyName})";
        }
        else
        {
            Text = "Device Control \u2014 Share Mirror";
        }
    }
}
