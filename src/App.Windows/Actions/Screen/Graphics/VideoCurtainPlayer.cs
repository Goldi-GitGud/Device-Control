using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Ui.Theme;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal sealed unsafe class VideoCurtainPlayer : IDisposable
{
    private readonly D3D11GraphicsDevice graphicsDevice;
    private readonly Action<string> diagnostics;
    private readonly object frameGate = new();
    private MediaPlayer? mediaPlayer;
    private MediaSource? mediaSource;
    private nint frameTexture;
    private nint frameSrv;
    private IDirect3DSurface? frameSurface;
    private int frameWidth;
    private int frameHeight;
    private bool hasFrame;
    private volatile string? failureMessage;
    private int failedSignaled;
    private int disposed;

    internal VideoCurtainPlayer(
        D3D11GraphicsDevice graphicsDevice,
        string filePath,
        bool playAudio = false,
        Action<string>? diagnostics = null)
    {
        this.graphicsDevice = graphicsDevice ?? throw new ArgumentNullException(nameof(graphicsDevice));
        this.diagnostics = diagnostics ?? (_ => { });

        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Video file path must not be empty.", nameof(filePath));
        }

        try
        {
            var fullPath = Path.GetFullPath(filePath.Trim());
            mediaSource = MediaSource.CreateFromUri(new Uri(fullPath));
            mediaPlayer = new MediaPlayer
            {
                IsVideoFrameServerEnabled = true,
                IsLoopingEnabled = true,
                IsMuted = !playAudio,
                AutoPlay = false,
            };

            mediaPlayer.VideoFrameAvailable += OnVideoFrameAvailable;
            mediaPlayer.MediaFailed += OnMediaFailed;
            mediaPlayer.MediaOpened += OnMediaOpened;
            mediaPlayer.Source = mediaSource;
            mediaPlayer.Play();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal event Action? FrameAvailable;

    internal event Action<string>? PlaybackFailed;

    internal string? FailureMessage => failureMessage;

    internal bool PresentTo(D3D11SwapChainPresenter presenter, CurtainImageScaleMode scaleMode)
    {
        ArgumentNullException.ThrowIfNull(presenter);

        lock (frameGate)
        {
            if (Volatile.Read(ref disposed) != 0 || !hasFrame || frameSrv == 0 || frameWidth <= 0 || frameHeight <= 0)
            {
                return presenter.PresentBlack();
            }

            return presenter.PresentTexture(frameSrv, frameWidth, frameHeight, scaleMode);
        }
    }

    internal void PresentToAll(IEnumerable<D3D11SwapChainPresenter> presenters, CurtainImageScaleMode scaleMode)
    {
        ArgumentNullException.ThrowIfNull(presenters);

        lock (frameGate)
        {
            var canDraw = Volatile.Read(ref disposed) == 0
                && hasFrame
                && frameSrv != 0
                && frameWidth > 0
                && frameHeight > 0;

            foreach (var presenter in presenters)
            {
                if (canDraw)
                {
                    _ = presenter.PresentTexture(frameSrv, frameWidth, frameHeight, scaleMode);
                }
                else
                {
                    _ = presenter.PresentBlack();
                }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        var player = mediaPlayer;
        mediaPlayer = null;
        if (player is not null)
        {
            try
            {
                player.VideoFrameAvailable -= OnVideoFrameAvailable;
                player.MediaFailed -= OnMediaFailed;
                player.MediaOpened -= OnMediaOpened;
                player.Pause();
                player.Source = null;
                player.Dispose();
            }
            catch (Exception)
            {
            }
        }

        var source = mediaSource;
        mediaSource = null;
        if (source is not null)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception)
            {
            }
        }

        lock (frameGate)
        {
            hasFrame = false;
            ReleaseFrameResourcesLocked();
        }
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        lock (frameGate)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            var session = sender.PlaybackSession;
            var w = (int)session.NaturalVideoWidth;
            var h = (int)session.NaturalVideoHeight;
            if (w > 0 && h > 0)
            {
                EnsureFrameResourcesLocked(w, h);
            }
        }
    }

    private void OnVideoFrameAvailable(MediaPlayer sender, object args)
    {
        if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed)
        {
            return;
        }

        var copied = false;
        try
        {
            lock (frameGate)
            {
                if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed)
                {
                    return;
                }

                var session = sender.PlaybackSession;
                var w = session.NaturalVideoWidth > 0 ? (int)session.NaturalVideoWidth : 1280;
                var h = session.NaturalVideoHeight > 0 ? (int)session.NaturalVideoHeight : 720;
                EnsureFrameResourcesLocked(w, h);

                if (frameSurface is null)
                {
                    return;
                }

                lock (graphicsDevice.RenderLock)
                {
                    if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed || frameSurface is null)
                    {
                        return;
                    }

                    sender.CopyFrameToVideoSurface(frameSurface);
                    hasFrame = true;
                    copied = true;
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or COMException)
        {
            diagnostics($"privacy curtain video frame copy skipped ({ex.GetType().Name}: {ex.Message})");
        }

        if (copied && Volatile.Read(ref disposed) == 0)
        {
            FrameAvailable?.Invoke();
        }
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var detail = string.IsNullOrWhiteSpace(args.ErrorMessage)
            ? args.Error.ToString()
            : args.ErrorMessage;
        var message = $"Could not play Privacy Curtain video ({args.Error}): {detail}";
        failureMessage = message;
        diagnostics($"privacy curtain video playback failed ({message})");

        if (Interlocked.Exchange(ref failedSignaled, 1) == 0)
        {
            PlaybackFailed?.Invoke(message);
        }
    }

    private void EnsureFrameResourcesLocked(int width, int height)
    {
        if (frameSurface is not null && frameWidth == width && frameHeight == height)
        {
            return;
        }

        ReleaseFrameResourcesLocked();

        lock (graphicsDevice.RenderLock)
        {
            if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed)
            {
                return;
            }

            frameTexture = graphicsDevice.CreateBgraTexture(width, height, renderTarget: true);
            frameSrv = graphicsDevice.CreateShaderResourceView(frameTexture);
            frameSurface = graphicsDevice.CreateWinRtSurface(frameTexture);
            frameWidth = width;
            frameHeight = height;
            hasFrame = false;
        }
    }

    private void ReleaseFrameResourcesLocked()
    {
        lock (graphicsDevice.RenderLock)
        {
            try
            {
                frameSurface?.Dispose();
            }
            catch (Exception)
            {
            }

            frameSurface = null;
            D3D11Native.SafeRelease(ref frameSrv);
            D3D11Native.SafeRelease(ref frameTexture);
            frameWidth = 0;
            frameHeight = 0;
        }
    }
}
