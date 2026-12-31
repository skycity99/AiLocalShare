using System.Runtime.InteropServices;

namespace AiLocalShare.App.Views.Dx11;

/// <summary>
/// Pure zero-dependency DirectX 11 + D3D9Ex (for WPF D3DImage shared surface) + D3DCompiler_47
/// unsafe COM vtable bindings calling only built-in Windows OS DLLs.
/// </summary>
internal static unsafe class NativeDx11
{
    public const int D3D_DRIVER_TYPE_HARDWARE = 1;
    public const int D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    public const int D3D11_SDK_VERSION = 7;

    public const int DXGI_FORMAT_R32G32B32_FLOAT = 6;
    public const int DXGI_FORMAT_R32G32B32A32_FLOAT = 2;
    public const int DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    public const int DXGI_FORMAT_R11G11B10_FLOAT = 26;
    public const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    public const int D3D11_USAGE_DEFAULT = 0;
    public const int D3D11_USAGE_DYNAMIC = 2;
    public const int D3D11_BIND_VERTEX_BUFFER = 0x1;
    public const int D3D11_BIND_CONSTANT_BUFFER = 0x4;
    public const int D3D11_BIND_SHADER_RESOURCE = 0x8;
    public const int D3D11_BIND_RENDER_TARGET = 0x20;
    public const int D3D11_BIND_UNORDERED_ACCESS = 0x80;
    public const int D3D11_CPU_ACCESS_WRITE = 0x10000;
    public const int D3D11_RESOURCE_MISC_SHARED = 0x2;
    public const int D3D11_RESOURCE_MISC_BUFFER_STRUCTURED = 0x40;
    public const int D3D11_MAP_WRITE_DISCARD = 4;

    public const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    public const int DXGI_SWAP_EFFECT_FLIP_DISCARD = 4;
    public const int DXGI_SCALING_STRETCH = 0;
    public const int DXGI_ALPHA_MODE_IGNORE = 3;
    public const uint DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING = 0x800;
    public const uint DXGI_PRESENT_ALLOW_TEARING = 0x200;

    public static readonly Guid IID_IDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    public static readonly Guid IID_IDXGIFactory5 = new("7632e1f5-ee65-4dca-87fd-84cd75f8838d");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SWAP_CHAIN_DESC1
    {
        public uint Width, Height;
        public int Format;
        public int Stereo;
        public uint SampleCount, SampleQuality;
        public uint BufferUsage;
        public uint BufferCount;
        public int Scaling;
        public int SwapEffect;
        public int AlphaMode;
        public uint Flags;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    public static extern int CreateDXGIFactory1(in Guid riid, out nint ppFactory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandleW(string? lpModuleName);

    public static int CreateSwapChainForHwnd(nint factory2, nint dev, nint hwnd, DXGI_SWAP_CHAIN_DESC1* desc, out nint swapChain)
    {
        fixed (nint* p = &swapChain)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nint, DXGI_SWAP_CHAIN_DESC1*, nint, nint, nint*, int>)(*(void***)factory2)[15])(factory2, dev, hwnd, desc, 0, 0, p);
    }

