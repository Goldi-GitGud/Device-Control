using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Actions.Screen.Graphics;

internal static unsafe partial class D3D11Native
{
    internal const int DriverTypeHardware = 1;
    internal const int DriverTypeWarp = 5;
    internal const uint CreateDeviceBgraSupport = 0x20;
    internal const uint SdkVersion = 7;

    internal const uint DxgiFormatB8G8R8A8Unorm = 87;
    internal const uint DxgiUsageRenderTargetOutput = 0x20;
    internal const uint DxgiSwapEffectDiscard = 0;
    internal const uint DxgiSwapEffectFlipDiscard = 4;
    internal const uint DxgiScalingStretch = 0;
    internal const uint DxgiAlphaModeIgnore = 3;

    internal const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    internal const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);

    internal const uint D3D11UsageDefault = 0;
    internal const uint D3D11BindShaderResource = 0x8;
    internal const uint D3D11BindRenderTarget = 0x20;
    internal const uint D3D11FilterMinMagMipLinear = 0x15;
    internal const uint D3D11TextureAddressClamp = 3;
    internal const uint D3D11ComparisonNever = 1;
    internal const uint D3D11PrimitiveTopologyTriangleList = 4;

    internal static readonly int[] DefaultFeatureLevels =
    {
        0xB100, // 11_1
        0xB000, // 11_0
        0xA100, // 10_1
        0xA000, // 10_0
    };

    internal static readonly Guid IidIDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    internal static readonly Guid IidIDxgiSurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    internal static readonly Guid IidIDxgiFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    internal static readonly Guid IidID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    internal static readonly Guid IidID3D10Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
    internal static readonly Guid IidIDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    internal static readonly Guid IidIGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    internal static readonly Guid IidIGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    [StructLayout(LayoutKind.Sequential)]
    internal struct DxgiSampleDesc
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DxgiSwapChainDesc1
    {
        public uint Width;
        public uint Height;
        public uint Format;
        public int Stereo;
        public DxgiSampleDesc SampleDesc;
        public uint BufferUsage;
        public uint BufferCount;
        public uint Scaling;
        public uint SwapEffect;
        public uint AlphaMode;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DxgiSampleDesc SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11SubresourceData
    {
        public nint SysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11SamplerDesc
    {
        public uint Filter;
        public uint AddressU;
        public uint AddressV;
        public uint AddressW;
        public float MipLodBias;
        public uint MaxAnisotropy;
        public uint ComparisonFunc;
        public fixed float BorderColor[4];
        public float MinLod;
        public float MaxLod;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11Viewport
    {
        public float TopLeftX;
        public float TopLeftY;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [LibraryImport("d3d11.dll")]
    internal static partial int D3D11CreateDevice(
        nint pAdapter,
        int driverType,
        nint software,
        uint flags,
        int* pFeatureLevels,
        int featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out int pFeatureLevel,
        out nint ppImmediateContext);

    [LibraryImport("d3d11.dll")]
    internal static partial int CreateDirect3D11DeviceFromDXGIDevice(
        nint dxgiDevice,
        out nint graphicsDevice);

    [LibraryImport("d3d11.dll")]
    internal static partial int CreateDirect3D11SurfaceFromDXGISurface(
        nint dxgiSurface,
        out nint graphicsSurface);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    internal static extern int D3DCompile(
        byte* pSrcData,
        nuint srcDataSize,
        string? pSourceName,
        nint pDefines,
        nint pInclude,
        string pEntrypoint,
        string pTarget,
        uint flags1,
        uint flags2,
        out nint ppCode,
        out nint ppErrorMsgs);

    internal static void SafeRelease(ref nint comPtr)
    {
        if (comPtr != 0)
        {
            var ptr = comPtr;
            comPtr = 0;
            Marshal.Release(ptr);
        }
    }

    internal static int SetMultithreadProtected(nint multithread, int protect)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, int, int>)GetVtblSlot(multithread, 5);
        return fn(multithread, protect);
    }

    internal static int DxgiDeviceGetAdapter(nint dxgiDevice, out nint adapter)
    {
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetVtblSlot(dxgiDevice, 7);
        var hr = fn(dxgiDevice, &result);
        adapter = result;
        return hr;
    }

    internal static int DxgiObjectGetParent(nint dxgiObject, in Guid riid, out nint parent)
    {
        var id = riid;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtblSlot(dxgiObject, 6);
        var hr = fn(dxgiObject, &id, &result);
        parent = result;
        return hr;
    }

    internal static int CreateSwapChainForHwnd(
        nint factory2,
        nint device,
        nint hwnd,
        in DxgiSwapChainDesc1 desc,
        out nint swapChain)
    {
        var localDesc = desc;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, DxgiSwapChainDesc1*, nint, nint, nint*, int>)GetVtblSlot(factory2, 15);
        var hr = fn(factory2, device, hwnd, &localDesc, 0, 0, &result);
        swapChain = result;
        return hr;
    }

    internal static int SwapChainPresent(nint swapChain, uint syncInterval, uint flags)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)GetVtblSlot(swapChain, 8);
        return fn(swapChain, syncInterval, flags);
    }

    internal static int SwapChainGetBuffer(nint swapChain, uint bufferIndex, in Guid riid, out nint surface)
    {
        var id = riid;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)GetVtblSlot(swapChain, 9);
        var hr = fn(swapChain, bufferIndex, &id, &result);
        surface = result;
        return hr;
    }

    internal static int SwapChainResizeBuffers(
        nint swapChain,
        uint bufferCount,
        uint width,
        uint height,
        uint format,
        uint flags)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, int>)GetVtblSlot(swapChain, 13);
        return fn(swapChain, bufferCount, width, height, format, flags);
    }

    internal static int DeviceCreateTexture2D(
        nint device,
        in D3D11Texture2DDesc desc,
        D3D11SubresourceData* initialData,
        out nint texture)
    {
        var localDesc = desc;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int>)GetVtblSlot(device, 5);
        var hr = fn(device, &localDesc, (nint)initialData, &result);
        texture = result;
        return hr;
    }

    internal static int DeviceCreateShaderResourceView(nint device, nint resource, out nint srv)
    {
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)GetVtblSlot(device, 7);
        var hr = fn(device, resource, 0, &result);
        srv = result;
        return hr;
    }

    internal static int DeviceCreateRenderTargetView(nint device, nint resource, out nint rtv)
    {
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)GetVtblSlot(device, 9);
        var hr = fn(device, resource, 0, &result);
        rtv = result;
        return hr;
    }

    internal static int DeviceCreateVertexShader(nint device, nint bytecode, nuint length, out nint vertexShader)
    {
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)GetVtblSlot(device, 12);
        var hr = fn(device, bytecode, length, 0, &result);
        vertexShader = result;
        return hr;
    }

    internal static int DeviceCreatePixelShader(nint device, nint bytecode, nuint length, out nint pixelShader)
    {
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)GetVtblSlot(device, 15);
        var hr = fn(device, bytecode, length, 0, &result);
        pixelShader = result;
        return hr;
    }

    internal static int DeviceCreateSamplerState(nint device, in D3D11SamplerDesc desc, out nint samplerState)
    {
        var localDesc = desc;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11SamplerDesc*, nint*, int>)GetVtblSlot(device, 23);
        var hr = fn(device, &localDesc, &result);
        samplerState = result;
        return hr;
    }

    internal static void ContextPsSetShaderResources(nint context, uint startSlot, uint count, nint* srvs)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)GetVtblSlot(context, 8);
        fn(context, startSlot, count, srvs);
    }

    internal static void ContextPsSetShader(nint context, nint pixelShader)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)GetVtblSlot(context, 9);
        fn(context, pixelShader, 0, 0);
    }

    internal static void ContextPsSetSamplers(nint context, uint startSlot, uint count, nint* samplers)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)GetVtblSlot(context, 10);
        fn(context, startSlot, count, samplers);
    }

    internal static void ContextVsSetShader(nint context, nint vertexShader)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)GetVtblSlot(context, 11);
        fn(context, vertexShader, 0, 0);
    }

    internal static void ContextDraw(nint context, uint vertexCount, uint startVertexLocation)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, uint, void>)GetVtblSlot(context, 13);
        fn(context, vertexCount, startVertexLocation);
    }

    internal static void ContextIaSetPrimitiveTopology(nint context, uint topology)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, void>)GetVtblSlot(context, 24);
        fn(context, topology);
    }

    internal static void ContextOmSetRenderTargets(nint context, uint numViews, nint* rtvs)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)GetVtblSlot(context, 33);
        fn(context, numViews, rtvs, 0);
    }

    internal static void ContextRsSetViewports(nint context, uint numViewports, in D3D11Viewport viewport)
    {
        var vp = viewport;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, D3D11Viewport*, void>)GetVtblSlot(context, 44);
        fn(context, numViewports, &vp);
    }

    internal static void ContextCopyResource(nint context, nint destination, nint source)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, void>)GetVtblSlot(context, 47);
        fn(context, destination, source);
    }

    internal static void ContextUpdateSubresource(nint context, nint destination, nint data, uint rowPitch)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint, uint, uint, void>)GetVtblSlot(context, 48);
        fn(context, destination, 0, 0, data, rowPitch, 0);
    }

    internal static void ContextClearRenderTargetView(nint context, nint rtv, float r, float g, float b, float a)
    {
        var rgba = stackalloc float[4];
        rgba[0] = r;
        rgba[1] = g;
        rgba[2] = b;
        rgba[3] = a;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, float*, void>)GetVtblSlot(context, 50);
        fn(context, rtv, rgba);
    }

    internal static nint BlobGetBufferPointer(nint blob)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint>)GetVtblSlot(blob, 3);
        return fn(blob);
    }

    internal static nuint BlobGetBufferSize(nint blob)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nuint>)GetVtblSlot(blob, 4);
        return fn(blob);
    }

    internal static int DxgiInterfaceAccessGetInterface(nint access, in Guid riid, out nint resultPtr)
    {
        var id = riid;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtblSlot(access, 3);
        var hr = fn(access, &id, &result);
        resultPtr = result;
        return hr;
    }

    internal static int CaptureItemInteropCreateForMonitor(nint interop, nint hMonitor, in Guid riid, out nint itemPtr)
    {
        var id = riid;
        nint result = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)GetVtblSlot(interop, 4);
        var hr = fn(interop, hMonitor, &id, &result);
        itemPtr = result;
        return hr;
    }

    internal static void ThrowIfFailed(int hr, string operation)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
            throw new InvalidOperationException($"{operation} failed with HRESULT 0x{hr:X8}.");
        }
    }

    private static nint GetVtblSlot(nint comPtr, int index) =>
        (*((nint**)comPtr))[index];
}
