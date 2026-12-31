using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views.Dx11;

/// <summary>
/// Pure zero-dependency DirectX 11 + HLSL SM5.0 + 2-Pass Gaussian Bloom Snake renderer
/// embedded seamlessly inside WPF via D3DImage (zero-copy D3D11 -> D3D9Ex shared surface).
/// Automatically notifies Dx11Unavailable for clean fallback to optimized WPF 2D if needed.
/// </summary>
public sealed unsafe class SnakeDx11Control : FrameworkElement, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CubeVert { public float X, Y, Z, NX, NY, NZ; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CubeInstance
    {
        public float PX, PY, PZ, Scale;
        public float RX, RY, RZ, Glow;
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SceneParams
    {
        public float Width, Height, Time, Shake;
        public float Cols, Rows, Aspect, Pad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurParams { public float DX, DY, P0, P1; }

    private struct DxParticle
    {
        public float X, Y, Z, VX, VY, VZ, Life, MaxLife, Scale, RX, RY, RSX, RSY, R, G, B;
    }

    private struct BgShardData { public float X, Y, Z, Scale, RX, RY, RZ, RSX, RSY, VX, VY, R, G, B; }

    private const int MaxInstances = 4096;
    private const int MaxParticles = 1024;
    private const int MaxWires = 512;

    // Exact soft pastel-bright neon themes matching WPF Screenshot #1!
    private static readonly (float[] HeadHot, float[] Mid, float[] TailDeep)[] ThemeCols =
    [
        ([0.92f, 0.99f, 1.0f], [0.29f, 0.93f, 1.0f], [0.07f, 0.28f, 0.84f]),   // Cyan -> Blue
        ([1.0f, 0.93f, 0.96f], [1.0f, 0.46f, 0.60f], [0.70f, 0.06f, 0.27f]),   // Pastel Pink -> Deep Crimson
        ([0.91f, 1.0f, 0.93f], [0.37f, 1.0f, 0.58f], [0.03f, 0.54f, 0.46f]),   // Mint -> Teal
        ([0.92f, 0.95f, 1.0f], [0.46f, 0.66f, 1.0f], [0.11f, 0.16f, 0.72f]),   // Sky -> Royal Blue
        ([1.0f, 0.98f, 0.87f], [1.0f, 0.88f, 0.32f], [0.85f, 0.24f, 0.05f]),   // Gold -> Amber
        ([0.97f, 0.91f, 1.0f], [0.88f, 0.52f, 1.0f], [0.42f, 0.07f, 0.71f])    // Violet
    ];

    private static readonly float[][] OrbColors =
    [
        [0.0f, 0.92f, 1.0f],
        [1.0f, 0.27f, 0.66f],
        [0.25f, 1.0f, 0.54f],
        [1.0f, 0.80f, 0.19f]
    ];

    // Zero-GC frozen WPF overlay resources (eliminates DirectWrite + Brush/Pen UI-thread bottleneck!)
    private static readonly System.Windows.Media.Pen FrameBorderPen = FreezePen(WpfColor.FromArgb(145, 0, 232, 255), 2.2);
    private static readonly System.Windows.Media.Pen WhiteDashPen = FreezeDashPen(Colors.White, 1.5);
    private static readonly System.Windows.Media.Pen NextPortalPen = FreezeDashPen(WpfColor.FromArgb(200, 255, 240, 120), 1.8);
    private static readonly System.Windows.Media.Brush PortalCyanFill = FreezeBrush(WpfColor.FromArgb(46, 0, 255, 255));
    private static readonly System.Windows.Media.Pen PortalCyanPen = FreezePen(Colors.Cyan, 2.5);
    private static readonly System.Windows.Media.Brush PortalMagFill = FreezeBrush(WpfColor.FromArgb(46, 255, 0, 255));
    private static readonly System.Windows.Media.Pen PortalMagPen = FreezePen(Colors.Magenta, 2.5);
    private static readonly System.Windows.Media.Brush MagFill = FreezeBrush(WpfColor.FromArgb(20, 0, 240, 255));
    private static readonly System.Windows.Media.Pen MagPen = FreezeDashPen(WpfColor.FromArgb(165, 0, 244, 255), 1.6);
    private static readonly System.Windows.Media.Brush ShieldFill = FreezeBrush(WpfColor.FromArgb(30, 95, 190, 255));
    private static readonly System.Windows.Media.Pen ShieldPen = FreezePen(Colors.White, 1.8);
    private static readonly System.Windows.Media.Pen RamPen = FreezePen(WpfColor.FromRgb(255, 128, 32), 2.8);
    private static readonly System.Windows.Media.Pen HintPen = FreezePen(Colors.Yellow, 2.8);
    private static readonly System.Windows.Media.Brush PillFill = FreezeBrush(WpfColor.FromArgb(178, 6, 12, 28));
    private static readonly System.Windows.Media.Pen PillBorderPen = FreezePen(WpfColor.FromArgb(150, 0, 224, 255), 1.2);
    private static readonly System.Windows.Media.Brush FpsGreenBrush = FreezeBrush(WpfColor.FromRgb(64, 255, 138));
    private static readonly System.Windows.Media.Brush FpsYellowBrush = FreezeBrush(WpfColor.FromRgb(255, 224, 56));
    private static readonly System.Windows.Media.Brush FpsRedBrush = FreezeBrush(WpfColor.FromRgb(255, 92, 92));
    private static readonly System.Windows.Media.Brush[] OrbHaloBrushes =
    [
        FreezeBrush(WpfColor.FromArgb(46, 0, 234, 255)),
        FreezeBrush(WpfColor.FromArgb(46, 255, 68, 168)),
        FreezeBrush(WpfColor.FromArgb(46, 64, 255, 138)),
        FreezeBrush(WpfColor.FromArgb(46, 255, 204, 48))
    ];
    private static readonly Dictionary<SnakeTreasureKind, System.Windows.Media.Brush> SpecialHaloBrushes = new()
    {
        [SnakeTreasureKind.GoldenStar] = FreezeBrush(WpfColor.FromArgb(52, 255, 215, 0)),
        [SnakeTreasureKind.PrismGem] = FreezeBrush(WpfColor.FromArgb(56, 0, 240, 255)),
        [SnakeTreasureKind.Magnet] = FreezeBrush(WpfColor.FromArgb(50, 0, 244, 255)),
        [SnakeTreasureKind.TailScissors] = FreezeBrush(WpfColor.FromArgb(50, 255, 88, 188)),
        [SnakeTreasureKind.Overdrive] = FreezeBrush(WpfColor.FromArgb(52, 255, 152, 24)),
        [SnakeTreasureKind.PhaseShield] = FreezeBrush(WpfColor.FromArgb(50, 82, 178, 255)),
        [SnakeTreasureKind.FrostClock] = FreezeBrush(WpfColor.FromArgb(50, 185, 248, 255)),
        [SnakeTreasureKind.BumperRam] = FreezeBrush(WpfColor.FromArgb(54, 255, 82, 28)),
        [SnakeTreasureKind.ShockBomb] = FreezeBrush(WpfColor.FromArgb(56, 255, 118, 24)),
        [SnakeTreasureKind.TreasureRain] = FreezeBrush(WpfColor.FromArgb(56, 255, 232, 62)),
        [SnakeTreasureKind.PlasmaBeam] = FreezeBrush(WpfColor.FromArgb(56, 0, 245, 255)),
        [SnakeTreasureKind.ExtraLife] = FreezeBrush(WpfColor.FromArgb(56, 255, 68, 128))
    };
    private static readonly System.Windows.Media.Pen BeamOuterPen = FreezePen(WpfColor.FromArgb(175, 0, 245, 255), 14);
    private static readonly System.Windows.Media.Pen BeamCorePen = FreezePen(Colors.White, 4.2);
    private static readonly Dictionary<SnakeTreasureKind, System.Windows.Media.Imaging.BitmapSource> IconGlyphs = [];

    private static System.Windows.Media.Brush FreezeBrush(WpfColor c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static System.Windows.Media.Pen FreezePen(WpfColor c, double t) { var p = new System.Windows.Media.Pen(FreezeBrush(c), t); p.Freeze(); return p; }
    private static System.Windows.Media.Pen FreezeDashPen(WpfColor c, double t) { var p = new System.Windows.Media.Pen(FreezeBrush(c), t) { DashStyle = DashStyles.Dash }; p.Freeze(); return p; }

    private static void EnsureIconGlyphs()
    {
        if (IconGlyphs.Count > 0) return;
        (SnakeTreasureKind Kind, string Text)[] icons =
        [
            (SnakeTreasureKind.GoldenStar, "★"), (SnakeTreasureKind.PrismGem, "◆"), (SnakeTreasureKind.Magnet, "U"),
            (SnakeTreasureKind.TailScissors, "✂"), (SnakeTreasureKind.Overdrive, "⚡"), (SnakeTreasureKind.PhaseShield, "⛨"),
            (SnakeTreasureKind.BumperRam, "💥"), (SnakeTreasureKind.FrostClock, "❄"), (SnakeTreasureKind.ShockBomb, "💣"),
            (SnakeTreasureKind.TreasureRain, "✨"), (SnakeTreasureKind.PlasmaBeam, "🔫"), (SnakeTreasureKind.ExtraLife, "♥")
        ];
        var tf = new Typeface(new System.Windows.Media.FontFamily("Segoe UI Symbol, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        foreach (var (kind, txt) in icons)
        {
            const int sz = 32;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var ft = new FormattedText(txt, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, tf, 20, System.Windows.Media.Brushes.White, 1.0);
                dc.DrawText(ft, new WpfPoint((sz - ft.Width) * 0.5, (sz - ft.Height) * 0.5));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv); bmp.Freeze();
            IconGlyphs[kind] = bmp;
        }
    }

    private FormattedText? _cachedFpsFt, _cachedHudFt, _cachedBannerFt, _cachedOverlayFt;
    private int _lastHudFps = -1, _lastHudScore = -1, _lastHudLen = -1, _lastHudAlive = -1, _lastHudLives = -1;
    private string _lastBannerStr = "", _lastOverlayStr = "";

    public Func<SnakeSnapshot?>? SnapshotProvider { get; set; }
    public int LocalSnakeId { get; set; } = 1;
    public SnakeDir? AiHintDir { get; set; }
    public bool ShowAiHint { get; set; }
    public string LeftTitle { get; set; } = "NEON SNAKE 3D";
    public string LeftStatusOverlay { get; set; } = string.Empty;
    public int TargetFps { get; set; } = 60;
    public event Action<string>? Dx11Unavailable;

    private readonly D3DImage _d3dImage = new();
    private readonly CubeInstance[] _solidInst = new CubeInstance[MaxInstances];
    private readonly CubeInstance[] _wireInst = new CubeInstance[MaxWires];
    private readonly DxParticle[] _particles = new DxParticle[MaxParticles];
    private int _particleCursor;
    private float _lastCols = 80, _lastRows = 45, _lastAspect = 1.77f;
    private readonly BgShardData[] _shards = new BgShardData[38];
    private readonly Dictionary<int, (GridPt Head, double ShownT)> _monoInterp = [];
    private readonly Random _rng = new(20261230);
    private readonly Typeface _hudTf = new(new System.Windows.Media.FontFamily("Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private nint _dev, _ctx, _d3d9ex, _dev9ex;
    private nint _sharedTex, _sharedRtv, _sharedDxgi, _sharedHandle, _tex9, _surf9;
    private nint _hdrTex, _hdrRtv, _hdrSrv;
    private nint _bloomTexA, _bloomRtvA, _bloomSrvA;
    private nint _bloomTexB, _bloomRtvB, _bloomSrvB;
    private nint _fsVS, _bgPS, _cubeVS, _cubePS, _wirePS, _brightPS, _blurPS, _compPS;
    private nint _cubeVB, _wireVB, _solidInstVB, _wireInstVB, _cubeLayout;
    private nint _sceneCB, _blurCB, _blendAlpha, _blendOpaque, _rsNoCull, _sampler, _gpuFence;

    private int _rtW, _rtH, _fpsAccum, _displayFps;
    private double _fpsTimer;
    private TimeSpan _lastRenderTime = TimeSpan.MinValue;
    private bool _dxReady, _dxFailed, _renderingHooked;
    private double _animTime, _lastFrameSec, _nextFrameSec, _shake;
    private string _bannerText = string.Empty;
    private WpfColor _bannerCol = Colors.Cyan;
    private double _bannerLife;
    private readonly List<(int X1, int Y1, int X2, int Y2, double Life, double MaxLife)> _plasmaBeams = [];
    private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();

    public SnakeDx11Control()
    {
        Focusable = true;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        EnsureIconGlyphs();
        InitShards();
        Loaded += (_, _) => { if (IsVisible) StartLoop(); };
        Unloaded += (_, _) => StopLoop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded) StartLoop(); else StopLoop(); };
    }

    private void InitShards()
    {
        float[][] pal =
        [
            [1.0f, 0.24f, 0.36f], [1.0f, 0.56f, 0.12f], [0.68f, 0.22f, 1.0f],
            [0.0f, 0.86f, 1.0f], [0.22f, 0.46f, 1.0f], [1.0f, 0.22f, 0.72f]
        ];
        for (int i = 0; i < _shards.Length; i++)
        {
            var c = pal[i % pal.Length];
            _shards[i] = new BgShardData
            {
                X = (float)(_rng.NextDouble() * 3.4 - 1.7),
                Y = (float)(_rng.NextDouble() * 1.9 - 0.95),
                Z = (float)(1.2 + _rng.NextDouble() * 2.2),
                Scale = (float)(0.008 + _rng.NextDouble() * 0.011), // subtle tiny background shards like Screenshot #1!
                RX = (float)(_rng.NextDouble() * Math.PI * 2),
                RY = (float)(_rng.NextDouble() * Math.PI * 2),
                RZ = (float)(_rng.NextDouble() * Math.PI * 2),
                RSX = (float)((_rng.NextDouble() - 0.5) * 1.1),
                RSY = (float)((_rng.NextDouble() - 0.5) * 1.3),
                VX = (float)((_rng.NextDouble() - 0.5) * 0.05),
                VY = (float)((_rng.NextDouble() - 0.5) * 0.04),
                R = c[0], G = c[1], B = c[2]
            };
        }
    }

    public void TriggerBanner(string text, WpfColor col, double duration = 1.1, double shake = 0.0)
    {
        _bannerText = text;
        _bannerCol = col;
        _bannerLife = duration;
        _shake = Math.Max(_shake, shake);
    }

    private (float WX, float WY) GridToWorld(float gx, float gy)
    {
        const float arenaSpanX = 0.94f, arenaSpanY = 0.88f;
        float cellW = (arenaSpanX * 2f) / Math.Max(1f, _lastCols);
        float cellH = (arenaSpanY * 2f) / Math.Max(1f, _lastRows);
        return ((-arenaSpanX + (gx + 0.5f) * cellW) * _lastAspect, arenaSpanY - (gy + 0.5f) * cellH);
    }

    private void SpawnDxBurst(int gx, int gy, int count, float r, float g, float b, float speed = 0.85f, float scale = 0.014f, float maxLife = 0.58f, bool rainbow = false)
    {
        var (wx, wy) = GridToWorld(gx, gy);
        for (int i = 0; i < count; i++)
        {
            double ang = _rng.NextDouble() * Math.PI * 2.0;
            double spd = (0.28 + _rng.NextDouble() * 0.95) * speed;
            float pr = r, pg = g, pb = b;
            if (rainbow)
            {
                var c = OrbColors[i & 3];
                pr = c[0]; pg = c[1]; pb = c[2];
            }
            _particles[_particleCursor] = new DxParticle
            {
                X = wx, Y = wy, Z = -0.05f,
                VX = (float)(Math.Cos(ang) * spd),
                VY = (float)(Math.Sin(ang) * spd * 0.85 + 0.12),
                VZ = (float)((_rng.NextDouble() - 0.5) * 0.65),
                Life = 0, MaxLife = maxLife * (0.65f + (float)_rng.NextDouble() * 0.6f),
                Scale = scale * (0.55f + (float)_rng.NextDouble() * 0.85f),
                RX = (float)(_rng.NextDouble() * 6.28), RY = (float)(_rng.NextDouble() * 6.28),
                RSX = (float)((_rng.NextDouble() - 0.5) * 14.0), RSY = (float)((_rng.NextDouble() - 0.5) * 14.0),
                R = pr, G = pg, B = pb
            };
            _particleCursor = (_particleCursor + 1) % MaxParticles;
        }
    }

    public void TriggerEatVfx(SnakeEatEvent ev)
    {
        var c = GetKindRgb(ev.Kind, ev.ColorTheme);
        if (ev.Kind == SnakeTreasureKind.PrismGem)
        {
            SpawnDxBurst(ev.X, ev.Y, 56, c[0], c[1], c[2], speed: 1.45f, scale: 0.020f, maxLife: 0.92f, rainbow: true);
            TriggerBanner($"PRISM +{ev.ScoreGained}", Colors.Cyan, 1.4, 0.025);
        }
        else if (ev.Kind == SnakeTreasureKind.GoldenStar)
        {
            SpawnDxBurst(ev.X, ev.Y, 36, 1.0f, 0.84f, 0.12f, speed: 1.15f, scale: 0.017f, maxLife: 0.72f);
            TriggerBanner($"STAR +{ev.ScoreGained}", Colors.Gold, 1.1, 0.012);
        }
        else if (ev.Kind != SnakeTreasureKind.EnergyOrb)
        {
            SpawnDxBurst(ev.X, ev.Y, 30, c[0], c[1], c[2], speed: 1.05f, scale: 0.016f, maxLife: 0.68f);
            string lbl = ev.Kind switch { SnakeTreasureKind.Magnet => "MAGNET!", SnakeTreasureKind.TailScissors => "SNIP!", SnakeTreasureKind.Overdrive => "OVERDRIVE!", SnakeTreasureKind.PhaseShield => "SHIELD!", SnakeTreasureKind.BumperRam => "RAM READY!", SnakeTreasureKind.ShockBomb => "SHOCKWAVE!", SnakeTreasureKind.TreasureRain => "TREASURE RAIN!", SnakeTreasureKind.PlasmaBeam => "PLASMA BEAM!", SnakeTreasureKind.ExtraLife => "LIFE +1!", _ => "FROST!" };
            TriggerBanner(lbl, Colors.Cyan, 1.1, 0.01);
        }
        else
        {
            SpawnDxBurst(ev.X, ev.Y, 18, c[0], c[1], c[2], speed: 0.72f, scale: 0.012f, maxLife: 0.48f);
        }
    }

    public void TriggerTreasureExpiredVfx(SnakeTreasure tr)
    {
        var c = GetTreasureRgb(tr);
        SpawnDxBurst(tr.X, tr.Y, 16, c[0], c[1], c[2], speed: 0.50f, scale: 0.011f, maxLife: 0.52f);
    }

    public void TriggerLifeLostVfx(SnakeLifeLostEvent ev)
    {
        var th = ThemeCols[Math.Clamp(ev.ColorTheme, 0, ThemeCols.Length - 1)].Mid;
        for (int i = 0; i < ev.ShatteredBody.Length; i += 2)
            SpawnDxBurst(ev.ShatteredBody[i].X, ev.ShatteredBody[i].Y, 6, th[0], th[1], th[2], speed: 1.1f, scale: 0.018f, maxLife: 0.75f);
        TriggerBanner($"LIFE -1  {new string('♥', Math.Max(0, ev.RemainingLives))}{new string('♡', Math.Max(0, ev.MaxLives - ev.RemainingLives))}", Colors.OrangeRed, 1.5, 0.032);
    }

    public void TriggerKillVfx(SnakeKillEvent ev)
    {
        var th = ThemeCols[Math.Clamp(ev.ColorTheme, 0, ThemeCols.Length - 1)].Mid;
        for (int i = 0; i < ev.ShatteredBody.Length; i += 2)
            SpawnDxBurst(ev.ShatteredBody[i].X, ev.ShatteredBody[i].Y, 7, th[0], th[1], th[2], speed: 1.25f, scale: 0.020f, maxLife: 0.85f);
        _shake = Math.Max(_shake, 0.035);
    }

    public void TriggerRamImpactVfx(SnakeRamImpactEvent ev)
    {
        SpawnDxBurst(ev.X, ev.Y, 34, 1.0f, 0.42f, 0.08f, speed: 1.35f, scale: 0.019f, maxLife: 0.72f);
        if (ev.KnockedCells is { Length: > 0 })
            foreach (var kc in ev.KnockedCells)
                SpawnDxBurst(kc.X, kc.Y, 8, 1.0f, 0.82f, 0.14f, speed: 0.9f, scale: 0.014f, maxLife: 0.6f);
        TriggerBanner(ev.SegmentsKnockedOff > 0 ? $"SMASH! -{ev.SegmentsKnockedOff} · +{ev.ScoreBonus}" : $"SMASH! +{ev.ScoreBonus}", Colors.Orange, 1.1, 0.028);
    }

    public void TriggerPortalVfx(SnakePortalEvent ev)
    {
        SpawnDxBurst(ev.From.X, ev.From.Y, 14, 0.0f, 0.95f, 1.0f, speed: 0.65f, scale: 0.012f, maxLife: 0.45f);
        SpawnDxBurst(ev.To.X, ev.To.Y, 18, 1.0f, 0.18f, 0.82f, speed: 0.80f, scale: 0.013f, maxLife: 0.52f);
        _shake = Math.Max(_shake, 0.008);
    }

    public void TriggerPortalMovedVfx(SnakePortalMovedEvent ev)
    {
        float r = ev.ColorTheme == 0 ? 0f : 1f, g = ev.ColorTheme == 0 ? 0.95f : 0.18f, b = 1f;
        SpawnDxBurst(ev.OldA.X, ev.OldA.Y, 12, r, g, b, speed: 0.6f, scale: 0.012f, maxLife: 0.45f);
        SpawnDxBurst(ev.OldB.X, ev.OldB.Y, 12, r, g, b, speed: 0.6f, scale: 0.012f, maxLife: 0.45f);
        SpawnDxBurst(ev.NewA.X, ev.NewA.Y, 16, 1f, 1f, 1f, speed: 0.85f, scale: 0.013f, maxLife: 0.50f);
        SpawnDxBurst(ev.NewB.X, ev.NewB.Y, 16, 1f, 1f, 1f, speed: 0.85f, scale: 0.013f, maxLife: 0.50f);
    }

    public void TriggerShockBombVfx(SnakeShockBombEvent ev)
    {
        SpawnDxBurst(ev.X, ev.Y, 48, 1.0f, 0.45f, 0.08f, speed: 1.65f, scale: 0.022f, maxLife: 0.85f);
        foreach (var kc in ev.KnockedCells)
            SpawnDxBurst(kc.X, kc.Y, 6, 1.0f, 0.85f, 0.12f, speed: 0.85f, scale: 0.014f, maxLife: 0.55f);
        if (ev.HitCount > 0) TriggerBanner($"BOOM! ×{ev.HitCount}", Colors.Orange, 1.2, 0.032);
    }

    public void TriggerPlasmaBeamVfx(SnakePlasmaBeamEvent ev)
    {
        _plasmaBeams.Add((ev.FromX, ev.FromY, ev.ToX, ev.ToY, 0, 0.45));
        foreach (var sc in ev.SlicedCells)
            SpawnDxBurst(sc.X, sc.Y, 7, 0.0f, 0.96f, 1.0f, speed: 1.15f, scale: 0.015f, maxLife: 0.62f);
        _shake = Math.Max(_shake, 0.020);
    }

    public void TriggerTreasureRainVfx(SnakeTreasureRainEvent ev)
    {
        foreach (var p in ev.SpawnedCells)
            SpawnDxBurst(p.X, p.Y, 5, 1.0f, 0.90f, 0.25f, speed: 0.55f, scale: 0.013f, maxLife: 0.50f);
    }

    public void TriggerPreviewVfx(int tier)
    {
        SpawnDxBurst((int)(_lastCols * 0.5f), (int)(_lastRows * 0.5f), 20 + tier * 10, 0.0f, 0.95f, 1.0f, speed: 1.2f, scale: 0.018f, maxLife: 0.8f, rainbow: tier >= 3);
        TriggerBanner($"DX11 BLOOM ×{tier}", Colors.Cyan, 1.0, 0.018);
    }

    private void StartLoop()
    {
        if (_renderingHooked) return;
        _dxFailed = false;
        _lastFrameSec = _sw.Elapsed.TotalSeconds;
        _nextFrameSec = _lastFrameSec;
        _lastRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRenderFrame;
        _renderingHooked = true;
    }

    private void StopLoop()
    {
        if (!_renderingHooked) return;
        CompositionTarget.Rendering -= OnRenderFrame;
        _renderingHooked = false;
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            StopLoop();
            return;
        }
        if (e is RenderingEventArgs re)
        {
            if (re.RenderingTime == _lastRenderTime) return;
            _lastRenderTime = re.RenderingTime;
        }
        double now = _sw.Elapsed.TotalSeconds;
        if (TargetFps > 0)
        {
            double interval = 1.0 / TargetFps;
            if (now + 0.003 < _nextFrameSec) return;
            _nextFrameSec = (now - _nextFrameSec > interval) ? now + interval : _nextFrameSec + interval;
        }
        double dt = Math.Clamp(now - _lastFrameSec, 0.0, 0.05);
        _lastFrameSec = now;
        _animTime += dt;
        _fpsAccum++;
        _fpsTimer += dt;
        if (_fpsTimer >= 0.5)
        {
            _displayFps = (int)Math.Round(_fpsAccum / _fpsTimer);
            _fpsAccum = 0; _fpsTimer = 0;
        }
        _shake = Math.Max(0, _shake - dt * 0.09);
        if (_bannerLife > 0) _bannerLife = Math.Max(0, _bannerLife - dt);
        for (int i = _plasmaBeams.Count - 1; i >= 0; i--)
        {
            var b = _plasmaBeams[i];
            if (b.Life + dt >= b.MaxLife) _plasmaBeams.RemoveAt(i);
            else _plasmaBeams[i] = (b.X1, b.Y1, b.X2, b.Y2, b.Life + dt, b.MaxLife);
        }

        if (ActualWidth < 16 || ActualHeight < 16) return;
        // Native physical pixel resolution (sharp 1:1 on 125%/150%/200% high-DPI monitors!)
        var dpi = VisualTreeHelper.GetDpi(this);
        int pw = Math.Max(64, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
        int ph = Math.Max(64, (int)Math.Round(ActualHeight * dpi.DpiScaleY));

        if (!_dxReady && !_dxFailed)
        {
            if (!TryInitDx11(out string err))
            {
                _dxFailed = true;
                StopLoop();
                Dx11Unavailable?.Invoke(err);
                return;
            }
        }
        if (!_dxReady) return;

        if (pw != _rtW || ph != _rtH)
        {
            if (!RecreateRenderTargets(pw, ph, out string err))
            {
                _dxFailed = true;
                StopLoop();
                Dx11Unavailable?.Invoke(err);
                return;
            }
        }

        RenderDx11Frame(dt, pw, ph);
        InvalidateVisual();
    }

    private bool TryInitDx11(out string error)
    {
        error = string.Empty;
        try
        {
            int[] fls = [0xB000, 0xA100, 0xA000]; // 11_0, 10_1, 10_0
            fixed (int* pFl = fls)
            {
                int hr = NativeDx11.D3D11CreateDevice(0, NativeDx11.D3D_DRIVER_TYPE_HARDWARE, 0,
                    NativeDx11.D3D11_CREATE_DEVICE_BGRA_SUPPORT, pFl, (uint)fls.Length, NativeDx11.D3D11_SDK_VERSION,
                    out _dev, out _, out _ctx);
                if (hr < 0 || _dev == 0) { error = $"D3D11CreateDevice failed (0x{hr:X8})"; return false; }
            }

            // D3D9Ex for zero-copy WPF D3DImage interop
            int hr9 = NativeDx11.Direct3DCreate9Ex(NativeDx11.D3D_SDK_VERSION_9, out _d3d9ex);
            if (hr9 < 0 || _d3d9ex == 0) { error = $"Direct3DCreate9Ex failed (0x{hr9:X8})"; return false; }
            var pp = new NativeDx11.D3DPRESENT_PARAMETERS
            {
                BackBufferWidth = 1, BackBufferHeight = 1, BackBufferFormat = NativeDx11.D3DFMT_A8R8G8B8,
                BackBufferCount = 1, SwapEffect = NativeDx11.D3DSWAPEFFECT_DISCARD,
                hDeviceWindow = NativeDx11.GetDesktopWindow(), Windowed = 1
            };
            hr9 = NativeDx11.D3D9ExCreateDeviceEx(_d3d9ex, 0, NativeDx11.D3DDEVTYPE_HAL, pp.hDeviceWindow,
                NativeDx11.D3DCREATE_HARDWARE_VERTEXPROCESSING | NativeDx11.D3DCREATE_MULTITHREADED | NativeDx11.D3DCREATE_FPU_PRESERVE,
                &pp, 0, out _dev9ex);
            if (hr9 < 0 || _dev9ex == 0) { error = $"CreateDeviceEx failed (0x{hr9:X8})"; return false; }

            // Compile all HLSL SM5.0 shaders via built-in d3dcompiler_47.dll
            if (!CompileVS(SnakeDx11Shaders.FullscreenVS, out _fsVS, out _, out error)) return false;
            if (!CompilePS(SnakeDx11Shaders.BackgroundPS, out _bgPS, out error)) return false;
            if (!CompileVS(SnakeDx11Shaders.CubeVS, out _cubeVS, out nint cubeBlob, out error)) return false;
            if (!CompilePS(SnakeDx11Shaders.CubePS, out _cubePS, out error)) { NativeDx11.SafeRelease(ref cubeBlob); return false; }
            if (!CompilePS(SnakeDx11Shaders.WirePS, out _wirePS, out error)) { NativeDx11.SafeRelease(ref cubeBlob); return false; }
            if (!CompilePS(SnakeDx11Shaders.BloomBrightPS, out _brightPS, out error)) { NativeDx11.SafeRelease(ref cubeBlob); return false; }
            if (!CompilePS(SnakeDx11Shaders.BloomBlurPS, out _blurPS, out error)) { NativeDx11.SafeRelease(ref cubeBlob); return false; }
            if (!CompilePS(SnakeDx11Shaders.BloomCompositePS, out _compPS, out error)) { NativeDx11.SafeRelease(ref cubeBlob); return false; }

            // Build InputLayout for instanced 3D cubes
            byte[] sPos = Encoding.ASCII.GetBytes("POSITION\0");
            byte[] sNorm = Encoding.ASCII.GetBytes("NORMAL\0");
            byte[] sIPos = Encoding.ASCII.GetBytes("INST_POS_SCALE\0");
            byte[] sIRot = Encoding.ASCII.GetBytes("INST_ROT\0");
            byte[] sICol = Encoding.ASCII.GetBytes("INST_COLOR\0");
            fixed (byte* p0 = sPos, p1 = sNorm, p2 = sIPos, p3 = sIRot, p4 = sICol)
            {
                var elems = stackalloc NativeDx11.D3D11_INPUT_ELEMENT_DESC[5];
                elems[0] = new() { SemanticName = p0, Format = NativeDx11.DXGI_FORMAT_R32G32B32_FLOAT, InputSlot = 0, AlignedByteOffset = 0, InputSlotClass = NativeDx11.D3D11_INPUT_PER_VERTEX_DATA };
                elems[1] = new() { SemanticName = p1, Format = NativeDx11.DXGI_FORMAT_R32G32B32_FLOAT, InputSlot = 0, AlignedByteOffset = 12, InputSlotClass = NativeDx11.D3D11_INPUT_PER_VERTEX_DATA };
                elems[2] = new() { SemanticName = p2, Format = NativeDx11.DXGI_FORMAT_R32G32B32A32_FLOAT, InputSlot = 1, AlignedByteOffset = 0, InputSlotClass = NativeDx11.D3D11_INPUT_PER_INSTANCE_DATA, InstanceDataStepRate = 1 };
                elems[3] = new() { SemanticName = p3, Format = NativeDx11.DXGI_FORMAT_R32G32B32A32_FLOAT, InputSlot = 1, AlignedByteOffset = 16, InputSlotClass = NativeDx11.D3D11_INPUT_PER_INSTANCE_DATA, InstanceDataStepRate = 1 };
                elems[4] = new() { SemanticName = p4, Format = NativeDx11.DXGI_FORMAT_R32G32B32A32_FLOAT, InputSlot = 1, AlignedByteOffset = 32, InputSlotClass = NativeDx11.D3D11_INPUT_PER_INSTANCE_DATA, InstanceDataStepRate = 1 };
                int hrL = NativeDx11.CreateInputLayout(_dev, elems, 5, NativeDx11.BlobPtr(cubeBlob), NativeDx11.BlobSize(cubeBlob), out _cubeLayout);
                NativeDx11.SafeRelease(ref cubeBlob);
                if (hrL < 0) { error = $"CreateInputLayout failed (0x{hrL:X8})"; return false; }
            }

            CreateGeometryAndStates();
            _dxReady = true;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void CreateGeometryAndStates()
    {
        // Unit cube 36 vertices (6 faces × 2 tris) with outward normals
        CubeVert[] cubeVerts =
        [
            // Front (-Z)
            new() { X=-1,Y=-1,Z=-1, NZ=-1 }, new() { X=-1,Y= 1,Z=-1, NZ=-1 }, new() { X= 1,Y= 1,Z=-1, NZ=-1 },
            new() { X=-1,Y=-1,Z=-1, NZ=-1 }, new() { X= 1,Y= 1,Z=-1, NZ=-1 }, new() { X= 1,Y=-1,Z=-1, NZ=-1 },
            // Back (+Z)
            new() { X= 1,Y=-1,Z= 1, NZ= 1 }, new() { X= 1,Y= 1,Z= 1, NZ= 1 }, new() { X=-1,Y= 1,Z= 1, NZ= 1 },
            new() { X= 1,Y=-1,Z= 1, NZ= 1 }, new() { X=-1,Y= 1,Z= 1, NZ= 1 }, new() { X=-1,Y=-1,Z= 1, NZ= 1 },
            // Top (+Y)
            new() { X=-1,Y= 1,Z=-1, NY= 1 }, new() { X=-1,Y= 1,Z= 1, NY= 1 }, new() { X= 1,Y= 1,Z= 1, NY= 1 },
            new() { X=-1,Y= 1,Z=-1, NY= 1 }, new() { X= 1,Y= 1,Z= 1, NY= 1 }, new() { X= 1,Y= 1,Z=-1, NY= 1 },
            // Bottom (-Y)
            new() { X=-1,Y=-1,Z= 1, NY=-1 }, new() { X=-1,Y=-1,Z=-1, NY=-1 }, new() { X= 1,Y=-1,Z=-1, NY=-1 },
            new() { X=-1,Y=-1,Z= 1, NY=-1 }, new() { X= 1,Y=-1,Z=-1, NY=-1 }, new() { X= 1,Y=-1,Z= 1, NY=-1 },
            // Right (+X)
            new() { X= 1,Y=-1,Z=-1, NX= 1 }, new() { X= 1,Y= 1,Z=-1, NX= 1 }, new() { X= 1,Y= 1,Z= 1, NX= 1 },
            new() { X= 1,Y=-1,Z=-1, NX= 1 }, new() { X= 1,Y= 1,Z= 1, NX= 1 }, new() { X= 1,Y=-1,Z= 1, NX= 1 },
            // Left (-X)
            new() { X=-1,Y=-1,Z= 1, NX=-1 }, new() { X=-1,Y= 1,Z= 1, NX=-1 }, new() { X=-1,Y= 1,Z=-1, NX=-1 },
            new() { X=-1,Y=-1,Z= 1, NX=-1 }, new() { X=-1,Y= 1,Z=-1, NX=-1 }, new() { X=-1,Y=-1,Z=-1, NX=-1 }
        ];
        fixed (CubeVert* pV = cubeVerts)
        {
            var bd = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)(cubeVerts.Length * sizeof(CubeVert)), Usage = NativeDx11.D3D11_USAGE_DEFAULT, BindFlags = NativeDx11.D3D11_BIND_VERTEX_BUFFER };
            var sd = new NativeDx11.D3D11_SUBRESOURCE_DATA { pSysMem = pV };
            NativeDx11.CreateBuffer(_dev, &bd, &sd, out _cubeVB);
        }

        // Unit wireframe cube (12 edges = 24 vertices)
        CubeVert[] wireVerts =
        [
            new(){X=-1,Y=-1,Z=-1},new(){X=1,Y=-1,Z=-1}, new(){X=1,Y=-1,Z=-1},new(){X=1,Y=1,Z=-1},
            new(){X=1,Y=1,Z=-1},new(){X=-1,Y=1,Z=-1}, new(){X=-1,Y=1,Z=-1},new(){X=-1,Y=-1,Z=-1},
            new(){X=-1,Y=-1,Z=1},new(){X=1,Y=-1,Z=1}, new(){X=1,Y=-1,Z=1},new(){X=1,Y=1,Z=1},
            new(){X=1,Y=1,Z=1},new(){X=-1,Y=1,Z=1}, new(){X=-1,Y=1,Z=1},new(){X=-1,Y=-1,Z=1},
            new(){X=-1,Y=-1,Z=-1},new(){X=-1,Y=-1,Z=1}, new(){X=1,Y=-1,Z=-1},new(){X=1,Y=-1,Z=1},
            new(){X=1,Y=1,Z=-1},new(){X=1,Y=1,Z=1}, new(){X=-1,Y=1,Z=-1},new(){X=-1,Y=1,Z=1}
        ];
        fixed (CubeVert* pW = wireVerts)
        {
            var bd = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)(wireVerts.Length * sizeof(CubeVert)), Usage = NativeDx11.D3D11_USAGE_DEFAULT, BindFlags = NativeDx11.D3D11_BIND_VERTEX_BUFFER };
            var sd = new NativeDx11.D3D11_SUBRESOURCE_DATA { pSysMem = pW };
            NativeDx11.CreateBuffer(_dev, &bd, &sd, out _wireVB);
        }

        // Dynamic instance buffers
        var sbd = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)(MaxInstances * sizeof(CubeInstance)), Usage = NativeDx11.D3D11_USAGE_DYNAMIC, BindFlags = NativeDx11.D3D11_BIND_VERTEX_BUFFER, CPUAccessFlags = NativeDx11.D3D11_CPU_ACCESS_WRITE };
        NativeDx11.CreateBuffer(_dev, &sbd, null, out _solidInstVB);
        var wbd = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)(MaxWires * sizeof(CubeInstance)), Usage = NativeDx11.D3D11_USAGE_DYNAMIC, BindFlags = NativeDx11.D3D11_BIND_VERTEX_BUFFER, CPUAccessFlags = NativeDx11.D3D11_CPU_ACCESS_WRITE };
        NativeDx11.CreateBuffer(_dev, &wbd, null, out _wireInstVB);

        // Constant buffers
        var cbd = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)sizeof(SceneParams), Usage = NativeDx11.D3D11_USAGE_DYNAMIC, BindFlags = NativeDx11.D3D11_BIND_CONSTANT_BUFFER, CPUAccessFlags = NativeDx11.D3D11_CPU_ACCESS_WRITE };
        NativeDx11.CreateBuffer(_dev, &cbd, null, out _sceneCB);
        var bbd = new NativeDx11.D3D11_BUFFER_DESC { ByteWidth = (uint)sizeof(BlurParams), Usage = NativeDx11.D3D11_USAGE_DYNAMIC, BindFlags = NativeDx11.D3D11_BIND_CONSTANT_BUFFER, CPUAccessFlags = NativeDx11.D3D11_CPU_ACCESS_WRITE };
        NativeDx11.CreateBuffer(_dev, &bbd, null, out _blurCB);

        // Blend, Rasterizer & Sampler states
        var bAlpha = new NativeDx11.D3D11_BLEND_DESC
        {
            RT0 = new()
            {
                BlendEnable = 1, SrcBlend = NativeDx11.D3D11_BLEND_SRC_ALPHA, DestBlend = NativeDx11.D3D11_BLEND_INV_SRC_ALPHA, BlendOp = NativeDx11.D3D11_BLEND_OP_ADD,
                SrcBlendAlpha = NativeDx11.D3D11_BLEND_ONE, DestBlendAlpha = NativeDx11.D3D11_BLEND_INV_SRC_ALPHA, BlendOpAlpha = NativeDx11.D3D11_BLEND_OP_ADD, RenderTargetWriteMask = 0xF
            }
        };
        NativeDx11.CreateBlendState(_dev, &bAlpha, out _blendAlpha);
        var bOp = new NativeDx11.D3D11_BLEND_DESC { RT0 = new() { BlendEnable = 0, RenderTargetWriteMask = 0xF } };
        NativeDx11.CreateBlendState(_dev, &bOp, out _blendOpaque);

        var rsd = new NativeDx11.D3D11_RASTERIZER_DESC { FillMode = NativeDx11.D3D11_FILL_SOLID, CullMode = NativeDx11.D3D11_CULL_NONE, DepthClipEnable = 1 };
        NativeDx11.CreateRasterizerState(_dev, &rsd, out _rsNoCull);

        var sdLinear = new NativeDx11.D3D11_SAMPLER_DESC
        {
            Filter = NativeDx11.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = NativeDx11.D3D11_TEXTURE_ADDRESS_CLAMP, AddressV = NativeDx11.D3D11_TEXTURE_ADDRESS_CLAMP, AddressW = NativeDx11.D3D11_TEXTURE_ADDRESS_CLAMP,
            MaxLOD = float.MaxValue
        };
        NativeDx11.CreateSamplerState(_dev, &sdLinear, out _sampler);
        var qd = new NativeDx11.D3D11_QUERY_DESC { Query = NativeDx11.D3D11_QUERY_EVENT };
        NativeDx11.CreateQuery(_dev, &qd, out _gpuFence);
    }

    private bool RecreateRenderTargets(int w, int h, out string err)
    {
        err = string.Empty;
        ReleaseRenderTargets();
        _rtW = w; _rtH = h;

        // Shared BGRA output texture for WPF D3DImage
        var shDesc = new NativeDx11.D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = NativeDx11.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleCount = 1, Usage = NativeDx11.D3D11_USAGE_DEFAULT,
            BindFlags = NativeDx11.D3D11_BIND_RENDER_TARGET | NativeDx11.D3D11_BIND_SHADER_RESOURCE,
            MiscFlags = NativeDx11.D3D11_RESOURCE_MISC_SHARED
        };
        int hr = NativeDx11.CreateTexture2D(_dev, &shDesc, null, out _sharedTex);
        if (hr < 0) { err = $"Shared tex failed (0x{hr:X8})"; return false; }
        NativeDx11.CreateRTV(_dev, _sharedTex, 0, out _sharedRtv);
        hr = NativeDx11.QueryInterface(_sharedTex, NativeDx11.IID_IDXGIResource, out _sharedDxgi);
        if (hr < 0) { err = "IDXGIResource QI failed"; return false; }
        hr = NativeDx11.GetSharedHandle(_sharedDxgi, out _sharedHandle);
        if (hr < 0 || _sharedHandle == 0) { err = "GetSharedHandle failed"; return false; }

        hr = NativeDx11.D3D9CreateTexture(_dev9ex, (uint)w, (uint)h, 1, NativeDx11.D3DUSAGE_RENDERTARGET, NativeDx11.D3DFMT_A8R8G8B8, NativeDx11.D3DPOOL_DEFAULT, out _tex9, ref _sharedHandle);
        if (hr < 0) { err = $"D3D9 shared tex failed (0x{hr:X8})"; return false; }
        hr = NativeDx11.D3D9TextureGetSurfaceLevel(_tex9, 0, out _surf9);
        if (hr < 0) { err = "GetSurfaceLevel failed"; return false; }

        // HDR Scene + quarter-res silky Bloom ping-pong targets (4x faster GPU fillrate + wider glow!)
        CreateTarget(w, h, NativeDx11.DXGI_FORMAT_R16G16B16A16_FLOAT, out _hdrTex, out _hdrRtv, out _hdrSrv);
        int bw = Math.Max(32, w / 4), bh = Math.Max(32, h / 4);
        CreateTarget(bw, bh, NativeDx11.DXGI_FORMAT_R16G16B16A16_FLOAT, out _bloomTexA, out _bloomRtvA, out _bloomSrvA);
        CreateTarget(bw, bh, NativeDx11.DXGI_FORMAT_R16G16B16A16_FLOAT, out _bloomTexB, out _bloomRtvB, out _bloomSrvB);

        _d3dImage.Lock();
        _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _surf9);
        _d3dImage.Unlock();
        return true;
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

    private void RenderDx11Frame(double dt, int w, int h)
    {
        var snap = SnapshotProvider?.Invoke();
        int cols = snap?.Width ?? 80, rows = snap?.Height ?? 45;
        float aspect = Math.Max(0.5f, (float)w / h);
        _lastCols = cols; _lastRows = rows; _lastAspect = aspect;
        // Normalized NDC arena span (0.94 keeps snakes & treasures strictly inside glowing cyan frame!)
        float arenaSpanX = 0.94f, arenaSpanY = 0.88f;

        int nSolid = 0, nWire = 0;

        // 0. Active 3D GPU Burst Particles (eat, expire, ram, shatter, portal!)
        float fdt = (float)dt;
        for (int i = 0; i < MaxParticles && nSolid < MaxInstances; i++)
        {
            ref var pt = ref _particles[i];
            if (pt.MaxLife <= 0f || pt.Life >= pt.MaxLife) continue;
            pt.Life += fdt;
            if (pt.Life >= pt.MaxLife) continue;
            pt.X += pt.VX * fdt; pt.Y += pt.VY * fdt; pt.Z += pt.VZ * fdt;
            pt.VY -= 0.75f * fdt; // subtle gravity arc
            pt.VX *= MathF.Exp(-2.2f * fdt); pt.VZ *= MathF.Exp(-2.0f * fdt);
            pt.RX += pt.RSX * fdt; pt.RY += pt.RSY * fdt;
            float fade = 1f - pt.Life / pt.MaxLife;
            _solidInst[nSolid++] = new()
            {
                PX = pt.X, PY = pt.Y, PZ = pt.Z, Scale = pt.Scale * (0.35f + fade * 0.85f),
                RX = pt.RX, RY = pt.RY, Glow = 0.85f * fade,
                R = pt.R, G = pt.G, B = pt.B, A = fade * 0.95f
            };
        }

        // 1. Floating 3D background geometric shards
        for (int i = 0; i < _shards.Length && nSolid < MaxInstances; i++)
        {
            ref var sh = ref _shards[i];
            sh.X += sh.VX * (float)dt; sh.Y += sh.VY * (float)dt;
            if (sh.X < -1.8f) sh.X = 1.8f; if (sh.X > 1.8f) sh.X = -1.8f;
            if (sh.Y < -1.0f) sh.Y = 1.0f; if (sh.Y > 1.0f) sh.Y = -1.0f;
            sh.RX += sh.RSX * (float)dt; sh.RY += sh.RSY * (float)dt;
            _solidInst[nSolid++] = new() { PX = sh.X, PY = sh.Y, PZ = sh.Z, Scale = sh.Scale, RX = sh.RX, RY = sh.RY, RZ = sh.RZ, Glow = 0.0f, R = sh.R, G = sh.G, B = sh.B, A = 0.36f };
        }

        if (snap is not null)
        {
            float cellW = (arenaSpanX * 2f) / cols;
            float cellH = (arenaSpanY * 2f) / rows;
            float baseScale = Math.Min(cellW * aspect, cellH) * 0.46f;

            // Obstacles
            foreach (var o in snap.Obstacles)
            {
                if (nSolid >= MaxInstances) break;
                float wx = (-arenaSpanX + (o.X + 0.5f) * cellW) * aspect;
                float wy = arenaSpanY - (o.Y + 0.5f) * cellH;
                _solidInst[nSolid++] = new() { PX = wx, PY = wy, PZ = 0.05f, Scale = baseScale * 1.1f, Glow = 0.15f, R = 0.58f, G = 0.45f, B = 0.85f, A = 0.92f };
            }

            // Dual-layer rotating 3D treasures — bold juicy sizes matching Screenshot #1!
            foreach (var tr in snap.Treasures)
            {
                float wx = (-arenaSpanX + (tr.X + 0.5f) * cellW) * aspect;
                float wy = arenaSpanY - (tr.Y + 0.5f) * cellH;
                float szMul = tr.Scale >= 1.8f ? 3.10f : tr.Scale >= 1.3f ? 2.25f : 1.55f;
                bool expiring = tr.MaxSec > 0 && tr.RemainingSec <= 6.0;
                float pulse = expiring ? 0.80f + 0.28f * MathF.Abs(MathF.Sin((float)_animTime * 6.5f)) : 0.96f + 0.06f * MathF.Sin((float)_animTime * 2.2f + tr.Id);
                float t = (float)_animTime + tr.Id * 1.37f;

                var c = GetTreasureRgb(tr);
                if (nSolid < MaxInstances)
                    _solidInst[nSolid++] = new() { PX = wx, PY = wy, PZ = -0.04f, Scale = baseScale * szMul * 0.56f * pulse, RX = -t * 1.1f, RY = t * 1.45f, Glow = 0.25f, R = c[0], G = c[1], B = c[2], A = 0.92f };
                if (nWire < MaxWires)
                    _wireInst[nWire++] = new() { PX = wx, PY = wy, PZ = -0.04f, Scale = baseScale * szMul * 0.98f * pulse, RX = t * 0.65f, RY = t * 0.92f, Glow = 0.35f, R = c[0], G = c[1], B = c[2], A = 0.94f };
            }

            // Tapered white-hot -> vivid -> deep gradient 3D cube snakes!
            long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var s in snap.Snakes)
            {
                if (!s.IsAlive || s.Body.Length == 0) continue;
                if (s.InvincibleSec > 0 && (((int)(_animTime * 14.0)) & 1) == 1) continue;

                var head = s.Body[0];
                double rawT = SnakeEngine.ComputeInterpolatedProgress(s, snap.SnapshotTimestamp, nowTs);
                double shownT = rawT;
                if (_monoInterp.TryGetValue(s.Id, out var prev) && prev.Head.X == head.X && prev.Head.Y == head.Y)
                    shownT = Math.Max(prev.ShownT, rawT);
                _monoInterp[s.Id] = (head, shownT);

                int thIdx = s.OverdriveSec > 0 ? 4 : Math.Clamp(s.ColorTheme, 0, ThemeCols.Length - 1);
                var th = ThemeCols[thIdx];
                int len = s.Body.Length;

                for (int i = len - 1; i >= 0 && nSolid < MaxInstances; i--)
                {
                    float u = len > 1 ? i / (float)(len - 1) : 0f;
                    float taper = 1.62f - u * 0.82f; // Bold head -> slender tail matching Screenshot #1!
                    var curr = s.Body[i];
                    double ix = curr.X, iy = curr.Y;
                    if (s.PrevBody is not null && i < s.PrevBody.Length)
                    {
                        var pr = s.PrevBody[i];
                        if (Math.Abs(curr.X - pr.X) <= 1.5 && Math.Abs(curr.Y - pr.Y) <= 1.5)
                        { ix = pr.X + (curr.X - pr.X) * shownT; iy = pr.Y + (curr.Y - pr.Y) * shownT; }
                    }
                    double whip = s.StunSec > 0 ? Math.Sin(s.WhipPhase - i * 0.55) * 0.35 * (s.StunSec / 0.6) : 0;
                    float wx = (-arenaSpanX + ((float)(ix + s.VisualOffsetX + whip) + 0.5f) * cellW) * aspect;
                    float wy = arenaSpanY - ((float)(iy + s.VisualOffsetY) + 0.5f) * cellH;

                    float r, g, b;
                    if (u < 0.35f)
                    {
                        float k = u / 0.35f;
                        r = th.HeadHot[0] * 0.60f + th.Mid[0] * 0.40f + (th.Mid[0] - (th.HeadHot[0] * 0.60f + th.Mid[0] * 0.40f)) * k;
                        g = th.HeadHot[1] * 0.60f + th.Mid[1] * 0.40f + (th.Mid[1] - (th.HeadHot[1] * 0.60f + th.Mid[1] * 0.40f)) * k;
                        b = th.HeadHot[2] * 0.60f + th.Mid[2] * 0.40f + (th.Mid[2] - (th.HeadHot[2] * 0.60f + th.Mid[2] * 0.40f)) * k;
                    }
                    else
                    {
                        float k = (u - 0.35f) / 0.65f;
                        r = th.Mid[0] + (th.TailDeep[0] - th.Mid[0]) * k;
                        g = th.Mid[1] + (th.TailDeep[1] - th.Mid[1]) * k;
                        b = th.Mid[2] + (th.TailDeep[2] - th.Mid[2]) * k;
                    }
                    float alpha = 0.96f - u * 0.24f;
                    float glow = i == 0 ? 0.32f : 0.08f;
                    _solidInst[nSolid++] = new() { PX = wx, PY = wy, PZ = -0.02f + u * 0.04f, Scale = baseScale * taper, RX = 0.05f, RY = -0.08f, Glow = glow, R = r, G = g, B = b, A = alpha };
                }

                // Glowing bow cage if Kinetic Ram active!
                if (s.RamSec > 0 && nWire < MaxWires)
                {
                    float wx = (-arenaSpanX + ((float)(head.X + s.VisualOffsetX) + 0.5f) * cellW) * aspect;
                    float wy = arenaSpanY - ((float)(head.Y + s.VisualOffsetY) + 0.5f) * cellH;
                    _wireInst[nWire++] = new() { PX = wx, PY = wy, PZ = -0.05f, Scale = baseScale * 2.2f, RX = (float)_animTime * 2f, RY = (float)_animTime * 2.4f, Glow = 1.5f, R = 1.0f, G = 0.45f, B = 0.12f, A = 1.0f };
                }
            }
        }

        // Upload CB & instances
        if (NativeDx11.Map(_ctx, _sceneCB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mCb) >= 0)
        {
            *(SceneParams*)mCb.pData = new SceneParams { Width = w, Height = h, Time = (float)_animTime, Shake = (float)_shake, Cols = cols, Rows = rows, Aspect = aspect };
            NativeDx11.Unmap(_ctx, _sceneCB, 0);
        }
        if (nSolid > 0 && NativeDx11.Map(_ctx, _solidInstVB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mS) >= 0)
        {
            fixed (CubeInstance* pSrc = _solidInst) Buffer.MemoryCopy(pSrc, mS.pData, (long)MaxInstances * sizeof(CubeInstance), (long)nSolid * sizeof(CubeInstance));
            NativeDx11.Unmap(_ctx, _solidInstVB, 0);
        }
        if (nWire > 0 && NativeDx11.Map(_ctx, _wireInstVB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var mW) >= 0)
        {
            fixed (CubeInstance* pSrc = _wireInst) Buffer.MemoryCopy(pSrc, mW.pData, (long)MaxWires * sizeof(CubeInstance), (long)nWire * sizeof(CubeInstance));
            NativeDx11.Unmap(_ctx, _wireInstVB, 0);
        }

        // --- PASS 1: Procedural HDR background ---
        var vpFull = new NativeDx11.D3D11_VIEWPORT { Width = w, Height = h, MaxDepth = 1f };
        NativeDx11.OMSetRT(_ctx, _hdrRtv);
        NativeDx11.RSSetViewport(_ctx, &vpFull);
        NativeDx11.RSSetState(_ctx, _rsNoCull);
        NativeDx11.OMSetBlend(_ctx, _blendOpaque);
        NativeDx11.ClearRTV(_ctx, _hdrRtv, 0.01f, 0.015f, 0.045f, 1f);
        NativeDx11.IASetTopology(_ctx, NativeDx11.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        NativeDx11.VSSetShader(_ctx, _fsVS);
        NativeDx11.PSSetShader(_ctx, _bgPS);
        NativeDx11.PSSetCB(_ctx, 0, _sceneCB);
        NativeDx11.Draw(_ctx, 3, 0);

        // --- PASS 2 & 3: Instanced 3D Cubes + Wireframe Cages ---
        NativeDx11.OMSetBlend(_ctx, _blendAlpha);
        NativeDx11.IASetInputLayout(_ctx, _cubeLayout);
        NativeDx11.VSSetShader(_ctx, _cubeVS);
        NativeDx11.VSSetCB(_ctx, 0, _sceneCB);
        if (nSolid > 0)
        {
            nint* vbs = stackalloc nint[2] { _cubeVB, _solidInstVB };
            uint* strides = stackalloc uint[2] { (uint)sizeof(CubeVert), (uint)sizeof(CubeInstance) };
            uint* offsets = stackalloc uint[2] { 0, 0 };
            NativeDx11.IASetVBs(_ctx, 0, 2, vbs, strides, offsets);
            NativeDx11.PSSetShader(_ctx, _cubePS);
            NativeDx11.DrawInstanced(_ctx, 36, (uint)nSolid, 0, 0);
        }
        if (nWire > 0)
        {
            NativeDx11.IASetTopology(_ctx, NativeDx11.D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
            nint* vbs = stackalloc nint[2] { _wireVB, _wireInstVB };
            uint* strides = stackalloc uint[2] { (uint)sizeof(CubeVert), (uint)sizeof(CubeInstance) };
            uint* offsets = stackalloc uint[2] { 0, 0 };
            NativeDx11.IASetVBs(_ctx, 0, 2, vbs, strides, offsets);
            NativeDx11.PSSetShader(_ctx, _wirePS);
            NativeDx11.DrawInstanced(_ctx, 24, (uint)nWire, 0, 0);
        }

        // --- PASS 4: Real 2-Pass Quarter-Res Gaussian HDR Bloom (fast & wide luminous glow!) ---
        int bw = Math.Max(32, w / 4), bh = Math.Max(32, h / 4);
        var vpHalf = new NativeDx11.D3D11_VIEWPORT { Width = bw, Height = bh, MaxDepth = 1f };
        nint* nulls = stackalloc nint[2] { 0, 0 };
        NativeDx11.OMSetBlend(_ctx, _blendOpaque);
        NativeDx11.IASetTopology(_ctx, NativeDx11.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        NativeDx11.VSSetShader(_ctx, _fsVS);
        NativeDx11.PSSetSampler(_ctx, 0, _sampler);

        // Bright-pass: HDR -> A
        NativeDx11.PSSetSRVs(_ctx, 0, 2, nulls);
        NativeDx11.OMSetRT(_ctx, _bloomRtvA);
        NativeDx11.RSSetViewport(_ctx, &vpHalf);
        NativeDx11.PSSetSRV(_ctx, 0, _hdrSrv);
        NativeDx11.PSSetShader(_ctx, _brightPS);
        NativeDx11.Draw(_ctx, 3, 0);

        // Horizontal Blur: A -> B
        NativeDx11.PSSetSRVs(_ctx, 0, 2, nulls);
        WriteBlurCB(1f / bw, 0f);
        NativeDx11.OMSetRT(_ctx, _bloomRtvB);
        NativeDx11.PSSetSRV(_ctx, 0, _bloomSrvA);
        NativeDx11.PSSetCB(_ctx, 0, _blurCB);
        NativeDx11.PSSetShader(_ctx, _blurPS);
        NativeDx11.Draw(_ctx, 3, 0);

        // Vertical Blur: B -> A
        NativeDx11.PSSetSRVs(_ctx, 0, 2, nulls);
        WriteBlurCB(0f, 1f / bh);
        NativeDx11.OMSetRT(_ctx, _bloomRtvA);
        NativeDx11.PSSetSRV(_ctx, 0, _bloomSrvB);
        NativeDx11.Draw(_ctx, 3, 0);

        // Composite Scene + Bloom -> Shared WPF D3DImage Output
        NativeDx11.PSSetSRVs(_ctx, 0, 2, nulls);
        NativeDx11.OMSetRT(_ctx, _sharedRtv);
        NativeDx11.RSSetViewport(_ctx, &vpFull);
        nint* srvs = stackalloc nint[2] { _hdrSrv, _bloomSrvA };
        NativeDx11.PSSetSRVs(_ctx, 0, 2, srvs);
        NativeDx11.PSSetShader(_ctx, _compPS);
        NativeDx11.Draw(_ctx, 3, 0);

        NativeDx11.PSSetSRVs(_ctx, 0, 2, nulls);
        NativeDx11.Flush(_ctx);

        // Non-blocking D3DImage update -> true CPU/GPU parallel pipeline for max FPS!
        if (_d3dImage.IsFrontBufferAvailable)
        {
            _d3dImage.Lock();
            _d3dImage.AddDirtyRect(new Int32Rect(0, 0, _rtW, _rtH));
            _d3dImage.Unlock();
        }
    }

    private void WriteBlurCB(float dx, float dy)
    {
        if (NativeDx11.Map(_ctx, _blurCB, 0, NativeDx11.D3D11_MAP_WRITE_DISCARD, 0, out var m) >= 0)
        {
            *(BlurParams*)m.pData = new BlurParams { DX = dx, DY = dy };
            NativeDx11.Unmap(_ctx, _blurCB, 0);
        }
    }

    private float[] GetKindRgb(SnakeTreasureKind kind, int seedId) => kind switch
    {
        SnakeTreasureKind.GoldenStar => [1.0f, 0.84f, 0.12f],
        SnakeTreasureKind.PrismGem => [0.2f + 0.8f * MathF.Abs(MathF.Sin((float)_animTime * 0.4f)), 0.85f, 1.0f],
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

    private float[] GetTreasureRgb(SnakeTreasure tr) => GetKindRgb(tr.Kind, tr.Id);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        if (_dxReady && _d3dImage.IsFrontBufferAvailable)
            dc.DrawImage(_d3dImage, new Rect(0, 0, ActualWidth, ActualHeight));
        else
            dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(0, 0, ActualWidth, ActualHeight));

        // Crisp Screenshot-#1 gameplay overlays mapped cleanly from NDC -> DIPs!
        var snap = SnapshotProvider?.Invoke();
        if (snap is not null)
        {
            double aw = ActualWidth, ah = ActualHeight;
            double leftPx = aw * (0.5 - 0.94 * 0.5), topPx = ah * (0.5 - 0.88 * 0.5);
            double spanW = aw * 0.94, spanH = ah * 0.88;
            double cellPx = Math.Min(spanW / snap.Width, spanH / snap.Height);

            double GridX(double gx) => leftPx + (gx + 0.5) * (spanW / snap.Width);
            double GridY(double gy) => topPx + (gy + 0.5) * (spanH / snap.Height);

            // Soft outer neon arena frame (frozen pen!)
            dc.DrawRectangle(null, FrameBorderPen, new Rect(leftPx, topPx, spanW, spanH));

            // Dynamic Warp Portals + 3s telegraph preview (frozen brushes/pens!)
            foreach (var p in snap.Portals)
            {
                bool cy = p.ColorTheme == 0;
                var pFill = cy ? PortalCyanFill : PortalMagFill;
                var pPen = cy ? PortalCyanPen : PortalMagPen;
                bool reloc = p.RemainingSec <= 3.0;
                double pr = Math.Max(11, cellPx * 1.65) * (reloc ? (0.72 + 0.28 * Math.Abs(Math.Sin(_animTime * 9.0))) : 1.0);
                var pA = new WpfPoint(GridX(p.A.X), GridY(p.A.Y));
                var pB = new WpfPoint(GridX(p.B.X), GridY(p.B.Y));
                dc.DrawEllipse(pFill, pPen, pA, pr, pr);
                dc.DrawEllipse(null, WhiteDashPen, pA, pr * 0.65, pr * 0.65);
                dc.DrawEllipse(pFill, pPen, pB, pr, pr);
                dc.DrawEllipse(null, WhiteDashPen, pB, pr * 0.65, pr * 0.65);
                if (p.NextA.HasValue && p.NextB.HasValue)
                {
                    double nr = Math.Max(9, cellPx * (1.1 + 0.35 * Math.Abs(Math.Sin(_animTime * 6.0))));
                    dc.DrawEllipse(null, NextPortalPen, new WpfPoint(GridX(p.NextA.Value.X), GridY(p.NextA.Value.Y)), nr, nr);
                    dc.DrawEllipse(null, NextPortalPen, new WpfPoint(GridX(p.NextB.Value.X), GridY(p.NextB.Value.Y)), nr, nr);
                }
            }

            // Active Plasma Beam laser streaks (frozen pens!)
            foreach (var b in _plasmaBeams)
            {
                var p1b = new WpfPoint(GridX(b.X1), GridY(b.Y1));
                var p2b = new WpfPoint(GridX(b.X2), GridY(b.Y2));
                dc.DrawLine(BeamOuterPen, p1b, p2b);
                dc.DrawLine(BeamCorePen, p1b, p2b);
            }

            // Soft halo + pre-baked BitmapSource icon glyphs (ZERO FormattedText per frame!)
            foreach (var tr in snap.Treasures)
            {
                var halo = tr.Kind == SnakeTreasureKind.EnergyOrb
                    ? OrbHaloBrushes[Math.Abs(tr.Id) & 3]
                    : (SpecialHaloBrushes.TryGetValue(tr.Kind, out var sb) ? sb : OrbHaloBrushes[0]);
                double hr = Math.Max(12, cellPx * (tr.Scale >= 1.8f ? 2.8 : tr.Scale >= 1.3f ? 2.0 : 1.4));
                double tx = GridX(tr.X), ty = GridY(tr.Y);
                dc.DrawEllipse(halo, null, new WpfPoint(tx, ty), hr, hr);
                if (tr.Kind != SnakeTreasureKind.EnergyOrb && IconGlyphs.TryGetValue(tr.Kind, out var glyph))
                {
                    double gSz = Math.Max(14, hr * 0.85);
                    dc.DrawImage(glyph, new Rect(tx - gSz * 0.5, ty - gSz * 0.5, gSz, gSz));
                }
            }

            // Snake eyes, Magnet ring, Shield halo & Kinetic Ram bow (frozen pens!)
            foreach (var s in snap.Snakes)
            {
                if (!s.IsAlive || s.Body.Length == 0) continue;
                var head = s.Body[0];
                double ix = head.X, iy = head.Y;
                if (s.PrevBody is not null && s.PrevBody.Length > 0 && _monoInterp.TryGetValue(s.Id, out var st))
                {
                    var pr = s.PrevBody[0];
                    if (Math.Abs(head.X - pr.X) <= 1.5 && Math.Abs(head.Y - pr.Y) <= 1.5)
                    { ix = pr.X + (head.X - pr.X) * st.ShownT; iy = pr.Y + (head.Y - pr.Y) * st.ShownT; }
                }
                double hx = GridX(ix + s.VisualOffsetX), hy = GridY(iy + s.VisualOffsetY);
                var (dx, dy) = SnakeEngine.DirDelta(s.Direction);
                if (s.MagnetSec > 0) dc.DrawEllipse(MagFill, MagPen, new WpfPoint(hx, hy), cellPx * 6.5, cellPx * 6.5);
                if (s.ShieldSec > 0 || s.InvincibleSec > 0) dc.DrawEllipse(ShieldFill, ShieldPen, new WpfPoint(hx, hy), cellPx * 1.65, cellPx * 1.65);
                if (s.RamSec > 0)
                {
                    dc.PushTransform(new TranslateTransform(hx, hy));
                    dc.PushTransform(new RotateTransform(Math.Atan2(dy, dx) * 180.0 / Math.PI));
                    double br = cellPx * 1.5;
                    dc.DrawLine(RamPen, new WpfPoint(br * 0.9, 0), new WpfPoint(-br * 0.3, -br * 0.9));
                    dc.DrawLine(RamPen, new WpfPoint(br * 0.9, 0), new WpfPoint(-br * 0.3, br * 0.9));
                    dc.Pop(); dc.Pop();
                }
                double eOff = Math.Max(2.5, cellPx * 0.34), eR = Math.Max(1.7, cellPx * 0.18);
                dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new WpfPoint(hx + dx * eOff - dy * eOff * 0.65, hy + dy * eOff + dx * eOff * 0.65), eR, eR);
                dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new WpfPoint(hx + dx * eOff + dy * eOff * 0.65, hy + dy * eOff - dx * eOff * 0.65), eR, eR);
            }

            if (ShowAiHint && AiHintDir.HasValue)
            {
                var p1h = snap.Snakes.FirstOrDefault(s => s.Id == 1 && s.IsAlive);
                if (p1h is not null && p1h.Body.Length > 0)
                {
                    var (dx, dy) = SnakeEngine.DirDelta(AiHintDir.Value);
                    double hx = GridX(p1h.Body[0].X), hy = GridY(p1h.Body[0].Y);
                    dc.DrawLine(HintPen, new WpfPoint(hx, hy), new WpfPoint(hx + dx * cellPx * 4.5, hy + dy * cellPx * 4.5));
                }
            }
        }

        // Cached FPS & HUD pill badge (rebuilds FormattedText ONLY when values actually change!)
        int curScore = snap?.PlayerScore ?? 0, curLen = snap?.PlayerLength ?? 0, curAlive = snap?.AliveCount ?? 0;
        var p1Cur = snap?.Snakes.FirstOrDefault(s => s.Id == 1);
        int curLives = p1Cur?.Lives ?? 0;
        if (_cachedFpsFt is null || _lastHudFps != _displayFps)
        {
            _lastHudFps = _displayFps;
            var fpsBrush = _displayFps >= 55 ? FpsGreenBrush : _displayFps >= 35 ? FpsYellowBrush : FpsRedBrush;
            _cachedFpsFt = new FormattedText($"FPS {_displayFps}", System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _hudTf, 13, fpsBrush, 1.0);
        }
        if (_cachedHudFt is null || _lastHudScore != curScore || _lastHudLen != curLen || _lastHudAlive != curAlive || _lastHudLives != curLives)
        {
            _lastHudScore = curScore; _lastHudLen = curLen; _lastHudAlive = curAlive; _lastHudLives = curLives;
            string infoText = snap is null
                ? $"{LeftTitle} [DX11 · {_rtW}×{_rtH}]"
                : $"{LeftTitle} [DX11 · {_rtW}×{_rtH}]  ·  {snap.Width}×{snap.Height}  ·  {(p1Cur is { MaxLives: > 1 } ? new string('♥', Math.Max(0, p1Cur.Lives)) + new string('♡', Math.Max(0, p1Cur.MaxLives - p1Cur.Lives)) + "  ·  " : "")}SCORE {curScore:N0}  ·  LEN {curLen}  ·  ALIVE {curAlive}";
            _cachedHudFt = new FormattedText(infoText, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _hudTf, 12.5, System.Windows.Media.Brushes.White, 1.0);
        }
        double pillW = _cachedFpsFt.Width + _cachedHudFt.Width + 32;
        dc.DrawRoundedRectangle(PillFill, PillBorderPen, new Rect(12, 10, pillW, 26), 6, 6);
        dc.DrawText(_cachedFpsFt, new WpfPoint(22, 14.5));
        dc.DrawText(_cachedHudFt, new WpfPoint(22 + _cachedFpsFt.Width + 12, 15));

        if (_bannerLife > 0 && !string.IsNullOrEmpty(_bannerText))
        {
            if (_cachedBannerFt is null || _lastBannerStr != _bannerText)
            {
                _lastBannerStr = _bannerText;
                _cachedBannerFt = new FormattedText(_bannerText, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _hudTf, 30, FreezeBrush(_bannerCol), 1.0);
            }
            dc.DrawText(_cachedBannerFt, new WpfPoint((ActualWidth - _cachedBannerFt.Width) * 0.5, ActualHeight * 0.16));
        }

        if (!string.IsNullOrEmpty(LeftStatusOverlay))
        {
            if (_cachedOverlayFt is null || _lastOverlayStr != LeftStatusOverlay)
            {
                _lastOverlayStr = LeftStatusOverlay;
                _cachedOverlayFt = new FormattedText(LeftStatusOverlay, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, _hudTf, 36, System.Windows.Media.Brushes.Cyan, 1.0);
            }
            dc.DrawText(_cachedOverlayFt, new WpfPoint((ActualWidth - _cachedOverlayFt.Width) * 0.5, (ActualHeight - _cachedOverlayFt.Height) * 0.5));
        }
    }

    private bool CompileVS(string hlsl, out nint vs, out nint blob, out string err)
    {
        vs = 0; blob = 0; err = string.Empty;
        if (!CompileHlsl(hlsl, "vs_5_0", out blob, out err)) return false;
        int hr = NativeDx11.CreateVertexShader(_dev, NativeDx11.BlobPtr(blob), NativeDx11.BlobSize(blob), out vs);
        if (hr < 0) { err = $"CreateVS failed (0x{hr:X8})"; NativeDx11.SafeRelease(ref blob); return false; }
        return true;
    }

    private bool CompilePS(string hlsl, out nint ps, out string err)
    {
        ps = 0; err = string.Empty;
        if (!CompileHlsl(hlsl, "ps_5_0", out nint blob, out err)) return false;
        int hr = NativeDx11.CreatePixelShader(_dev, NativeDx11.BlobPtr(blob), NativeDx11.BlobSize(blob), out ps);
        NativeDx11.SafeRelease(ref blob);
        if (hr < 0) { err = $"CreatePS failed (0x{hr:X8})"; return false; }
        return true;
    }

    private static bool CompileHlsl(string src, string target, out nint blob, out string err)
    {
        blob = 0; err = string.Empty;
        byte[] srcBytes = Encoding.ASCII.GetBytes(src);
        byte[] entry = Encoding.ASCII.GetBytes("main\0");
        byte[] tgt = Encoding.ASCII.GetBytes(target + "\0");
        fixed (byte* pS = srcBytes, pE = entry, pT = tgt)
        {
            int hr = NativeDx11.D3DCompile(pS, (nuint)srcBytes.Length, null, 0, 0, pE, pT, 0, 0, out blob, out nint errBlob);
            if (hr < 0)
            {
                if (errBlob != 0)
                {
                    err = Marshal.PtrToStringAnsi(NativeDx11.BlobPtr(errBlob)) ?? $"HLSL error 0x{hr:X8}";
                    NativeDx11.SafeRelease(ref errBlob);
                }
                else err = $"D3DCompile {target} failed (0x{hr:X8})";
                return false;
            }
            NativeDx11.SafeRelease(ref errBlob);
            return true;
        }
    }

    private void ReleaseRenderTargets()
    {
        NativeDx11.SafeRelease(ref _hdrSrv); NativeDx11.SafeRelease(ref _hdrRtv); NativeDx11.SafeRelease(ref _hdrTex);
        NativeDx11.SafeRelease(ref _bloomSrvA); NativeDx11.SafeRelease(ref _bloomRtvA); NativeDx11.SafeRelease(ref _bloomTexA);
        NativeDx11.SafeRelease(ref _bloomSrvB); NativeDx11.SafeRelease(ref _bloomRtvB); NativeDx11.SafeRelease(ref _bloomTexB);
        NativeDx11.SafeRelease(ref _surf9); NativeDx11.SafeRelease(ref _tex9);
        NativeDx11.SafeRelease(ref _sharedDxgi); NativeDx11.SafeRelease(ref _sharedRtv); NativeDx11.SafeRelease(ref _sharedTex);
        _sharedHandle = 0;
    }

    public void Dispose()
    {
        StopLoop();
        ReleaseRenderTargets();
        NativeDx11.SafeRelease(ref _gpuFence); NativeDx11.SafeRelease(ref _sampler); NativeDx11.SafeRelease(ref _rsNoCull);
        NativeDx11.SafeRelease(ref _blendOpaque); NativeDx11.SafeRelease(ref _blendAlpha);
        NativeDx11.SafeRelease(ref _blurCB); NativeDx11.SafeRelease(ref _sceneCB);
        NativeDx11.SafeRelease(ref _wireInstVB); NativeDx11.SafeRelease(ref _solidInstVB);
        NativeDx11.SafeRelease(ref _wireVB); NativeDx11.SafeRelease(ref _cubeVB); NativeDx11.SafeRelease(ref _cubeLayout);
        NativeDx11.SafeRelease(ref _compPS); NativeDx11.SafeRelease(ref _blurPS); NativeDx11.SafeRelease(ref _brightPS);
        NativeDx11.SafeRelease(ref _wirePS); NativeDx11.SafeRelease(ref _cubePS); NativeDx11.SafeRelease(ref _cubeVS);
        NativeDx11.SafeRelease(ref _bgPS); NativeDx11.SafeRelease(ref _fsVS);
        NativeDx11.SafeRelease(ref _dev9ex); NativeDx11.SafeRelease(ref _d3d9ex);
        NativeDx11.SafeRelease(ref _ctx); NativeDx11.SafeRelease(ref _dev);
        _dxReady = false;
    }
}
