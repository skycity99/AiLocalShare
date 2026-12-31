using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfBrush = System.Windows.Media.Brush;

namespace AiLocalShare.App.Views;

/// <summary>
/// Option-A ultra-smooth Zero-GC WPF 2D Aetherium Snake stage (solid 60fps!):
/// - Monotonic interpolation (fixes backwards jitter at 1.2x+ speed!)
/// - Zero PushOpacity offscreen layers (glass alpha pre-baked into sprites!)
/// - Cached frozen backdrop BitmapSource (perspective grid + lasers + bottom fog = 1 draw call!)
/// - Pre-cached icon glyph sprites (zero FormattedText DirectWrite cost per frame!)
/// - Pre-frozen brushes, pens, and shard geometries
/// </summary>
public sealed class SnakeNeonCanvas : NeonStageBase
{
    private struct NebulaDot { public double Nx, Ny, Size; public int PaletteIdx; }
    private struct FloatingShard { public double Nx, Ny, Size, SpeedX, SpeedY, Rot, RotSpd; public int ColorIdx; public bool IsTri; }
    private struct DigestivePulse { public int SnakeId; public double Progress; public WpfColor Color; }
    private readonly record struct Vec3(double X, double Y, double Z);
    private readonly List<DigestivePulse> _digestPulses = new(16);

    private static readonly (WpfColor HeadHot, WpfColor Bright, WpfColor Mid, WpfColor TailDeep, WpfColor Side)[] SnakeThemes =
    [
        (WpfColor.FromRgb(235, 254, 255), WpfColor.FromRgb(75, 238, 255), WpfColor.FromRgb(0, 178, 255), WpfColor.FromRgb(18, 72, 215), WpfColor.FromRgb(0, 118, 175)),
        (WpfColor.FromRgb(255, 238, 245), WpfColor.FromRgb(255, 118, 152), WpfColor.FromRgb(255, 36, 128), WpfColor.FromRgb(178, 16, 68), WpfColor.FromRgb(145, 16, 72)),
        (WpfColor.FromRgb(232, 255, 238), WpfColor.FromRgb(95, 255, 148), WpfColor.FromRgb(22, 228, 112), WpfColor.FromRgb(8, 138, 118), WpfColor.FromRgb(12, 132, 72)),
        (WpfColor.FromRgb(235, 242, 255), WpfColor.FromRgb(118, 168, 255), WpfColor.FromRgb(56, 108, 255), WpfColor.FromRgb(28, 42, 185), WpfColor.FromRgb(26, 52, 155)),
        (WpfColor.FromRgb(255, 250, 222), WpfColor.FromRgb(255, 224, 82), WpfColor.FromRgb(255, 152, 24), WpfColor.FromRgb(218, 62, 12), WpfColor.FromRgb(175, 78, 10)),
        (WpfColor.FromRgb(248, 232, 255), WpfColor.FromRgb(224, 132, 255), WpfColor.FromRgb(178, 52, 255), WpfColor.FromRgb(108, 18, 182), WpfColor.FromRgb(92, 16, 148))
    ];

    private static readonly WpfColor[] FixedOrbPalette =
    [
        WpfColor.FromRgb(0, 234, 255),
        WpfColor.FromRgb(255, 68, 168),
        WpfColor.FromRgb(64, 255, 138),
        WpfColor.FromRgb(255, 204, 48)
    ];

    private static readonly Vec3[] CubeVerts =
    [
        new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
        new(-1, -1,  1), new(1, -1,  1), new(1, 1,  1), new(-1, 1,  1)
    ];
    private static readonly (int A, int B)[] CubeEdges =
    [
        (0,1),(1,2),(2,3),(3,0),
        (4,5),(5,6),(6,7),(7,4),
        (0,4),(1,5),(2,6),(3,7)
    ];
    private static readonly int[][] CubeFaces =
    [
        [0,1,2,3], [4,5,6,7], [0,1,5,4], [2,3,7,6], [0,3,7,4], [1,2,6,5]
    ];

    private const int SpriteTiers = 4;
    private static readonly Dictionary<int, BitmapSource[]> CubeSpriteTiers = [];
    private static readonly Dictionary<SnakeTreasureKind, BitmapSource> IconGlyphCache = [];
    private static readonly WpfBrush[] NebulaBrushes = new WpfBrush[6];
    private static readonly WpfBrush[] ShardBrushes = new WpfBrush[6];
    private static readonly WpfBrush[] OrbHaloBrushes = new WpfBrush[4];
    private static readonly WpfBrush[] OrbFaceBrushes = new WpfBrush[4];
    private static readonly WpfPen[] OrbCagePens = new WpfPen[4];
    private static readonly Dictionary<SnakeTreasureKind, (WpfBrush Halo, WpfBrush Face0, WpfBrush Face1, WpfBrush Face2, WpfPen Cage, WpfPen CageLg)> SpecialBrushes = [];
    private static readonly StreamGeometry UnitTriGeo;
    private static readonly WpfPen WhiteThinPen;
    private static readonly WpfPen RamOuterPen;
    private static readonly WpfPen RamGlowPen;
    private static readonly WpfPen RamCorePen;
    private static readonly WpfBrush RamArmorFill;
    private static readonly WpfPen RamArmorPen;
    private static readonly WpfPen FrostSpikePen;
    private static readonly WpfBrush FrostRingFill;
    private static readonly WpfPen FrostRingPen;
    private static readonly WpfPen ShieldHexPen;
    private static readonly WpfBrush ShieldHexFill;
    private static readonly WpfPen MagnetPen;
    private static readonly WpfBrush MagnetFill;
    private static readonly WpfBrush ShieldFill;
    private static readonly WpfPen ShieldPen;
    private static readonly WpfBrush InvincFill;
    private static readonly WpfPen InvincPen;
    private static readonly WpfPen HintLinePen;
    private static readonly WpfBrush HintDotBrush;
    private static readonly WpfPen ExpiryPen;
    private static readonly WpfBrush ObstacleFill;
    private static readonly WpfPen ObstaclePen;
    private static readonly WpfBrush TitleBrush;
    private static readonly WpfPen CyanBorderPen;
    private static readonly WpfPen CyanGlow1Pen;
    private static readonly WpfPen CyanGlow2Pen;
    private static readonly WpfBrush PortalCyanFill;
    private static readonly WpfPen PortalCyanPen;
    private static readonly WpfBrush PortalMagFill;
    private static readonly WpfPen PortalMagPen;
    private static readonly WpfPen PortalDashPen;
    private static readonly WpfBrush PrismHaloBrush;
    private static readonly WpfBrush PrismFaceBrush;
    private static readonly WpfPen PrismCagePen;

