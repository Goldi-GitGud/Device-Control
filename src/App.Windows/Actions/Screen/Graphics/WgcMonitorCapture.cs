using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Ui.Theme;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal sealed unsafe class WgcMonitorCapture : IDisposable
{
    private readonly D3D11GraphicsDevice graphicsDevice;
    private readonly Action<string> diagnostics;
    private readonly object frameGate = new();
    private GraphicsCaptureItem? captureItem;
    private Direct3D11CaptureFramePool? framePool;
    private GraphicsCaptureSession? captureSession;
    private SizeInt32 currentPoolSize;
    private nint captureTexture;
    private nint captureSrv;
    private int captureWidth;
    private int captureHeight;
    private bool hasFrame;
    private int disposed;

    internal WgcMonitorCapture(
        D3D11GraphicsDevice graphicsDevice,
        nint hMonitor,
        Action<string>? diagnostics = null)
    {
        this.graphicsDevice = graphicsDevice ?? throw new ArgumentNullException(nameof(graphicsDevice));
        this.diagnostics = diagnostics ?? (_ => { });

        if (hMonitor == 0)
        {
            throw new ArgumentException("Monitor handle must not be zero.", nameof(hMonitor));
        }

        if (!IsSupported)
        {
            throw new NotSupportedException("Windows Graphics Capture is not supported on this device.");
        }

        try
        {
            using var interopRef = ActivationFactory.Get(
                "Windows.Graphics.Capture.GraphicsCaptureItem",
                D3D11Native.IidIGraphicsCaptureItemInterop);
            D3D11Native.ThrowIfFailed(
                D3D11Native.CaptureItemInteropCreateForMonitor(
                    interopRef.ThisPtr,
                    hMonitor,
                    D3D11Native.IidIGraphicsCaptureItem,
                    out var itemPtr),
                "IGraphicsCaptureItemInterop.CreateForMonitor");

            try
            {
                captureItem = GraphicsCaptureItem.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(itemPtr);
            }

            captureItem.Closed += OnCaptureItemClosed;
            currentPoolSize = captureItem.Size;
            if (currentPoolSize.Width <= 0 || currentPoolSize.Height <= 0)
            {
                throw new InvalidOperationException("Capture target monitor has non-positive dimensions.");
            }

            framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                graphicsDevice.WinRtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                currentPoolSize);
            framePool.FrameArrived += OnFrameArrived;

            captureSession = framePool.CreateCaptureSession(captureItem);
            try
            {
                captureSession.IsCursorCaptureEnabled = true;
            }
            catch (Exception)
            {
            }

            captureSession.StartCapture();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static bool IsSupported
    {
        get
        {
            try
            {
                return GraphicsCaptureSession.IsSupported();
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    internal event Action? FrameAvailable;

    internal event Action? CaptureClosed;

    internal bool PresentTo(D3D11SwapChainPresenter presenter, CurtainImageScaleMode scaleMode)
    {
        ArgumentNullException.ThrowIfNull(presenter);

        lock (frameGate)
        {
            if (Volatile.Read(ref disposed) != 0 || !hasFrame || captureSrv == 0 || captureWidth <= 0 || captureHeight <= 0)
            {
                return presenter.PresentBlack();
            }

            return presenter.PresentTexture(captureSrv, captureWidth, captureHeight, scaleMode);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        var session = captureSession;
        captureSession = null;
        if (session is not null)
        {
            try
            {
                session.Dispose();
            }
            catch (Exception)
            {
            }
        }

        var pool = framePool;
        framePool = null;
        if (pool is not null)
        {
            try
            {
                pool.FrameArrived -= OnFrameArrived;
                pool.Dispose();
            }
            catch (Exception)
            {
            }
        }

        var item = captureItem;
        captureItem = null;
        if (item is not null)
        {
            try
            {
                item.Closed -= OnCaptureItemClosed;
            }
            catch (Exception)
            {
            }
        }

        lock (frameGate)
        {
            hasFrame = false;
            ReleaseTextureLocked();
        }
    }

    private void OnCaptureItemClosed(GraphicsCaptureItem sender, object args)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        diagnostics("share mirror monitor capture item closed");
        CaptureClosed?.Invoke();
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed)
        {
            return;
        }

        var copied = false;
        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame is null || Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            var contentSize = frame.ContentSize;
            if (contentSize.Width <= 0 || contentSize.Height <= 0)
            {
                return;
            }

            var recreatePool = false;
            lock (frameGate)
            {
                if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed)
                {
                    return;
                }

                using var surfMarshaler = MarshalInterface<IDirect3DSurface>.CreateMarshaler(frame.Surface);
                var accessGuid = D3D11Native.IidIDirect3DDxgiInterfaceAccess;
                var hrAccess = Marshal.QueryInterface(surfMarshaler.ThisPtr, in accessGuid, out var accessPtr);
                if (hrAccess < 0 || accessPtr == 0)
                {
                    return;
                }

                nint srcTexture = 0;
                try
                {
                    D3D11Native.ThrowIfFailed(
                        D3D11Native.DxgiInterfaceAccessGetInterface(accessPtr, D3D11Native.IidID3D11Texture2D, out srcTexture),
                        "IDirect3DDxgiInterfaceAccess.GetInterface");

                    lock (graphicsDevice.RenderLock)
                    {
                        if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed)
                        {
                            return;
                        }

                        EnsureCaptureTextureLocked(contentSize.Width, contentSize.Height);
                        if (captureTexture != 0)
                        {
                            graphicsDevice.CopyResource(captureTexture, srcTexture);
                            hasFrame = true;
                            copied = true;
                        }
                    }
                }
                finally
                {
                    D3D11Native.SafeRelease(ref srcTexture);
                    D3D11Native.SafeRelease(ref accessPtr);
                }

                if (contentSize.Width != currentPoolSize.Width || contentSize.Height != currentPoolSize.Height)
                {
                    recreatePool = true;
                }
            }

            if (recreatePool && Volatile.Read(ref disposed) == 0 && framePool is not null)
            {
                lock (frameGate)
                {
                    if (Volatile.Read(ref disposed) == 0 && framePool is not null && !graphicsDevice.IsDisposed)
                    {
                        framePool.Recreate(
                            graphicsDevice.WinRtDevice,
                            DirectXPixelFormat.B8G8R8A8UIntNormalized,
                            2,
                            contentSize);
                        currentPoolSize = contentSize;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or COMException)
        {
            diagnostics($"share mirror capture frame skipped ({ex.GetType().Name}: {ex.Message})");
        }

        if (copied && Volatile.Read(ref disposed) == 0)
        {
            FrameAvailable?.Invoke();
        }
    }

    private void EnsureCaptureTextureLocked(int width, int height)
    {
        if (captureTexture != 0 && captureWidth == width && captureHeight == height)
        {
            return;
        }

        ReleaseTextureLocked();
        captureTexture = graphicsDevice.CreateBgraTexture(width, height, renderTarget: false);
        captureSrv = graphicsDevice.CreateShaderResourceView(captureTexture);
        captureWidth = width;
        captureHeight = height;
        hasFrame = false;
    }

    private void ReleaseTextureLocked()
    {
        lock (graphicsDevice.RenderLock)
        {
            D3D11Native.SafeRelease(ref captureSrv);
            D3D11Native.SafeRelease(ref captureTexture);
            captureWidth = 0;
            captureHeight = 0;
        }
    }
}
