using System.Runtime.InteropServices;
using AiLocalShare.Core.Models;

namespace AiLocalShare.App.Media.Native;

/// <summary>
/// Zero-dependency Windows Graphics Capture (WGC) session using pure combase.dll + WinRT COM vtables
/// and D3D11 staging readback. Eliminates the ~24 MB Microsoft.Windows.SDK.NET.dll + WinRT.Runtime.dll
/// single-file overhead while keeping full WGC monitor/window capture, occlusion-free rendering,
/// cursor capture, and Windows 11 borderless capture.
/// </summary>
internal sealed unsafe class WgcCaptureSession : IDisposable
{
    private const string GraphicsCaptureSessionClass = "Windows.Graphics.Capture.GraphicsCaptureSession";
    private const string GraphicsCaptureItemClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
    private const string Direct3D11CaptureFramePoolClass = "Windows.Graphics.Capture.Direct3D11CaptureFramePool";

    private static readonly Guid IidGraphicsCaptureSessionStatics = new("2224A540-5974-49AA-B232-0882536F4CB5");
    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidDirect3D11CaptureFramePoolStatics2 = new("589B103F-6BBC-5DF5-A991-02E28B3B66D5");
    private static readonly Guid IidDirect3D11CaptureFramePool = new("24EB6D22-1975-422E-82E7-780DBD8DDF24");
    private static readonly Guid IidDirect3D11CaptureFrame = new("FA50C623-38DA-4B32-ACF3-FA9734AD800E");
    private static readonly Guid IidGraphicsCaptureSession = new("814E42A9-F70F-4AD7-939B-FDDCC6EB880D");
    private static readonly Guid IidGraphicsCaptureSession2 = new("2C39AE40-7D2E-5044-804E-8B6799D4CF9E");
    private static readonly Guid IidGraphicsCaptureSession3 = new("F2CDD966-22AE-5EA1-9596-3A289344C3BE");
    private static readonly Guid IidClosable = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
    private static readonly Guid IidDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidD3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private const int DirectXPixelFormat_B8G8R8A8UIntNormalized = 87;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;

    private static int _winrtInitAttempted;
    private static int _supportedCache = -1; // -1 unknown, 0 false, 1 true

    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _stagingTex;
    private uint _stagingW;
    private uint _stagingH;
    private uint _stagingFormat;

    private IntPtr _winrtDevice;  // IDirect3DDevice
    private IntPtr _item;         // IGraphicsCaptureItem
    private IntPtr _framePool;    // IDirect3D11CaptureFramePool
    private IntPtr _session;      // IGraphicsCaptureSession

    private SizeInt32 _lastSize;
    private bool _disposed;

    // 4-slot ring buffer to reduce per-frame GC allocation while staying safe for async UI rendering
    private byte[][]? _ringBuffers;
    private int _ringIndex;
    private int _bufW;
    private int _bufH;

    public bool IsClosed { get; private set; }
    public byte[]? LastFrameData { get; private set; }
    public int LastFrameWidth { get; private set; }
    public int LastFrameHeight { get; private set; }

    public WgcCaptureSession(Action<string, string> log)
    {
        _log = log;
    }

    private static void EnsureWinRtInitialized()
    {
        if (Interlocked.Exchange(ref _winrtInitAttempted, 1) == 0)
        {
            // RO_INIT_MULTITHREADED = 1; S_FALSE or RPC_E_CHANGED_MODE are benign on already-initialized threads
            try { RoInitialize(1); } catch { }
        }
    }