    public static int CheckAllowTearing(nint factory5)
    {
        int allow = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, int, int*, uint, int>)(*(void***)factory5)[28])(factory5, 0, &allow, 4);
        return hr >= 0 ? allow : 0;
    }

    public static int SwapChainPresent(nint sc, uint syncInterval, uint flags) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)(*(void***)sc)[8])(sc, syncInterval, flags);

    public static int SwapChainGetBuffer(nint sc, uint index, in Guid iid, out nint surface)
    {
        var g = iid;
        fixed (nint* p = &surface)
            return ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)(*(void***)sc)[9])(sc, index, &g, p);
    }

    public static int SwapChainResizeBuffers(nint sc, uint count, uint w, uint h, int fmt, uint flags) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)(*(void***)sc)[13])(sc, count, w, h, fmt, flags);

    public static int CreateUAV(nint dev, nint res, nint desc, out nint uav)
    {
        fixed (nint* p = &uav)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)(*(void***)dev)[8])(dev, res, desc, p);
    }

    public static int CreateComputeShader(nint dev, nint bytecode, nuint len, out nint cs)
    {
        fixed (nint* p = &cs)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)(*(void***)dev)[18])(dev, bytecode, len, 0, p);
    }

    public static void VSSetSRVs(nint ctx, uint slot, uint count, nint* srvs) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[25])(ctx, slot, count, srvs);

    public static void Dispatch(nint ctx, uint x, uint y, uint z) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)(*(void***)ctx)[41])(ctx, x, y, z);

    public static void CSSetSRVs(nint ctx, uint slot, uint count, nint* srvs) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[67])(ctx, slot, count, srvs);

    public static void CSSetUAVs(nint ctx, uint slot, uint count, nint* uavs)
    {
        uint* init = stackalloc uint[(int)count];
        for (int i = 0; i < count; i++) init[i] = 0xFFFFFFFF;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, void>)(*(void***)ctx)[68])(ctx, slot, count, uavs, init);
    }

    public static void CSSetShader(nint ctx, nint cs) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)(*(void***)ctx)[69])(ctx, cs, 0, 0);

    public static void CSSetCB(nint ctx, uint slot, nint cb) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[71])(ctx, slot, 1, &cb);

    public const int D3D11_PRIMITIVE_TOPOLOGY_LINELIST = 2;
    public const int D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST = 4;

    public const int D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    public const int D3D11_TEXTURE_ADDRESS_CLAMP = 3;
    public const int D3D11_CULL_NONE = 1;
    public const int D3D11_FILL_SOLID = 3;

    public const int D3D11_BLEND_ONE = 2;
    public const int D3D11_BLEND_SRC_ALPHA = 5;
    public const int D3D11_BLEND_INV_SRC_ALPHA = 6;
    public const int D3D11_BLEND_OP_ADD = 1;

    public const int D3D11_INPUT_PER_VERTEX_DATA = 0;
    public const int D3D11_INPUT_PER_INSTANCE_DATA = 1;

    public const uint D3D_SDK_VERSION_9 = 32;
    public const int D3DDEVTYPE_HAL = 1;
    public const uint D3DCREATE_FPU_PRESERVE = 0x02;
    public const uint D3DCREATE_MULTITHREADED = 0x04;
    public const uint D3DCREATE_HARDWARE_VERTEXPROCESSING = 0x40;
    public const uint D3DUSAGE_RENDERTARGET = 0x01;
    public const int D3DFMT_A8R8G8B8 = 21;
    public const int D3DPOOL_DEFAULT = 0;
    public const int D3DSWAPEFFECT_DISCARD = 1;

    public static readonly Guid IID_IDXGIResource = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");

    public const int D3D11_QUERY_EVENT = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_QUERY_DESC { public int Query; public uint MiscFlags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth;
        public int Usage;
        public uint BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SUBRESOURCE_DATA
    {
        public void* pSysMem;
        public uint SysMemPitch, SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_INPUT_ELEMENT_DESC
    {
        public byte* SemanticName;
        public uint SemanticIndex;
        public int Format;
        public uint InputSlot, AlignedByteOffset;
        public int InputSlotClass;
        public uint InstanceDataStepRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_VIEWPORT
    {
        public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_MAPPED_SUBRESOURCE
    {
        public void* pData;
        public uint RowPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_RENDER_TARGET_BLEND_DESC
    {
        public int BlendEnable;
        public int SrcBlend, DestBlend, BlendOp;
        public int SrcBlendAlpha, DestBlendAlpha, BlendOpAlpha;
        public byte RenderTargetWriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BLEND_DESC
    {
        public int AlphaToCoverageEnable;
        public int IndependentBlendEnable;
        public D3D11_RENDER_TARGET_BLEND_DESC RT0, RT1, RT2, RT3, RT4, RT5, RT6, RT7;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_RASTERIZER_DESC
    {
        public int FillMode, CullMode, FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp, SlopeScaledDepthBias;
        public int DepthClipEnable, ScissorEnable, MultisampleEnable, AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SAMPLER_DESC
    {
        public int Filter, AddressU, AddressV, AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public int ComparisonFunc;
        public float BorderR, BorderG, BorderB, BorderA;
        public float MinLOD, MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3DPRESENT_PARAMETERS
    {
        public uint BackBufferWidth, BackBufferHeight;
        public int BackBufferFormat;
        public uint BackBufferCount;
        public int MultiSampleType;
        public uint MultiSampleQuality;
        public int SwapEffect;
        public nint hDeviceWindow;
        public int Windowed;
        public int EnableAutoDepthStencil;
        public int AutoDepthStencilFormat;
        public uint Flags;
        public uint FullScreen_RefreshRateInHz;
        public uint PresentationInterval;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    public static extern int D3D11CreateDevice(
        nint pAdapter, int driverType, nint software, uint flags,
        int* pFeatureLevels, uint featureLevels, uint sdkVersion,
        out nint ppDevice, out int pFeatureLevel, out nint ppImmediateContext);

    [DllImport("d3d9.dll", ExactSpelling = true)]
    public static extern int Direct3DCreate9Ex(uint sdkVersion, out nint ppD3D9Ex);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    public static extern int D3DCompile(
        byte* pSrcData, nuint srcDataSize, byte* pSourceName,
        nint pDefines, nint pInclude, byte* pEntrypoint, byte* pTarget,
        uint flags1, uint flags2, out nint ppCode, out nint ppErrorMsgs);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint GetDesktopWindow();

    public static void SafeRelease(ref nint ptr)
    {
        if (ptr == 0) return;
        var vt = *(void***)ptr;
        ((delegate* unmanaged[Stdcall]<nint, uint>)vt[2])(ptr);
        ptr = 0;
    }

    public static int QueryInterface(nint obj, in Guid iid, out nint ppv)
    {
        var g = iid;
        var vt = *(void***)obj;
        fixed (nint* p = &ppv)
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vt[0])(obj, &g, p);
    }

    public static nint BlobPtr(nint blob) => ((delegate* unmanaged[Stdcall]<nint, nint>)(*(void***)blob)[3])(blob);
    public static nuint BlobSize(nint blob) => ((delegate* unmanaged[Stdcall]<nint, nuint>)(*(void***)blob)[4])(blob);

    // ID3D11Device vtable helpers
    public static int CreateBuffer(nint dev, D3D11_BUFFER_DESC* desc, D3D11_SUBRESOURCE_DATA* init, out nint buf)
    {
        fixed (nint* p = &buf)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, nint*, int>)(*(void***)dev)[3])(dev, desc, init, p);
    }

    public static int CreateTexture2D(nint dev, D3D11_TEXTURE2D_DESC* desc, D3D11_SUBRESOURCE_DATA* init, out nint tex)
    {
        fixed (nint* p = &tex)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_TEXTURE2D_DESC*, D3D11_SUBRESOURCE_DATA*, nint*, int>)(*(void***)dev)[5])(dev, desc, init, p);
    }

    public static int CreateSRV(nint dev, nint res, nint desc, out nint srv)
    {
        fixed (nint* p = &srv)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)(*(void***)dev)[7])(dev, res, desc, p);
    }

    public static int CreateRTV(nint dev, nint res, nint desc, out nint rtv)
    {
        fixed (nint* p = &rtv)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)(*(void***)dev)[9])(dev, res, desc, p);
    }

    public static int CreateInputLayout(nint dev, D3D11_INPUT_ELEMENT_DESC* elems, uint count, nint bytecode, nuint len, out nint layout)
    {
        fixed (nint* p = &layout)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_INPUT_ELEMENT_DESC*, uint, nint, nuint, nint*, int>)(*(void***)dev)[11])(dev, elems, count, bytecode, len, p);
    }

    public static int CreateVertexShader(nint dev, nint bytecode, nuint len, out nint vs)
    {
        fixed (nint* p = &vs)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)(*(void***)dev)[12])(dev, bytecode, len, 0, p);
    }

    public static int CreatePixelShader(nint dev, nint bytecode, nuint len, out nint ps)
    {
        fixed (nint* p = &ps)
            return ((delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)(*(void***)dev)[15])(dev, bytecode, len, 0, p);
    }

    public static int CreateBlendState(nint dev, D3D11_BLEND_DESC* desc, out nint bs)
    {
        fixed (nint* p = &bs)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_BLEND_DESC*, nint*, int>)(*(void***)dev)[20])(dev, desc, p);
    }

    public static int CreateRasterizerState(nint dev, D3D11_RASTERIZER_DESC* desc, out nint rs)
    {
        fixed (nint* p = &rs)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_RASTERIZER_DESC*, nint*, int>)(*(void***)dev)[22])(dev, desc, p);
    }

    public static int CreateSamplerState(nint dev, D3D11_SAMPLER_DESC* desc, out nint ss)
    {
        fixed (nint* p = &ss)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_SAMPLER_DESC*, nint*, int>)(*(void***)dev)[23])(dev, desc, p);
    }

    public static int CreateQuery(nint dev, D3D11_QUERY_DESC* desc, out nint q)
    {
        fixed (nint* p = &q)
            return ((delegate* unmanaged[Stdcall]<nint, D3D11_QUERY_DESC*, nint*, int>)(*(void***)dev)[24])(dev, desc, p);
    }

    public static void EndQuery(nint ctx, nint q) => ((delegate* unmanaged[Stdcall]<nint, nint, void>)(*(void***)ctx)[28])(ctx, q);
    public static int GetQueryData(nint ctx, nint q, void* data, uint size, uint flags) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, void*, uint, uint, int>)(*(void***)ctx)[29])(ctx, q, data, size, flags);

    // IDXGIResource slot 8
    public static int GetSharedHandle(nint dxgiRes, out nint handle)
    {
        fixed (nint* p = &handle)
            return ((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(void***)dxgiRes)[8])(dxgiRes, p);
    }

    // IDirect3D9Ex slot 20, IDirect3DDevice9Ex slot 23, IDirect3DTexture9 slot 18
    public static int D3D9ExCreateDeviceEx(nint d3d9ex, uint adapter, int devType, nint hwnd, uint flags, D3DPRESENT_PARAMETERS* pp, nint fsMode, out nint dev9ex)
    {
        fixed (nint* p = &dev9ex)
            return ((delegate* unmanaged[Stdcall]<nint, uint, int, nint, uint, D3DPRESENT_PARAMETERS*, nint, nint*, int>)(*(void***)d3d9ex)[20])(d3d9ex, adapter, devType, hwnd, flags, pp, fsMode, p);
    }

    public static int D3D9CreateTexture(nint dev9, uint w, uint h, uint levels, uint usage, int fmt, int pool, out nint tex9, ref nint sharedHandle)
    {
        fixed (nint* pT = &tex9, pH = &sharedHandle)
            return ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, int, int, nint*, nint*, int>)(*(void***)dev9)[23])(dev9, w, h, levels, usage, fmt, pool, pT, pH);
    }

    public static int D3D9TextureGetSurfaceLevel(nint tex9, uint level, out nint surf9)
    {
        fixed (nint* p = &surf9)
            return ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(void***)tex9)[18])(tex9, level, p);
    }

    // ID3D11DeviceContext vtable helpers (verified slots!)
    public static void VSSetCB(nint ctx, uint slot, nint cb) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[7])(ctx, slot, 1, &cb);
    public static void PSSetSRV(nint ctx, uint slot, nint srv) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[8])(ctx, slot, 1, &srv);
    public static void PSSetSRVs(nint ctx, uint slot, uint count, nint* srvs) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[8])(ctx, slot, count, srvs);
    public static void PSSetShader(nint ctx, nint ps) => ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)(*(void***)ctx)[9])(ctx, ps, 0, 0);
    public static void PSSetSampler(nint ctx, uint slot, nint ss) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[10])(ctx, slot, 1, &ss);
    public static void VSSetShader(nint ctx, nint vs) => ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)(*(void***)ctx)[11])(ctx, vs, 0, 0);
    public static void Draw(nint ctx, uint count, uint start) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)(*(void***)ctx)[13])(ctx, count, start);
    public static int Map(nint ctx, nint res, uint sub, int type, uint flags, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        fixed (D3D11_MAPPED_SUBRESOURCE* p = &mapped)
            return ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, D3D11_MAPPED_SUBRESOURCE*, int>)(*(void***)ctx)[14])(ctx, res, sub, type, flags, p);
    }
    public static void Unmap(nint ctx, nint res, uint sub) => ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)(*(void***)ctx)[15])(ctx, res, sub);
    public static void PSSetCB(nint ctx, uint slot, nint cb) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(void***)ctx)[16])(ctx, slot, 1, &cb);
    public static void IASetInputLayout(nint ctx, nint layout) => ((delegate* unmanaged[Stdcall]<nint, nint, void>)(*(void***)ctx)[17])(ctx, layout);
    public static void IASetVBs(nint ctx, uint start, uint count, nint* bufs, uint* strides, uint* offsets) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, uint*, void>)(*(void***)ctx)[18])(ctx, start, count, bufs, strides, offsets);
    public static void DrawInstanced(nint ctx, uint vtxPerInst, uint instCount, uint startVtx, uint startInst) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)(*(void***)ctx)[21])(ctx, vtxPerInst, instCount, startVtx, startInst);
    public static void IASetTopology(nint ctx, int topo) => ((delegate* unmanaged[Stdcall]<nint, int, void>)(*(void***)ctx)[24])(ctx, topo);
    public static void OMSetRT(nint ctx, nint rtv) => ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)(*(void***)ctx)[33])(ctx, 1, &rtv, 0);
    public static void OMSetBlend(nint ctx, nint bs)
    {
        float* factor = stackalloc float[4];
        factor[0] = factor[1] = factor[2] = factor[3] = 1f;
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)(*(void***)ctx)[35])(ctx, bs, factor, 0xFFFFFFFF);
    }
    public static void RSSetState(nint ctx, nint rs) => ((delegate* unmanaged[Stdcall]<nint, nint, void>)(*(void***)ctx)[43])(ctx, rs);
    public static void RSSetViewport(nint ctx, D3D11_VIEWPORT* vp) => ((delegate* unmanaged[Stdcall]<nint, uint, D3D11_VIEWPORT*, void>)(*(void***)ctx)[44])(ctx, 1, vp);
    public static void ClearRTV(nint ctx, nint rtv, float r, float g, float b, float a)
    {
        float* col = stackalloc float[4];
        col[0] = r; col[1] = g; col[2] = b; col[3] = a;
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)(*(void***)ctx)[50])(ctx, rtv, col);
    }
    public static void Flush(nint ctx) => ((delegate* unmanaged[Stdcall]<nint, void>)(*(void***)ctx)[111])(ctx);
}
