using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics.DirectX.Direct3D11;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal sealed unsafe class D3D11GraphicsDevice : IDisposable
{
    private const string VertexShaderHlsl = """
        struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        VSOut main(uint id : SV_VertexID) {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
            o.uv = uv;
            return o;
        }
        """;

    private const string PixelShaderHlsl = """
        Texture2D tex0 : register(t0);
        SamplerState smp0 : register(s0);
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float4 c = tex0.Sample(smp0, uv);
            return float4(c.rgb, 1.0f);
        }
        """;

    private nint device;
    private nint context;
    private nint dxgiDevice;
    private nint dxgiAdapter;
    private nint dxgiFactory2;
    private nint multithread;
    private nint vertexShader;
    private nint pixelShader;
    private nint samplerState;
    private IDirect3DDevice? winRtDevice;
    private int disposed;

    private D3D11GraphicsDevice()
    {
        try
        {
            InitializeDevice();
            InitializeShaders();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal object RenderLock { get; } = new();

    internal nint DevicePtr => device;

    internal nint ContextPtr => context;

    internal nint Factory2Ptr => dxgiFactory2;

    internal nint VertexShaderPtr => vertexShader;

    internal nint PixelShaderPtr => pixelShader;

    internal nint SamplerStatePtr => samplerState;

    internal IDirect3DDevice WinRtDevice =>
        winRtDevice ?? throw new ObjectDisposedException(nameof(D3D11GraphicsDevice));

    internal bool IsDisposed => Volatile.Read(ref disposed) != 0;

    internal static D3D11GraphicsDevice Create() => new();

    internal nint CreateBgraTexture(int width, int height, bool renderTarget, nint initialPixels = 0, uint rowPitch = 0)
    {
        ThrowIfDisposed();

        var desc = new D3D11Native.D3D11Texture2DDesc
        {
            Width = (uint)Math.Max(1, width),
            Height = (uint)Math.Max(1, height),
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Native.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Native.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Native.D3D11UsageDefault,
            BindFlags = D3D11Native.D3D11BindShaderResource | (renderTarget ? D3D11Native.D3D11BindRenderTarget : 0u),
            CpuAccessFlags = 0,
            MiscFlags = 0,
        };

        if (initialPixels != 0 && rowPitch > 0)
        {
            var subresource = new D3D11Native.D3D11SubresourceData
            {
                SysMem = initialPixels,
                SysMemPitch = rowPitch,
                SysMemSlicePitch = 0,
            };

            D3D11Native.ThrowIfFailed(
                D3D11Native.DeviceCreateTexture2D(device, in desc, &subresource, out var textureWithData),
                "CreateTexture2D(initial)");
            return textureWithData;
        }

        D3D11Native.ThrowIfFailed(
            D3D11Native.DeviceCreateTexture2D(device, in desc, null, out var texture),
            "CreateTexture2D");
        return texture;
    }

    internal nint CreateShaderResourceView(nint texture)
    {
        ThrowIfDisposed();
        D3D11Native.ThrowIfFailed(
            D3D11Native.DeviceCreateShaderResourceView(device, texture, out var srv),
            "CreateShaderResourceView");
        return srv;
    }

    internal nint CreateRenderTargetView(nint resource)
    {
        ThrowIfDisposed();
        D3D11Native.ThrowIfFailed(
            D3D11Native.DeviceCreateRenderTargetView(device, resource, out var rtv),
            "CreateRenderTargetView");
        return rtv;
    }

    internal IDirect3DSurface CreateWinRtSurface(nint texture2D)
    {
        ThrowIfDisposed();

        var surfaceGuid = D3D11Native.IidIDxgiSurface;
        D3D11Native.ThrowIfFailed(
            Marshal.QueryInterface(texture2D, in surfaceGuid, out var dxgiSurface),
            "QueryInterface(IDXGISurface)");

        try
        {
            D3D11Native.ThrowIfFailed(
                D3D11Native.CreateDirect3D11SurfaceFromDXGISurface(dxgiSurface, out var inspectableSurface),
                "CreateDirect3D11SurfaceFromDXGISurface");
            try
            {
                return WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(inspectableSurface);
            }
            finally
            {
                Marshal.Release(inspectableSurface);
            }
        }
        finally
        {
            Marshal.Release(dxgiSurface);
        }
    }

    internal nint CreateTextureFromBitmap(Bitmap bitmap, out nint srv)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ThrowIfDisposed();

        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var locked = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        nint texture = 0;
        try
        {
            texture = CreateBgraTexture(bitmap.Width, bitmap.Height, renderTarget: false, locked.Scan0, (uint)locked.Stride);
            srv = CreateShaderResourceView(texture);
            var result = texture;
            texture = 0;
            return result;
        }
        finally
        {
            bitmap.UnlockBits(locked);
            D3D11Native.SafeRelease(ref texture);
        }
    }

    internal void UpdateTextureFromBitmap(nint texture, Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ThrowIfDisposed();
        if (texture == 0)
        {
            return;
        }

        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var locked = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            lock (RenderLock)
            {
                if (!IsDisposed)
                {
                    D3D11Native.ContextUpdateSubresource(context, texture, locked.Scan0, (uint)locked.Stride);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(locked);
        }
    }

    internal void CopyResource(nint destinationTexture, nint sourceTexture)
    {
        ThrowIfDisposed();
        if (destinationTexture == 0 || sourceTexture == 0)
        {
            return;
        }

        D3D11Native.ContextCopyResource(context, destinationTexture, sourceTexture);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        lock (RenderLock)
        {
            try
            {
                winRtDevice?.Dispose();
            }
            catch (Exception)
            {
            }

            winRtDevice = null;

            D3D11Native.SafeRelease(ref samplerState);
            D3D11Native.SafeRelease(ref pixelShader);
            D3D11Native.SafeRelease(ref vertexShader);
            D3D11Native.SafeRelease(ref dxgiFactory2);
            D3D11Native.SafeRelease(ref dxgiAdapter);
            D3D11Native.SafeRelease(ref dxgiDevice);
            D3D11Native.SafeRelease(ref multithread);
            D3D11Native.SafeRelease(ref context);
            D3D11Native.SafeRelease(ref device);
        }
    }

    private void InitializeDevice()
    {
        var levels = D3D11Native.DefaultFeatureLevels;
        int hr;
        fixed (int* pLevels = levels)
        {
            hr = D3D11Native.D3D11CreateDevice(
                0,
                D3D11Native.DriverTypeHardware,
                0,
                D3D11Native.CreateDeviceBgraSupport,
                pLevels,
                levels.Length,
                D3D11Native.SdkVersion,
                out device,
                out _,
                out context);

            if (hr < 0)
            {
                hr = D3D11Native.D3D11CreateDevice(
                    0,
                    D3D11Native.DriverTypeWarp,
                    0,
                    D3D11Native.CreateDeviceBgraSupport,
                    pLevels,
                    levels.Length,
                    D3D11Native.SdkVersion,
                    out device,
                    out _,
                    out context);
            }
        }

        D3D11Native.ThrowIfFailed(hr, "D3D11CreateDevice");

        var mtGuid = D3D11Native.IidID3D10Multithread;
        if (Marshal.QueryInterface(device, in mtGuid, out multithread) >= 0 && multithread != 0)
        {
            _ = D3D11Native.SetMultithreadProtected(multithread, 1);
        }

        var dxgiGuid = D3D11Native.IidIDxgiDevice;
        D3D11Native.ThrowIfFailed(
            Marshal.QueryInterface(device, in dxgiGuid, out dxgiDevice),
            "QueryInterface(IDXGIDevice)");

        D3D11Native.ThrowIfFailed(
            D3D11Native.DxgiDeviceGetAdapter(dxgiDevice, out dxgiAdapter),
            "IDXGIDevice.GetAdapter");

        D3D11Native.ThrowIfFailed(
            D3D11Native.DxgiObjectGetParent(dxgiAdapter, D3D11Native.IidIDxgiFactory2, out dxgiFactory2),
            "IDXGIAdapter.GetParent(IDXGIFactory2)");

        D3D11Native.ThrowIfFailed(
            D3D11Native.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectableDevice),
            "CreateDirect3D11DeviceFromDXGIDevice");
        try
        {
            winRtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectableDevice);
        }
        finally
        {
            Marshal.Release(inspectableDevice);
        }
    }

    private void InitializeShaders()
    {
        nint vsBlob = 0;
        nint psBlob = 0;
        try
        {
            vsBlob = CompileShader(VertexShaderHlsl, "main", "vs_4_0");
            D3D11Native.ThrowIfFailed(
                D3D11Native.DeviceCreateVertexShader(
                    device,
                    D3D11Native.BlobGetBufferPointer(vsBlob),
                    D3D11Native.BlobGetBufferSize(vsBlob),
                    out vertexShader),
                "CreateVertexShader");

            psBlob = CompileShader(PixelShaderHlsl, "main", "ps_4_0");
            D3D11Native.ThrowIfFailed(
                D3D11Native.DeviceCreatePixelShader(
                    device,
                    D3D11Native.BlobGetBufferPointer(psBlob),
                    D3D11Native.BlobGetBufferSize(psBlob),
                    out pixelShader),
                "CreatePixelShader");

            var samplerDesc = new D3D11Native.D3D11SamplerDesc
            {
                Filter = D3D11Native.D3D11FilterMinMagMipLinear,
                AddressU = D3D11Native.D3D11TextureAddressClamp,
                AddressV = D3D11Native.D3D11TextureAddressClamp,
                AddressW = D3D11Native.D3D11TextureAddressClamp,
                MipLodBias = 0f,
                MaxAnisotropy = 1,
                ComparisonFunc = D3D11Native.D3D11ComparisonNever,
                MinLod = 0f,
                MaxLod = float.MaxValue,
            };

            D3D11Native.ThrowIfFailed(
                D3D11Native.DeviceCreateSamplerState(device, in samplerDesc, out samplerState),
                "CreateSamplerState");
        }
        finally
        {
            D3D11Native.SafeRelease(ref psBlob);
            D3D11Native.SafeRelease(ref vsBlob);
        }
    }

    private static nint CompileShader(string source, string entryPoint, string target)
    {
        var bytes = Encoding.ASCII.GetBytes(source);
        nint codeBlob = 0;
        nint errorBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = bytes)
            {
                hr = D3D11Native.D3DCompile(
                    pSrc,
                    (nuint)bytes.Length,
                    null,
                    0,
                    0,
                    entryPoint,
                    target,
                    0,
                    0,
                    out codeBlob,
                    out errorBlob);
            }

            if (hr < 0)
            {
                var detail = errorBlob != 0
                    ? Marshal.PtrToStringAnsi(D3D11Native.BlobGetBufferPointer(errorBlob)) ?? $"0x{hr:X8}"
                    : $"0x{hr:X8}";
                throw new InvalidOperationException($"D3DCompile({target}) failed: {detail}");
            }

            var result = codeBlob;
            codeBlob = 0;
            return result;
        }
        finally
        {
            D3D11Native.SafeRelease(ref errorBlob);
            D3D11Native.SafeRelease(ref codeBlob);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }
}