    public static bool IsSupported()
    {
        int cached = Volatile.Read(ref _supportedCache);
        if (cached >= 0) return cached == 1;

        try
        {
            EnsureWinRtInitialized();
            int hr = GetActivationFactory(GraphicsCaptureSessionClass, IidGraphicsCaptureSessionStatics, out IntPtr pStatics);
            if (hr < 0 || pStatics == IntPtr.Zero)
            {
                Volatile.Write(ref _supportedCache, 0);
                return false;
            }
            try
            {
                // IInspectable (0..5), IsSupported (6)
                IntPtr* vtbl = *(IntPtr**)pStatics;
                var isSupported = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)vtbl[6];
                byte result = 0;
                hr = isSupported(pStatics, &result);
                bool ok = hr >= 0 && result != 0;
                Volatile.Write(ref _supportedCache, ok ? 1 : 0);
                return ok;
            }
            finally
            {
                Marshal.Release(pStatics);
            }
        }
        catch
        {
            Volatile.Write(ref _supportedCache, 0);
            return false;
        }
    }

    public bool Start(ScreenShareTarget target, int targetWidth, int targetHeight)
    {
        lock (_lock)
        {
            if (_disposed) return false;
            try
            {
                if (!IsSupported())
                {
                    _log("WGC", "GraphicsCaptureSession.IsSupported() returned false.");
                    return false;
                }

                EnsureWinRtInitialized();

                // 1. Create dedicated D3D11 device (BGRA support)
                uint[] levels = [0xB100, 0xB000, 0xA100, 0xA000];
                int hr = MfNative.D3D11CreateDevice(
                    IntPtr.Zero,
                    1 /* D3D_DRIVER_TYPE_HARDWARE */,
                    IntPtr.Zero,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    levels,
                    (uint)levels.Length,
                    D3D11_SDK_VERSION,
                    out _d3dDevice,
                    out _,
                    out _d3dContext);

                if (hr < 0 || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero)
                {
                    _log("WGC", $"D3D11CreateDevice failed: 0x{hr:X8}");
                    DisposeLocked();
                    return false;
                }

                object devObj = Marshal.GetObjectForIUnknown(_d3dDevice);
                if (devObj is ID3D10Multithread mt)
                    mt.SetMultithreadProtected(true);

                // 2. Wrap IDXGIDevice as WinRT IDirect3DDevice
                Guid iidDxgi = IidDxgiDevice;
                hr = Marshal.QueryInterface(_d3dDevice, in iidDxgi, out IntPtr dxgiDevPtr);
                if (hr < 0 || dxgiDevPtr == IntPtr.Zero)
                {
                    _log("WGC", $"QI IDXGIDevice failed: 0x{hr:X8}");
                    DisposeLocked();
                    return false;
                }
                try
                {
                    hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevPtr, out _winrtDevice);
                    if (hr < 0 || _winrtDevice == IntPtr.Zero)
                    {
                        _log("WGC", $"CreateDirect3D11DeviceFromDXGIDevice failed: 0x{hr:X8}");
                        DisposeLocked();
                        return false;
                    }
                }
                finally
                {
                    Marshal.Release(dxgiDevPtr);
                }

                // 3. Create GraphicsCaptureItem for monitor or window via IGraphicsCaptureItemInterop
                _item = CreateCaptureItem(target);
                if (_item == IntPtr.Zero)
                {
                    _log("WGC", $"Failed to create GraphicsCaptureItem for {target.Kind} handle=0x{target.Handle:X}");
                    DisposeLocked();
                    return false;
                }

                if (!TryGetItemSize(_item, out _lastSize) || _lastSize.Width <= 0 || _lastSize.Height <= 0)
                {
                    _log("WGC", $"GraphicsCaptureItem has invalid size {_lastSize.Width}x{_lastSize.Height}");
                    DisposeLocked();
                    return false;
                }

                _bufW = targetWidth;
                _bufH = targetHeight;
                _ringBuffers = new byte[4][];
                for (int i = 0; i < _ringBuffers.Length; i++)
                    _ringBuffers[i] = new byte[targetWidth * targetHeight * 4];

                // 4. Create FreeThreaded frame pool (IDirect3D11CaptureFramePoolStatics2::CreateFreeThreaded)
                hr = GetActivationFactory(Direct3D11CaptureFramePoolClass, IidDirect3D11CaptureFramePoolStatics2, out IntPtr pPoolStatics2);
                if (hr < 0 || pPoolStatics2 == IntPtr.Zero)
                {
                    _log("WGC", $"GetActivationFactory(CaptureFramePoolStatics2) failed: 0x{hr:X8}");
                    DisposeLocked();
                    return false;
                }
                try
                {
                    // IInspectable (0..5), CreateFreeThreaded (6)
                    IntPtr* vtbl = *(IntPtr**)pPoolStatics2;
                    var createFreeThreaded = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, IntPtr*, int>)vtbl[6];
                    IntPtr pool = IntPtr.Zero;
                    hr = createFreeThreaded(pPoolStatics2, _winrtDevice, DirectXPixelFormat_B8G8R8A8UIntNormalized, 2, _lastSize, &pool);
                    if (hr < 0 || pool == IntPtr.Zero)
                    {
                        _log("WGC", $"CreateFreeThreaded failed: 0x{hr:X8}");
                        DisposeLocked();
                        return false;
                    }
                    _framePool = pool;
                }
                finally
                {
                    Marshal.Release(pPoolStatics2);
                }

                // 5. CreateCaptureSession (IDirect3D11CaptureFramePool slot 10)
                {
                    IntPtr* vtbl = *(IntPtr**)_framePool;
                    var createSession = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[10];
                    IntPtr sess = IntPtr.Zero;
                    hr = createSession(_framePool, _item, &sess);
                    if (hr < 0 || sess == IntPtr.Zero)
                    {
                        _log("WGC", $"CreateCaptureSession failed: 0x{hr:X8}");
                        DisposeLocked();
                        return false;
                    }
                    _session = sess;
                }

                TryConfigureSession(_session);

                // 6. StartCapture (IGraphicsCaptureSession slot 6)
                {
                    IntPtr* vtbl = *(IntPtr**)_session;
                    var startCapture = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[6];
                    hr = startCapture(_session);
                    if (hr < 0)
                    {
                        _log("WGC", $"StartCapture failed: 0x{hr:X8}");
                        DisposeLocked();
                        return false;
                    }
                }

                _log("WGC", $"Started WGC capture (zero-dep COM): {target.Kind} '{target.DisplayName}' ({_lastSize.Width}x{_lastSize.Height} -> {targetWidth}x{targetHeight})");
                return true;
            }
            catch (Exception ex)
            {
                _log("WGC", $"Start exception: {ex.Message}");
                DisposeLocked();
                return false;
            }
        }
    }

    /// <summary>
    /// Polls the frame pool for the latest captured frame. Returns a new RawVideoFrame if available,
    /// or null when no new frame has been produced yet.
    /// </summary>
    public RawVideoFrame? TryCaptureNextFrame()
    {
        IntPtr frame = IntPtr.Zero;
        IntPtr surface = IntPtr.Zero;
        IntPtr srcTex = IntPtr.Zero;

        lock (_lock)
        {
            if (_disposed || IsClosed || _framePool == IntPtr.Zero || _winrtDevice == IntPtr.Zero || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero)
                return null;

            try
            {
                // IDirect3D11CaptureFramePool slot 7: TryGetNextFrame
                IntPtr* poolVtbl = *(IntPtr**)_framePool;
                var tryGetNext = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)poolVtbl[7];
                int hr = tryGetNext(_framePool, &frame);
                if (hr < 0)
                {
                    IsClosed = true;
                    _log("WGC", $"TryGetNextFrame error: 0x{hr:X8}");
                    return null;
                }
                if (frame == IntPtr.Zero)
                    return null;

                // Drain queued frames so we always encode the freshest desktop/window frame
                while (true)
                {
                    IntPtr newer = IntPtr.Zero;
                    int hr2 = tryGetNext(_framePool, &newer);
                    if (hr2 < 0 || newer == IntPtr.Zero) break;
                    CloseAndRelease(frame);
                    frame = newer;
                }

                // IDirect3D11CaptureFrame slot 8: get_ContentSize
                IntPtr* frameVtbl = *(IntPtr**)frame;
                var getContentSize = (delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)frameVtbl[8];
                SizeInt32 contentSize = default;
                if (getContentSize(frame, &contentSize) < 0 || contentSize.Width <= 0 || contentSize.Height <= 0)
                    return null;

                if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
                {
                    _lastSize = contentSize;
                    // IDirect3D11CaptureFramePool slot 6: Recreate
                    var recreate = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, int>)poolVtbl[6];
                    recreate(_framePool, _winrtDevice, DirectXPixelFormat_B8G8R8A8UIntNormalized, 2, _lastSize);
                }

                // IDirect3D11CaptureFrame slot 6: get_Surface
                var getSurface = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)frameVtbl[6];
                if (getSurface(frame, &surface) < 0 || surface == IntPtr.Zero)
                    return null;

                // QueryInterface IDirect3DDxgiInterfaceAccess -> GetInterface(ID3D11Texture2D)
                Guid iidAccess = IidDirect3DDxgiInterfaceAccess;
                if (Marshal.QueryInterface(surface, in iidAccess, out IntPtr pAccess) < 0 || pAccess == IntPtr.Zero)
                    return null;
                try
                {
                    Guid iidTex = IidD3D11Texture2D;
                    IntPtr* accVtbl = *(IntPtr**)pAccess;
                    var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)accVtbl[3];
                    if (getInterface(pAccess, &iidTex, &srcTex) < 0 || srcTex == IntPtr.Zero)
                        return null;
                }
                finally
                {
                    Marshal.Release(pAccess);
                }

                var desc = GetTexture2DDesc(srcTex);
                if (desc.Width == 0 || desc.Height == 0)
                    return null;

                if (!EnsureStagingTexture(desc.Width, desc.Height, desc.Format))
                    return null;

                CopyResource(_d3dContext, _stagingTex, srcTex);

                var mapped = new D3D11_MAPPED_SUBRESOURCE();
                hr = MapTexture(_d3dContext, _stagingTex, 0, D3D11_MAP_READ, 0, ref mapped);
                if (hr < 0 || mapped.pData == IntPtr.Zero)
                    return null;

                try
                {
                    int srcW = Math.Min((int)desc.Width, contentSize.Width);
                    int srcH = Math.Min((int)desc.Height, contentSize.Height);
                    if (srcW <= 0 || srcH <= 0 || _ringBuffers is null)
                        return null;

                    byte[] dst = _ringBuffers[_ringIndex];
                    _ringIndex = (_ringIndex + 1) % _ringBuffers.Length;

                    ScreenShareEnumerator.ScaleLetterboxBgra(
                        mapped.pData, srcW, srcH, (int)mapped.RowPitch,
                        dst, _bufW, _bufH);

                    LastFrameData = dst;
                    LastFrameWidth = _bufW;
                    LastFrameHeight = _bufH;

                    return new RawVideoFrame
                    {
                        Width = _bufW,
                        Height = _bufH,
                        BgraData = dst,
                        TimestampMs = Environment.TickCount64
                    };
                }
                finally
                {
                    UnmapTexture(_d3dContext, _stagingTex, 0);
                }
            }
            catch (Exception ex)
            {
                _log("WGC", $"TryCaptureNextFrame error: {ex.Message}");
                return null;
            }
            finally
            {
                if (srcTex != IntPtr.Zero) Marshal.Release(srcTex);
                if (surface != IntPtr.Zero) Marshal.Release(surface);
                if (frame != IntPtr.Zero) CloseAndRelease(frame);
            }
        }
    }

    private IntPtr CreateCaptureItem(ScreenShareTarget target)
    {
        int hr = GetActivationFactory(GraphicsCaptureItemClass, IidGraphicsCaptureItemInterop, out IntPtr pInterop);
        if (hr < 0 || pInterop == IntPtr.Zero)
        {
            _log("WGC", $"GetActivationFactory(CaptureItemInterop) failed: 0x{hr:X8}");
            return IntPtr.Zero;
        }

        try
        {
            Guid iidItem = IidGraphicsCaptureItem;
            IntPtr* vtbl = *(IntPtr**)pInterop;
            // IUnknown (0..2), CreateForWindow (3), CreateForMonitor (4)
            IntPtr itemPtr = IntPtr.Zero;
            if (target.Kind == ScreenShareTargetKind.Monitor)
            {
                var createForMonitor = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtbl[4];
                hr = createForMonitor(pInterop, target.Handle, &iidItem, &itemPtr);
            }
            else
            {
                var createForWindow = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtbl[3];
                hr = createForWindow(pInterop, target.Handle, &iidItem, &itemPtr);
            }

            if (hr < 0 || itemPtr == IntPtr.Zero)
            {
                _log("WGC", $"IGraphicsCaptureItemInterop failed: 0x{hr:X8}");
                return IntPtr.Zero;
            }
            return itemPtr;
        }
        finally
        {
            Marshal.Release(pInterop);
        }
    }

    private static bool TryGetItemSize(IntPtr item, out SizeInt32 size)
    {
        size = default;
        IntPtr* vtbl = *(IntPtr**)item;
        // IInspectable (0..5), get_DisplayName (6), get_Size (7)
        var getSize = (delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)vtbl[7];
        fixed (SizeInt32* pSize = &size)
        {
            return getSize(item, pSize) >= 0;
        }
    }

    private static void TryConfigureSession(IntPtr session)
    {
        // Enable cursor capture (Windows 10 2004+, IGraphicsCaptureSession2 slot 7: put_IsCursorCaptureEnabled)
        try
        {
            Guid iid2 = IidGraphicsCaptureSession2;
            if (Marshal.QueryInterface(session, in iid2, out IntPtr pSession2) == 0 && pSession2 != IntPtr.Zero)
            {
                try
                {
                    IntPtr* vtbl = *(IntPtr**)pSession2;
                    var putCursor = (delegate* unmanaged[Stdcall]<IntPtr, byte, int>)vtbl[7];
                    putCursor(pSession2, 1);
                }
                finally
                {
                    Marshal.Release(pSession2);
                }
            }
        }
        catch { }

        // Disable Windows 11 yellow capture border (IGraphicsCaptureSession3 slot 7: put_IsBorderRequired)
        try
        {
            Guid iid3 = IidGraphicsCaptureSession3;
            if (Marshal.QueryInterface(session, in iid3, out IntPtr pSession3) == 0 && pSession3 != IntPtr.Zero)
            {
                try
                {
                    IntPtr* vtbl = *(IntPtr**)pSession3;
                    var putBorder = (delegate* unmanaged[Stdcall]<IntPtr, byte, int>)vtbl[7];
                    putBorder(pSession3, 0);
                }
                finally
                {
                    Marshal.Release(pSession3);
                }
            }
        }
        catch { }
    }

    private static int GetActivationFactory(string activatableClassId, Guid iid, out IntPtr factory)
    {
        factory = IntPtr.Zero;
        fixed (char* pChars = activatableClassId)
        {
            var hdr = new HSTRING_HEADER();
            int hr = WindowsCreateStringReference(pChars, (uint)activatableClassId.Length, out hdr, out IntPtr hStr);
            if (hr < 0) return hr;
            return RoGetActivationFactory(hStr, in iid, out factory);
        }
    }

    private static void CloseAndRelease(IntPtr winrtObj)
    {
        if (winrtObj == IntPtr.Zero) return;
        try
        {
            Guid iidClosable = IidClosable;
            if (Marshal.QueryInterface(winrtObj, in iidClosable, out IntPtr pClosable) == 0 && pClosable != IntPtr.Zero)
            {
                try
                {
                    IntPtr* vtbl = *(IntPtr**)pClosable;
                    var close = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[6];
                    close(pClosable);
                }
                finally
                {
                    Marshal.Release(pClosable);
                }
            }
        }
        catch { }
        try { Marshal.Release(winrtObj); } catch { }
    }

    private bool EnsureStagingTexture(uint width, uint height, uint format)
    {
        if (_stagingTex != IntPtr.Zero && _stagingW == width && _stagingH == height && _stagingFormat == format)
            return true;

        if (_stagingTex != IntPtr.Zero)
        {
            Marshal.Release(_stagingTex);
            _stagingTex = IntPtr.Zero;
        }

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_READ,
            MiscFlags = 0
        };

        // ID3D11Device vtable slot 5: CreateTexture2D
        IntPtr* vtbl = *(IntPtr**)_d3dDevice;
        var createTex2D = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)vtbl[5];
        IntPtr outTex = IntPtr.Zero;
        int hr = createTex2D(_d3dDevice, &desc, IntPtr.Zero, &outTex);
        if (hr < 0 || outTex == IntPtr.Zero)
        {
            _log("WGC", $"CreateTexture2D(staging {width}x{height}) failed: 0x{hr:X8}");
            return false;
        }

        _stagingTex = outTex;
        _stagingW = width;
        _stagingH = height;
        _stagingFormat = format;
        return true;
    }

    private static D3D11_TEXTURE2D_DESC GetTexture2DDesc(IntPtr tex2D)
    {
        D3D11_TEXTURE2D_DESC desc = default;
        IntPtr* vtbl = *(IntPtr**)tex2D;
        var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, void>)vtbl[10];
        getDesc(tex2D, &desc);
        return desc;
    }

    private static void CopyResource(IntPtr ctx, IntPtr dst, IntPtr src)
    {
        IntPtr* vtbl = *(IntPtr**)ctx;
        var copyRes = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)vtbl[47];
        copyRes(ctx, dst, src);
    }

    private static int MapTexture(IntPtr ctx, IntPtr res, uint subresource, uint mapType, uint mapFlags, ref D3D11_MAPPED_SUBRESOURCE mapped)
    {
        IntPtr* vtbl = *(IntPtr**)ctx;
        var map = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)vtbl[14];
        fixed (D3D11_MAPPED_SUBRESOURCE* pMapped = &mapped)
        {
            return map(ctx, res, subresource, mapType, mapFlags, pMapped);
        }
    }

    private static void UnmapTexture(IntPtr ctx, IntPtr res, uint subresource)
    {
        IntPtr* vtbl = *(IntPtr**)ctx;
        var unmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)vtbl[15];
        unmap(ctx, res, subresource);
    }

    private void DisposeLocked()
    {
        if (_session != IntPtr.Zero) { CloseAndRelease(_session); _session = IntPtr.Zero; }
        if (_framePool != IntPtr.Zero) { CloseAndRelease(_framePool); _framePool = IntPtr.Zero; }
        if (_item != IntPtr.Zero) { try { Marshal.Release(_item); } catch { } _item = IntPtr.Zero; }
        if (_winrtDevice != IntPtr.Zero) { CloseAndRelease(_winrtDevice); _winrtDevice = IntPtr.Zero; }
        if (_stagingTex != IntPtr.Zero) { try { Marshal.Release(_stagingTex); } catch { } _stagingTex = IntPtr.Zero; }
        if (_d3dContext != IntPtr.Zero) { try { Marshal.Release(_d3dContext); } catch { } _d3dContext = IntPtr.Zero; }
        if (_d3dDevice != IntPtr.Zero) { try { Marshal.Release(_d3dDevice); } catch { } _d3dDevice = IntPtr.Zero; }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            DisposeLocked();
        }
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateStringReference(
        char* sourceString,
        uint length,
        out HSTRING_HEADER hstringHeader,
        out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(
        IntPtr activatableClassId,
        in Guid iid,
        out IntPtr factory);

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = false, PreserveSig = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [StructLayout(LayoutKind.Sequential)]
    private struct HSTRING_HEADER
    {
        public IntPtr Reserved1;
        public IntPtr Reserved2;
        public IntPtr Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeInt32
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }
}