    static SnakeNeonCanvas()
    {
        WhiteThinPen = FreezePen(WpfColor.FromArgb(220, 255, 255, 255), 1.1);
        RamOuterPen = FreezePen(WpfColor.FromRgb(255, 118, 28), 3.6);
        RamGlowPen = FreezePen(WpfColor.FromArgb(145, 255, 72, 18), 7.2);
        RamCorePen = FreezePen(WpfColor.FromRgb(255, 250, 210), 1.8);
        RamArmorFill = FreezeBrush(WpfColor.FromArgb(110, 255, 110, 24));
        RamArmorPen = FreezePen(WpfColor.FromArgb(225, 255, 224, 102), 1.4);
        FrostSpikePen = FreezePen(WpfColor.FromArgb(215, 200, 248, 255), 1.5);
        FrostRingFill = FreezeBrush(WpfColor.FromArgb(30, 175, 242, 255));
        FrostRingPen = FreezePen(WpfColor.FromArgb(185, 205, 250, 255), 1.4);
        ShieldHexPen = FreezePen(WpfColor.FromArgb(230, 130, 225, 255), 1.8);
        ShieldHexFill = FreezeBrush(WpfColor.FromArgb(46, 95, 205, 255));
        MagnetFill = FreezeBrush(WpfColor.FromArgb(24, 0, 240, 255));
        MagnetPen = new WpfPen(FreezeBrush(WpfColor.FromArgb(165, 0, 244, 255)), 1.6) { DashStyle = DashStyles.Dash };
        MagnetPen.Freeze();
        ShieldFill = FreezeBrush(WpfColor.FromArgb(52, 95, 190, 255));
        ShieldPen = FreezePen(Colors.White, 2.0);
        InvincFill = FreezeBrush(WpfColor.FromArgb(26, 95, 190, 255));
        InvincPen = FreezePen(WpfColor.FromArgb(195, 255, 255, 255), 1.4);
        HintLinePen = FreezePen(WpfColor.FromArgb(230, 255, 238, 48), 3.0);
        HintDotBrush = FreezeBrush(WpfColor.FromArgb(245, 255, 238, 48));
        ExpiryPen = new WpfPen(FreezeBrush(WpfColor.FromArgb(215, 255, 240, 120)), 1.9) { DashStyle = DashStyles.Dash };
        ExpiryPen.Freeze();
        ObstacleFill = FreezeBrush(WpfColor.FromRgb(125, 118, 155));
        ObstaclePen = FreezePen(WpfColor.FromRgb(225, 115, 255), 1.0);
        TitleBrush = FreezeBrush(WpfColor.FromArgb(245, 225, 250, 255));
        CyanBorderPen = FreezePen(WpfColor.FromArgb(245, 195, 252, 255), 1.8);
        CyanGlow1Pen = FreezePen(WpfColor.FromArgb(118, 0, 232, 255), 3.5);
        CyanGlow2Pen = FreezePen(WpfColor.FromArgb(48, 0, 232, 255), 2.5);
        PortalCyanFill = FreezeBrush(WpfColor.FromArgb(48, 0, 255, 255));
        PortalCyanPen = FreezePen(Colors.Cyan, 2.4);
        PortalMagFill = FreezeBrush(WpfColor.FromArgb(48, 255, 0, 255));
        PortalMagPen = FreezePen(Colors.Magenta, 2.4);
        PortalDashPen = new WpfPen(FreezeBrush(Colors.White), 1.4) { DashStyle = DashStyles.Dash };
        PortalDashPen.Freeze();
        PrismHaloBrush = FreezeBrush(WpfColor.FromArgb(62, 0, 245, 255));
        PrismFaceBrush = FreezeBrush(WpfColor.FromArgb(228, 110, 245, 255));
        PrismCagePen = FreezePen(WpfColor.FromArgb(230, 255, 95, 245), 2.2);

        UnitTriGeo = new StreamGeometry();
        using (var ctx = UnitTriGeo.Open())
        {
            ctx.BeginFigure(new WpfPoint(0, -0.6), true, true);
            ctx.LineTo(new WpfPoint(0.52, 0.45), true, false);
            ctx.LineTo(new WpfPoint(-0.52, 0.45), true, false);
        }
        UnitTriGeo.Freeze();

        WpfColor[] nebCols =
        [
            WpfColor.FromArgb(120, 0, 238, 255),
            WpfColor.FromArgb(100, 0, 185, 225),
            WpfColor.FromArgb(125, 255, 78, 38),
            WpfColor.FromArgb(105, 255, 42, 138),
            WpfColor.FromArgb(90, 168, 82, 255),
            WpfColor.FromArgb(115, 255, 196, 48)
        ];
        for (int i = 0; i < nebCols.Length; i++) NebulaBrushes[i] = FreezeBrush(nebCols[i]);

        WpfColor[] shardCols =
        [
            WpfColor.FromArgb(128, 255, 58, 92),
            WpfColor.FromArgb(124, 255, 138, 28),
            WpfColor.FromArgb(128, 165, 52, 255),
            WpfColor.FromArgb(124, 0, 212, 255),
            WpfColor.FromArgb(128, 52, 118, 255),
            WpfColor.FromArgb(124, 255, 58, 178)
        ];
        for (int i = 0; i < shardCols.Length; i++) ShardBrushes[i] = FreezeBrush(shardCols[i]);

        for (int i = 0; i < FixedOrbPalette.Length; i++)
        {
            var c = FixedOrbPalette[i];
            OrbHaloBrushes[i] = FreezeBrush(WpfColor.FromArgb(42, c.R, c.G, c.B));
            OrbFaceBrushes[i] = FreezeBrush(WpfColor.FromArgb(138, c.R, c.G, c.B));
            OrbCagePens[i] = FreezePen(WpfColor.FromArgb(178, c.R, c.G, c.B), 1.4);
        }

        (SnakeTreasureKind Kind, WpfColor Col)[] specials =
        [
            (SnakeTreasureKind.GoldenStar, Colors.Gold),
            (SnakeTreasureKind.Magnet, WpfColor.FromRgb(0, 244, 255)),
            (SnakeTreasureKind.TailScissors, WpfColor.FromRgb(255, 88, 188)),
            (SnakeTreasureKind.Overdrive, WpfColor.FromRgb(255, 152, 24)),
            (SnakeTreasureKind.PhaseShield, WpfColor.FromRgb(82, 178, 255)),
            (SnakeTreasureKind.FrostClock, WpfColor.FromRgb(185, 248, 255)),
            (SnakeTreasureKind.BumperRam, WpfColor.FromRgb(255, 82, 28)),
            (SnakeTreasureKind.ShockBomb, WpfColor.FromRgb(255, 118, 24)),
            (SnakeTreasureKind.TreasureRain, WpfColor.FromRgb(255, 232, 62)),
            (SnakeTreasureKind.PlasmaBeam, WpfColor.FromRgb(0, 245, 255)),
            (SnakeTreasureKind.ExtraLife, WpfColor.FromRgb(255, 68, 128))
        ];
        foreach (var (kind, c) in specials)
        {
            SpecialBrushes[kind] = (
                FreezeBrush(WpfColor.FromArgb(48, c.R, c.G, c.B)),
                FreezeBrush(WpfColor.FromArgb(118, (byte)(c.R * 0.72), (byte)(c.G * 0.72), (byte)(c.B * 0.72))),
                FreezeBrush(WpfColor.FromArgb(145, (byte)(c.R * 0.90), (byte)(c.G * 0.90), (byte)(c.B * 0.90))),
                FreezeBrush(WpfColor.FromArgb(172, (byte)Math.Min(255, c.R + 48), (byte)Math.Min(255, c.G + 48), (byte)Math.Min(255, c.B + 48))),
                FreezePen(WpfColor.FromArgb(188, c.R, c.G, c.B), 1.5),
                FreezePen(WpfColor.FromArgb(212, c.R, c.G, c.B), 1.95)
            );
        }
    }

    private readonly NebulaDot[] _nebula = new NebulaDot[210];
    private readonly FloatingShard[] _shards = new FloatingShard[46];
    private readonly WpfPoint[] _projOuter = new WpfPoint[8];
    private readonly WpfPoint[] _projInner = new WpfPoint[8];
    private readonly double[] _innerZ = new double[8];
    private readonly int[] _faceOrder = [0, 1, 2, 3, 4, 5];
    private readonly double[] _faceDepth = new double[6];
    private readonly Dictionary<int, (GridPt Head, double ShownT)> _monoInterp = [];

    private readonly List<(double X1, double Y1, double X2, double Y2, double Life, double MaxLife, WpfColor Col)> _plasmaBeams = [];
    private BitmapSource? _backdropCache;
    private int _cacheW, _cacheH, _cacheCols, _cacheRows;
    private double _animTime, _fpsTimer;
    private int _fpsAccum, _displayFps;
    private Rect _arenaRect;
    private double _cellSize;

    private WpfPoint? _lastMousePos;
    private bool _pointerSteeringActive;

    public Func<SnakeSnapshot?>? SnapshotProvider { get; set; }
    public SnakeDir? AiHintDir { get; set; }
    public int LocalSnakeId { get; set; } = 1;
    public event Action<double>? PointerHeadingChanged;

