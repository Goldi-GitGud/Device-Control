using DeviceControl.App.Windows.Ui.Theme;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal readonly record struct ViewportRect(float X, float Y, float Width, float Height);

internal sealed unsafe class D3D11SwapChainPresenter : IDisposable
{
    private readonly D3D11GraphicsDevice graphicsDevice;
    private nint swapChain;
    private nint renderTargetView;
    private uint bufferCount;
    private int width;
    private int height;
    private int disposed;

    private D3D11SwapChainPresenter(
        D3D11GraphicsDevice graphicsDevice,
        nint swapChain,
        nint renderTargetView,
        uint bufferCount,
        int width,
        int height)
    {
        this.graphicsDevice = graphicsDevice;
        this.swapChain = swapChain;
        this.renderTargetView = renderTargetView;
        this.bufferCount = bufferCount;
        this.width = width;
        this.height = height;
    }

    internal int Width => width;

    internal int Height => height;

    internal static D3D11SwapChainPresenter Create(D3D11GraphicsDevice graphicsDevice, nint hwnd, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(graphicsDevice);
        if (hwnd == 0)
        {
            throw new ArgumentException("Window handle must not be zero.", nameof(hwnd));
        }

        var w = Math.Max(1, width);
        var h = Math.Max(1, height);
        nint sc = 0;
        nint rtv = 0;
        uint usedBufferCount = 2;

        try
        {
            var flipDesc = new D3D11Native.DxgiSwapChainDesc1
            {
                Width = (uint)w,
                Height = (uint)h,
                Format = D3D11Native.DxgiFormatB8G8R8A8Unorm,
                Stereo = 0,
                SampleDesc = new D3D11Native.DxgiSampleDesc { Count = 1, Quality = 0 },
                BufferUsage = D3D11Native.DxgiUsageRenderTargetOutput,
                BufferCount = 2,
                Scaling = D3D11Native.DxgiScalingStretch,
                SwapEffect = D3D11Native.DxgiSwapEffectFlipDiscard,
                AlphaMode = D3D11Native.DxgiAlphaModeIgnore,
                Flags = 0,
            };

            var hr = D3D11Native.CreateSwapChainForHwnd(
                graphicsDevice.Factory2Ptr,
                graphicsDevice.DevicePtr,
                hwnd,
                in flipDesc,
                out sc);

            if (hr < 0)
            {
                usedBufferCount = 1;
                var discardDesc = flipDesc;
                discardDesc.BufferCount = 1;
                discardDesc.SwapEffect = D3D11Native.DxgiSwapEffectDiscard;
                D3D11Native.ThrowIfFailed(
                    D3D11Native.CreateSwapChainForHwnd(
                        graphicsDevice.Factory2Ptr,
                        graphicsDevice.DevicePtr,
                        hwnd,
                        in discardDesc,
                        out sc),
                    "CreateSwapChainForHwnd");
            }

            rtv = CreateBackBufferRtv(graphicsDevice, sc);
            var presenter = new D3D11SwapChainPresenter(graphicsDevice, sc, rtv, usedBufferCount, w, h);
            sc = 0;
            rtv = 0;
            return presenter;
        }
        finally
        {
            D3D11Native.SafeRelease(ref rtv);
            D3D11Native.SafeRelease(ref sc);
        }
    }

    internal static ViewportRect ComputeViewport(
        int surfaceWidth,
        int surfaceHeight,
        int contentWidth,
        int contentHeight,
        CurtainImageScaleMode scaleMode)
    {
        if (surfaceWidth <= 0 || surfaceHeight <= 0)
        {
            return new ViewportRect(0f, 0f, 0f, 0f);
        }

        if (contentWidth <= 0 || contentHeight <= 0 || scaleMode == CurtainImageScaleMode.Stretch)
        {
            return new ViewportRect(0f, 0f, surfaceWidth, surfaceHeight);
        }

        if (scaleMode == CurtainImageScaleMode.Center
            && contentWidth <= surfaceWidth
            && contentHeight <= surfaceHeight)
        {
            var x = (surfaceWidth - contentWidth) * 0.5f;
            var y = (surfaceHeight - contentHeight) * 0.5f;
            return new ViewportRect(x, y, contentWidth, contentHeight);
        }

        var scaleX = (double)surfaceWidth / contentWidth;
        var scaleY = (double)surfaceHeight / contentHeight;
        var scale = Math.Min(scaleX, scaleY);
        var fitW = (float)Math.Max(1.0, Math.Round(contentWidth * scale));
        var fitH = (float)Math.Max(1.0, Math.Round(contentHeight * scale));
        fitW = Math.Min(fitW, surfaceWidth);
        fitH = Math.Min(fitH, surfaceHeight);
        var fitX = Math.Max(0f, (surfaceWidth - fitW) * 0.5f);
        var fitY = Math.Max(0f, (surfaceHeight - fitH) * 0.5f);
        return new ViewportRect(fitX, fitY, fitW, fitH);
    }

