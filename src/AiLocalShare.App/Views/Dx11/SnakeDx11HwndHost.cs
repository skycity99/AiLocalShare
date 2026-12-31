using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AiLocalShare.Core.Games;

namespace AiLocalShare.App.Views.Dx11;

/// <summary>
/// Full-speed native DirectX 11 Flip-Model (DXGI_SWAP_EFFECT_FLIP_DISCARD + ALLOW_TEARING)
/// renderer hosted via HwndHost with a dedicated Render Thread, 100% zero third-party packages!
/// Features:
/// - GPU Compute Shader (cs_5_0) updating 16,384 3D particles (zero CPU particle loop!)
/// - Zero Vertex Buffer + SV_VertexID StructuredBuffer rendering (cubes, cages, velocity-stretched particle streaks)
/// - 32-bit R11G11B10_FLOAT HDR targets (half memory bandwidth!)
/// - Dynamic Render Scale (50% / 67% / 75% / 100%, default 75%)
/// - Ping-Pong Trail buffer + 1/2 -> 1/4 dual-stage separable Gaussian Bloom
/// </summary>
public sealed unsafe class SnakeDx11HwndHost : HwndHost
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ParticleGpu
    {
        public float PX, PY, PZ, Life;
        public float VX, VY, VZ, Size;
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CubeInst
    {
        public float PX, PY, PZ, Scale;
        public float RX, RY, RZ, Glow;
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SceneCB
    {
        public float Width, Height, Time, Shake;
        public float Cols, Rows, Aspect, Pad;
        public float P0Ax, P0Ay, P0Bx, P0By;
        public float P1Ax, P1Ay, P1Bx, P1By;
        public float PortalCount, PortalAspect, PM2, PM3;
        public float RippleX, RippleY, RippleAge, RippleStrength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComputeCB
    {
        public float Time, Dt, TotalCount, Aspect;
        public float BurstX, BurstY, BurstSpeed, BurstCount;
        public float BurstR, BurstG, BurstB, Seed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurCB { public float DX, DY, P0, P1; }

    private readonly record struct BurstReq(int GX, int GY, int Count, float Speed, float R, float G, float B);

    private const int ParticleCount = 16384;
    private const int MaxCubes = 4096;
    private const int MaxWires = 1024;

    private static readonly (float[] HeadHot, float[] Mid, float[] TailDeep)[] ThemeCols =
    [
        ([0.92f, 0.99f, 1.0f], [0.29f, 0.93f, 1.0f], [0.07f, 0.28f, 0.84f]),
        ([1.0f, 0.93f, 0.96f], [1.0f, 0.46f, 0.60f], [0.70f, 0.06f, 0.27f]),
        ([0.91f, 1.0f, 0.93f], [0.37f, 1.0f, 0.58f], [0.03f, 0.54f, 0.46f]),
        ([0.92f, 0.95f, 1.0f], [0.46f, 0.66f, 1.0f], [0.11f, 0.16f, 0.72f]),
        ([1.0f, 0.98f, 0.87f], [1.0f, 0.88f, 0.32f], [0.85f, 0.24f, 0.05f]),
        ([0.97f, 0.91f, 1.0f], [0.88f, 0.52f, 1.0f], [0.42f, 0.07f, 0.71f])
    ];

    private static readonly float[][] OrbColors =
    [
        [0.0f, 0.92f, 1.0f], [1.0f, 0.27f, 0.66f], [0.25f, 1.0f, 0.54f], [1.0f, 0.80f, 0.19f]
    ];

    public Func<SnakeSnapshot?>? SnapshotProvider { get; set; }
    public int LocalSnakeId { get; set; } = 1;
    public event Action<string>? Dx11Unavailable;
    public event Action<double>? PointerHeadingChanged;

    private volatile bool _ptrActive;
    private float _ptrU, _ptrV;
    private double _lastPtrDipX = -9999, _lastPtrDipY = -9999;
    private double _lastDispatchedHeading = -999;
    private long _lastDispatchedHeadingTs;

    public void SuspendPointerSteering() => _ptrActive = false;

    public void ClearPointerPosition()
    {
        _ptrActive = false;
        _lastPtrDipX = -9999;
        _lastPtrDipY = -9999;
    }

    public void UpdatePointerPosition(System.Windows.Point localPos)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 8 || h < 8) return;
        double mdx = localPos.X - _lastPtrDipX, mdy = localPos.Y - _lastPtrDipY;
        if (mdx * mdx + mdy * mdy >= 4.0) _ptrActive = true;
        _lastPtrDipX = localPos.X;
        _lastPtrDipY = localPos.Y;
        _ptrU = (float)Math.Clamp(localPos.X / w, 0.0, 1.0);
        _ptrV = (float)Math.Clamp(localPos.Y / h, 0.0, 1.0);

        if (!_ptrActive || PointerHeadingChanged is null) return;
        var snap = SnapshotProvider?.Invoke();
        var me = snap?.Snakes.FirstOrDefault(x => x.Id == LocalSnakeId && x.IsAlive && x.IsFreeAngle);
        if (me is null || me.Body.Length == 0) return;
        long nowTs = Stopwatch.GetTimestamp();
        double floatT = SnakeEngine.ComputeFloatInterpT(me, snap!.SnapshotTimestamp, nowTs);
        var (hx, hy) = GetSnakeCellPos(me, 0, me.MoveProgress, floatT);
        double hu = 0.03 + (hx + 0.5) / Math.Max(1, snap.Width) * 0.94;
        double hv = 0.06 + (hy + 0.5) / Math.Max(1, snap.Height) * 0.88;
        double vx = (_ptrU - hu) * w;
        double vy = (_ptrV - hv) * h;
        if (vx * vx + vy * vy >= 64.0)
        {
            double rad = Math.Atan2(vy, vx);
            _lastDispatchedHeading = rad;
            _lastDispatchedHeadingTs = nowTs;
            PointerHeadingChanged.Invoke(rad);
        }
    }

    private static (double X, double Y) GetSnakeCellPos(SnakeActorSnapshot s, int idx, double gridT, double floatT)
    {
        if (s.IsFreeAngle && s.BodyFloatXY is not null && idx * 2 + 1 < s.BodyFloatXY.Length)
        {
            double cx = s.BodyFloatXY[idx * 2];
            double cy = s.BodyFloatXY[idx * 2 + 1];
            if (floatT < 0.999 && s.PrevBodyFloatXY is not null && idx * 2 + 1 < s.PrevBodyFloatXY.Length)
            {
                double px = s.PrevBodyFloatXY[idx * 2];
                double py = s.PrevBodyFloatXY[idx * 2 + 1];
                if (Math.Abs(cx - px) <= 3.5 && Math.Abs(cy - py) <= 3.5)
                    return (px + (cx - px) * floatT, py + (cy - py) * floatT);
            }
            return (cx, cy);
        }
        var curr = s.Body[idx];
        if (s.PrevBody is not null && idx < s.PrevBody.Length)
        {
            var pr = s.PrevBody[idx];
            if (Math.Abs(curr.X - pr.X) <= 1.5 && Math.Abs(curr.Y - pr.Y) <= 1.5)
                return (pr.X + (curr.X - pr.X) * gridT, pr.Y + (curr.Y - pr.Y) * gridT);
        }
        return (curr.X, curr.Y);
    }

    public volatile int LiveFps;
    public volatile bool VSyncEnabled;
    private volatile int _targetFps = 60;
    public int TargetFps
    {
        get => _targetFps;
        set => _targetFps = value <= 0 ? 0 : Math.Clamp(value, 15, 240);
    }
    private volatile float _renderScale = 0.75f;
    public double RenderScale
    {
        get => _renderScale;
        set => _renderScale = (float)Math.Clamp(value, 0.50, 1.00);
    }

    private readonly CubeInst[] _cubes = new CubeInst[MaxCubes];
    private readonly CubeInst[] _wires = new CubeInst[MaxWires];
    private readonly ConcurrentQueue<BurstReq> _bursts = new();
    private readonly Dictionary<int, (GridPt Head, double ShownT)> _monoInterp = [];
    private readonly List<(int X1, int Y1, int X2, int Y2, double Life, double MaxLife)> _beams = [];
    private readonly List<(int SnakeId, float Progress)> _dxDigestPulses = [];
    private float _rippleUvX = 0.5f, _rippleUvY = 0.5f, _rippleAge = 1f, _rippleStrength = 0f;
    private readonly object _vfxSync = new();
    private readonly Random _rng = new(998877);
    private readonly ManualResetEventSlim _wakeEvent = new(false);

    private nint _hwnd;
    private Thread? _renderThread;
    private volatile bool _stopRequested;
    private volatile bool _isVisible;
    private volatile bool _dxInitFailed;
    private volatile int _targetW = 1280, _targetH = 720;
    private int _rtW, _rtH, _scW, _scH, _allowTearing;
    private float _scaledUsed;
    private uint _burstCursor;
    private double _lastCols = 80, _lastRows = 45;
    private float _lastAspect = 1.77f;

    // D3D11 + DXGI handles
    private nint _dev, _ctx, _factory2, _swapChain, _bbRtv;
    private nint _sceneTex, _sceneRtv, _sceneSrv;
    private nint _trailTexA, _trailRtvA, _trailSrvA, _trailTexB, _trailRtvB, _trailSrvB;
    private nint _bloomHTex, _bloomHRtv, _bloomHSrv, _bloomHTmpTex, _bloomHTmpRtv, _bloomHTmpSrv;
    private nint _bloomQTex, _bloomQRtv, _bloomQSrv, _bloomQTmpTex, _bloomQTmpRtv, _bloomQTmpSrv;
    private nint _particleBuf, _particleSrv, _particleUav;
    private nint _cubeBuf, _cubeSrv, _wireBuf, _wireSrv;
    private nint _sceneCB, _computeCB, _blurCB, _blendAlpha, _blendAdd, _blendOpaque, _rsNoCull, _sampler;
    private nint _fsVS, _bgPS, _partCS, _partVS, _partPS, _cubeVS, _cubePS, _wireVS, _wirePS;
    private nint _trailPS, _brightPS, _blurPS, _compPS;
    private int _trailIdx;

    public SnakeDx11HwndHost()
    {
        Focusable = true;
        Loaded += (_, _) => UpdateVisibilityState();
        Unloaded += (_, _) => SetVisible(false);
        IsVisibleChanged += (_, _) => UpdateVisibilityState();
    }

    private void UpdateVisibilityState()
    {
        bool visible = IsLoaded && IsVisible;
        if (visible) UpdatePhysicalSize();
        SetVisible(visible);
    }

    private void SetVisible(bool visible)
    {
        _isVisible = visible;
        if (_hwnd != 0)
            NativeDx11.ShowWindow(_hwnd, visible ? 5 : 0); // SW_SHOW / SW_HIDE
        if (visible)
        {
            _dxInitFailed = false;
            _wakeEvent.Set();
        }
        else
        {
            LiveFps = 0;
            _wakeEvent.Reset();
        }
    }

    public void QueueBurst(int gx, int gy, int count, float speed, float r, float g, float b)
    {
        if (_bursts.Count < 32) _bursts.Enqueue(new(gx, gy, count, speed, r, g, b));
    }

    private void TriggerGridRipple(int gx, int gy, float strength = 1.0f)
    {
        lock (_vfxSync)
        {
            _rippleUvX = 0.03f + (gx + 0.5f) / Math.Max(1f, (float)_lastCols) * 0.94f;
            _rippleUvY = 0.06f + (gy + 0.5f) / Math.Max(1f, (float)_lastRows) * 0.88f;
            _rippleAge = 0f;
            _rippleStrength = Math.Clamp(strength, 0.2f, 1.5f);
        }
    }

    public void TriggerEatVfx(SnakeEatEvent ev)
    {
        var c = GetKindRgb(ev.Kind, ev.ColorTheme, 0);
        int cnt = ev.Kind == SnakeTreasureKind.PrismGem ? 120 : ev.Kind == SnakeTreasureKind.GoldenStar ? 85 : ev.Kind == SnakeTreasureKind.EnergyOrb ? 28 : 65;
        QueueBurst(ev.X, ev.Y, cnt, ev.Kind == SnakeTreasureKind.PrismGem ? 1.15f : 0.85f, c[0], c[1], c[2]);
        lock (_vfxSync)
        {
            if (_dxDigestPulses.Count < 16) _dxDigestPulses.Add((ev.SnakeId, 0f));
        }
        if (ev.Kind is SnakeTreasureKind.PrismGem or SnakeTreasureKind.GoldenStar or SnakeTreasureKind.ShockBomb or SnakeTreasureKind.PlasmaBeam)
            TriggerGridRipple(ev.X, ev.Y, ev.Kind == SnakeTreasureKind.PrismGem ? 1.25f : 0.85f);
    }
    public void TriggerTreasureExpiredVfx(SnakeTreasure tr)
    {
        var c = GetKindRgb(tr.Kind, tr.Id, 0);
        QueueBurst(tr.X, tr.Y, 24, 0.45f, c[0], c[1], c[2]);
    }
    public void TriggerLifeLostVfx(SnakeLifeLostEvent ev)
    {
        var th = ThemeCols[Math.Clamp(ev.ColorTheme, 0, ThemeCols.Length - 1)].Mid;
        for (int i = 0; i < ev.ShatteredBody.Length; i += 4)
            QueueBurst(ev.ShatteredBody[i].X, ev.ShatteredBody[i].Y, 22, 0.9f, th[0], th[1], th[2]);
        if (ev.ShatteredBody.Length > 0) TriggerGridRipple(ev.ShatteredBody[0].X, ev.ShatteredBody[0].Y, 1.15f);
    }
    public void TriggerKillVfx(SnakeKillEvent ev)
    {
        var th = ThemeCols[Math.Clamp(ev.ColorTheme, 0, ThemeCols.Length - 1)].Mid;
        for (int i = 0; i < ev.ShatteredBody.Length; i += 4)
            QueueBurst(ev.ShatteredBody[i].X, ev.ShatteredBody[i].Y, 26, 1.0f, th[0], th[1], th[2]);
        if (ev.ShatteredBody.Length > 0) TriggerGridRipple(ev.ShatteredBody[0].X, ev.ShatteredBody[0].Y, 1.35f);
    }
    public void TriggerRamImpactVfx(SnakeRamImpactEvent ev)
    {
        QueueBurst(ev.X, ev.Y, 90, 1.1f, 1.0f, 0.48f, 0.12f);
        TriggerGridRipple(ev.X, ev.Y, 1.05f);
    }
    public void TriggerPortalVfx(SnakePortalEvent ev)
    {
        QueueBurst(ev.From.X, ev.From.Y, 36, 0.65f, 0.0f, 0.95f, 1.0f);
        QueueBurst(ev.To.X, ev.To.Y, 44, 0.75f, 1.0f, 0.22f, 0.85f);
    }
    public void TriggerPortalMovedVfx(SnakePortalMovedEvent ev)
    {
        float r = ev.ColorTheme == 0 ? 0f : 1f, g = ev.ColorTheme == 0 ? 0.95f : 0.2f;
        QueueBurst(ev.OldA.X, ev.OldA.Y, 28, 0.5f, r, g, 1f);
        QueueBurst(ev.NewA.X, ev.NewA.Y, 36, 0.7f, 1f, 1f, 1f);
        QueueBurst(ev.NewB.X, ev.NewB.Y, 36, 0.7f, 1f, 1f, 1f);
    }
    public void TriggerShockBombVfx(SnakeShockBombEvent ev)
    {
        QueueBurst(ev.X, ev.Y, 160, 1.35f, 1.0f, 0.48f, 0.10f);
        TriggerGridRipple(ev.X, ev.Y, 1.45f);
    }
    public void TriggerPlasmaBeamVfx(SnakePlasmaBeamEvent ev)
    {
        lock (_beams) _beams.Add((ev.FromX, ev.FromY, ev.ToX, ev.ToY, 0, 0.42));
        foreach (var sc in ev.SlicedCells) QueueBurst(sc.X, sc.Y, 28, 0.9f, 0.0f, 0.95f, 1.0f);
    }
    public void TriggerTreasureRainVfx(SnakeTreasureRainEvent ev)
    {
        foreach (var p in ev.SpawnedCells) QueueBurst(p.X, p.Y, 18, 0.5f, 1.0f, 0.90f, 0.22f);
    }
    public void TriggerPreviewVfx(int tier)
        => QueueBurst((int)(_lastCols * 0.5), (int)(_lastRows * 0.5), 60 + tier * 35, 1.0f, 0.0f, 0.95f, 1.0f);

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // WS_DISABLED lets all keyboard/mouse input pass straight through to WPF GamesView!
        const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000, WS_DISABLED = 0x08000000;
        bool visible = IsLoaded && IsVisible;
        uint style = WS_CHILD | WS_CLIPSIBLINGS | WS_DISABLED | (visible ? WS_VISIBLE : 0u);
        _hwnd = NativeDx11.CreateWindowExW(0, "STATIC", "", style,
            0, 0, Math.Max(64, _targetW), Math.Max(64, _targetH),
            hwndParent.Handle, 0, NativeDx11.GetModuleHandleW(null), 0);

        UpdatePhysicalSize();
        _stopRequested = false;
        SetVisible(visible);
        _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "SnakeDx11Render", Priority = ThreadPriority.Normal };
        _renderThread.Start();
        return new HandleRef(this, _hwnd);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        UpdatePhysicalSize();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdatePhysicalSize();
    }

    private void UpdatePhysicalSize()
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        var source = PresentationSource.FromVisual(this);
        double sx = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double sy = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        _targetW = Math.Max(64, (int)Math.Round(ActualWidth * sx));
        _targetH = Math.Max(64, (int)Math.Round(ActualHeight * sy));
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _stopRequested = true;
        _isVisible = false;
        _wakeEvent.Set();
        bool joined = _renderThread?.Join(2000) ?? true;
        _renderThread = null;
        if (joined) _wakeEvent.Dispose();
        if (hwnd.Handle != 0) NativeDx11.DestroyWindow(hwnd.Handle);
        _hwnd = 0;
    }

    private void RenderLoop()
    {
        var sw = Stopwatch.StartNew();
        double lastSec = 0, nextFrameSec = 0, fpsTimer = 0;
        int fpsCount = 0;

        while (!_stopRequested)
        {
            if (!_isVisible || _dxInitFailed)
            {
                if (_dev != 0)
                {
                    ReleaseAll();
                    _scW = _scH = _rtW = _rtH = 0;
                    _scaledUsed = 0;
                    _trailIdx = 0;
                    _monoInterp.Clear();
                }
                LiveFps = 0;
                fpsCount = 0;
                fpsTimer = 0;
                if (!_stopRequested)
                {
                    try { _wakeEvent.Wait(); }
                    catch (ObjectDisposedException) { break; }
                }
                lastSec = sw.Elapsed.TotalSeconds;
                nextFrameSec = lastSec;
                continue;
            }

            if (_dev == 0)
            {
                if (!InitDx11(out string err))
                {
                    ReleaseAll();
                    _scW = _scH = _rtW = _rtH = 0;
                    _scaledUsed = 0;
                    _trailIdx = 0;
                    _dxInitFailed = true;
                    LiveFps = 0;
                    Dx11Unavailable?.Invoke(err);
                    continue;
                }
                lastSec = sw.Elapsed.TotalSeconds;
                nextFrameSec = lastSec;
                fpsCount = 0;
                fpsTimer = 0;
            }

            double now = sw.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - lastSec, 0.0005, 0.05);
            lastSec = now;
            fpsCount++;
            fpsTimer += dt;
            if (fpsTimer >= 0.4)
            {
                LiveFps = (int)Math.Round(fpsCount / fpsTimer);
                fpsCount = 0; fpsTimer = 0;
            }

            int w = _targetW, h = _targetH;
            float rs = _renderScale;
            if (w != _scW || h != _scH)
                ResizeSwapChain(w, h);
            if (MathF.Abs(rs - _scaledUsed) > 0.01f || _rtW == 0)
                RecreateScaledTargets(w, h, rs);

            if (_bbRtv != 0 && _sceneRtv != 0)
            {
                RenderFrame(now, dt, _scW, _scH, _rtW, _rtH);
                uint sync = VSyncEnabled ? 1u : 0u;
                uint flags = (!VSyncEnabled && _allowTearing != 0) ? NativeDx11.DXGI_PRESENT_ALLOW_TEARING : 0u;
                NativeDx11.SwapChainPresent(_swapChain, sync, flags);
            }
            else
            {
                Thread.Sleep(4);
            }

            int fpsCap = _targetFps;
            if (fpsCap > 0)
            {
                double frameBudget = 1.0 / fpsCap;
                nextFrameSec += frameBudget;
                double after = sw.Elapsed.TotalSeconds;
                if (nextFrameSec < after - frameBudget)
                    nextFrameSec = after;
                double rem = nextFrameSec - after;
                while (rem > 0.002 && !_stopRequested && _isVisible)
                {
                    Thread.Sleep(rem > 0.015 ? (int)(rem * 1000) - 2 : 1);
                    rem = nextFrameSec - sw.Elapsed.TotalSeconds;
                }
                while (sw.Elapsed.TotalSeconds < nextFrameSec && !_stopRequested && _isVisible)
                {
                    Thread.SpinWait(64);
                }
            }
            else
            {
                nextFrameSec = sw.Elapsed.TotalSeconds;
            }
        }

        ReleaseAll();
    }

    private bool InitDx11(out string err)
    {
        err = string.Empty;
        try
        {
            int[] fls = [0xB000, 0xA100, 0xA000];
            fixed (int* pFl = fls)
            {
                int hr = NativeDx11.D3D11CreateDevice(0, NativeDx11.D3D_DRIVER_TYPE_HARDWARE, 0,
                    NativeDx11.D3D11_CREATE_DEVICE_BGRA_SUPPORT, pFl, (uint)fls.Length, NativeDx11.D3D11_SDK_VERSION,
                    out _dev, out _, out _ctx);
                if (hr < 0 || _dev == 0) { err = $"D3D11CreateDevice 0x{hr:X8}"; return false; }
            }

            int hrF = NativeDx11.CreateDXGIFactory1(NativeDx11.IID_IDXGIFactory2, out _factory2);
            if (hrF < 0 || _factory2 == 0) { err = $"CreateDXGIFactory1 0x{hrF:X8}"; return false; }

            if (NativeDx11.QueryInterface(_factory2, NativeDx11.IID_IDXGIFactory5, out nint f5) >= 0 && f5 != 0)
            {
                _allowTearing = NativeDx11.CheckAllowTearing(f5);
                NativeDx11.SafeRelease(ref f5);
            }

            _scW = Math.Max(64, _targetW);
            _scH = Math.Max(64, _targetH);
            var scDesc = new NativeDx11.DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)_scW, Height = (uint)_scH,
                Format = NativeDx11.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleCount = 1,
                BufferUsage = NativeDx11.DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = NativeDx11.DXGI_SCALING_STRETCH,
                SwapEffect = NativeDx11.DXGI_SWAP_EFFECT_FLIP_DISCARD,
                AlphaMode = NativeDx11.DXGI_ALPHA_MODE_IGNORE,
                Flags = _allowTearing != 0 ? NativeDx11.DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u
            };
            hrF = NativeDx11.CreateSwapChainForHwnd(_factory2, _dev, _hwnd, &scDesc, out _swapChain);
            if (hrF < 0 || _swapChain == 0) { err = $"CreateSwapChainForHwnd 0x{hrF:X8}"; return false; }
            CreateBackBufferRtv();

            // Compile all 13 HLSL SM5.0 shaders
            if (!CompileVS(SnakeDx11ComputeShaders.FullscreenVS, out _fsVS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.BgPS, out _bgPS, out err)) return false;
            if (!CompileCS(SnakeDx11ComputeShaders.ParticleCS, out _partCS, out err)) return false;
            if (!CompileVS(SnakeDx11ComputeShaders.ParticleVS, out _partVS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.ParticlePS, out _partPS, out err)) return false;
            if (!CompileVS(SnakeDx11ComputeShaders.ZeroVbCubeVS, out _cubeVS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.CubePS, out _cubePS, out err)) return false;
            if (!CompileVS(SnakeDx11ComputeShaders.ZeroVbWireVS, out _wireVS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.WirePS, out _wirePS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.TrailPS, out _trailPS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.BloomBrightPS, out _brightPS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.BloomBlurPS, out _blurPS, out err)) return false;
            if (!CompilePS(SnakeDx11ComputeShaders.CompositePS, out _compPS, out err)) return false;

            CreateBuffersAndStates();
            RecreateScaledTargets(_scW, _scH, _renderScale);
            return true;
        }
        catch (Exception ex) { err = ex.Message; return false; }
    }

    private void CreateBackBufferRtv()
    {
        NativeDx11.SafeRelease(ref _bbRtv);
        if (NativeDx11.SwapChainGetBuffer(_swapChain, 0, NativeDx11.IID_ID3D11Texture2D, out nint bb) >= 0 && bb != 0)
        {
            NativeDx11.CreateRTV(_dev, bb, 0, out _bbRtv);
            NativeDx11.SafeRelease(ref bb);
        }
    }

    private void ResizeSwapChain(int w, int h)
    {
        if (w < 64 || h < 64 || _swapChain == 0) return;
        NativeDx11.SafeRelease(ref _bbRtv);
        uint flags = _allowTearing != 0 ? NativeDx11.DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0u;
        if (NativeDx11.SwapChainResizeBuffers(_swapChain, 2, (uint)w, (uint)h, NativeDx11.DXGI_FORMAT_B8G8R8A8_UNORM, flags) >= 0)
        {
            _scW = w; _scH = h;
            CreateBackBufferRtv();
            RecreateScaledTargets(w, h, _renderScale);
        }
    }

    private void RecreateScaledTargets(int w, int h, float scale)
    {
        ReleaseScaledTargets();
        _scaledUsed = scale;
        _rtW = Math.Max(64, (int)Math.Round(w * scale));
        _rtH = Math.Max(64, (int)Math.Round(h * scale));
        int hw = Math.Max(32, _rtW / 2), hh = Math.Max(32, _rtH / 2);
        int qw = Math.Max(16, _rtW / 4), qh = Math.Max(16, _rtH / 4);

        // 32-bit R11G11B10_FLOAT HDR targets (HALF VRAM & bandwidth vs R16G16B16A16_FLOAT!)
        const int hdr = NativeDx11.DXGI_FORMAT_R11G11B10_FLOAT;
        CreateTarget(_rtW, _rtH, hdr, out _sceneTex, out _sceneRtv, out _sceneSrv);
        CreateTarget(_rtW, _rtH, hdr, out _trailTexA, out _trailRtvA, out _trailSrvA);
        CreateTarget(_rtW, _rtH, hdr, out _trailTexB, out _trailRtvB, out _trailSrvB);
        CreateTarget(hw, hh, hdr, out _bloomHTex, out _bloomHRtv, out _bloomHSrv);
        CreateTarget(hw, hh, hdr, out _bloomHTmpTex, out _bloomHTmpRtv, out _bloomHTmpSrv);
        CreateTarget(qw, qh, hdr, out _bloomQTex, out _bloomQRtv, out _bloomQSrv);
        CreateTarget(qw, qh, hdr, out _bloomQTmpTex, out _bloomQTmpRtv, out _bloomQTmpSrv);
    }

    private void CreateTarget(int w, int h, int fmt, out nint tex, out nint rtv, out nint srv)
    {
        var d = new NativeDx11.D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = fmt,
            SampleCount = 1, Usage = NativeDx11.D3D11_USAGE_DEFAULT,
            BindFlags = NativeDx11.D3D11_BIND_RENDER_TARGET | NativeDx11.D3D11_BIND_SHADER_RESOURCE
        };
        NativeDx11.CreateTexture2D(_dev, &d, null, out tex);
        NativeDx11.CreateRTV(_dev, tex, 0, out rtv);
        NativeDx11.CreateSRV(_dev, tex, 0, out srv);
    }

    private void CreateBuffersAndStates()
    {
        // Initialize calm 320 stardust particles (burst slots remain empty until events fire!)
        var initParts = new ParticleGpu[ParticleCount];
        for (int i = 0; i < 320; i++)
        {
            bool left = _rng.NextDouble() < 0.5;
            var c = left ? OrbColors[0] : OrbColors[1];
            initParts[i] = new()
            {
                PX = (float)(_rng.NextDouble() * 3.2 - 1.6),
                PY = (float)(_rng.NextDouble() * 1.8 - 0.9),
                VX = (float)((_rng.NextDouble() - 0.5) * 0.025),
                VY = (float)((_rng.NextDouble() - 0.5) * 0.018),
                Size = (float)(0.0020 + _rng.NextDouble() * 0.0022),
                Life = (float)_rng.NextDouble(),
                R = c[0], G = c[1], B = c[2], A = 0.36f
            };
        }
        fixed (ParticleGpu* pInit = initParts)
        {
            var pd = new NativeDx11.D3D11_BUFFER_DESC
            {
                ByteWidth = (uint)(ParticleCount * sizeof(ParticleGpu)),
                Usage = NativeDx11.D3D11_USAGE_DEFAULT,
                BindFlags = NativeDx11.D3D11_BIND_SHADER_RESOURCE | NativeDx11.D3D11_BIND_UNORDERED_ACCESS,
                MiscFlags = NativeDx11.D3D11_RESOURCE_MISC_BUFFER_STRUCTURED,
                StructureByteStride = (uint)sizeof(ParticleGpu)
            };
            var sd = new NativeDx11.D3D11_SUBRESOURCE_DATA { pSysMem = pInit };
            NativeDx11.CreateBuffer(_dev, &pd, &sd, out _particleBuf);
            NativeDx11.CreateSRV(_dev, _particleBuf, 0, out _particleSrv);
            NativeDx11.CreateUAV(_dev, _particleBuf, 0, out _particleUav);
        }

        // Dynamic StructuredBuffers for zero-VB instanced cubes & wireframe cages
        var cbd = new NativeDx11.D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)(MaxCubes * sizeof(CubeInst)), Usage = NativeDx11.D3D11_USAGE_DYNAMIC,
            BindFlags = NativeDx11.D3D11_BIND_SHADER_RESOURCE, CPUAccessFlags = NativeDx11.D3D11_CPU_ACCESS_WRITE,
            MiscFlags = NativeDx11.D3D11_RESOURCE_MISC_BUFFER_STRUCTURED, StructureByteStride = (uint)sizeof(CubeInst)
        };
        NativeDx11.CreateBuffer(_dev, &cbd, null, out _cubeBuf);
        NativeDx11.CreateSRV(_dev, _cubeBuf, 0, out _cubeSrv);

        var wbd = cbd; wbd.ByteWidth = (uint)(MaxWires * sizeof(CubeInst));
        NativeDx11.CreateBuffer(_dev, &wbd, null, out _wireBuf);
        NativeDx11.CreateSRV(_dev, _wireBuf, 0, out _wireSrv);

        // Constant buffers
        var cbScene = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)sizeof(SceneCB), Usage = NativeDx11.D3D11_USAGE_DYNAMIC, BindFlags = NativeDx11.D3D11_BIND_CONSTANT_BUFFER, CPUAccessFlags = NativeDx11.D3D11_CPU_ACCESS_WRITE };
        NativeDx11.CreateBuffer(_dev, &cbScene, null, out _sceneCB);
        var cbComp = cbScene; cbComp.ByteWidth = (uint)sizeof(ComputeCB);
        NativeDx11.CreateBuffer(_dev, &cbComp, null, out _computeCB);
        var cbBlur = cbScene; cbBlur.ByteWidth = (uint)sizeof(BlurCB);
        NativeDx11.CreateBuffer(_dev, &cbBlur, null, out _blurCB);

        // States
        var ba = new NativeDx11.D3D11_BLEND_DESC { RT0 = new() { BlendEnable = 1, SrcBlend = NativeDx11.D3D11_BLEND_SRC_ALPHA, DestBlend = NativeDx11.D3D11_BLEND_INV_SRC_ALPHA, BlendOp = 1, SrcBlendAlpha = 2, DestBlendAlpha = 6, BlendOpAlpha = 1, RenderTargetWriteMask = 0xF } };
        NativeDx11.CreateBlendState(_dev, &ba, out _blendAlpha);
        var bAdd = new NativeDx11.D3D11_BLEND_DESC { RT0 = new() { BlendEnable = 1, SrcBlend = NativeDx11.D3D11_BLEND_ONE, DestBlend = NativeDx11.D3D11_BLEND_ONE, BlendOp = 1, SrcBlendAlpha = 2, DestBlendAlpha = 2, BlendOpAlpha = 1, RenderTargetWriteMask = 0xF } };
        NativeDx11.CreateBlendState(_dev, &bAdd, out _blendAdd);
        var bOp = new NativeDx11.D3D11_BLEND_DESC { RT0 = new() { BlendEnable = 0, RenderTargetWriteMask = 0xF } };
        NativeDx11.CreateBlendState(_dev, &bOp, out _blendOpaque);

        var rs = new NativeDx11.D3D11_RASTERIZER_DESC { FillMode = NativeDx11.D3D11_FILL_SOLID, CullMode = NativeDx11.D3D11_CULL_NONE, DepthClipEnable = 1 };
        NativeDx11.CreateRasterizerState(_dev, &rs, out _rsNoCull);

        var sp = new NativeDx11.D3D11_SAMPLER_DESC { Filter = NativeDx11.D3D11_FILTER_MIN_MAG_MIP_LINEAR, AddressU = 3, AddressV = 3, AddressW = 3, MaxLOD = float.MaxValue };
        NativeDx11.CreateSamplerState(_dev, &sp, out _sampler);
    }

    private void RenderFrame(double time, double dt, int scW, int scH, int rtW, int rtH)
    {
        var snap = SnapshotProvider?.Invoke();
        int cols = snap?.Width ?? 80, rows = snap?.Height ?? 45;
        float aspect = Math.Max(0.5f, (float)scW / scH);
        _lastCols = cols; _lastRows = rows; _lastAspect = aspect;
        const float spanX = 0.94f, spanY = 0.88f;
        float cellW = spanX * 2f / cols, cellH = spanY * 2f / rows;
        float baseScale = Math.Min(cellW * aspect, cellH) * 0.46f;

        // 1. Dispatch GPU Compute Shader for all 16,384 particles (ZERO CPU particle loop!)
        BurstReq burst = default;
        bool hasBurst = _bursts.TryDequeue(out burst);
        if (NativeDx11.Map(_ctx, _computeCB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mC) >= 0)
        {
            float bx = hasBurst ? (-spanX + (burst.GX + 0.5f) * cellW) * aspect : 0f;
            float by = hasBurst ? (spanY - (burst.GY + 0.5f) * cellH) : 0f;
            *(ComputeCB*)mC.pData = new ComputeCB
            {
                Time = (float)time, Dt = (float)dt, TotalCount = ParticleCount, Aspect = aspect,
                BurstX = bx, BurstY = by, BurstSpeed = burst.Speed, BurstCount = hasBurst ? burst.Count : 0,
                BurstR = burst.R, BurstG = burst.G, BurstB = burst.B, Seed = _burstCursor
            };
            NativeDx11.Unmap(_ctx, _computeCB, 0);
            if (hasBurst) _burstCursor = (_burstCursor + (uint)burst.Count) % 4096u;
        }
        nint* null1 = stackalloc nint[1] { 0 };
        nint* null2 = stackalloc nint[2] { 0, 0 };
        nint* null4 = stackalloc nint[4] { 0, 0, 0, 0 };
        NativeDx11.VSSetSRVs(_ctx, 0, 1, null1);
        NativeDx11.CSSetShader(_ctx, _partCS);
        NativeDx11.CSSetCB(_ctx, 0, _computeCB);
        nint uav0 = _particleUav;
        NativeDx11.CSSetUAVs(_ctx, 0, 1, &uav0);
        NativeDx11.Dispatch(_ctx, (ParticleCount + 255) / 256, 1, 1);
        NativeDx11.CSSetUAVs(_ctx, 0, 1, null1);

        // 2. Pack cubes & wireframe cages once into StructuredBuffers (portals & GPU grid ripples drawn razor-sharp inside BgPS!)
        int nCube = 0, nWire = 0;
        var scb = new SceneCB { Width = rtW, Height = rtH, Time = (float)time, Cols = cols, Rows = rows, Aspect = aspect, PortalAspect = aspect };
        lock (_vfxSync)
        {
            if (_rippleStrength > 0.005f)
            {
                _rippleAge += (float)dt * 1.15f;
                _rippleStrength = Math.Max(0f, _rippleStrength - (float)dt * 1.45f);
                scb.RippleX = _rippleUvX;
                scb.RippleY = _rippleUvY;
                scb.RippleAge = _rippleAge;
                scb.RippleStrength = _rippleStrength;
            }
            for (int i = _dxDigestPulses.Count - 1; i >= 0; i--)
            {
                float np = _dxDigestPulses[i].Progress + (float)dt * 2.1f;
                if (np >= 1f) _dxDigestPulses.RemoveAt(i);
                else _dxDigestPulses[i] = (_dxDigestPulses[i].SnakeId, np);
            }
        }
        if (snap is not null)
        {
            scb.PortalCount = Math.Min(2, snap.Portals.Length);
            if (snap.Portals.Length >= 1)
            {
                var p0 = snap.Portals[0];
                scb.P0Ax = 0.03f + (p0.A.X + 0.5f) / cols * 0.94f; scb.P0Ay = 0.06f + (p0.A.Y + 0.5f) / rows * 0.88f;
                scb.P0Bx = 0.03f + (p0.B.X + 0.5f) / cols * 0.94f; scb.P0By = 0.06f + (p0.B.Y + 0.5f) / rows * 0.88f;
            }
            if (snap.Portals.Length >= 2)
            {
                var p1 = snap.Portals[1];
                scb.P1Ax = 0.03f + (p1.A.X + 0.5f) / cols * 0.94f; scb.P1Ay = 0.06f + (p1.A.Y + 0.5f) / rows * 0.88f;
                scb.P1Bx = 0.03f + (p1.B.X + 0.5f) / cols * 0.94f; scb.P1By = 0.06f + (p1.B.Y + 0.5f) / rows * 0.88f;
            }

            // Active plasma beam streaks
            lock (_beams)
            {
                for (int i = _beams.Count - 1; i >= 0; i--)
                {
                    var bm = _beams[i];
                    if (bm.Life + dt >= bm.MaxLife) { _beams.RemoveAt(i); continue; }
                    _beams[i] = (bm.X1, bm.Y1, bm.X2, bm.Y2, bm.Life + dt, bm.MaxLife);
                    int steps = 18;
                    for (int k = 0; k <= steps && nCube < MaxCubes; k++)
                    {
                        float f = k / (float)steps;
                        float gx = bm.X1 + (bm.X2 - bm.X1) * f, gy = bm.Y1 + (bm.Y2 - bm.Y1) * f;
                        _cubes[nCube++] = new() { PX = (-spanX + (gx + 0.5f) * cellW) * aspect, PY = spanY - (gy + 0.5f) * cellH, PZ = -0.05f, Scale = baseScale * 1.5f, Glow = 1.6f, R = 0.1f, G = 0.98f, B = 1.0f, A = (float)(1.0 - bm.Life / bm.MaxLife) };
                    }
                }
            }

            // Obstacles
            foreach (var o in snap.Obstacles)
            {
                if (nCube >= MaxCubes) break;
                _cubes[nCube++] = new() { PX = (-spanX + (o.X + 0.5f) * cellW) * aspect, PY = spanY - (o.Y + 0.5f) * cellH, PZ = 0.04f, Scale = baseScale * 1.1f, Glow = 0.2f, R = 0.58f, G = 0.45f, B = 0.85f, A = 0.92f };
            }

            // Bold 3D dual-layer rotating treasures
            foreach (var tr in snap.Treasures)
            {
                float wx = (-spanX + (tr.X + 0.5f) * cellW) * aspect;
                float wy = spanY - (tr.Y + 0.5f) * cellH;
                float szMul = tr.Scale >= 1.8f ? 2.72f : tr.Scale >= 1.3f ? 1.98f : 1.36f;
                float t = (float)time + tr.Id * 1.37f;
                var c = GetKindRgb(tr.Kind, tr.Id, time);
                if (nCube < MaxCubes) _cubes[nCube++] = new() { PX = wx, PY = wy, PZ = -0.04f, Scale = baseScale * szMul * 0.56f, RX = -t * 1.1f, RY = t * 1.45f, Glow = 0.36f, R = c[0], G = c[1], B = c[2], A = 0.58f };
                if (nWire < MaxWires) _wires[nWire++] = new() { PX = wx, PY = wy, PZ = -0.04f, Scale = baseScale * szMul * 0.96f, RX = t * 0.65f, RY = t * 0.92f, Glow = 0.52f, R = c[0], G = c[1], B = c[2], A = 0.72f };
            }

            // Tapered pastel-bright 3D cube snakes with continuous sub-frame interpolation!
            long nowTs = Stopwatch.GetTimestamp();
            foreach (var s in snap.Snakes)
            {
                if (!s.IsAlive || s.Body.Length == 0) continue;
                if (s.InvincibleSec > 0 && (((int)(time * 14.0)) & 1) == 1) continue;
                var head = s.Body[0];
                double rawT = SnakeEngine.ComputeInterpolatedProgress(s, snap.SnapshotTimestamp, nowTs), shownT = rawT;
                if (_monoInterp.TryGetValue(s.Id, out var prev) && prev.Head.X == head.X && prev.Head.Y == head.Y) shownT = Math.Max(prev.ShownT, rawT);
                _monoInterp[s.Id] = (head, shownT);

                bool isLocal = s.Id == LocalSnakeId;
                var baseTh = ThemeCols[Math.Clamp(s.ColorTheme, 0, ThemeCols.Length - 1)];
                var th = ThemeCols[s.OverdriveSec > 0 ? 4 : Math.Clamp(s.ColorTheme, 0, ThemeCols.Length - 1)];
                int len = s.Body.Length;
                double floatT = SnakeEngine.ComputeFloatInterpT(s, snap.SnapshotTimestamp, nowTs);
                var (hx0, hy0) = GetSnakeCellPos(s, 0, shownT, floatT);

                // Continuous Slither-style stationary cursor steering in DX11 360° mode
                if (isLocal && s.IsFreeAngle && _ptrActive && PointerHeadingChanged is not null)
                {
                    double elapsedMs = (nowTs - _lastDispatchedHeadingTs) * 1000.0 / Stopwatch.Frequency;
                    if (elapsedMs >= 28.0)
                    {
                        double hu = 0.03 + (hx0 + 0.5) / Math.Max(1, cols) * 0.94;
                        double hv = 0.06 + (hy0 + 0.5) / Math.Max(1, rows) * 0.88;
                        double dvx = (_ptrU - hu) * scW;
                        double dvy = (_ptrV - hv) * scH;
                        if (dvx * dvx + dvy * dvy >= 64.0)
                        {
                            double rad = Math.Atan2(dvy, dvx);
                            double diff = Math.Abs(rad - _lastDispatchedHeading);
                            if (diff > Math.PI) diff = Math.PI * 2 - diff;
                            if (diff >= 0.035)
                            {
                                _lastDispatchedHeading = rad;
                                _lastDispatchedHeadingTs = nowTs;
                                _ = Dispatcher.BeginInvoke(() => PointerHeadingChanged?.Invoke(rad));
                            }
                        }
                    }
                }

                if (isLocal && nWire < MaxWires)
                {
                    float hwx = (-spanX + ((float)(hx0 + s.VisualOffsetX) + 0.5f) * cellW) * aspect;
                    float hwy = spanY - ((float)(hy0 + s.VisualOffsetY) + 0.5f) * cellH;
                    float pMul = 2.8f + 0.40f * (float)Math.Sin(time * 6.5);
                    _wires[nWire++] = new() { PX = hwx, PY = hwy, PZ = -0.02f, Scale = baseScale * pMul, RX = (float)time * 1.4f, RY = (float)time * 1.9f, Glow = 1.0f, R = baseTh.HeadHot[0], G = baseTh.HeadHot[1], B = baseTh.HeadHot[2], A = 1.0f };
                }
                else if (s.IsHuman && !isLocal && nWire < MaxWires)
                {
                    float hwx = (-spanX + ((float)(hx0 + s.VisualOffsetX) + 0.5f) * cellW) * aspect;
                    float hwy = spanY - ((float)(hy0 + s.VisualOffsetY) + 0.5f) * cellH;
                    _wires[nWire++] = new() { PX = hwx, PY = hwy, PZ = -0.02f, Scale = baseScale * 2.35f, RX = (float)time * 0.9f, RY = (float)time * 1.1f, Glow = 0.78f, R = baseTh.HeadHot[0], G = baseTh.HeadHot[1], B = baseTh.HeadHot[2], A = 0.85f };
                }
                for (int i = len - 1; i >= 0 && nCube < MaxCubes; i--)
                {
                    float u = len > 1 ? i / (float)(len - 1) : 0f;
                    var (ix, iy) = GetSnakeCellPos(s, i, shownT, floatT);
                    double whip = s.StunSec > 0 ? Math.Sin(s.WhipPhase - i * 0.55) * 0.35 * (s.StunSec / 0.6) : 0;
                    float wx = (-spanX + ((float)(ix + s.VisualOffsetX + whip) + 0.5f) * cellW) * aspect;
                    float wy = spanY - ((float)(iy + s.VisualOffsetY) + 0.5f) * cellH;
                    float r, g, b;
                    if (s.OverdriveSec > 0)
                    {
                        float hue = ((float)time * 240f - i * 24f) % 360f;
                        if (hue < 0) hue += 360f;
                        float hsvSector = hue / 60f, f = hsvSector - (int)hsvSector, q = 1f - f;
                        (r, g, b) = ((int)hsvSector % 6) switch { 0 => (1f, f, 0f), 1 => (q, 1f, 0f), 2 => (0f, 1f, f), 3 => (0f, q, 1f), 4 => (f, 0f, 1f), _ => (1f, 0f, q) };
                    }
                    else if (s.RamSec > 0)
                    {
                        r = 1.0f; g = 0.45f + (1f - u) * 0.42f; b = 0.08f + (i == 0 ? 0.45f : 0f);
                    }
                    else if (s.FrostSec > 0)
                    {
                        r = 0.72f; g = 0.94f; b = 1.0f;
                    }
                    else if (u < 0.35f) { float k = u / 0.35f; r = th.HeadHot[0] * 0.6f + th.Mid[0] * 0.4f + (th.Mid[0] - (th.HeadHot[0] * 0.6f + th.Mid[0] * 0.4f)) * k; g = th.HeadHot[1] * 0.6f + th.Mid[1] * 0.4f + (th.Mid[1] - (th.HeadHot[1] * 0.6f + th.Mid[1] * 0.4f)) * k; b = th.HeadHot[2] * 0.6f + th.Mid[2] * 0.4f + (th.Mid[2] - (th.HeadHot[2] * 0.6f + th.Mid[2] * 0.4f)) * k; }
                    else { float k = (u - 0.35f) / 0.65f; r = th.Mid[0] + (th.TailDeep[0] - th.Mid[0]) * k; g = th.Mid[1] + (th.TailDeep[1] - th.Mid[1]) * k; b = th.Mid[2] + (th.TailDeep[2] - th.Mid[2]) * k; }

                    float digestBoost = 0f;
                    lock (_vfxSync)
                    {
                        for (int pi = 0; pi < _dxDigestPulses.Count; pi++)
                        {
                            if (_dxDigestPulses[pi].SnakeId != s.Id) continue;
                            float dd = Math.Abs(u - _dxDigestPulses[pi].Progress);
                            if (dd < 0.14f) digestBoost = Math.Max(digestBoost, 1f - dd / 0.14f);
                        }
                    }
                    float buffScale = (s.RamSec > 0 ? 1.20f : (s.OverdriveSec > 0 ? (1.0f + 0.14f * (float)Math.Sin(time * 14.0 - i * 0.6)) : 1.0f)) * (1.0f + digestBoost * 0.30f);
                    float sizeRole = isLocal ? 1.14f : (s.IsHuman ? 1.04f : 0.92f);
                    float alpha = (s.ShieldSec > 0 ? 0.68f : 0.96f - u * 0.24f) * (isLocal ? 1.0f : (s.IsHuman ? 0.94f : 0.70f));
                    float glowVal = (i == 0 || s.RamSec > 0 || s.OverdriveSec > 0 ? 0.52f : 0.12f) + digestBoost * 1.95f;
                    if (digestBoost > 0.05f) { r = Math.Min(1f, r + digestBoost * 0.55f); g = Math.Min(1f, g + digestBoost * 0.55f); b = Math.Min(1f, b + digestBoost * 0.55f); }
                    _cubes[nCube++] = new() { PX = wx, PY = wy, PZ = -0.02f + u * 0.04f, Scale = baseScale * (1.62f - u * 0.82f) * buffScale * sizeRole, RX = s.RamSec > 0 ? 0.78f : 0.05f, RY = s.RamSec > 0 ? 0.78f : -0.08f, Glow = glowVal, R = r, G = g, B = b, A = alpha };

                    // Outer wireframe armor/shield cage on alternating segments for dramatic buff silhouettes!
                    if (nWire < MaxWires && (i % 2 == 0) && (s.RamSec > 0 || s.ShieldSec > 0 || s.FrostSec > 0))
                    {
                        float wr = s.RamSec > 0 ? 1.0f : 0.60f, wg = s.RamSec > 0 ? 0.72f : 0.94f, wb = s.RamSec > 0 ? 0.18f : 1.0f;
                        _wires[nWire++] = new() { PX = wx, PY = wy, PZ = -0.02f, Scale = baseScale * (1.95f - u * 0.80f) * sizeRole, RX = (float)time * 1.2f + i * 0.3f, RY = (float)time * 1.6f, Glow = 0.72f, R = wr, G = wg, B = wb, A = 0.72f };
                    }
                }
            }
        }

        // Upload CB & StructuredBuffers
        if (NativeDx11.Map(_ctx, _sceneCB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mS) >= 0)
        { *(SceneCB*)mS.pData = scb; NativeDx11.Unmap(_ctx, _sceneCB, 0); }
        if (nCube > 0 && NativeDx11.Map(_ctx, _cubeBuf, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mCb) >= 0)
        { fixed (CubeInst* p = _cubes) Buffer.MemoryCopy(p, mCb.pData, (long)MaxCubes * sizeof(CubeInst), (long)nCube * sizeof(CubeInst)); NativeDx11.Unmap(_ctx, _cubeBuf, 0); }
        if (nWire > 0 && NativeDx11.Map(_ctx, _wireBuf, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mW) >= 0)
        { fixed (CubeInst* p = _wires) Buffer.MemoryCopy(p, mW.pData, (long)MaxWires * sizeof(CubeInst), (long)nWire * sizeof(CubeInst)); NativeDx11.Unmap(_ctx, _wireBuf, 0); }

        // ZERO Vertex Buffer / InputLayout binding!
        NativeDx11.IASetInputLayout(_ctx, 0);
        NativeDx11.IASetTopology(_ctx, NativeDx11.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        NativeDx11.RSSetState(_ctx, _rsNoCull);
        NativeDx11.PSSetSampler(_ctx, 0, _sampler);

        // PASS A: Scene at scaled R11G11B10_FLOAT resolution
        var vpS = new NativeDx11.D3D11_VIEWPORT { Width = rtW, Height = rtH, MaxDepth = 1f };
        NativeDx11.PSSetSRVs(_ctx, 0, 4, null4);
        NativeDx11.OMSetRT(_ctx, _sceneRtv);
        NativeDx11.RSSetViewport(_ctx, &vpS);
        NativeDx11.OMSetBlend(_ctx, _blendOpaque);
        NativeDx11.VSSetShader(_ctx, _fsVS);
        NativeDx11.PSSetShader(_ctx, _bgPS);
        NativeDx11.PSSetCB(_ctx, 0, _sceneCB);
        NativeDx11.Draw(_ctx, 3, 0);

        // GPU Particles (single Draw call, zero VB, velocity-stretched Billboards!)
        NativeDx11.OMSetBlend(_ctx, _blendAdd);
        NativeDx11.VSSetShader(_ctx, _partVS);
        NativeDx11.VSSetCB(_ctx, 0, _sceneCB);
        nint pSrv = _particleSrv;
        NativeDx11.VSSetSRVs(_ctx, 0, 1, &pSrv);
        NativeDx11.PSSetShader(_ctx, _partPS);
        NativeDx11.Draw(_ctx, ParticleCount * 6, 0);

        // Zero-VB StructuredBuffer 3D Cubes + Wireframes!
        NativeDx11.OMSetBlend(_ctx, _blendAlpha);
        if (nCube > 0)
        {
            nint cSrv = _cubeSrv;
            NativeDx11.VSSetShader(_ctx, _cubeVS);
            NativeDx11.VSSetSRVs(_ctx, 0, 1, &cSrv);
            NativeDx11.PSSetShader(_ctx, _cubePS);
            NativeDx11.Draw(_ctx, (uint)nCube * 36, 0);
        }
        if (nWire > 0)
        {
            nint wSrv = _wireSrv;
            NativeDx11.IASetTopology(_ctx, NativeDx11.D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
            NativeDx11.VSSetShader(_ctx, _wireVS);
            NativeDx11.VSSetSRVs(_ctx, 0, 1, &wSrv);
            NativeDx11.PSSetShader(_ctx, _wirePS);
            NativeDx11.Draw(_ctx, (uint)nWire * 24, 0);
            NativeDx11.IASetTopology(_ctx, NativeDx11.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        }
        NativeDx11.VSSetSRVs(_ctx, 0, 1, null1);

        // PASS B: Ping-Pong Trail
        NativeDx11.OMSetBlend(_ctx, _blendOpaque);
        NativeDx11.VSSetShader(_ctx, _fsVS);
        nint prevTrailSrv = _trailIdx == 0 ? _trailSrvA : _trailSrvB;
        nint dstTrailRtv = _trailIdx == 0 ? _trailRtvB : _trailRtvA;
        nint dstTrailSrv = _trailIdx == 0 ? _trailSrvB : _trailSrvA;
        _trailIdx ^= 1;
        NativeDx11.OMSetRT(_ctx, dstTrailRtv);
        nint* tSrvs = stackalloc nint[2] { prevTrailSrv, _sceneSrv };
        NativeDx11.PSSetSRVs(_ctx, 0, 2, tSrvs);
        NativeDx11.PSSetShader(_ctx, _trailPS);
        NativeDx11.Draw(_ctx, 3, 0);

        // PASS C: Dual-Stage Separable Gaussian Bloom (1/2 -> 1/4)
        int hw = Math.Max(32, rtW / 2), hh = Math.Max(32, rtH / 2);
        int qw = Math.Max(16, rtW / 4), qh = Math.Max(16, rtH / 4);
        var vpH = new NativeDx11.D3D11_VIEWPORT { Width = hw, Height = hh, MaxDepth = 1f };
        var vpQ = new NativeDx11.D3D11_VIEWPORT { Width = qw, Height = qh, MaxDepth = 1f };
        NativeDx11.PSSetSRVs(_ctx, 0, 2, null2);
        NativeDx11.OMSetRT(_ctx, _bloomHRtv);
        NativeDx11.RSSetViewport(_ctx, &vpH);
        NativeDx11.PSSetSRV(_ctx, 0, _sceneSrv);
        NativeDx11.PSSetShader(_ctx, _brightPS);
        NativeDx11.Draw(_ctx, 3, 0);

        BlurPass(_bloomHSrv, _bloomHTmpRtv, vpH, 1f / hw, 0f);
        BlurPass(_bloomHTmpSrv, _bloomHRtv, vpH, 0f, 1f / hh);
        BlurPass(_bloomHSrv, _bloomQTmpRtv, vpQ, 1f / qw, 0f);
        BlurPass(_bloomQTmpSrv, _bloomQRtv, vpQ, 0f, 1f / qh);

        // PASS D: Native 100% Composite straight to Flip-Model SwapChain BackBuffer!
        var vpOut = new NativeDx11.D3D11_VIEWPORT { Width = scW, Height = scH, MaxDepth = 1f };
        NativeDx11.PSSetSRVs(_ctx, 0, 4, null4);
        NativeDx11.OMSetRT(_ctx, _bbRtv);
        NativeDx11.RSSetViewport(_ctx, &vpOut);
        nint* compSrvs = stackalloc nint[4] { _sceneSrv, dstTrailSrv, _bloomHSrv, _bloomQSrv };
        NativeDx11.PSSetSRVs(_ctx, 0, 4, compSrvs);
        NativeDx11.PSSetShader(_ctx, _compPS);
        NativeDx11.Draw(_ctx, 3, 0);
        NativeDx11.PSSetSRVs(_ctx, 0, 4, null4);
    }

    private void BlurPass(nint srcSrv, nint dstRtv, NativeDx11.D3D11_VIEWPORT vp, float dx, float dy)
    {
        nint null0 = 0;
        NativeDx11.PSSetSRVs(_ctx, 0, 1, &null0);
        if (NativeDx11.Map(_ctx, _blurCB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var m) >= 0)
        { *(BlurCB*)m.pData = new BlurCB { DX = dx, DY = dy }; NativeDx11.Unmap(_ctx, _blurCB, 0); }
        NativeDx11.OMSetRT(_ctx, dstRtv);
        NativeDx11.RSSetViewport(_ctx, &vp);
        NativeDx11.PSSetSRV(_ctx, 0, srcSrv);
        NativeDx11.PSSetCB(_ctx, 0, _blurCB);
        NativeDx11.PSSetShader(_ctx, _blurPS);
        NativeDx11.Draw(_ctx, 3, 0);
    }

    private static float[] GetKindRgb(SnakeTreasureKind kind, int seedId, double time) => kind switch
    {
        SnakeTreasureKind.GoldenStar => [1.0f, 0.84f, 0.12f],
        SnakeTreasureKind.PrismGem => [0.2f + 0.8f * MathF.Abs(MathF.Sin((float)time * 0.4f)), 0.85f, 1.0f],
        SnakeTreasureKind.Magnet => [0.0f, 0.96f, 1.0f],
        SnakeTreasureKind.TailScissors => [1.0f, 0.35f, 0.74f],
        SnakeTreasureKind.Overdrive => [1.0f, 0.60f, 0.10f],
        SnakeTreasureKind.PhaseShield => [0.32f, 0.70f, 1.0f],
        SnakeTreasureKind.FrostClock => [0.72f, 0.97f, 1.0f],
        SnakeTreasureKind.BumperRam => [1.0f, 0.32f, 0.11f],
        SnakeTreasureKind.ShockBomb => [1.0f, 0.46f, 0.09f],
        SnakeTreasureKind.TreasureRain => [1.0f, 0.91f, 0.24f],
        SnakeTreasureKind.PlasmaBeam => [0.0f, 0.96f, 1.0f],
        SnakeTreasureKind.ExtraLife => [1.0f, 0.27f, 0.50f],
        _ => OrbColors[Math.Abs(seedId) & 3]
    };

    private bool CompileVS(string src, out nint vs, out string err)
    {
        vs = 0; err = "";
        if (!CompileHlsl(src, "vs_5_0", out nint b, out err)) return false;
        int hr = NativeDx11.CreateVertexShader(_dev, NativeDx11.BlobPtr(b), NativeDx11.BlobSize(b), out vs);
        NativeDx11.SafeRelease(ref b);
        if (hr < 0) { err = $"CreateVS 0x{hr:X8}"; return false; }
        return true;
    }
    private bool CompilePS(string src, out nint ps, out string err)
    {
        ps = 0; err = "";
        if (!CompileHlsl(src, "ps_5_0", out nint b, out err)) return false;
        int hr = NativeDx11.CreatePixelShader(_dev, NativeDx11.BlobPtr(b), NativeDx11.BlobSize(b), out ps);
        NativeDx11.SafeRelease(ref b);
        if (hr < 0) { err = $"CreatePS 0x{hr:X8}"; return false; }
        return true;
    }
    private bool CompileCS(string src, out nint cs, out string err)
    {
        cs = 0; err = "";
        if (!CompileHlsl(src, "cs_5_0", out nint b, out err)) return false;
        int hr = NativeDx11.CreateComputeShader(_dev, NativeDx11.BlobPtr(b), NativeDx11.BlobSize(b), out cs);
        NativeDx11.SafeRelease(ref b);
        if (hr < 0) { err = $"CreateCS 0x{hr:X8}"; return false; }
        return true;
    }

    private static bool CompileHlsl(string src, string tgt, out nint blob, out string err)
    {
        blob = 0; err = "";
        byte[] sb = Encoding.ASCII.GetBytes(src), en = Encoding.ASCII.GetBytes("main\0"), tb = Encoding.ASCII.GetBytes(tgt + "\0");
        fixed (byte* pS = sb, pE = en, pT = tb)
        {
            int hr = NativeDx11.D3DCompile(pS, (nuint)sb.Length, null, 0, 0, pE, pT, 0, 0, out blob, out nint eb);
            if (hr < 0)
            {
                err = eb != 0 ? (Marshal.PtrToStringAnsi(NativeDx11.BlobPtr(eb)) ?? $"HLSL 0x{hr:X8}") : $"D3DCompile 0x{hr:X8}";
                NativeDx11.SafeRelease(ref eb);
                return false;
            }
            NativeDx11.SafeRelease(ref eb);
            return true;
        }
    }

    private void ReleaseScaledTargets()
    {
        NativeDx11.SafeRelease(ref _sceneSrv); NativeDx11.SafeRelease(ref _sceneRtv); NativeDx11.SafeRelease(ref _sceneTex);
        NativeDx11.SafeRelease(ref _trailSrvA); NativeDx11.SafeRelease(ref _trailRtvA); NativeDx11.SafeRelease(ref _trailTexA);
        NativeDx11.SafeRelease(ref _trailSrvB); NativeDx11.SafeRelease(ref _trailRtvB); NativeDx11.SafeRelease(ref _trailTexB);
        NativeDx11.SafeRelease(ref _bloomHSrv); NativeDx11.SafeRelease(ref _bloomHRtv); NativeDx11.SafeRelease(ref _bloomHTex);
        NativeDx11.SafeRelease(ref _bloomHTmpSrv); NativeDx11.SafeRelease(ref _bloomHTmpRtv); NativeDx11.SafeRelease(ref _bloomHTmpTex);
        NativeDx11.SafeRelease(ref _bloomQSrv); NativeDx11.SafeRelease(ref _bloomQRtv); NativeDx11.SafeRelease(ref _bloomQTex);
        NativeDx11.SafeRelease(ref _bloomQTmpSrv); NativeDx11.SafeRelease(ref _bloomQTmpRtv); NativeDx11.SafeRelease(ref _bloomQTmpTex);
    }

    private void ReleaseAll()
    {
        ReleaseScaledTargets();
        NativeDx11.SafeRelease(ref _bbRtv); NativeDx11.SafeRelease(ref _swapChain); NativeDx11.SafeRelease(ref _factory2);
        NativeDx11.SafeRelease(ref _particleUav); NativeDx11.SafeRelease(ref _particleSrv); NativeDx11.SafeRelease(ref _particleBuf);
        NativeDx11.SafeRelease(ref _cubeSrv); NativeDx11.SafeRelease(ref _cubeBuf);
        NativeDx11.SafeRelease(ref _wireSrv); NativeDx11.SafeRelease(ref _wireBuf);
        NativeDx11.SafeRelease(ref _sceneCB); NativeDx11.SafeRelease(ref _computeCB); NativeDx11.SafeRelease(ref _blurCB);
        NativeDx11.SafeRelease(ref _blendAlpha); NativeDx11.SafeRelease(ref _blendAdd); NativeDx11.SafeRelease(ref _blendOpaque);
        NativeDx11.SafeRelease(ref _rsNoCull); NativeDx11.SafeRelease(ref _sampler);
        NativeDx11.SafeRelease(ref _compPS); NativeDx11.SafeRelease(ref _blurPS); NativeDx11.SafeRelease(ref _brightPS);
        NativeDx11.SafeRelease(ref _trailPS); NativeDx11.SafeRelease(ref _wirePS); NativeDx11.SafeRelease(ref _wireVS);
        NativeDx11.SafeRelease(ref _cubePS); NativeDx11.SafeRelease(ref _cubeVS);
        NativeDx11.SafeRelease(ref _partPS); NativeDx11.SafeRelease(ref _partVS); NativeDx11.SafeRelease(ref _partCS);
        NativeDx11.SafeRelease(ref _bgPS); NativeDx11.SafeRelease(ref _fsVS);
        NativeDx11.SafeRelease(ref _ctx); NativeDx11.SafeRelease(ref _dev);
    }
}