    public void SuspendPointerSteering() => _pointerSteeringActive = false;

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        if (_lastMousePos.HasValue)
        {
            double mdx = pos.X - _lastMousePos.Value.X, mdy = pos.Y - _lastMousePos.Value.Y;
            if (mdx * mdx + mdy * mdy >= 4.0) _pointerSteeringActive = true;
        }
        else
        {
            _pointerSteeringActive = true;
        }
        _lastMousePos = pos;
        EmitPointerHeadingFrom(pos);
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _lastMousePos = null;
        _pointerSteeringActive = false;
    }

    private void EmitPointerHeadingFrom(WpfPoint pos)
    {
        if (!_pointerSteeringActive || _arenaRect.Width <= 1 || _cellSize <= 0.1 || PointerHeadingChanged is null) return;
        var snap = SnapshotProvider?.Invoke();
        var me = snap?.Snakes.FirstOrDefault(x => x.Id == LocalSnakeId && x.IsAlive && x.IsFreeAngle);
        if (me is null) return;
        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        double floatT = SnakeEngine.ComputeFloatInterpT(me, snap!.SnapshotTimestamp, nowTs);
        var (ihx, ihy) = GetInterpolatedCell(me, 0, me.MoveProgress, floatT);
        double hx = _arenaRect.Left + (ihx + 0.5) * _cellSize;
        double hy = _arenaRect.Top + (ihy + 0.5) * _cellSize;
        double vx = pos.X - hx, vy = pos.Y - hy;
        if (vx * vx + vy * vy >= 64.0) // 8px deadzone around head
            PointerHeadingChanged.Invoke(Math.Atan2(vy, vx));
    }

    public SnakeNeonCanvas()
    {
        ShowOpponent = false;
        EnsureCubeSprites();
        EnsureIconGlyphs();
        InitBackdrop();
    }

    private static WpfBrush FreezeBrush(WpfColor c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static WpfPen FreezePen(WpfColor c, double t) { var p = new WpfPen(FreezeBrush(c), t); p.Freeze(); return p; }

    private void InitBackdrop()
    {
        for (int i = 0; i < _nebula.Length; i++)
        {
            double nx = Rng.NextDouble();
            bool leftSide = nx < 0.52;
            int pal = leftSide ? (i % 2 == 0 ? 0 : 1) : (i % 3 == 0 ? 2 : i % 3 == 1 ? 3 : 5);
            if (Rng.NextDouble() < 0.14) pal = 4;
            _nebula[i] = new NebulaDot
            {
                Nx = nx,
                Ny = Math.Clamp(0.18 + (Rng.NextDouble() + Rng.NextDouble()) * 0.36, 0.04, 0.96),
                Size = 0.8 + Rng.NextDouble() * 1.9,
                PaletteIdx = pal
            };
        }
        for (int i = 0; i < _shards.Length; i++)
        {
            _shards[i] = new FloatingShard
            {
                Nx = Rng.NextDouble(),
                Ny = Rng.NextDouble(),
                Size = 5.0 + Rng.NextDouble() * 10.5,
                SpeedX = (Rng.NextDouble() - 0.5) * 0.011,
                SpeedY = (Rng.NextDouble() - 0.5) * 0.009,
                Rot = Rng.NextDouble() * 360.0,
                RotSpd = (Rng.NextDouble() - 0.5) * 26.0,
                ColorIdx = i % ShardBrushes.Length,
                IsTri = i % 3 == 0
            };
        }
    }

    private static void EnsureIconGlyphs()
    {
        if (IconGlyphCache.Count > 0) return;
        (SnakeTreasureKind Kind, string Text)[] icons =
        [
            (SnakeTreasureKind.GoldenStar, "★"),
            (SnakeTreasureKind.PrismGem, "◆"),
            (SnakeTreasureKind.Magnet, "U"),
            (SnakeTreasureKind.TailScissors, "✂"),
            (SnakeTreasureKind.Overdrive, "⚡"),
            (SnakeTreasureKind.PhaseShield, "⛨"),
            (SnakeTreasureKind.BumperRam, "💥"),
            (SnakeTreasureKind.FrostClock, "❄"),
            (SnakeTreasureKind.ShockBomb, "💣"),
            (SnakeTreasureKind.TreasureRain, "✨"),
            (SnakeTreasureKind.PlasmaBeam, "🔫"),
            (SnakeTreasureKind.ExtraLife, "♥")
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
            var bmp = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            IconGlyphCache[kind] = bmp;
        }
    }

    private static void EnsureCubeSprites()
    {
        if (CubeSpriteTiers.Count > 0) return;
        const int sz = 48;
        const double pad = 8;
        const double core = sz - pad * 2;
        const double d = 4.6;

        for (int t = 0; t < SnakeThemes.Length; t++)
        {
            var th = SnakeThemes[t];
            var tiers = new BitmapSource[SpriteTiers];
            for (int tier = 0; tier < SpriteTiers; tier++)
            {
                double frac = tier / (double)(SpriteTiers - 1);
                var faceStart = LerpColor(th.HeadHot, th.Mid, Math.Min(1, frac * 1.15));
                var faceEnd = LerpColor(th.Bright, th.TailDeep, frac);
                var topCol = LerpColor(th.HeadHot, th.Bright, frac * 0.85);
                var sideCol = LerpColor(th.Bright, th.Side, Math.Min(1, 0.35 + frac * 0.65));
                var borderCol = LerpColor(Colors.White, th.Bright, frac * 0.55);
                // Glass alpha baked DIRECTLY into sprite -> ZERO PushOpacity layers needed!
                byte haloAlpha = (byte)(150 - frac * 90);
                byte bodyAlpha = (byte)(248 - frac * 68);

                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var aura = new RadialGradientBrush { GradientOrigin = new WpfPoint(0.5, 0.5), Center = new WpfPoint(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                    var hc = tier == 0 ? th.HeadHot : th.Bright;
                    aura.GradientStops.Add(new GradientStop(WpfColor.FromArgb(haloAlpha, hc.R, hc.G, hc.B), 0.0));
                    aura.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, hc.R, hc.G, hc.B), 1.0));
                    dc.DrawEllipse(aura, null, new WpfPoint(sz * 0.5, sz * 0.5), 24, 24);

                    var topGeo = new StreamGeometry();
                    using (var ctx = topGeo.Open())
                    {
                        ctx.BeginFigure(new WpfPoint(pad, pad), true, true);
                        ctx.LineTo(new WpfPoint(pad + d, pad - d), true, false);
                        ctx.LineTo(new WpfPoint(pad + core + d, pad - d), true, false);
                        ctx.LineTo(new WpfPoint(pad + core, pad), true, false);
                    }
                    dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb(bodyAlpha, topCol.R, topCol.G, topCol.B)),
                        new WpfPen(new SolidColorBrush(WpfColor.FromArgb(190, borderCol.R, borderCol.G, borderCol.B)), 0.8), topGeo);

                    var sideGeo = new StreamGeometry();
                    using (var ctx = sideGeo.Open())
                    {
                        ctx.BeginFigure(new WpfPoint(pad + core, pad), true, true);
                        ctx.LineTo(new WpfPoint(pad + core + d, pad - d), true, false);
                        ctx.LineTo(new WpfPoint(pad + core + d, pad + core - d), true, false);
                        ctx.LineTo(new WpfPoint(pad + core, pad + core), true, false);
                    }
                    dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb(bodyAlpha, sideCol.R, sideCol.G, sideCol.B)),
                        new WpfPen(new SolidColorBrush(WpfColor.FromArgb(150, borderCol.R, borderCol.G, borderCol.B)), 0.7), sideGeo);

                    var faceGrad = new LinearGradientBrush(
                        WpfColor.FromArgb(bodyAlpha, faceStart.R, faceStart.G, faceStart.B),
                        WpfColor.FromArgb(bodyAlpha, faceEnd.R, faceEnd.G, faceEnd.B),
                        new WpfPoint(0, 0), new WpfPoint(1, 1));
                    dc.DrawRoundedRectangle(faceGrad,
                        new WpfPen(new SolidColorBrush(WpfColor.FromArgb(tier == 0 ? (byte)255 : (byte)215, borderCol.R, borderCol.G, borderCol.B)), tier == 0 ? 1.5 : 1.1),
                        new Rect(pad, pad, core, core), 2.5, 2.5);

                    dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(tier == 0 ? (byte)108 : (byte)58, 255, 255, 255)),
                        new WpfPen(new SolidColorBrush(WpfColor.FromArgb(160, borderCol.R, borderCol.G, borderCol.B)), 0.75),
                        new Rect(pad + 4, pad + 4, core - 8, core - 8), 1.5, 1.5);
                }
                var bmp = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(dv);
                bmp.Freeze();
                tiers[tier] = bmp;
            }
            CubeSpriteTiers[t] = tiers;
        }
    }

    private void EnsureBackdropCache(int bw, int bh, int cols, int rows)
    {
        if (_backdropCache is not null && _cacheW == bw && _cacheH == bh && _cacheCols == cols && _cacheRows == rows)
            return;
        if (bw < 16 || bh < 16) return;
        _cacheW = bw; _cacheH = bh; _cacheCols = cols; _cacheRows = rows;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(FreezeBrush(WpfColor.FromArgb(235, 3, 5, 16)), null, new Rect(0, 0, bw, bh));

            // 3D perspective converging floor & ceiling neon grids
            double vx = bw * 0.5, vy = bh * 0.48;
            var gridTeal = FreezePen(WpfColor.FromArgb(52, 0, 224, 198), 0.9);
            var gridWarm = FreezePen(WpfColor.FromArgb(62, 255, 108, 32), 1.0);
            for (int i = 0; i <= 18; i++)
            {
                double bx = bw * (i / 18.0);
                var pen = (i % 2 == 0) ? gridTeal : gridWarm;
                dc.DrawLine(pen, new WpfPoint(bx, 0), new WpfPoint(vx + (bx - vx) * 0.25, vy - bh * 0.20));
                dc.DrawLine(pen, new WpfPoint(bx, bh), new WpfPoint(vx + (bx - vx) * 0.25, vy + bh * 0.22));
            }
            for (int r = 1; r <= 4; r++)
            {
                double d = Math.Pow(r / 4.0, 1.55);
                double ty = bh * 0.28 * (1 - d);
                double by = bh - bh * 0.26 * (1 - d);
                dc.DrawLine(gridTeal, new WpfPoint(0, ty), new WpfPoint(bw, ty));
                dc.DrawLine(gridWarm, new WpfPoint(0, by), new WpfPoint(bw, by));
            }

            // Sparse major gridlines
            var majPen = FreezePen(WpfColor.FromArgb(28, 0, 220, 255), 0.75);
            double cs = bw / (double)cols;
            for (int x = 5; x < cols; x += 5) dc.DrawLine(majPen, new WpfPoint(x * cs, 0), new WpfPoint(x * cs, bh));
            for (int y = 5; y < rows; y += 5) dc.DrawLine(majPen, new WpfPoint(0, y * cs), new WpfPoint(bw, y * cs));

            // Bottom fiery ember horizon fog
            var fog = new LinearGradientBrush(WpfColor.FromArgb(0, 255, 42, 118), WpfColor.FromArgb(190, 255, 42, 152), new WpfPoint(0, 0), new WpfPoint(0, 1));
            fog.GradientStops.Add(new GradientStop(WpfColor.FromArgb(95, 255, 108, 28), 0.55));
            dc.DrawRectangle(fog, null, new Rect(0, bh - 28, bw, 28));

            // Baked dual-tone stardust cloud!
            for (int i = 0; i < _nebula.Length; i++)
            {
                var nd = _nebula[i];
                dc.DrawEllipse(NebulaBrushes[nd.PaletteIdx], null, new WpfPoint(nd.Nx * bw, nd.Ny * bh), nd.Size, nd.Size);
            }
        }
        var bmp = new RenderTargetBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        _backdropCache = bmp;
    }

    private static WpfColor LerpColor(WpfColor a, WpfColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return WpfColor.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    public void TriggerEatVfx(SnakeEatEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        double cx = _arenaRect.Left + (ev.X + 0.5) * _cellSize, cy = _arenaRect.Top + (ev.Y + 0.5) * _cellSize;
        var col = ev.Kind switch
        {
            SnakeTreasureKind.GoldenStar => Colors.Gold,
            SnakeTreasureKind.PrismGem => Colors.Cyan,
            SnakeTreasureKind.Magnet => WpfColor.FromRgb(0, 240, 255),
            SnakeTreasureKind.Overdrive => WpfColor.FromRgb(255, 145, 24),
            SnakeTreasureKind.TailScissors => WpfColor.FromRgb(255, 95, 185),
            SnakeTreasureKind.PhaseShield => WpfColor.FromRgb(105, 180, 255),
            SnakeTreasureKind.FrostClock => WpfColor.FromRgb(175, 245, 255),
            SnakeTreasureKind.BumperRam => WpfColor.FromRgb(255, 88, 32),
            SnakeTreasureKind.ShockBomb => WpfColor.FromRgb(255, 118, 24),
            SnakeTreasureKind.TreasureRain => WpfColor.FromRgb(255, 232, 62),
            SnakeTreasureKind.PlasmaBeam => WpfColor.FromRgb(0, 245, 255),
            SnakeTreasureKind.ExtraLife => WpfColor.FromRgb(255, 68, 128),
            _ => SnakeThemes[Math.Clamp(ev.ColorTheme, 0, SnakeThemes.Length - 1)].Bright
        };
        if (_digestPulses.Count < 16)
            _digestPulses.Add(new DigestivePulse { SnakeId = ev.SnakeId, Progress = 0.0, Color = col });
        if (ev.SnakeId == LocalSnakeId)
            BoostFever(ev.Kind == SnakeTreasureKind.EnergyOrb ? 0.09 : 0.25);
        if (ev.Kind == SnakeTreasureKind.PrismGem)
        {
            SpawnImplosionParticles(cx, cy, 20, Colors.Cyan, _cellSize * 6);
            SpawnCoolParticleBurst(cx, cy, 5, Colors.Cyan, Colors.Magenta, _arenaRect.Bottom, includeVortex: true);
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 6, EndRadius = Math.Max(_arenaRect.Width, _arenaRect.Height) * 0.65, Life = 0, MaxLife = 0.72, Thickness = 4.5, Color = Colors.Cyan, Diamond = true });
            AddScreenImpact(true, 10, 1.3, 0.45, 8, 2.5, rainbow: true);
            TriggerBanner(true, $"PRISM +{ev.ScoreGained}", Colors.Cyan, 32, 4);
        }
        else if (ev.Kind == SnakeTreasureKind.GoldenStar)
        {
            SpawnCoolParticleBurst(cx, cy, 3, Colors.Gold, Colors.Magenta, _arenaRect.Bottom, includeVortex: true);
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 4, EndRadius = _cellSize * 8, Life = 0, MaxLife = 0.45, Thickness = 3.0, Color = Colors.Gold });
            AddScreenImpact(true, 4.5, 0.45, 0.16, 0, 0.8);
            TriggerBanner(true, $"STAR +{ev.ScoreGained}", Colors.Gold, 22, 2);
        }
        else if (ev.Kind != SnakeTreasureKind.EnergyOrb)
        {
            SpawnCoolParticleBurst(cx, cy, 2, col, Colors.White, _arenaRect.Bottom, includeVortex: true);
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 4, EndRadius = _cellSize * 6.5, Life = 0, MaxLife = 0.40, Thickness = 2.6, Color = col });
            string lbl = ev.Kind switch { SnakeTreasureKind.Magnet => "🧲 MAGNET!", SnakeTreasureKind.TailScissors => "✂ SNIP!", SnakeTreasureKind.Overdrive => "⚡ OVERDRIVE!", SnakeTreasureKind.PhaseShield => "🛡 SHIELD!", SnakeTreasureKind.BumperRam => "💥 RAM READY!", SnakeTreasureKind.ShockBomb => "💣 SHOCKWAVE!", SnakeTreasureKind.TreasureRain => "✨ TREASURE RAIN!", SnakeTreasureKind.PlasmaBeam => "🔫 PLASMA BEAM!", SnakeTreasureKind.ExtraLife => "♥ LIFE +1!", _ => "❄ FROST!" };
            TriggerBanner(true, lbl, col, 20, 2);
        }
        else
        {
            SpawnRadialSparks(cx, cy, 6, col, 48, 170, kind: 8);
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 3, EndRadius = _cellSize * 3.0, Life = 0, MaxLife = 0.28, Thickness = 1.9, Color = col });
        }
    }

    public void TriggerTreasureExpiredVfx(SnakeTreasure tr)
    {
        if (_arenaRect.Width <= 1) return;
        double cx = _arenaRect.Left + (tr.X + 0.5) * _cellSize, cy = _arenaRect.Top + (tr.Y + 0.5) * _cellSize;
        var col = FixedOrbPalette[Math.Abs(tr.Id) & 3];
        SpawnRadialSparks(cx, cy, 10, col, 30, 125, kind: 7);
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 4, EndRadius = _cellSize * 3.6, Life = 0, MaxLife = 0.34, Thickness = 1.8, Color = col });
    }

    public void TriggerLifeLostVfx(SnakeLifeLostEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        var col = SnakeThemes[Math.Clamp(ev.ColorTheme, 0, SnakeThemes.Length - 1)].Bright;
        for (int i = 0; i < ev.ShatteredBody.Length; i += 2)
        {
            var pt = ev.ShatteredBody[i];
            SpawnRadialSparks(_arenaRect.Left + (pt.X + 0.5) * _cellSize, _arenaRect.Top + (pt.Y + 0.5) * _cellSize, 3, col, 65, 210, kind: 9);
        }
        if (ev.ShatteredBody.Length > 0)
        {
            var h = ev.ShatteredBody[0];
            Rings.Add(new ShockwaveRing { Cx = _arenaRect.Left + (h.X + 0.5) * _cellSize, Cy = _arenaRect.Top + (h.Y + 0.5) * _cellSize, StartRadius = 6, EndRadius = _cellSize * 9, Life = 0, MaxLife = 0.55, Thickness = 3.8, Color = Colors.OrangeRed, Diamond = true });
        }
        AddScreenImpact(true, 10, 0.9, 0.35, 6, 1.4, rainbow: false);
        TriggerBanner(true, $"LIFE -1   {new string('♥', Math.Max(0, ev.RemainingLives))}{new string('♡', Math.Max(0, ev.MaxLives - ev.RemainingLives))}", Colors.OrangeRed, 28, 3);
    }

    public void TriggerKillVfx(SnakeKillEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        var col = SnakeThemes[Math.Clamp(ev.ColorTheme, 0, SnakeThemes.Length - 1)].Bright;
        for (int i = 0; i < ev.ShatteredBody.Length; i += 2)
            SpawnRadialSparks(_arenaRect.Left + (ev.ShatteredBody[i].X + 0.5) * _cellSize, _arenaRect.Top + (ev.ShatteredBody[i].Y + 0.5) * _cellSize, 3, col, 70, 240, kind: 9);
        if (ev.ShatteredBody.Length > 0)
            SpawnCoolParticleBurst(_arenaRect.Left + (ev.ShatteredBody[0].X + 0.5) * _cellSize, _arenaRect.Top + (ev.ShatteredBody[0].Y + 0.5) * _cellSize, 4, col, Colors.White, _arenaRect.Bottom);
        AddScreenImpact(true, 11, 1.0, 0.35, 7, 1.6, rainbow: ev.SnakeId == 1);
    }

    public void TriggerRamImpactVfx(SnakeRamImpactEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        double cx = _arenaRect.Left + (ev.X + 0.5) * _cellSize, cy = _arenaRect.Top + (ev.Y + 0.5) * _cellSize;
        double fs = Math.Clamp(ev.Power / 24.0, 0.8, 2.2);
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 4, EndRadius = _cellSize * 5.8 * fs, Life = 0, MaxLife = 0.42, Thickness = 4.2, Color = Colors.OrangeRed });
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 8, EndRadius = _cellSize * 8.2 * fs, Life = -0.05, MaxLife = 0.52, Thickness = 2.8, Color = Colors.Gold, Diamond = true });
        Starbursts.Add(new StarburstGlint { Cx = cx, Cy = cy, MaxRadius = _cellSize * 3.2 * fs, Life = 0, MaxLife = 0.45, Rot = 0, Color = Colors.White, Points = 8 });
        SpawnCoolParticleBurst(cx, cy, (int)Math.Clamp(2 + fs, 2, 5), WpfColor.FromRgb(255, 118, 24), Colors.White, _arenaRect.Bottom, includeVortex: false);
        if (ev.KnockedCells is { Length: > 0 })
            foreach (var kc in ev.KnockedCells)
                SpawnRadialSparks(_arenaRect.Left + (kc.X + 0.5) * _cellSize, _arenaRect.Top + (kc.Y + 0.5) * _cellSize, 5, Colors.Gold, 90, 260, kind: 9);
        AddScreenImpact(true, 6.5 * fs, 0.65 * fs, 0.25, fs >= 1.2 ? 6.5 : 0, 1.0);
        TriggerBanner(true, ev.SegmentsKnockedOff > 0 ? $"SMASH! -{ev.SegmentsKnockedOff} · +{ev.ScoreBonus}" : $"SMASH! +{ev.ScoreBonus}", Colors.Orange, Math.Min(34, 20 + fs * 5.5), 3);
    }

    public void TriggerPortalVfx(SnakePortalEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        double x1 = _arenaRect.Left + (ev.From.X + 0.5) * _cellSize, y1 = _arenaRect.Top + (ev.From.Y + 0.5) * _cellSize;
        double x2 = _arenaRect.Left + (ev.To.X + 0.5) * _cellSize, y2 = _arenaRect.Top + (ev.To.Y + 0.5) * _cellSize;
        Rings.Add(new ShockwaveRing { Cx = x1, Cy = y1, StartRadius = 4, EndRadius = _cellSize * 4.5, Life = 0, MaxLife = 0.36, Thickness = 2.6, Color = Colors.Cyan });
        Rings.Add(new ShockwaveRing { Cx = x2, Cy = y2, StartRadius = 4, EndRadius = _cellSize * 5.2, Life = 0, MaxLife = 0.42, Thickness = 3.0, Color = Colors.Magenta });
        SpawnRadialSparks(x2, y2, 12, Colors.Cyan, 80, 220, kind: 7);
    }

    public void TriggerPortalMovedVfx(SnakePortalMovedEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        var col = ev.ColorTheme == 0 ? Colors.Cyan : Colors.Magenta;
        foreach (var o in new[] { ev.OldA, ev.OldB })
            SpawnRadialSparks(_arenaRect.Left + (o.X + 0.5) * _cellSize, _arenaRect.Top + (o.Y + 0.5) * _cellSize, 10, col, 40, 140, kind: 7);
        foreach (var n in new[] { ev.NewA, ev.NewB })
        {
            double nx = _arenaRect.Left + (n.X + 0.5) * _cellSize, ny = _arenaRect.Top + (n.Y + 0.5) * _cellSize;
            Rings.Add(new ShockwaveRing { Cx = nx, Cy = ny, StartRadius = 4, EndRadius = _cellSize * 5.0, Life = 0, MaxLife = 0.42, Thickness = 2.6, Color = col });
            SpawnRadialSparks(nx, ny, 10, Colors.White, 60, 180, kind: 8);
        }
    }

    public void TriggerShockBombVfx(SnakeShockBombEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        double cx = _arenaRect.Left + (ev.X + 0.5) * _cellSize, cy = _arenaRect.Top + (ev.Y + 0.5) * _cellSize;
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 8, EndRadius = _cellSize * ev.RadiusCells, Life = 0, MaxLife = 0.55, Thickness = 5.0, Color = Colors.OrangeRed, Diamond = true });
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 4, EndRadius = _cellSize * ev.RadiusCells * 0.72, Life = -0.05, MaxLife = 0.45, Thickness = 3.2, Color = Colors.Gold });
        SpawnCoolParticleBurst(cx, cy, 4, Colors.OrangeRed, Colors.Gold, _arenaRect.Bottom, includeVortex: false);
        foreach (var kc in ev.KnockedCells)
            SpawnRadialSparks(_arenaRect.Left + (kc.X + 0.5) * _cellSize, _arenaRect.Top + (kc.Y + 0.5) * _cellSize, 5, Colors.Gold, 80, 240, kind: 9);
        AddScreenImpact(true, 11, 1.0, 0.35, 7, 1.5, rainbow: ev.HitCount > 0);
        if (ev.HitCount > 0) TriggerBanner(true, $"BOOM! ×{ev.HitCount}", Colors.Orange, 30, 3);
    }

    public void TriggerPlasmaBeamVfx(SnakePlasmaBeamEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        double x1 = _arenaRect.Left + (ev.FromX + 0.5) * _cellSize, y1 = _arenaRect.Top + (ev.FromY + 0.5) * _cellSize;
        double x2 = _arenaRect.Left + (ev.ToX + 0.5) * _cellSize, y2 = _arenaRect.Top + (ev.ToY + 0.5) * _cellSize;
        _plasmaBeams.Add((x1, y1, x2, y2, 0, 0.48, Colors.Cyan));
        foreach (var sc in ev.SlicedCells)
            SpawnRadialSparks(_arenaRect.Left + (sc.X + 0.5) * _cellSize, _arenaRect.Top + (sc.Y + 0.5) * _cellSize, 6, Colors.Cyan, 80, 250, kind: 9);
        AddScreenImpact(true, 8, 0.75, 0.25, 5, 1.2);
    }

    public void TriggerTreasureRainVfx(SnakeTreasureRainEvent ev)
    {
        if (_arenaRect.Width <= 1) return;
        foreach (var p in ev.SpawnedCells)
            SpawnRadialSparks(_arenaRect.Left + (p.X + 0.5) * _cellSize, _arenaRect.Top + (p.Y + 0.5) * _cellSize, 4, Colors.Gold, 30, 120, kind: 7);
        AddScreenImpact(true, 4, 0.45, 0.18, 0, 0.9, rainbow: true);
    }

    public void TriggerPreviewVfx(int tier)
    {
        if (_arenaRect.Width <= 1) return;
        SpawnCoolParticleBurst(_arenaRect.Left + _arenaRect.Width * 0.5, _arenaRect.Top + _arenaRect.Height * 0.5, tier, Colors.Cyan, Colors.Magenta, _arenaRect.Bottom, includeVortex: true);
        AddScreenImpact(true, 4 + tier * 2, 0.5 + tier * 0.25, 0.2, tier >= 3 ? 6 : 0, 1.2, rainbow: tier >= 4);
    }

    protected override void OnGameFrameTick(double dt)
    {
        _animTime += dt;
        _fpsAccum++;
        _fpsTimer += dt;
        if (_fpsTimer >= 0.5)
        {
            _displayFps = (int)Math.Round(_fpsAccum / _fpsTimer);
            _fpsAccum = 0; _fpsTimer = 0;
        }
        for (int i = _digestPulses.Count - 1; i >= 0; i--)
        {
            var dp = _digestPulses[i];
            dp.Progress += dt * 2.1;
            if (dp.Progress >= 1.0) _digestPulses.RemoveAt(i);
            else _digestPulses[i] = dp;
        }
        for (int i = _plasmaBeams.Count - 1; i >= 0; i--)
        {
            var b = _plasmaBeams[i];
            double nl = b.Life + dt;
            if (nl >= b.MaxLife) _plasmaBeams.RemoveAt(i);
            else _plasmaBeams[i] = (b.X1, b.Y1, b.X2, b.Y2, nl, b.MaxLife, b.Col);
        }
        for (int i = 0; i < _shards.Length; i++)
        {
            _shards[i].Nx = ((_shards[i].Nx + _shards[i].SpeedX * dt) % 1.0 + 1.0) % 1.0;
            _shards[i].Ny = ((_shards[i].Ny + _shards[i].SpeedY * dt) % 1.0 + 1.0) % 1.0;
            _shards[i].Rot += _shards[i].RotSpd * dt;
        }
        // Continuous Slither-style steering toward stationary cursor while mouse steering is active
        if (_pointerSteeringActive && _lastMousePos.HasValue)
            EmitPointerHeadingFrom(_lastMousePos.Value);
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        var snap = SnapshotProvider?.Invoke();
        int cols = snap?.Width ?? 80;
        int rows = snap?.Height ?? 45;

        const double topPad = 38, sidePad = 20, botPad = 18;
        _cellSize = Math.Min((w - sidePad * 2) / cols, (h - topPad - botPad) / rows);
        double bw = _cellSize * cols;
        double bh = _cellSize * rows;
        _arenaRect = new Rect((w - bw) * 0.5, topPad + (h - topPad - botPad - bh) * 0.5, bw, bh);
        LeftBoardRect = _arenaRect;
        LeftCellSize = _cellSize;

        double sx = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.4 : 0;
        double sy = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.4 : 0;
        dc.PushTransform(new TranslateTransform(sx, sy));

        // 1. SINGLE DrawImage for entire cached 3D perspective grid + lasers + fog + 210 stardust dots!
        EnsureBackdropCache((int)Math.Ceiling(bw), (int)Math.Ceiling(bh), cols, rows);
        if (_backdropCache is not null)
            dc.DrawImage(_backdropCache, _arenaRect);

        // 2. Drifting translucent 3D shards using frozen UnitTriGeo (zero per-frame geometry alloc!)
        for (int i = 0; i < _shards.Length; i++)
        {
            var sh = _shards[i];
            double px = _arenaRect.Left + sh.Nx * bw;
            double py = _arenaRect.Top + sh.Ny * bh;
            var br = ShardBrushes[sh.ColorIdx];
            dc.PushTransform(new TranslateTransform(px, py));
            dc.PushTransform(new RotateTransform(sh.Rot));
            if (sh.IsTri)
            {
                dc.PushTransform(new ScaleTransform(sh.Size, sh.Size));
                dc.DrawGeometry(br, null, UnitTriGeo);
                dc.Pop();
            }
            else
            {
                double s = sh.Size;
                dc.DrawRectangle(br, null, new Rect(-s * 0.5, -s * 0.5, s, s * 0.82));
            }
            dc.Pop();
            dc.Pop();
        }

        if (snap is not null)
        {
            // Dynamic Warp Portals (with 3s telegraph preview at next location!)
            foreach (var p in snap.Portals)
            {
                bool cy = p.ColorTheme == 0;
                DrawPortal(dc, p.A, cy ? PortalCyanFill : PortalMagFill, cy ? PortalCyanPen : PortalMagPen, p.RemainingSec <= 3.0);
                DrawPortal(dc, p.B, cy ? PortalCyanFill : PortalMagFill, cy ? PortalCyanPen : PortalMagPen, p.RemainingSec <= 3.0);
                if (p.NextA.HasValue && p.NextB.HasValue)
                {
                    DrawPortalPreview(dc, p.NextA.Value, cy ? PortalCyanPen : PortalMagPen);
                    DrawPortalPreview(dc, p.NextB.Value, cy ? PortalCyanPen : PortalMagPen);
                }
            }

            // Active Plasma Beam laser streaks!
            foreach (var b in _plasmaBeams)
            {
                double fade = Math.Clamp(1.0 - b.Life / b.MaxLife, 0, 1);
                dc.DrawLine(new WpfPen(FreezeBrush(WpfColor.FromArgb((byte)(160 * fade), b.Col.R, b.Col.G, b.Col.B)), 18.0 * fade), new WpfPoint(b.X1, b.Y1), new WpfPoint(b.X2, b.Y2));
                dc.DrawLine(new WpfPen(FreezeBrush(WpfColor.FromArgb((byte)(245 * fade), 255, 255, 255)), 5.0 * fade), new WpfPoint(b.X1, b.Y1), new WpfPoint(b.X2, b.Y2));
            }

            // Obstacles
            foreach (var obs in snap.Obstacles)
                dc.DrawRoundedRectangle(ObstacleFill, ObstaclePen, new Rect(_arenaRect.Left + obs.X * _cellSize, _arenaRect.Top + obs.Y * _cellSize, _cellSize, _cellSize), 2, 2);

            // True 3D Dual-Layer Rotating Treasures (zero brush/text alloc!)
            foreach (var tr in snap.Treasures)
                Draw3DTreasure(dc, tr);

            // Update monotonic interpolation table once per snake using sub-frame timestamp progress & draw!
            long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var s in snap.Snakes)
            {
                if (!s.IsAlive || s.Body.Length == 0) continue;
                var head = s.Body[0];
                double rawT = SnakeEngine.ComputeInterpolatedProgress(s, snap.SnapshotTimestamp, nowTs);
                double shownT = rawT;
                if (_monoInterp.TryGetValue(s.Id, out var prev) && prev.Head.X == head.X && prev.Head.Y == head.Y)
                    shownT = Math.Max(prev.ShownT, rawT); // STRICTLY MONOTONIC — zero backwards jitter!
                _monoInterp[s.Id] = (head, shownT);
                double floatT = SnakeEngine.ComputeFloatInterpT(s, snap.SnapshotTimestamp, nowTs);
                DrawCubeSnake(dc, s, shownT, floatT);
            }

            // AI Hint arrow
            if (ShowAiHint && AiHintDir.HasValue)
            {
                var p1 = snap.Snakes.FirstOrDefault(s => s.Id == LocalSnakeId && s.IsAlive);
                if (p1 is not null && p1.Body.Length > 0 && _monoInterp.TryGetValue(LocalSnakeId, out var st))
                {
                    var (dx, dy) = SnakeEngine.DirDelta(AiHintDir.Value);
                    double floatT = SnakeEngine.ComputeFloatInterpT(p1, snap.SnapshotTimestamp, nowTs);
                    var (ihx, ihy) = GetInterpolatedCell(p1, 0, st.ShownT, floatT);
                    double hx = _arenaRect.Left + (ihx + 0.5) * _cellSize + p1.VisualOffsetX * _cellSize;
                    double hy = _arenaRect.Top + (ihy + 0.5) * _cellSize + p1.VisualOffsetY * _cellSize;
                    double tx = hx + dx * _cellSize * 4.5, ty = hy + dy * _cellSize * 4.5;
                    dc.DrawLine(HintLinePen, new WpfPoint(hx, hy), new WpfPoint(tx, ty));
                    dc.DrawEllipse(HintDotBrush, null, new WpfPoint(tx, ty), Math.Max(4.5, _cellSize * 0.48), Math.Max(4.5, _cellSize * 0.48));
                }
            }
        }

        // Frozen cyan outer neon frame
        dc.DrawRectangle(null, CyanGlow2Pen, new Rect(_arenaRect.Left - 8, _arenaRect.Top - 8, bw + 16, bh + 16));
        dc.DrawRectangle(null, CyanGlow1Pen, new Rect(_arenaRect.Left - 3.5, _arenaRect.Top - 3.5, bw + 7, bh + 7));
        dc.DrawRectangle(null, CyanBorderPen, _arenaRect);

        // Header bar
        var p1Snap = snap?.Snakes.FirstOrDefault(x => x.Id == LocalSnakeId);
        string hearts = p1Snap is not null && p1Snap.MaxLives > 1
            ? $"  ·  {new string('♥', Math.Max(0, p1Snap.Lives))}{new string('♡', Math.Max(0, p1Snap.MaxLives - p1Snap.Lives))}"
            : string.Empty;
        string title = snap is null ? LeftTitle : $"FPS {_displayFps}  ·  {LeftTitle} [WPF]  ·  {cols}×{rows}{hearts}  |  SCORE {p1Snap?.Score ?? snap.PlayerScore:N0}  ·  LEN {p1Snap?.Body.Length ?? snap.PlayerLength}  ·  ALIVE {snap.AliveCount}";
        var titleFt = CreateText(title, 13.5, TitleBrush, HudTypeface);
        dc.DrawText(titleFt, new WpfPoint(_arenaRect.Left + 2, _arenaRect.Top - titleFt.Height - 7));

        if (!string.IsNullOrEmpty(LeftStatusOverlay))
            DrawStatusOverlay(dc, _arenaRect, LeftStatusOverlay, Colors.Cyan);

        dc.Pop();
    }

    private void DrawPortal(DrawingContext dc, GridPt pt, WpfBrush fill, WpfPen pen, bool relocating)
    {
        double cx = _arenaRect.Left + (pt.X + 0.5) * _cellSize, cy = _arenaRect.Top + (pt.Y + 0.5) * _cellSize;
        double pulse = relocating ? (0.72 + 0.28 * Math.Abs(Math.Sin(_animTime * 9.0))) : 1.0;
        double r = Math.Max(10, _cellSize * 1.65) * pulse;
        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(_animTime * (relocating ? 220 : 90)));
        dc.DrawEllipse(fill, pen, new WpfPoint(0, 0), r, r);
        dc.DrawEllipse(null, PortalDashPen, new WpfPoint(0, 0), r * 0.65, r * 0.65);
        dc.Pop();
        dc.Pop();
    }

    private void DrawPortalPreview(DrawingContext dc, GridPt pt, WpfPen pen)
    {
        double cx = _arenaRect.Left + (pt.X + 0.5) * _cellSize, cy = _arenaRect.Top + (pt.Y + 0.5) * _cellSize;
        double r = Math.Max(8, _cellSize * (1.1 + 0.35 * Math.Abs(Math.Sin(_animTime * 6.0))));
        dc.DrawEllipse(null, ExpiryPen, new WpfPoint(cx, cy), r, r);
    }

    private void Draw3DTreasure(DrawingContext dc, SnakeTreasure tr)
    {
        double cx = _arenaRect.Left + (tr.X + 0.5) * _cellSize;
        double cy = _arenaRect.Top + (tr.Y + 0.5) * _cellSize;
        bool expiringSoon = tr.MaxSec > 0 && tr.RemainingSec <= 6.0;
        double breathe = expiringSoon ? 0.80 + 0.25 * Math.Abs(Math.Sin(_animTime * 6.0)) : 0.96 + 0.06 * Math.Sin(_animTime * 2.1 + tr.Id);
        double baseScale = tr.Scale >= 1.8f ? 1.85 : tr.Scale >= 1.3f ? 1.35 : 0.95;
        double radius = Math.Max(8.5, _cellSize * baseScale) * breathe;

        WpfBrush halo, face0, face1, face2;
        WpfPen cage;
        if (tr.Kind == SnakeTreasureKind.EnergyOrb)
        {
            int oi = Math.Abs(tr.Id) & 3;
            halo = OrbHaloBrushes[oi]; face0 = face1 = face2 = OrbFaceBrushes[oi]; cage = OrbCagePens[oi];
        }
        else if (tr.Kind == SnakeTreasureKind.PrismGem)
        {
            halo = PrismHaloBrush; face0 = face1 = face2 = PrismFaceBrush; cage = PrismCagePen;
        }
        else if (SpecialBrushes.TryGetValue(tr.Kind, out var sb))
        {
            halo = sb.Halo; face0 = sb.Face0; face1 = sb.Face1; face2 = sb.Face2;
            cage = tr.Scale >= 1.8f ? sb.CageLg : sb.Cage;
        }
        else
        {
            halo = OrbHaloBrushes[0]; face0 = face1 = face2 = OrbFaceBrushes[0]; cage = OrbCagePens[0];
        }

        dc.DrawEllipse(halo, null, new WpfPoint(cx, cy), radius * 1.85, radius * 1.85);
        if (expiringSoon)
        {
            double frac = Math.Clamp(tr.RemainingSec / 6.0, 0, 1);
            dc.DrawEllipse(null, ExpiryPen, new WpfPoint(cx, cy), radius * (1.28 + 0.55 * frac), radius * (1.28 + 0.55 * frac));
        }

        double t = _animTime + tr.Id * 1.37;
        ProjectCube(CubeVerts, cx, cy, radius * 0.98, t * 0.65, t * 0.92, _projOuter, null);
        ProjectCube(CubeVerts, cx, cy, radius * 0.58, -t * 1.12, t * 1.48, _projInner, _innerZ);

        for (int f = 0; f < 6; f++)
        {
            var fv = CubeFaces[f];
            _faceDepth[f] = (_innerZ[fv[0]] + _innerZ[fv[1]] + _innerZ[fv[2]] + _innerZ[fv[3]]) * 0.25;
            _faceOrder[f] = f;
        }
        Array.Sort(_faceOrder, (a, b) => _faceDepth[a].CompareTo(_faceDepth[b]));

        for (int fi = 3; fi < 6; fi++)
        {
            var fv = CubeFaces[_faceOrder[fi]];
            var fg = new StreamGeometry();
            using (var ctx = fg.Open())
            {
                ctx.BeginFigure(_projInner[fv[0]], true, true);
                ctx.LineTo(_projInner[fv[1]], true, false);
                ctx.LineTo(_projInner[fv[2]], true, false);
                ctx.LineTo(_projInner[fv[3]], true, false);
            }
            dc.DrawGeometry(fi == 3 ? face0 : fi == 4 ? face1 : face2, WhiteThinPen, fg);
        }

        foreach (var (a, b) in CubeEdges)
            dc.DrawLine(cage, _projOuter[a], _projOuter[b]);

        if (tr.Kind != SnakeTreasureKind.EnergyOrb && IconGlyphCache.TryGetValue(tr.Kind, out var glyph))
        {
            double gSz = Math.Max(13, radius * 1.12);
            dc.PushOpacity(0.96);
            dc.DrawImage(glyph, new Rect(cx - gSz * 0.5, cy - gSz * 0.5, gSz, gSz));
            dc.Pop();
        }
    }

    private static void ProjectCube(Vec3[] verts, double cx, double cy, double scale, double rx, double ry, WpfPoint[] outPts, double[]? outZ)
    {
        double sx = Math.Sin(rx), cxr = Math.Cos(rx), sy = Math.Sin(ry), cyr = Math.Cos(ry);
        for (int i = 0; i < 8; i++)
        {
            var v = verts[i];
            double y1 = v.Y * cxr - v.Z * sx;
            double z1 = v.Y * sx + v.Z * cxr;
            double x2 = v.X * cyr + z1 * sy;
            double z2 = -v.X * sy + z1 * cyr;
            double persp = 3.6 / (3.6 - z2 * 0.65);
            outPts[i] = new WpfPoint(cx + x2 * scale * persp, cy + y1 * scale * persp);
            if (outZ is not null) outZ[i] = z2;
        }
    }

    private static (double X, double Y) GetInterpolatedCell(SnakeActorSnapshot s, int idx, double t, double floatT = 1.0)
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
        if (s.PrevBody is null || idx >= s.PrevBody.Length) return (curr.X, curr.Y);
        var prev = s.PrevBody[idx];
        if (Math.Abs(curr.X - prev.X) > 1.5 || Math.Abs(curr.Y - prev.Y) > 1.5) return (curr.X, curr.Y);
        return (prev.X + (curr.X - prev.X) * t, prev.Y + (curr.Y - prev.Y) * t);
    }

    private void DrawCubeSnake(DrawingContext dc, SnakeActorSnapshot s, double t, double floatT = 1.0)
    {
        // Classic zero-layer arcade blink during invincibility (NO PushOpacity!)
        if (s.InvincibleSec > 0 && (((int)(_animTime * 14.0)) & 1) == 1) return;

        bool isLocal = s.Id == LocalSnakeId;
        bool isHumanRival = s.IsHuman && !isLocal;
        int baseThemeIdx = Math.Clamp(s.ColorTheme, 0, SnakeThemes.Length - 1);
        int themeIdx = s.OverdriveSec > 0 ? 4 : (s.RamSec > 0 ? 4 : baseThemeIdx);
        var baseCol = SnakeThemes[baseThemeIdx].Bright;
        if (!CubeSpriteTiers.TryGetValue(themeIdx, out var tiers)) return;
        int len = s.Body.Length;
        double baseOffX = s.VisualOffsetX * _cellSize, baseOffY = s.VisualOffsetY * _cellSize;
        double sizeBoost = (isLocal ? 1.16 : (isHumanRival ? 1.04 : 0.94)) * (s.RamSec > 0 ? 1.14 : 1.0);
        double snakeAlpha = isLocal ? 1.0 : (isHumanRival ? 0.92 : 0.62);
        if (s.ShieldSec > 0) snakeAlpha *= 0.78;
        bool ramBlink = s.RamSec > 0 && s.RamSec < 2.0 && (((int)(_animTime * 12.0)) & 1) == 1;
        bool shieldBlink = s.ShieldSec > 0 && s.ShieldSec < 2.0 && (((int)(_animTime * 10.0)) & 1) == 1;

        if (isLocal)
            UpdateDangerState(s.IsAlive && s.MaxLives > 1 && s.Lives <= 1 ? 0.85 : 0.0);

        if (snakeAlpha < 0.99) dc.PushOpacity(snakeAlpha);
        for (int i = len - 1; i >= 0; i--)
        {
            double u = len > 1 ? i / (double)(len - 1) : 0.0;
            double digestGlow = 0;
            WpfColor digestCol = Colors.White;
            for (int pi = 0; pi < _digestPulses.Count; pi++)
            {
                if (_digestPulses[pi].SnakeId != s.Id) continue;
                double dist = Math.Abs(u - _digestPulses[pi].Progress);
                if (dist < 0.14)
                {
                    double g = 1.0 - dist / 0.14;
                    if (g > digestGlow) { digestGlow = g; digestCol = _digestPulses[pi].Color; }
                }
            }
            double waveScale = (s.OverdriveSec > 0 ? (1.0 + 0.16 * Math.Sin(_animTime * 14.0 - i * 0.6)) : 1.0) * (1.0 + digestGlow * 0.34);
            double sz = Math.Max(6.5, _cellSize * (1.85 - u * 1.03) * sizeBoost * waveScale);
            var bmp = tiers[Math.Clamp((int)(u * (SpriteTiers - 0.01)), 0, SpriteTiers - 1)];
            var (ix, iy) = GetInterpolatedCell(s, i, t, floatT);
            double whip = s.StunSec > 0 ? Math.Sin(s.WhipPhase - i * 0.55) * _cellSize * 0.35 * (s.StunSec / 0.6) : 0;
            double cx = _arenaRect.Left + (ix + 0.5) * _cellSize + baseOffX + whip;
            double cy = _arenaRect.Top + (iy + 0.5) * _cellSize + baseOffY;

            // Special power-up body transformations + luminous Digestive Energy Pulse Wave!
            if (digestGlow > 0.05)
            {
                byte da = (byte)(digestGlow * 195);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(da * 0.55), digestCol.R, digestCol.G, digestCol.B)),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(da, 255, 255, 255)), 1.6),
                    new WpfPoint(cx, cy), sz * 0.68, sz * 0.68);
            }
            if (s.OverdriveSec > 0)
            {
                var rCol = HsvToColor((_animTime * 240.0 - i * 24.0) % 360.0, 0.92, 1.0);
                dc.DrawEllipse(FreezeBrush(WpfColor.FromArgb(145, rCol.R, rCol.G, rCol.B)), null, new WpfPoint(cx, cy), sz * 0.66, sz * 0.66);
            }
            dc.DrawImage(bmp, new Rect(cx - sz * 0.5, cy - sz * 0.5, sz, sz));

            if (s.RamSec > 0 && (i % 2 == 0) && !ramBlink)
            {
                double ar = sz * 0.54;
                dc.PushTransform(new TranslateTransform(cx, cy));
                dc.PushTransform(new RotateTransform(45));
                dc.DrawRectangle(RamArmorFill, RamArmorPen, new Rect(-ar * 0.72, -ar * 0.72, ar * 1.44, ar * 1.44));
                dc.Pop();
                dc.Pop();
            }
            else if (s.ShieldSec > 0 && (i % 2 == 0) && !shieldBlink)
            {
                double hr = sz * 0.62;
                dc.DrawEllipse(ShieldHexFill, ShieldHexPen, new WpfPoint(cx, cy), hr, hr);
            }
            if (s.FrostSec > 0 && (i % 2 == 0))
            {
                double sp = sz * 0.70;
                dc.DrawLine(FrostSpikePen, new WpfPoint(cx - sp, cy), new WpfPoint(cx + sp, cy));
                dc.DrawLine(FrostSpikePen, new WpfPoint(cx, cy - sp), new WpfPoint(cx, cy + sp));
            }
        }
        if (snakeAlpha < 0.99) dc.Pop();

        var (ihx, ihy) = GetInterpolatedCell(s, 0, t, floatT);
        double hx = _arenaRect.Left + (ihx + 0.5) * _cellSize + baseOffX;
        double hy = _arenaRect.Top + (ihy + 0.5) * _cellSize + baseOffY;
        double dx, dy;
        if (s.IsFreeAngle)
        {
            dx = Math.Cos(s.HeadingRad);
            dy = Math.Sin(s.HeadingRad);
        }
        else
        {
            var d = SnakeEngine.DirDelta(s.Direction);
            dx = d.Dx; dy = d.Dy;
        }

        // Sonic Boom Mach Cone during Overdrive or Ram!
        if (s.OverdriveSec > 0 || s.RamSec > 0)
        {
            dc.PushTransform(new TranslateTransform(hx, hy));
            dc.PushTransform(new RotateTransform(Math.Atan2(dy, dx) * 180.0 / Math.PI));
            double coneLen = _cellSize * 3.4;
            double coneHalf = _cellSize * 1.85;
            var coneCol = s.RamSec > 0 ? WpfColor.FromRgb(255, 132, 36) : HsvToColor((_animTime * 220) % 360, 0.92, 1.0);
            var conePen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(145, coneCol.R, coneCol.G, coneCol.B)), 2.2);
            dc.DrawLine(conePen, new WpfPoint(_cellSize * 1.25, 0), new WpfPoint(-coneLen * 0.65, -coneHalf));
            dc.DrawLine(conePen, new WpfPoint(_cellSize * 1.25, 0), new WpfPoint(-coneLen * 0.65, coneHalf));
            dc.Pop();
            dc.Pop();
        }

        // Local player pulsing double halo + forward searchlight cone & direction chevron
        if (isLocal)
        {
            // Subtle forward directional headlight cone
            var coneGeo = new StreamGeometry();
            using (var gctx = coneGeo.Open())
            {
                double bLen = _cellSize * 4.2, bHalf = _cellSize * 1.4;
                double pxn = -dy, pyn = dx;
                gctx.BeginFigure(new WpfPoint(hx, hy), true, true);
                gctx.LineTo(new WpfPoint(hx + dx * bLen + pxn * bHalf, hy + dy * bLen + pyn * bHalf), false, false);
                gctx.LineTo(new WpfPoint(hx + dx * bLen - pxn * bHalf, hy + dy * bLen - pyn * bHalf), false, false);
            }
            coneGeo.Freeze();
            dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb(24, baseCol.R, baseCol.G, baseCol.B)), null, coneGeo);

            double pulse = 1.0 + 0.14 * Math.Sin(_animTime * 6.5);
            dc.DrawEllipse(null, FreezePen(WpfColor.FromArgb(225, baseCol.R, baseCol.G, baseCol.B), 2.5), new WpfPoint(hx, hy), _cellSize * 1.65 * pulse, _cellSize * 1.65 * pulse);
            dc.DrawEllipse(null, FreezePen(WpfColor.FromArgb(145, 255, 255, 255), 1.4), new WpfPoint(hx, hy), _cellSize * 2.15 * pulse, _cellSize * 2.15 * pulse);
            double chevDist = _cellSize * 2.45;
            double chx = hx + dx * chevDist, chy = hy + dy * chevDist;
            double px = -dy * _cellSize * 0.55, py2 = dx * _cellSize * 0.55;
            var chevPen = FreezePen(Colors.White, 2.0);
            dc.DrawLine(chevPen, new WpfPoint(chx + dx * _cellSize * 0.45, chy + dy * _cellSize * 0.45), new WpfPoint(chx - dx * _cellSize * 0.25 + px, chy - dy * _cellSize * 0.25 + py2));
            dc.DrawLine(chevPen, new WpfPoint(chx + dx * _cellSize * 0.45, chy + dy * _cellSize * 0.45), new WpfPoint(chx - dx * _cellSize * 0.25 - px, chy - dy * _cellSize * 0.25 - py2));
        }
        else if (isHumanRival)
        {
            // Distinct crisp tracking ring for real human rivals so they stand out from AI bots
            dc.DrawEllipse(null, FreezePen(WpfColor.FromArgb(205, baseCol.R, baseCol.G, baseCol.B), 1.8), new WpfPoint(hx, hy), _cellSize * 1.55, _cellSize * 1.55);
        }

        // High-clarity tiered name tag above head: ★ YOU > 👤 Human Rival > AI Bot
        string rawName = string.IsNullOrEmpty(s.Name) ? $"P{s.Id}" : s.Name;
        string hearts = s.MaxLives > 1 && (isLocal || isHumanRival) ? $" {new string('♥', Math.Max(0, s.Lives))}" : string.Empty;
        string tag = isLocal ? $"★ YOU{hearts}" : (isHumanRival ? $"👤 {rawName}{hearts}" : rawName);
        double fontSize = isLocal ? 11.5 : (isHumanRival ? 10.0 : 8.5);
        var txtCol = isLocal ? Colors.White : (isHumanRival ? WpfColor.FromArgb(245, 250, 252, 255) : WpfColor.FromArgb(185, 210, 222, 240));
        var ft = CreateText(tag, fontSize, FreezeBrush(txtCol), HudTypeface);
        double pw = ft.Width + (isLocal ? 14 : 10), ph = ft.Height + (isLocal ? 4 : 2);
        double py = hy - _cellSize * (isLocal ? 2.3 : isHumanRival ? 1.95 : 1.55) - ph;
        var pillRect = new Rect(hx - pw * 0.5, py, pw, ph);
        byte bgAlpha = isLocal ? (byte)235 : (isHumanRival ? (byte)205 : (byte)130);
        byte brAlpha = isLocal ? (byte)250 : (isHumanRival ? (byte)220 : (byte)115);
        double brThick = isLocal ? 2.0 : (isHumanRival ? 1.5 : 0.9);
        dc.DrawRoundedRectangle(FreezeBrush(WpfColor.FromArgb(bgAlpha, 8, 12, 28)),
            FreezePen(WpfColor.FromArgb(brAlpha, baseCol.R, baseCol.G, baseCol.B), brThick),
            pillRect, ph * 0.5, ph * 0.5);
        dc.DrawText(ft, new WpfPoint(pillRect.Left + (isLocal ? 7 : 5), pillRect.Top + (isLocal ? 2 : 1)));

        // Compact active power-up badge right above the name tag (shows capability + remaining seconds!)
        string buffTag = s.RamSec > 0 ? $"RAM {s.RamSec:0.0}s"
            : s.OverdriveSec > 0 ? $"⚡ OD {s.OverdriveSec:0.0}s"
            : s.ShieldSec > 0 ? $"🛡 {s.ShieldSec:0.0}s"
            : s.MagnetSec > 0 ? $"MAG {s.MagnetSec:0.0}s"
            : s.FrostSec > 0 ? $"❄ {s.FrostSec:0.0}s"
            : string.Empty;
        if (buffTag.Length > 0)
        {
            var bCol = s.RamSec > 0 ? WpfColor.FromRgb(255, 118, 28)
                : s.OverdriveSec > 0 ? WpfColor.FromRgb(255, 224, 56)
                : s.ShieldSec > 0 ? WpfColor.FromRgb(110, 215, 255)
                : s.MagnetSec > 0 ? WpfColor.FromRgb(0, 244, 255)
                : WpfColor.FromRgb(195, 248, 255);
            var bft = CreateText(buffTag, 8.8, FreezeBrush(Colors.White), HudTypeface);
            double bw = bft.Width + 10, bh = bft.Height + 2;
            var bRect = new Rect(hx - bw * 0.5, py - bh - 2, bw, bh);
            dc.DrawRoundedRectangle(FreezeBrush(WpfColor.FromArgb(215, (byte)(bCol.R * 0.25), (byte)(bCol.G * 0.25), (byte)(bCol.B * 0.25))),
                FreezePen(bCol, 1.3), bRect, bh * 0.5, bh * 0.5);
            dc.DrawText(bft, new WpfPoint(bRect.Left + 5, bRect.Top + 1));
        }

        if (s.RamSec > 0 && !ramBlink)
        {
            // Heavy armored double-layer V-ram plasma drill!
            dc.PushTransform(new TranslateTransform(hx, hy));
            dc.PushTransform(new RotateTransform(Math.Atan2(dy, dx) * 180.0 / Math.PI));
            double br = _cellSize * 2.15;
            dc.DrawLine(RamGlowPen, new WpfPoint(br * 1.12, 0), new WpfPoint(-br * 0.25, -br * 0.92));
            dc.DrawLine(RamGlowPen, new WpfPoint(br * 1.12, 0), new WpfPoint(-br * 0.25, br * 0.92));
            dc.DrawLine(RamOuterPen, new WpfPoint(br * 1.12, 0), new WpfPoint(-br * 0.25, -br * 0.92));
            dc.DrawLine(RamOuterPen, new WpfPoint(br * 1.12, 0), new WpfPoint(-br * 0.25, br * 0.92));
            dc.DrawLine(RamCorePen, new WpfPoint(br * 1.12, 0), new WpfPoint(-br * 0.25, -br * 0.92));
            dc.DrawLine(RamCorePen, new WpfPoint(br * 1.12, 0), new WpfPoint(-br * 0.25, br * 0.92));
            double br2 = _cellSize * 1.45;
            dc.DrawLine(RamCorePen, new WpfPoint(br2 * 0.95, 0), new WpfPoint(-br2 * 0.15, -br2 * 0.65));
            dc.DrawLine(RamCorePen, new WpfPoint(br2 * 0.95, 0), new WpfPoint(-br2 * 0.15, br2 * 0.65));
            dc.Pop();
            dc.Pop();
        }
        if (s.MagnetSec > 0)
        {
            double ph1 = 1.0 - ((_animTime * 1.45) % 1.0);
            double ph2 = 1.0 - (((_animTime * 1.45) + 0.5) % 1.0);
            dc.DrawEllipse(MagnetFill, MagnetPen, new WpfPoint(hx, hy), _cellSize * (1.8 + ph1 * 4.8), _cellSize * (1.8 + ph1 * 4.8));
            dc.DrawEllipse(null, MagnetPen, new WpfPoint(hx, hy), _cellSize * (1.8 + ph2 * 4.8), _cellSize * (1.8 + ph2 * 4.8));
        }
        if (s.ShieldSec > 0 && !shieldBlink)
        {
            double sr = _cellSize * 1.95;
            dc.DrawEllipse(ShieldHexFill, ShieldHexPen, new WpfPoint(hx, hy), sr, sr);
            dc.DrawEllipse(null, ShieldPen, new WpfPoint(hx, hy), sr * 0.82, sr * 0.82);
        }
        else if (s.InvincibleSec > 0)
        {
            dc.DrawEllipse(InvincFill, InvincPen, new WpfPoint(hx, hy), _cellSize * 1.75, _cellSize * 1.75);
        }
        if (s.FrostSec > 0)
            dc.DrawEllipse(FrostRingFill, FrostRingPen, new WpfPoint(hx, hy), _cellSize * 2.1, _cellSize * 2.1);

        double eyeOff = Math.Max(2.6, _cellSize * 0.34), eyeR = Math.Max(1.8, _cellSize * 0.19);
        dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new WpfPoint(hx + dx * eyeOff - dy * eyeOff * 0.65, hy + dy * eyeOff + dx * eyeOff * 0.65), eyeR, eyeR);
        dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new WpfPoint(hx + dx * eyeOff + dy * eyeOff * 0.65, hy + dy * eyeOff - dx * eyeOff * 0.65), eyeR, eyeR);
    }
}