    internal bool Resize(int newWidth, int newHeight)
    {
        if (newWidth <= 0 || newHeight <= 0)
        {
            return true;
        }

        lock (graphicsDevice.RenderLock)
        {
            if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed || swapChain == 0)
            {
                return false;
            }

            if (newWidth == width && newHeight == height && renderTargetView != 0)
            {
                return true;
            }

            D3D11Native.SafeRelease(ref renderTargetView);
            nint nullRtv = 0;
            D3D11Native.ContextOmSetRenderTargets(graphicsDevice.ContextPtr, 1, &nullRtv);

            var hr = D3D11Native.SwapChainResizeBuffers(
                swapChain,
                bufferCount,
                (uint)newWidth,
                (uint)newHeight,
                D3D11Native.DxgiFormatB8G8R8A8Unorm,
                0);
            if (hr < 0)
            {
                return false;
            }

            renderTargetView = CreateBackBufferRtv(graphicsDevice, swapChain);
            width = newWidth;
            height = newHeight;
            return true;
        }
    }

    internal bool PresentBlack() =>
        PresentTexture(0, 0, 0, CurtainImageScaleMode.Fit);

    internal bool PresentTexture(
        nint shaderResourceView,
        int contentWidth,
        int contentHeight,
        CurtainImageScaleMode scaleMode)
    {
        lock (graphicsDevice.RenderLock)
        {
            if (Volatile.Read(ref disposed) != 0 || graphicsDevice.IsDisposed || swapChain == 0 || renderTargetView == 0)
            {
                return false;
            }

            var ctx = graphicsDevice.ContextPtr;
            var rtv = renderTargetView;
            D3D11Native.ContextOmSetRenderTargets(ctx, 1, &rtv);
            D3D11Native.ContextClearRenderTargetView(ctx, rtv, 0f, 0f, 0f, 1f);

            if (shaderResourceView != 0 && contentWidth > 0 && contentHeight > 0)
            {
                var rect = ComputeViewport(width, height, contentWidth, contentHeight, scaleMode);
                if (rect.Width > 0f && rect.Height > 0f)
                {
                    var vp = new D3D11Native.D3D11Viewport
                    {
                        TopLeftX = rect.X,
                        TopLeftY = rect.Y,
                        Width = rect.Width,
                        Height = rect.Height,
                        MinDepth = 0f,
                        MaxDepth = 1f,
                    };

                    var srv = shaderResourceView;
                    var smp = graphicsDevice.SamplerStatePtr;

                    D3D11Native.ContextIaSetPrimitiveTopology(ctx, D3D11Native.D3D11PrimitiveTopologyTriangleList);
                    D3D11Native.ContextRsSetViewports(ctx, 1, in vp);
                    D3D11Native.ContextVsSetShader(ctx, graphicsDevice.VertexShaderPtr);
                    D3D11Native.ContextPsSetShader(ctx, graphicsDevice.PixelShaderPtr);
                    D3D11Native.ContextPsSetSamplers(ctx, 0, 1, &smp);
                    D3D11Native.ContextPsSetShaderResources(ctx, 0, 1, &srv);
                    D3D11Native.ContextDraw(ctx, 3, 0);

                    nint nullSrv = 0;
                    D3D11Native.ContextPsSetShaderResources(ctx, 0, 1, &nullSrv);
                }
            }

            var hr = D3D11Native.SwapChainPresent(swapChain, 0, 0);
            if (hr == D3D11Native.DxgiErrorDeviceRemoved || hr == D3D11Native.DxgiErrorDeviceReset)
            {
                return false;
            }

            return hr >= 0;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        lock (graphicsDevice.RenderLock)
        {
            D3D11Native.SafeRelease(ref renderTargetView);
            D3D11Native.SafeRelease(ref swapChain);
        }
    }

    private static nint CreateBackBufferRtv(D3D11GraphicsDevice graphicsDevice, nint sc)
    {
        nint backBuffer = 0;
        try
        {
            D3D11Native.ThrowIfFailed(
                D3D11Native.SwapChainGetBuffer(sc, 0, D3D11Native.IidID3D11Texture2D, out backBuffer),
                "IDXGISwapChain.GetBuffer");
            return graphicsDevice.CreateRenderTargetView(backBuffer);
        }
        finally
        {
            D3D11Native.SafeRelease(ref backBuffer);
        }
    }
}
