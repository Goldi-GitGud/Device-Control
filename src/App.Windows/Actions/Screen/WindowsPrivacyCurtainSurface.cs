using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Actions.Screen.Graphics;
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
    private readonly List<VideoCurtainOverlayForm> videoOverlayForms = new();

    private CurtainHudForm? hudForm;
    private ShareMirrorForm? shareMirrorForm;
    private Control? marshaller;
    private Thread? uiThread;
    private D3D11GraphicsDevice? videoGraphicsDevice;
    private VideoCurtainPlayer? videoPlayer;
    private CurtainImageScaleMode activeVideoScaleMode = CurtainImageScaleMode.Fit;
    private volatile string? lastImageWarning;
    private volatile string? shareMirrorMonitorDeviceName;
    private volatile bool shareMirrorOpen;
    private nint shareMirrorHandle;
    private volatile bool active;
    private bool displayHooked;
    private int videoSessionToken;
    private int videoFramePending;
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

    public bool IsShareMirrorOpen => shareMirrorOpen;

    public string? ShareMirrorMonitorDeviceName => shareMirrorMonitorDeviceName;

    internal int OverlayFormCountForTest => overlayForms.Count + videoOverlayForms.Count;

    internal nint ShareMirrorHandleForTest => Volatile.Read(ref shareMirrorHandle);

    public event Action<bool>? ActiveChanged;

    public event Action<bool>? ShareMirrorChanged;

    public bool OpenShareMirror(string? monitorDeviceName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        EnsureUiThread();

        var opened = false;
        var currentMarshaller = marshaller;
        if (currentMarshaller is null)
        {
            return false;
        }

        if (currentMarshaller.InvokeRequired)
        {
            currentMarshaller.Invoke((MethodInvoker)(() => opened = OpenShareMirrorOnUiThread(monitorDeviceName)));
        }
        else
        {
            opened = OpenShareMirrorOnUiThread(monitorDeviceName);
        }

        return opened;
    }

    public void CloseShareMirror()
    {
        Control? currentMarshaller;
        lock (lifecycleGate)
        {
            if (!shareMirrorOpen && shareMirrorForm is null)
            {
                return;
            }

            currentMarshaller = marshaller;
        }

        if (currentMarshaller is null || currentMarshaller.IsDisposed || !currentMarshaller.IsHandleCreated)
        {
            return;
        }

        try
        {
            if (currentMarshaller.InvokeRequired)
            {
                currentMarshaller.Invoke((MethodInvoker)CloseShareMirrorOnUiThread);
            }
            else
            {
                CloseShareMirrorOnUiThread();
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    public void SetShareMirrorMonitor(string? monitorDeviceName)
    {
        shareMirrorMonitorDeviceName = string.IsNullOrWhiteSpace(monitorDeviceName) ? null : monitorDeviceName.Trim();

        Control? currentMarshaller;
        lock (lifecycleGate)
        {
            if (!shareMirrorOpen || shareMirrorForm is null)
            {
                return;
            }

            currentMarshaller = marshaller;
        }

        if (currentMarshaller is null || currentMarshaller.IsDisposed || !currentMarshaller.IsHandleCreated)
        {
            return;
        }

        try
        {
            if (currentMarshaller.InvokeRequired)
            {
                currentMarshaller.Invoke((MethodInvoker)(() => SwitchShareMirrorMonitorOnUiThread(shareMirrorMonitorDeviceName)));
            }
            else
            {
                SwitchShareMirrorMonitorOnUiThread(shareMirrorMonitorDeviceName);
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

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
            if (!active
                && overlayForms.Count == 0
                && videoOverlayForms.Count == 0
                && hudForm is null
                && !(shareMirrorForm?.IsCurtainActive ?? false))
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
                    CloseShareMirrorOnUiThread();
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
        if (shareMirrorForm is { IsDisposed: false } mirror)
        {
            CloseOverlaysOnUiThread();
            UnhookDisplayEvents();
            var mirrorVisualOptions = ReadVisualOptionsSafe();
            mirror.SetCurtainActive(true, mirrorVisualOptions);
            lastImageWarning = mirror.LastCurtainWarning;
            if (lastImageWarning is not null)
            {
                diagnostics($"share mirror curtain using black fallback: {lastImageWarning}");
            }

            SetActiveState(true);
            return 1;
        }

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

        if (PrivacyCurtainImageLoader.IsSupportedVideoExtension(visualOptions.ImagePath))
        {
            var validation = PrivacyCurtainImageLoader.TryValidateVideo(visualOptions.ImagePath, diagnostics);
            if (validation.IsValid
                && TryShowVideoOverlaysOnUiThread(
                    screens,
                    validation.NormalizedPath!,
                    visualOptions.ScaleMode,
                    visualOptions.PlayVideoAudio))
            {
                ShowHudIfCaptureExcluded(screens, lastImageWarning, isVideoWarning: false);
                SetActiveState(true);
                return videoOverlayForms.Count;
            }

            if (validation.ErrorMessage is not null)
            {
                lastImageWarning = validation.ErrorMessage;
                diagnostics($"privacy curtain using black fallback: {validation.ErrorMessage}");
            }

            ShowImageOrBlackOverlaysOnUiThread(screens, imageData: null, visualOptions.ScaleMode);
            ShowHudIfCaptureExcluded(screens, lastImageWarning, isVideoWarning: true);
            SetActiveState(true);
            return overlayForms.Count;
        }

        var loadResult = PrivacyCurtainImageLoader.TryLoad(visualOptions.ImagePath, diagnostics);
        if (loadResult.ErrorMessage is not null)
        {
            lastImageWarning = loadResult.ErrorMessage;
            diagnostics($"privacy curtain using black fallback: {loadResult.ErrorMessage}");
        }

        ShowImageOrBlackOverlaysOnUiThread(screens, loadResult.Data, visualOptions.ScaleMode);
        ShowHudIfCaptureExcluded(screens, lastImageWarning, isVideoWarning: false);
        SetActiveState(true);
        return overlayForms.Count;
    }

    private bool TryShowVideoOverlaysOnUiThread(
        System.Windows.Forms.Screen[] screens,
        string videoPath,
        CurtainImageScaleMode scaleMode,
        bool playVideoAudio)
    {
        var sessionToken = unchecked(++videoSessionToken);
        activeVideoScaleMode = scaleMode;

        D3D11GraphicsDevice? device = null;
        VideoCurtainPlayer? player = null;
        try
        {
            device = D3D11GraphicsDevice.Create();

            foreach (var screen in screens)
            {
                VideoCurtainOverlayForm? videoForm = null;
                try
                {
                    videoForm = new VideoCurtainOverlayForm(RenderVideoOverlaysOnUiThread);
                    videoForm.Bounds = screen.Bounds;
                    _ = videoForm.Handle;
                    videoForm.InitializePresenter(device);
                    videoForm.Show();
                    _ = SetWindowPos(
                        videoForm.Handle,
                        HwndTopMost,
                        screen.Bounds.X,
                        screen.Bounds.Y,
                        screen.Bounds.Width,
                        screen.Bounds.Height,
                        SwpNoActivate | SwpShowWindow | SwpNoOwnerZOrder);
                    videoOverlayForms.Add(videoForm);
                    videoForm = null;
                }
                finally
                {
                    if (videoForm is not null)
                    {
                        videoForm.AllowClosing();
                        videoForm.Dispose();
                    }
                }
            }

            player = new VideoCurtainPlayer(device, videoPath, playVideoAudio, diagnostics);
            player.FrameAvailable += () => DispatchVideoFrameToUi(sessionToken);
            player.PlaybackFailed += message => DispatchVideoFailureToUi(sessionToken, message);

            videoGraphicsDevice = device;
            videoPlayer = player;
            device = null;
            player = null;
            return true;
        }
        catch (Exception exception)
        {
            player?.Dispose();
            CloseVideoOverlaysOnlyOnUiThread();
            device?.Dispose();

            lastImageWarning = $"Could not play Privacy Curtain video: {exception.Message}";
            diagnostics($"privacy curtain video fallback to black ({exception.GetType().Name}: {exception.Message})");
            return false;
        }
    }

    private void DispatchVideoFrameToUi(int sessionToken)
    {
        if (Interlocked.Exchange(ref videoFramePending, 1) != 0)
        {
            return;
        }

        var currentMarshaller = marshaller;
        if (currentMarshaller is null || currentMarshaller.IsDisposed || !currentMarshaller.IsHandleCreated)
        {
            Interlocked.Exchange(ref videoFramePending, 0);
            return;
        }

        try
        {
            currentMarshaller.BeginInvoke((MethodInvoker)(() =>
            {
                Interlocked.Exchange(ref videoFramePending, 0);
                if (!active || sessionToken != Volatile.Read(ref videoSessionToken) || Volatile.Read(ref disposed) != 0)
                {
                    return;
                }

                RenderVideoOverlaysOnUiThread();
            }));
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref videoFramePending, 0);
        }
    }

    private void RenderVideoOverlaysOnUiThread()
    {
        var player = videoPlayer;
        if (player is null || videoOverlayForms.Count == 0)
        {
            return;
        }

        var presenters = new List<D3D11SwapChainPresenter>(videoOverlayForms.Count);
        foreach (var form in videoOverlayForms)
        {
            if (!form.IsDisposed && form.Presenter is { } presenter)
            {
                presenters.Add(presenter);
            }
        }

        if (presenters.Count > 0)
        {
            player.PresentToAll(presenters, activeVideoScaleMode);
        }
    }

    private void DispatchVideoFailureToUi(int sessionToken, string errorMessage)
    {
        var currentMarshaller = marshaller;
        if (currentMarshaller is null || currentMarshaller.IsDisposed || !currentMarshaller.IsHandleCreated)
        {
            return;
        }

        try
        {
            currentMarshaller.BeginInvoke((MethodInvoker)(() =>
            {
                if (!active || sessionToken != Volatile.Read(ref videoSessionToken) || Volatile.Read(ref disposed) != 0)
                {
                    return;
                }

                lastImageWarning = errorMessage;
                try
                {
                    videoPlayer?.Dispose();
                }
                catch (Exception)
                {
                }

                videoPlayer = null;
                foreach (var form in videoOverlayForms)
                {
                    if (!form.IsDisposed)
                    {
                        form.PresentBlack();
                    }
                }

                if (hudForm is not null && !hudForm.IsDisposed)
                {
                    hudForm.UpdateWarning(errorMessage, isVideoWarning: true);
                }
            }));
        }
        catch (Exception)
        {
        }
    }

    private void ShowImageOrBlackOverlaysOnUiThread(
        System.Windows.Forms.Screen[] screens,
        LoadedCurtainImageData? imageData,
        CurtainImageScaleMode scaleMode)
    {
        foreach (var screen in screens)
        {
            CurtainImageInstance? imageInstance = null;
            if (imageData is not null)
            {
                try
                {
                    imageInstance = imageData.CreateIndependentInstance();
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
                form = new CurtainOverlayForm(imageInstance, scaleMode);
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
    }

    private void ShowHudIfCaptureExcluded(
        System.Windows.Forms.Screen[] screens,
        string? mediaWarning,
        bool isVideoWarning)
    {
        var targetScreen = System.Windows.Forms.Screen.PrimaryScreen ?? screens[0];
        var bounds = targetScreen.Bounds;
        var hud = new CurtainHudForm(HideCurtain, mediaWarning, isVideoWarning, bounds.Width);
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
        if (shareMirrorForm is { IsDisposed: false } mirror && mirror.IsCurtainActive)
        {
            mirror.SetCurtainActive(false, PrivacyCurtainVisualOptions.DefaultBlack);
        }

        UnhookDisplayEvents();
        CloseOverlaysOnUiThread();
        SetActiveState(false);
    }

    private bool OpenShareMirrorOnUiThread(string? monitorDeviceName)
    {
        if (shareMirrorForm is { IsDisposed: false } existing)
        {
            if (!string.IsNullOrWhiteSpace(monitorDeviceName))
            {
                existing.SwitchMonitor(monitorDeviceName);
                shareMirrorMonitorDeviceName = existing.ActiveMonitorDeviceName;
            }

            if (existing.WindowState == FormWindowState.Minimized)
            {
                existing.WindowState = FormWindowState.Normal;
            }

            existing.BringToFront();
            return true;
        }

        ShareMirrorForm? mirror = null;
        try
        {
            var chosenMonitor = string.IsNullOrWhiteSpace(monitorDeviceName)
                ? shareMirrorMonitorDeviceName
                : monitorDeviceName.Trim();

            mirror = new ShareMirrorForm(
                chosenMonitor,
                diagnostics,
                OnShareMirrorToggleCurtainRequested,
                OnShareMirrorMonitorSelectedByUser);
            mirror.InitializeGraphicsAndCapture();
            mirror.MirrorClosed += OnShareMirrorFormClosed;

            shareMirrorForm = mirror;
            Volatile.Write(ref shareMirrorHandle, mirror.Handle);
            shareMirrorMonitorDeviceName = mirror.ActiveMonitorDeviceName;

            if (active)
            {
                var visualOptions = ReadVisualOptionsSafe();
                CloseOverlaysOnUiThread();
                UnhookDisplayEvents();
                mirror.SetCurtainActive(true, visualOptions);
                lastImageWarning = mirror.LastCurtainWarning;
            }

            mirror.Show();
            mirror = null;
            SetShareMirrorState(true);
            return true;
        }
        catch (Exception exception)
        {
            diagnostics($"share mirror failed to open ({exception.GetType().Name}: {exception.Message})");
            if (mirror is not null)
            {
                mirror.MirrorClosed -= OnShareMirrorFormClosed;
                try
                {
                    mirror.Dispose();
                }
                catch (Exception)
                {
                }
            }

            return false;
        }
    }

    private void CloseShareMirrorOnUiThread()
    {
        var mirror = shareMirrorForm;
        shareMirrorForm = null;
        Volatile.Write(ref shareMirrorHandle, 0);

        if (mirror is not null)
        {
            mirror.MirrorClosed -= OnShareMirrorFormClosed;
            if (!mirror.IsDisposed)
            {
                try
                {
                    mirror.Close();
                }
                catch (Exception)
                {
                }

                try
                {
                    mirror.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        SetShareMirrorState(false);
        if (active)
        {
            lastImageWarning = null;
            SetActiveState(false);
        }
    }

    private void SwitchShareMirrorMonitorOnUiThread(string? monitorDeviceName)
    {
        if (shareMirrorForm is { IsDisposed: false } mirror)
        {
            mirror.SwitchMonitor(monitorDeviceName);
            shareMirrorMonitorDeviceName = mirror.ActiveMonitorDeviceName;
        }
    }

    private void OnShareMirrorToggleCurtainRequested()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        if (active)
        {
            HideOnUiThread();
        }
        else
        {
            _ = ShowOnUiThread();
        }
    }

    private void OnShareMirrorMonitorSelectedByUser(string? monitorDeviceName)
    {
        shareMirrorMonitorDeviceName = string.IsNullOrWhiteSpace(monitorDeviceName) ? null : monitorDeviceName.Trim();
    }

    private void OnShareMirrorFormClosed()
    {
        var mirror = shareMirrorForm;
        shareMirrorForm = null;
        Volatile.Write(ref shareMirrorHandle, 0);

        if (mirror is not null)
        {
            mirror.MirrorClosed -= OnShareMirrorFormClosed;
        }

        SetShareMirrorState(false);
        if (active)
        {
            lastImageWarning = null;
            SetActiveState(false);
        }
    }

    private void SetShareMirrorState(bool isOpen)
    {
        if (shareMirrorOpen == isOpen)
        {
            return;
        }

        shareMirrorOpen = isOpen;
        ShareMirrorChanged?.Invoke(isOpen);
    }

    private void CloseOverlaysOnUiThread()
    {
        _ = Interlocked.Increment(ref videoSessionToken);
        Interlocked.Exchange(ref videoFramePending, 0);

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

        CloseVideoOverlaysOnlyOnUiThread();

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

    private void CloseVideoOverlaysOnlyOnUiThread()
    {
        if (videoPlayer is not null)
        {
            try
            {
                videoPlayer.Dispose();
            }
            catch (Exception)
            {
            }

            videoPlayer = null;
        }

        foreach (var videoForm in videoOverlayForms)
        {
            try
            {
                videoForm.AllowClosing();
                videoForm.Close();
                videoForm.Dispose();
            }
            catch (Exception)
            {
            }
        }

        videoOverlayForms.Clear();

        if (videoGraphicsDevice is not null)
        {
            try
            {
                videoGraphicsDevice.Dispose();
            }
            catch (Exception)
            {
            }

            videoGraphicsDevice = null;
        }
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

    private sealed class VideoCurtainOverlayForm : Form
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
            BackColor = DefaultCurtainBackColor;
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
                cp.ExStyle |= WsExTopMost | WsExToolWindow | WsExNoActivate;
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

    private sealed class CurtainHudForm : Form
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
