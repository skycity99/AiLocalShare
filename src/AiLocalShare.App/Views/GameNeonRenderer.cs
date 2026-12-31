using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Games;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// High-performance 60fps WPF neon Tetris stage inspired by retro-futuristic 3D particle tunnels.
/// Features three-track independent HSV hue cycling, pre-baked glossy block sprites,
/// and 4-tier escalating line-clear VFX (Single / Double / Triple / Tetris) with live adjustable intensity.
/// </summary>
public sealed class TetrisNeonCanvas : FrameworkElement
{
    private struct BgShard
    {
        public double X, Y, Z;
        public double SpeedZ;
        public double Rot, RotSpeed;
        public double Size;
        public double HueOffset;
        public int Shape;
    }

    private struct Particle
    {
        public double X, Y;
        public double Vx, Vy;
        public double Size;
        public double Life, MaxLife;
        public double Rot, RotSpeed;
        public double ScaleGrow;     // >0 for Z-axis forward-zooming shards!
        public WpfColor Color;
        public int Kind;             // 0=solid cube, 1=wireframe cube, 2=spark dot, 3=streak spark, 4=z-shard quad
    }

    private struct RowSweepBand
    {
        public Rect RowRect;
        public double Life, MaxLife;
        public WpfColor ColorA, ColorB;
        public int Tier;             // 1..4
        public bool FullWidthExtend;
    }

    private struct ShockwaveRing
    {
        public double Cx, Cy;
        public double StartRadius, EndRadius;
        public double Life, MaxLife;
        public double Thickness;
        public WpfColor Color;
        public bool HalfTopOnly;
    }

    private struct ImpactPillar
    {
        public double X, BottomY, MaxHeight, Width;
        public double Life, MaxLife;
        public WpfColor Color;
    }

    private struct DropTrail
    {
        public bool IsLeft;
        public int GridX;
        public int FromY;
        public int ToY;
        public int BoardW;
        public int BoardH;
        public double Life, MaxLife;
        public WpfColor Color;
    }

    private sealed class HardDropSlideAnim
    {
        public byte ColorId;
        public double DropRows;
        public double ElapsedSec;
        public double DurationSec;
        public (int X, int Y)[] TargetCells = [];
        public HashSet<(int X, int Y)> TargetSet = [];
    }

    private sealed class ActiveShiftAnimation
    {
        public required ShiftBlockMove[] Moves;
        public required int[] OpportunityRows;
        public double ElapsedSec;
        public double TotalSec = 1.48;
        public bool CompletedBurstDone;
    }

    private struct AttackBeam
    {
        public WpfPoint Start, Control, End;
        public double T;
        public double Duration;
        public WpfColor Color;
        public int Lines;
        public bool TargetIsLeft;
        public int TargetSlot;
    }

    private struct FloatingText
    {
        public string Text;
        public double X, Y;
        public double Vy;
        public double Life, MaxLife;
        public WpfColor Color;
        public double Size;
        public int Tier;
    }

    private static readonly Dictionary<byte, (WpfColor Base, WpfColor Light, WpfColor Glow)> BlockPalette = new()
    {
        [(byte)TetrominoKind.I] = (WpfColor.FromRgb(0, 224, 255), WpfColor.FromRgb(180, 252, 255), WpfColor.FromRgb(0, 195, 255)),
        [(byte)TetrominoKind.O] = (WpfColor.FromRgb(255, 214, 10), WpfColor.FromRgb(255, 248, 175), WpfColor.FromRgb(255, 190, 0)),
        [(byte)TetrominoKind.T] = (WpfColor.FromRgb(235, 36, 255), WpfColor.FromRgb(255, 185, 255), WpfColor.FromRgb(215, 0, 255)),
        [(byte)TetrominoKind.S] = (WpfColor.FromRgb(58, 255, 78), WpfColor.FromRgb(198, 255, 198), WpfColor.FromRgb(30, 230, 70)),
        [(byte)TetrominoKind.Z] = (WpfColor.FromRgb(255, 42, 92), WpfColor.FromRgb(255, 178, 196), WpfColor.FromRgb(255, 20, 70)),
        [(byte)TetrominoKind.J] = (WpfColor.FromRgb(78, 108, 255), WpfColor.FromRgb(192, 206, 255), WpfColor.FromRgb(65, 90, 255)),
        [(byte)TetrominoKind.L] = (WpfColor.FromRgb(255, 128, 16), WpfColor.FromRgb(255, 216, 170), WpfColor.FromRgb(255, 108, 0)),
        [(byte)TetrominoKind.Garbage] = (WpfColor.FromRgb(138, 126, 175), WpfColor.FromRgb(210, 200, 235), WpfColor.FromRgb(170, 80, 255))
    };

    private static readonly Dictionary<byte, BitmapSource> SpriteCache = [];
    private static readonly Typeface HudTypeface = new(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface MonoTypeface = new(new System.Windows.Media.FontFamily("Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private const int MaxParticles = 1400;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastSeconds;
    private double _nextFrameSec;
    private TimeSpan _lastRenderTime = TimeSpan.MinValue;
    private bool _hooked;
    private readonly Random _rng = new();

    private readonly BgShard[] _shards = new BgShard[58];
    private readonly List<Particle> _particles = new(1024);
    private readonly List<RowSweepBand> _sweeps = new(24);
    private readonly List<ShockwaveRing> _rings = new(24);
    private readonly List<ImpactPillar> _pillars = new(16);
    private readonly List<DropTrail> _dropTrails = new(128);
    private readonly List<AttackBeam> _beams = new(32);
    private readonly List<FloatingText> _popups = new(24);
    private readonly List<HardDropSlideAnim> _leftHardDropSlides = new(4);
    private readonly List<HardDropSlideAnim> _rightHardDropSlides = new(4);

    private ActivePieceState? _prevLeftActive;
    private ActivePieceState? _prevRightActive;
    private ActiveShiftAnimation? _leftShiftAnim;
    private ActiveShiftAnimation? _rightShiftAnim;

    private double _hueTime;
    private double _gridScroll;
    private double _pulseIntensity;
    private double _hueBoost;
    private double _leftShake;
    private double _rightShake;
    private double _leftDangerFlash;
    private double _rightDangerFlash;
    private double _leftClearFlash;
    private double _rightClearFlash;
    private double _leftChromatic;
    private double _rightChromatic;
    private double _globalScreenFlash;
    private double _rainbowFrameTimer;
    private double _feverLevel;
    private double _borderChasePhase;
    private double _victoryFireworkTimer;
    private double _victoryNextBurst;
    private bool _wasDangerHigh;
    private double _levelShiftHue;

    private const int MaxSlots = 4;
    private static readonly WpfColor[] SlotBorderColors =
    [
        WpfColor.FromRgb(0, 224, 255),   // P0 (YOU) - Cyan
        WpfColor.FromRgb(255, 62, 156),  // P1 (AI-1) - Neon Pink
        WpfColor.FromRgb(58, 255, 128),  // P2 (AI-2) - Neon Lime
        WpfColor.FromRgb(255, 200, 42)   // P3 (AI-3) - Amber Gold
    ];

    private Rect _leftBoardRect;
    private Rect _rightBoardRect;
    private double _leftCellSize;
    private double _rightCellSize;

    private readonly Rect[] _slotRects = new Rect[MaxSlots];
    private readonly double[] _slotCellSizes = new double[MaxSlots];
    private readonly double[] _slotShake = new double[MaxSlots];
    private readonly double[] _slotDanger = new double[MaxSlots];
    private readonly double[] _slotClear = new double[MaxSlots];
    private readonly double[] _slotChromatic = new double[MaxSlots];
    private readonly List<HardDropSlideAnim>[] _slotHardDropSlides = [new(4), new(4), new(4), new(4)];
    private readonly Dictionary<uint, SolidColorBrush> _brushCache = new(256);
    private readonly Dictionary<ulong, WpfPen> _penCache = new(256);

    private SolidColorBrush GetCachedBrush(WpfColor c)
    {
        // Quantize alpha to 32 levels to bound cache size and eliminate per-frame GC stalls
        byte qa = (byte)(c.A & 0xF8);
        if (qa == 0 && c.A > 0) qa = 8;
        uint key = ((uint)qa << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (_brushCache.TryGetValue(key, out var cached)) return cached;
        if (_brushCache.Count > 512) _brushCache.Clear();
        var b = new SolidColorBrush(WpfColor.FromArgb(qa, c.R, c.G, c.B));
        b.Freeze();
        _brushCache[key] = b;
        return b;
    }

    private WpfPen GetCachedPen(WpfColor c, double thickness, bool roundCap = false)
    {
        byte qa = (byte)(c.A & 0xF8);
        if (qa == 0 && c.A > 0) qa = 8;
        uint qt = (uint)Math.Clamp((int)Math.Round(thickness * 4), 1, 255);
        ulong key = ((ulong)qa << 40) | ((ulong)c.R << 32) | ((ulong)c.G << 24) | ((ulong)c.B << 16) | (qt << 1) | (roundCap ? 1UL : 0UL);
        if (_penCache.TryGetValue(key, out var cached)) return cached;
        if (_penCache.Count > 512) _penCache.Clear();
        var p = new WpfPen(GetCachedBrush(c), qt * 0.25);
        if (roundCap) { p.StartLineCap = PenLineCap.Round; p.EndLineCap = PenLineCap.Round; }
        p.Freeze();
        _penCache[key] = p;
        return p;
    }

    // Live state pulled each frame via delegate
    public Func<TetrisSnapshot?>? LeftSnapshotProvider { get; set; }
    public Func<TetrisSnapshot?>? RightSnapshotProvider { get; set; }
    public int PlayerCount { get; set; } = 1;
    public Func<int, TetrisSnapshot?>? SlotSnapshotProvider { get; set; }
    public Func<int, string>? SlotTitleProvider { get; set; }
    public Func<int, string>? SlotBadgeProvider { get; set; }
    public Func<int, string>? SlotOverlayProvider { get; set; }
    public bool ShowOpponent { get; set; } = true;
    public GameLayoutRatio LayoutRatio { get; set; } = GameLayoutRatio.FocusSelf;
    public string LeftTitle { get; set; } = "YOU";
    public string RightTitle { get; set; } = "OPPONENT";
    public string RightBadge { get; set; } = string.Empty;
    public string CenterOverlayText { get; set; } = string.Empty;
    public string LeftStatusOverlay { get; set; } = string.Empty;
    public string RightStatusOverlay { get; set; } = string.Empty;

    // Dynamic adjustable VFX settings (update live mid-game!)
    public bool ColorCycleEnabled { get; set; } = true;
    public double ColorCycleSpeed { get; set; } = 1.0;
    public bool ReducedFlashing { get; set; }
    public double VfxIntensity { get; set; } = 1.0;          // 0.2 .. 2.0
    public double ShakeIntensity { get; set; } = 1.0;        // 0.0 .. 2.0
    public bool EnableSweepAndRings { get; set; } = true;
    public bool EnableChromaticSplit { get; set; } = true;
    public bool EnableZAxisShards { get; set; } = true;
    public GameVfxPreset VfxPreset { get; set; } = GameVfxPreset.NeonOverdrive;

    // AI Best-Placement Hint (rendered on Left/Self board only)
    public bool ShowAiHint { get; set; }
    public AiMovePlan? AiHintPlan { get; set; }
    public TetrominoKind AiHintPieceKind { get; set; }
    public TetrominoKind AiHintSourceActiveKind { get; set; }
    public bool AiSuggestHold { get; set; }
    public TetrominoKind AiSuggestHoldKind { get; set; }
    public double AiSuggestHoldDelta { get; set; }
    public bool EnableSkillsUi { get; set; } = true;
    public int TargetFps { get; set; } = 60;

    public TetrisNeonCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        EnsureSpritesBaked();
        InitShards();
        Loaded += (_, _) => { if (IsVisible) StartLoop(); };
        Unloaded += (_, _) => StopLoop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded) StartLoop(); else StopLoop(); };
    }

    private void StartLoop()
    {
        if (_hooked) return;
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        _nextFrameSec = _lastSeconds;
        _lastRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnFrame;
        _hooked = true;
    }

    private void StopLoop()
    {
        if (!_hooked) return;
        CompositionTarget.Rendering -= OnFrame;
        _hooked = false;
    }

    private void InitShards()
    {
        for (int i = 0; i < _shards.Length; i++)
        {
            _shards[i] = new BgShard
            {
                X = _rng.NextDouble() * 2.2 - 1.1,
                Y = _rng.NextDouble() * 2.0 - 1.0,
                Z = _rng.NextDouble() * 0.9 + 0.1,
                SpeedZ = 0.045 + _rng.NextDouble() * 0.075,
                Rot = _rng.NextDouble() * Math.PI * 2,
                RotSpeed = (_rng.NextDouble() - 0.5) * 2.2,
                Size = 6 + _rng.NextDouble() * 14,
                HueOffset = _rng.NextDouble() * 360,
                Shape = _rng.Next(3)
            };
        }
    }

    private static void EnsureSpritesBaked()
    {
        if (SpriteCache.Count > 0) return;
        const int sz = 48;
        const int pad = 6;
        const int core = sz - pad * 2;

        foreach (var (id, colors) in BlockPalette)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                for (int i = 3; i >= 1; i--)
                {
                    double inflate = i * 2.0;
                    byte alpha = (byte)(i == 3 ? 28 : i == 2 ? 52 : 84);
                    var gBrush = new SolidColorBrush(WpfColor.FromArgb(alpha, colors.Glow.R, colors.Glow.G, colors.Glow.B));
                    dc.DrawRoundedRectangle(gBrush, null,
                        new Rect(pad - inflate, pad - inflate, core + inflate * 2, core + inflate * 2),
                        4 + inflate * 0.5, 4 + inflate * 0.5);
                }

                var bodyBrush = new LinearGradientBrush(
                    WpfColor.FromArgb(238, colors.Light.R, colors.Light.G, colors.Light.B),
                    WpfColor.FromArgb(215, colors.Base.R, colors.Base.G, colors.Base.B),
                    new WpfPoint(0, 0), new WpfPoint(1, 1));
                var outerPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(245, colors.Light.R, colors.Light.G, colors.Light.B)), 1.6);
                dc.DrawRoundedRectangle(bodyBrush, outerPen, new Rect(pad, pad, core, core), 3.5, 3.5);

                var innerBrush = new LinearGradientBrush(
                    WpfColor.FromArgb(95, 255, 255, 255),
                    WpfColor.FromArgb(22, colors.Base.R, colors.Base.G, colors.Base.B),
                    new WpfPoint(0, 0), new WpfPoint(0, 1));
                var innerPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(120, 255, 255, 255)), 1.0);
                dc.DrawRoundedRectangle(innerBrush, innerPen, new Rect(pad + 5, pad + 5, core - 10, core - 10), 2, 2);

                dc.DrawLine(
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(200, 255, 255, 255)), 1.8),
                    new WpfPoint(pad + 4, pad + 2.5),
                    new WpfPoint(pad + core - 4, pad + 2.5));

                dc.DrawLine(
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(110, 0, 0, 0)), 2.2),
                    new WpfPoint(pad + core - 2, pad + 4),
                    new WpfPoint(pad + core - 2, pad + core - 2));
                dc.DrawLine(
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(110, 0, 0, 0)), 2.2),
                    new WpfPoint(pad + 4, pad + core - 2),
                    new WpfPoint(pad + core - 2, pad + core - 2));
            }

            var bmp = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            SpriteCache[id] = bmp;
        }
    }

    public void TriggerLineClearEffect(bool isLeft, TetrisClearedLineEvent ev, int boardWidth, int boardHeight)
    {
        var rect = isLeft ? _leftBoardRect : _rightBoardRect;
        double cell = isLeft ? _leftCellSize : _rightCellSize;
        if (rect.Width <= 1 || cell <= 1) return;

        int tier = Math.Clamp(ev.LineCount, 1, 4);
        int effectiveTier = Math.Clamp(tier + (ev.Combo >= 3 ? 1 : 0), 1, 4);
        double intensity = Math.Clamp(VfxIntensity, 0.2, 2.0);
        double flashScale = ReducedFlashing ? 0.22 : 1.0;
        double comboBoost = 1.0 + Math.Min(ev.Combo, 6) * 0.14;
        double shakeMult = Math.Clamp(ShakeIntensity, 0.0, 2.0) * intensity * comboBoost;

        double frameHue = (305 + _hueTime * 22 + _levelShiftHue) % 360;
        double compHue = (frameHue + 155) % 360;
        var colA = HsvToColor(frameHue, 0.92, 1.0);
        var colB = HsvToColor(compHue, 0.95, 1.0);

        // 1. Escalating tunnel surge, hue acceleration, screen shake, chromatic split & white flash
        double baseShake = tier switch { 1 => 2.8, 2 => 6.0, 3 => 10.5, _ => 16.0 };
        double shakeAdd = baseShake * shakeMult;
        double pulseAdd = (tier switch { 1 => 0.35, 2 => 0.65, 3 => 1.1, _ => 1.65 }) * intensity * flashScale;

        _pulseIntensity = Math.Min(2.4, _pulseIntensity + pulseAdd);
        _hueBoost = Math.Min(5.0, _hueBoost + (tier * 0.75 + Math.Min(ev.Combo, 5) * 0.25) * intensity);
        if (isLeft)
            _feverLevel = Math.Clamp(_feverLevel + tier * 0.16 + Math.Min(ev.Combo, 6) * 0.08 + (ev.IsTSpin ? 0.28 : 0) + (ev.IsBackToBack ? 0.15 : 0), 0, 1.0);

        // T-Spin purple vortex ring & starburst!
        if (ev.IsTSpin && EnableSweepAndRings)
        {
            double tcx = rect.Left + rect.Width * 0.5;
            double tcy = ev.VisibleRows.Length > 0 ? rect.Top + (ev.VisibleRows.Average() + 0.5) * cell : rect.Top + rect.Height * 0.5;
            var tCol = WpfColor.FromRgb(205, 70, 255);
            for (int k = 0; k < 2; k++)
            {
                _rings.Add(new ShockwaveRing
                {
                    Cx = tcx, Cy = tcy,
                    StartRadius = cell * (0.4 + k * 0.4),
                    EndRadius = rect.Width * (0.85 + k * 0.45),
                    Life = -k * 0.06, MaxLife = 0.52 + k * 0.1,
                    Thickness = 4.2, Color = k == 0 ? tCol : Colors.White
                });
            }
            for (int i = 0; i < 26 && _particles.Count < MaxParticles; i++)
            {
                double ang = (i / 26.0) * Math.PI * 2;
                double spd = 160 + _rng.NextDouble() * 180;
                _particles.Add(new Particle
                {
                    X = tcx, Y = tcy,
                    Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd,
                    Size = 4.5 + _rng.NextDouble() * 3.5, Life = 0, MaxLife = 0.52,
                    Rot = ang, RotSpeed = 10, ScaleGrow = 1.4, Color = i % 2 == 0 ? tCol : Colors.Cyan, Kind = 4
                });
            }
        }

        // Perfect Clear / All-Clear golden solar flare!
        bool isPerfectClear = ev.SpecialLabel is not null &&
            (ev.SpecialLabel.Contains("PERFECT", StringComparison.OrdinalIgnoreCase) || ev.SpecialLabel.Contains("ALL CLEAR", StringComparison.OrdinalIgnoreCase));
        if (!isPerfectClear && isLeft && LeftSnapshotProvider?.Invoke() is { } curSnap)
        {
            bool empty = true;
            for (int ci = 0; ci < curSnap.VisibleCells.Length; ci++)
                if (curSnap.VisibleCells[ci] != 0) { empty = false; break; }
            isPerfectClear = empty && ev.LineCount > 0;
        }
        if (isPerfectClear)
        {
            _rainbowFrameTimer = Math.Max(_rainbowFrameTimer, 2.2);
            _feverLevel = 1.0;
            if (!ReducedFlashing) _globalScreenFlash = Math.Min(0.85, _globalScreenFlash + 0.55);
            double pcx = rect.Left + rect.Width * 0.5, pcy = rect.Top + rect.Height * 0.45;
            for (int r = 0; r < 3; r++)
                _rings.Add(new ShockwaveRing { Cx = pcx, Cy = pcy, StartRadius = 12, EndRadius = Math.Max(ActualWidth, ActualHeight) * (0.45 + r * 0.25), Life = -r * 0.06, MaxLife = 0.72, Thickness = 5.5, Color = r % 2 == 0 ? Colors.Gold : Colors.White });
            TriggerSkillBanner(isLeft, "★ PERFECT CLEAR!! ★", Colors.Gold);
        }

        if (isLeft)
        {
            _leftShake = Math.Min(26, _leftShake + shakeAdd);
            _leftClearFlash = Math.Min(1.0, _leftClearFlash + (0.28 + tier * 0.20) * intensity * flashScale);
            if (EnableChromaticSplit && !ReducedFlashing && effectiveTier >= 2)
                _leftChromatic = Math.Min(16, _leftChromatic + (effectiveTier - 1) * 3.8 * intensity);
        }
        else
        {
            _rightShake = Math.Min(18, _rightShake + shakeAdd * 0.75);
            _rightClearFlash = Math.Min(1.0, _rightClearFlash + (0.25 + tier * 0.16) * intensity * flashScale);
            if (EnableChromaticSplit && !ReducedFlashing && effectiveTier >= 3)
                _rightChromatic = Math.Min(11, _rightChromatic + (effectiveTier - 2) * 3.0 * intensity);
        }

        if (tier >= 4)
        {
            _rainbowFrameTimer = Math.Max(_rainbowFrameTimer, 1.05 * Math.Clamp(intensity, 0.6, 1.5));
            if (!ReducedFlashing)
                _globalScreenFlash = Math.Min(0.75, _globalScreenFlash + 0.42 * intensity);
        }
        else if (tier == 3 && !ReducedFlashing)
        {
            _globalScreenFlash = Math.Min(0.4, _globalScreenFlash + 0.16 * intensity);
        }

        // 2. Horizontal laser sweep bands per cleared row
        double avgRowY = rect.Top + rect.Height * 0.5;
        if (ev.VisibleRows.Length > 0)
            avgRowY = rect.Top + (ev.VisibleRows.Average() + 0.5) * cell;

        if (EnableSweepAndRings)
        {
            foreach (int ry in ev.VisibleRows)
            {
                if (ry < 0 || ry >= boardHeight) continue;
                _sweeps.Add(new RowSweepBand
                {
                    RowRect = new Rect(rect.Left, rect.Top + ry * cell, rect.Width, cell),
                    Life = 0,
                    MaxLife = tier switch { 1 => 0.22, 2 => 0.34, 3 => 0.46, _ => 0.64 },
                    ColorA = colA,
                    ColorB = colB,
                    Tier = tier,
                    FullWidthExtend = tier >= 4 || (tier == 3 && isLeft)
                });
            }

            // Expanding Shockwave Rings (2+ lines)
            double cx = rect.Left + rect.Width * 0.5;
            if (effectiveTier >= 2)
            {
                int ringCount = tier switch { 2 => 1, 3 => 2, _ => 3 };
                for (int r = 0; r < ringCount; r++)
                {
                    double scale = (0.9 + r * 0.55) * Math.Clamp(intensity, 0.6, 1.7);
                    _rings.Add(new ShockwaveRing
                    {
                        Cx = cx,
                        Cy = avgRowY,
                        StartRadius = cell * (0.6 + r * 0.5),
                        EndRadius = Math.Max(rect.Width, rect.Height) * (0.65 + r * 0.45) * scale,
                        Life = -r * 0.055,
                        MaxLife = 0.42 + r * 0.12 + tier * 0.05,
                        Thickness = (2.5 + tier * 1.4) * Math.Clamp(intensity, 0.6, 1.5),
                        Color = r % 2 == 0 ? colB : colA
                    });
                }
            }
        }

        // 3. Tiered shatter particles (auto-scaled for wide 20-col boards to keep 60fps rock-solid)
        double widthFactor = boardWidth >= 20 ? 0.68 : boardWidth >= 16 ? 0.82 : 1.0;
        double basePerCell = tier switch { 1 => 3.0, 2 => 5.0, 3 => 6.8, _ => 8.5 };
        int perCell = Math.Clamp((int)Math.Round(basePerCell * widthFactor * intensity * comboBoost), 1, 10);

        for (int rIdx = 0; rIdx < ev.VisibleRows.Length; rIdx++)
        {
            int rowY = ev.VisibleRows[rIdx];
            if (rowY < 0 || rowY >= boardHeight) continue;
            var colors = rIdx < ev.RowColors.Length ? ev.RowColors[rIdx] : [];
            double py = rect.Top + (rowY + 0.5) * cell;

            for (int x = 0; x < boardWidth; x++)
            {
                if (_particles.Count >= MaxParticles) break;
                byte cid = x < colors.Length && colors[x] != 0 ? colors[x] : (byte)TetrominoKind.I;
                var pal = BlockPalette.GetValueOrDefault(cid, BlockPalette[(byte)TetrominoKind.I]);
                double px = rect.Left + (x + 0.5) * cell;

                for (int k = 0; k < perCell; k++)
                {
                    if (_particles.Count >= MaxParticles) break;
                    double angle = _rng.NextDouble() * Math.PI * 2;
                    double spd = (55 + _rng.NextDouble() * (140 + tier * 72)) * intensity * comboBoost;
                    int kind = k == 0 ? 0 : (k % 4 == 1 ? 1 : (k % 4 == 2 ? 3 : 2));
                    double grow = 0;

                    if (EnableZAxisShards && effectiveTier >= 3 && k == perCell - 1 && _rng.NextDouble() < (tier >= 4 ? 0.65 : 0.28))
                    {
                        kind = 4; // Forward-zooming Z-axis neon glass shard!
                        grow = 2.6 + _rng.NextDouble() * 2.2;
                        spd *= 1.35;
                    }

                    _particles.Add(new Particle
                    {
                        X = px + (_rng.NextDouble() - 0.5) * cell * 0.65,
                        Y = py + (_rng.NextDouble() - 0.5) * cell * 0.45,
                        Vx = Math.Cos(angle) * spd,
                        Vy = Math.Sin(angle) * spd - (75 + tier * 38) - _rng.NextDouble() * 90,
                        Size = Math.Max(3.2, cell * (kind == 4 ? 0.34 : (0.20 + _rng.NextDouble() * 0.28))),
                        Life = 0,
                        MaxLife = (0.45 + tier * 0.12 + _rng.NextDouble() * 0.42) * Math.Clamp(intensity, 0.7, 1.3),
                        Rot = _rng.NextDouble() * Math.PI * 2,
                        RotSpeed = (_rng.NextDouble() - 0.5) * (9 + tier * 3.5),
                        ScaleGrow = grow,
                        Color = k % 3 == 0 ? pal.Base : (k % 3 == 1 ? pal.Light : colB),
                        Kind = kind
                    });
                }
            }
        }

        // 4. Elastic neon callout text
        string callout = tier >= 4 ? "TETRIS!"
            : tier == 3 ? (ev.Combo > 0 ? $"TRIPLE ×{ev.Combo + 1}" : "TRIPLE!")
            : tier == 2 ? (ev.Combo > 0 ? $"DOUBLE ×{ev.Combo + 1}" : "DOUBLE")
            : ev.Combo > 0 ? $"COMBO ×{ev.Combo + 1}" : string.Empty;

        if (!string.IsNullOrEmpty(callout))
        {
            _popups.Add(new FloatingText
            {
                Text = callout,
                X = rect.Left + rect.Width * 0.5,
                Y = avgRowY - cell * 0.5,
                Vy = tier >= 4 ? -72 : -52,
                Life = 0,
                MaxLife = tier >= 4 ? 1.45 : (tier == 3 ? 1.2 : 0.95),
                Color = tier >= 4 ? Colors.White : colB,
                Size = Math.Clamp(cell * (tier switch { 1 => 0.85, 2 => 1.05, 3 => 1.25, _ => 1.65 }), 14, 48),
                Tier = tier
            });
        }
    }

    public void TriggerLockImpact(bool isLeft, TetrisLockEvent ev)
    {
        if (!ev.WasHardDrop) return;
        var rect = isLeft ? _leftBoardRect : _rightBoardRect;
        double cell = isLeft ? _leftCellSize : _rightCellSize;
        if (rect.Width <= 1 || cell <= 1) return;

        double shake = 2.6 * Math.Clamp(ShakeIntensity, 0, 2) * Math.Clamp(VfxIntensity, 0.2, 2);
        if (isLeft) _leftShake = Math.Min(12, _leftShake + shake);
        else _rightShake = Math.Min(8, _rightShake + shake * 0.7);

        var pal = BlockPalette.GetValueOrDefault((byte)ev.Kind, BlockPalette[(byte)TetrominoKind.I]);
        var prevAct = isLeft ? _prevLeftActive : _prevRightActive;
        if (prevAct is not null && prevAct.Kind == ev.Kind && ev.VisibleCells.Length > 0)
        {
            double dropRows = Math.Max(0.0, prevAct.GhostY - (prevAct.Y + prevAct.FallProgress));
            if (dropRows >= 0.45)
            {
                var set = new HashSet<(int X, int Y)>(ev.VisibleCells.Length);
                foreach (var c in ev.VisibleCells) set.Add(c);
                var list = isLeft ? _leftHardDropSlides : _rightHardDropSlides;
                list.Add(new HardDropSlideAnim
                {
                    ColorId = (byte)ev.Kind,
                    DropRows = dropRows,
                    ElapsedSec = 0,
                    DurationSec = Math.Clamp(0.042 + dropRows * 0.0022, 0.045, 0.078),
                    TargetCells = ev.VisibleCells,
                    TargetSet = set
                });
            }
        }
        int count = Math.Clamp((int)Math.Round(2 * VfxIntensity), 1, 4);
        foreach (var (x, y) in ev.VisibleCells)
        {
            if (_particles.Count >= MaxParticles) break;
            double px = rect.Left + (x + 0.5) * cell;
            double py = rect.Top + (y + 0.95) * cell;
            for (int i = 0; i < count; i++)
            {
                _particles.Add(new Particle
                {
                    X = px + (_rng.NextDouble() - 0.5) * cell * 0.85,
                    Y = py,
                    Vx = (_rng.NextDouble() - 0.5) * 95 * VfxIntensity,
                    Vy = -35 - _rng.NextDouble() * 85 * VfxIntensity,
                    Size = Math.Max(2.5, cell * 0.17),
                    Life = 0,
                    MaxLife = 0.25 + _rng.NextDouble() * 0.2,
                    Color = pal.Light,
                    Kind = i % 2 == 0 ? 3 : 2
                });
            }
        }
    }

    public void TriggerAttackBeam(bool fromLeftToRight, int lines, byte accentColorId)
    {
        if (!ShowOpponent || lines <= 0) return;
        var src = fromLeftToRight ? _leftBoardRect : _rightBoardRect;
        var dst = fromLeftToRight ? _rightBoardRect : _leftBoardRect;
        if (src.Width <= 1 || dst.Width <= 1) return;

        var pal = BlockPalette.GetValueOrDefault(accentColorId, BlockPalette[(byte)TetrominoKind.T]);
        int bolts = Math.Clamp(lines + (VfxIntensity > 1.25 ? 1 : 0), 1, 6);
        for (int i = 0; i < bolts; i++)
        {
            var start = new WpfPoint(
                src.Left + src.Width * (fromLeftToRight ? 0.86 : 0.14),
                src.Top + src.Height * (0.25 + _rng.NextDouble() * 0.5));
            var end = new WpfPoint(
                dst.Left + dst.Width * (0.2 + _rng.NextDouble() * 0.6),
                dst.Bottom - 6);
            var ctrl = new WpfPoint(
                (start.X + end.X) * 0.5,
                Math.Min(start.Y, end.Y) - 70 - _rng.NextDouble() * 65);

            _beams.Add(new AttackBeam
            {
                Start = start,
                Control = ctrl,
                End = end,
                T = -i * 0.055,
                Duration = 0.30 + _rng.NextDouble() * 0.12,
                Color = pal.Base,
                Lines = lines,
                TargetIsLeft = !fromLeftToRight,
                TargetSlot = fromLeftToRight ? 1 : 0
            });
        }
    }

    public void TriggerGarbageFlash(bool isLeft, int lines)
    {
        double shake = (2.8 + lines * 1.1) * Math.Clamp(ShakeIntensity, 0, 2) * Math.Clamp(VfxIntensity, 0.2, 2);
        var rect = isLeft ? _leftBoardRect : _rightBoardRect;
        if (isLeft)
        {
            _leftDangerFlash = Math.Min(1.0, _leftDangerFlash + 0.7);
            _leftShake = Math.Min(18, _leftShake + shake);
            if (EnableChromaticSplit && !ReducedFlashing)
                _leftChromatic = Math.Min(12, _leftChromatic + 4.5 * VfxIntensity);
        }
        else
        {
            _rightDangerFlash = Math.Min(1.0, _rightDangerFlash + 0.7);
            _rightShake = Math.Min(12, _rightShake + shake * 0.75);
        }

        if (EnableSweepAndRings && rect.Width > 1)
        {
            _pillars.Add(new ImpactPillar
            {
                X = rect.Left + rect.Width * 0.5,
                BottomY = rect.Bottom,
                MaxHeight = rect.Height * Math.Clamp(0.28 + lines * 0.1, 0.28, 0.85),
                Width = rect.Width,
                Life = 0,
                MaxLife = 0.42,
                Color = WpfColor.FromRgb(255, 36, 78)
            });
        }
    }

    public void TriggerLevelShift()
    {
        _levelShiftHue += 56;
        _pulseIntensity = Math.Min(2.0, _pulseIntensity + (ReducedFlashing ? 0.25 : 0.9) * VfxIntensity);
        _rainbowFrameTimer = Math.Max(_rainbowFrameTimer, 0.65);
    }

    public void TriggerVictoryCelebration()
    {
        _victoryFireworkTimer = 4.2;
        _victoryNextBurst = 0.05;
        _rainbowFrameTimer = Math.Max(_rainbowFrameTimer, 4.2);
        _feverLevel = 1.0;
    }

    public void ResetEffects()
    {
        _feverLevel = 0;
        _victoryFireworkTimer = 0;
        _rainbowFrameTimer = 0;
        _globalScreenFlash = 0;
        _wasDangerHigh = false;
    }

    public void TriggerSlotKoShatter(int slot)
    {
        var rect = (PlayerCount >= 3 && slot >= 0 && slot < MaxSlots) ? _slotRects[slot] : (slot == 0 ? _leftBoardRect : _rightBoardRect);
        if (rect.Width <= 1) return;
        double cx = rect.Left + rect.Width * 0.5;
        double cy = rect.Top + rect.Height * 0.5;
        var col = WpfColor.FromRgb(255, 72, 118);
        for (int i = 0; i < 36 && _particles.Count < MaxParticles; i++)
        {
            double ang = _rng.NextDouble() * Math.PI * 2;
            double spd = 95 + _rng.NextDouble() * 290;
            _particles.Add(new Particle
            {
                X = cx, Y = cy, Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd - 60,
                Size = 4.5 + _rng.NextDouble() * 5.5, Life = 0, MaxLife = 0.55 + _rng.NextDouble() * 0.4,
                Rot = ang, RotSpeed = (_rng.NextDouble() - 0.5) * 14, ScaleGrow = 1.5,
                Color = i % 3 == 0 ? Colors.White : col, Kind = 4
            });
        }
        _rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 10, EndRadius = Math.Max(rect.Width, rect.Height) * 0.85, Life = 0, MaxLife = 0.55, Thickness = 4.2, Color = col });
    }

    public void TriggerShiftAnimation(bool isLeft, TetrisShiftEvent ev)
    {
        if (ev.Moves.Length == 0) return;
        var anim = new ActiveShiftAnimation
        {
            Moves = ev.Moves,
            OpportunityRows = ev.OpportunityRows,
            ElapsedSec = 0,
            TotalSec = 1.48
        };

        if (isLeft)
        {
            _leftShiftAnim = anim;
            _leftShake = Math.Min(12, _leftShake + 5.5 * Math.Clamp(ShakeIntensity, 0, 2));
            if (EnableChromaticSplit && !ReducedFlashing)
                _leftChromatic = Math.Min(12, _leftChromatic + 5.5 * VfxIntensity);
        }
        else
        {
            _rightShiftAnim = anim;
            _rightShake = Math.Min(9, _rightShake + 4.0 * Math.Clamp(ShakeIntensity, 0, 2));
        }

        _pulseIntensity = Math.Min(2.2, _pulseIntensity + (ReducedFlashing ? 0.25 : 0.95));
        _hueBoost = Math.Min(4.5, _hueBoost + 1.8);
    }

    public void TriggerSkillBanner(bool isLeft, string text, WpfColor color)
    {
        var rect = isLeft ? _leftBoardRect : _rightBoardRect;
        double cell = isLeft ? _leftCellSize : _rightCellSize;
        if (rect.Width <= 1) return;
        _popups.Add(new FloatingText
        {
            Text = text,
            X = rect.Left + rect.Width * 0.5,
            Y = rect.Top + rect.Height * 0.34,
            Vy = -58,
            Life = 0,
            MaxLife = 1.25,
            Color = color,
            Size = Math.Clamp(cell * 1.15, 13, 36),
            Tier = 3
        });
    }

    private void OnFrame(object? sender, EventArgs e)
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
        double now = _clock.Elapsed.TotalSeconds;
        if (TargetFps > 0)
        {
            double interval = 1.0 / TargetFps;
            if (now + 0.003 < _nextFrameSec) return;
            _nextFrameSec = (now - _nextFrameSec > interval) ? now + interval : _nextFrameSec + interval;
        }
        double dt = Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;

        double cycleMult = ColorCycleEnabled ? Math.Clamp(ColorCycleSpeed, 0.2, 3.0) : 0.0;
        var leftCur = LeftSnapshotProvider?.Invoke();
        bool inZoneSlowMo = leftCur?.IsZoneActive == true;
        double timeScale = inZoneSlowMo ? 0.25 : 1.0;

        _hueTime += dt * cycleMult * (1.0 + _hueBoost) * timeScale;
        _hueBoost = Math.Max(0, _hueBoost - dt * 1.45);
        _gridScroll = (_gridScroll + dt * (0.28 + _pulseIntensity * 0.65) * timeScale) % 1.0;
        _pulseIntensity = Math.Max(0, _pulseIntensity - dt * 1.55);

        UpdateShiftAnim(ref _leftShiftAnim, true, dt);
        UpdateShiftAnim(ref _rightShiftAnim, false, dt);
        _leftShake = Math.Max(0, _leftShake - dt * 34);
        _rightShake = Math.Max(0, _rightShake - dt * 34);
        _leftDangerFlash = Math.Max(0, _leftDangerFlash - dt * 2.1);
        _rightDangerFlash = Math.Max(0, _rightDangerFlash - dt * 2.1);
        _leftClearFlash = Math.Max(0, _leftClearFlash - dt * 2.6);
        _rightClearFlash = Math.Max(0, _rightClearFlash - dt * 2.6);
        _leftChromatic = Math.Max(0, _leftChromatic - dt * 32);
        _rightChromatic = Math.Max(0, _rightChromatic - dt * 32);
        _globalScreenFlash = Math.Max(0, _globalScreenFlash - dt * 2.4);
        _rainbowFrameTimer = Math.Max(0, _rainbowFrameTimer - dt);

        // Background perspective shards
        for (int i = 0; i < _shards.Length; i++)
        {
            _shards[i].Z -= _shards[i].SpeedZ * dt * (1.0 + _pulseIntensity * 1.25);
            _shards[i].Rot += _shards[i].RotSpeed * dt;
            if (_shards[i].Z <= 0.06)
            {
                _shards[i].Z = 1.0;
                _shards[i].X = _rng.NextDouble() * 2.2 - 1.1;
                _shards[i].Y = _rng.NextDouble() * 2.0 - 1.0;
            }
        }

        // Advance fever, border chase & victory fireworks
        _feverLevel = Math.Max(0, _feverLevel - dt * 0.13);
        _borderChasePhase = (_borderChasePhase + dt * (0.65 + _feverLevel * 1.45)) % 1.0;
        if (_victoryFireworkTimer > 0 && ActualWidth > 40 && ActualHeight > 40)
        {
            _victoryFireworkTimer -= dt;
            _victoryNextBurst -= dt;
            if (_victoryNextBurst <= 0)
            {
                _victoryNextBurst = 0.28 + _rng.NextDouble() * 0.25;
                double fx = ActualWidth * (0.14 + _rng.NextDouble() * 0.72);
                double fy = ActualHeight * (0.14 + _rng.NextDouble() * 0.48);
                var c1 = HsvToColor(_rng.NextDouble() * 360, 0.95, 1.0);
                var c2 = HsvToColor(_rng.NextDouble() * 360, 0.9, 1.0);
                _rings.Add(new ShockwaveRing { Cx = fx, Cy = fy, StartRadius = 6, EndRadius = 105 + _rng.NextDouble() * 65, Life = 0, MaxLife = 0.55, Thickness = 3.0, Color = c1 });
                for (int k = 0; k < 28 && _particles.Count < MaxParticles; k++)
                {
                    double ang = (k / 28.0) * Math.PI * 2 + _rng.NextDouble() * 0.2;
                    double spd = 110 + _rng.NextDouble() * 240;
                    _particles.Add(new Particle
                    {
                        X = fx, Y = fy, Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd - 40,
                        Size = 3.2 + _rng.NextDouble() * 3.8, Life = 0, MaxLife = 0.65 + _rng.NextDouble() * 0.45,
                        Rot = ang, RotSpeed = (_rng.NextDouble() - 0.5) * 12,
                        Color = k % 3 == 0 ? Colors.Gold : (k % 2 == 0 ? c1 : c2), Kind = k % 2 == 0 ? 3 : 4
                    });
                }
            }
        }

        // Row sweep bands
        for (int i = _sweeps.Count - 1; i >= 0; i--)
        {
            var s = _sweeps[i];
            s.Life += dt;
            if (s.Life >= s.MaxLife) _sweeps.RemoveAt(i);
            else _sweeps[i] = s;
        }

        // Shockwave rings
        for (int i = _rings.Count - 1; i >= 0; i--)
        {
            var r = _rings[i];
            r.Life += dt;
            if (r.Life >= r.MaxLife) _rings.RemoveAt(i);
            else _rings[i] = r;
        }

        // Impact pillars
        for (int i = _pillars.Count - 1; i >= 0; i--)
        {
            var p = _pillars[i];
            p.Life += dt;
            if (p.Life >= p.MaxLife) _pillars.RemoveAt(i);
            else _pillars[i] = p;
        }

        // Active piece neon drop trails
        for (int i = _dropTrails.Count - 1; i >= 0; i--)
        {
            var tr = _dropTrails[i];
            tr.Life += dt;
            if (tr.Life >= tr.MaxLife) _dropTrails.RemoveAt(i);
            else _dropTrails[i] = tr;
        }

        // Smooth Hard Drop slide animations
        for (int i = _leftHardDropSlides.Count - 1; i >= 0; i--)
        {
            var s = _leftHardDropSlides[i];
            s.ElapsedSec += dt;
            if (s.ElapsedSec >= s.DurationSec) _leftHardDropSlides.RemoveAt(i);
        }
        for (int i = _rightHardDropSlides.Count - 1; i >= 0; i--)
        {
            var s = _rightHardDropSlides[i];
            s.ElapsedSec += dt;
            if (s.ElapsedSec >= s.DurationSec) _rightHardDropSlides.RemoveAt(i);
        }
        for (int s = 0; s < MaxSlots; s++)
        {
            _slotShake[s] = Math.Max(0, _slotShake[s] - dt * 34);
            _slotDanger[s] = Math.Max(0, _slotDanger[s] - dt * 2.1);
            _slotClear[s] = Math.Max(0, _slotClear[s] - dt * 2.6);
            _slotChromatic[s] = Math.Max(0, _slotChromatic[s] - dt * 32);
            var list = _slotHardDropSlides[s];
            for (int i = list.Count - 1; i >= 0; i--)
            {
                list[i].ElapsedSec += dt;
                if (list[i].ElapsedSec >= list[i].DurationSec) list.RemoveAt(i);
            }
        }

        // Shatter particles
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.Life += dt;
            if (p.Life >= p.MaxLife)
            {
                _particles.RemoveAt(i);
                continue;
            }
            p.Vy += (p.Kind == 4 ? 140 : 420) * dt;
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            p.Rot += p.RotSpeed * dt;
            _particles[i] = p;
        }

        // Attack beams
        for (int i = _beams.Count - 1; i >= 0; i--)
        {
            var b = _beams[i];
            b.T += dt / b.Duration;
            if (b.T >= 1.0)
            {
                if (PlayerCount >= 3 && b.TargetSlot >= 0 && b.TargetSlot < MaxSlots)
                {
                    _slotDanger[b.TargetSlot] = Math.Min(1.0, _slotDanger[b.TargetSlot] + 0.42);
                    _slotShake[b.TargetSlot] = Math.Min(12, _slotShake[b.TargetSlot] + 2.4 * Math.Clamp(ShakeIntensity, 0, 2));
                }
                else if (b.TargetIsLeft) _leftDangerFlash = Math.Min(1.0, _leftDangerFlash + 0.4);
                else _rightDangerFlash = Math.Min(1.0, _rightDangerFlash + 0.4);

                if (EnableSweepAndRings)
                {
                    _rings.Add(new ShockwaveRing
                    {
                        Cx = b.End.X,
                        Cy = b.End.Y,
                        StartRadius = 4,
                        EndRadius = (46 + b.Lines * 18) * Math.Clamp(VfxIntensity, 0.5, 1.8),
                        Life = 0,
                        MaxLife = 0.34,
                        Thickness = 2.8 + b.Lines * 0.7,
                        Color = b.Color,
                        HalfTopOnly = true
                    });
                }

                int burst = Math.Clamp((int)Math.Round((5 + b.Lines * 2) * VfxIntensity), 3, 14);
                for (int k = 0; k < burst && _particles.Count < MaxParticles; k++)
                {
                    double ang = Math.PI + _rng.NextDouble() * Math.PI;
                    double spd = (75 + _rng.NextDouble() * 180) * VfxIntensity;
                    _particles.Add(new Particle
                    {
                        X = b.End.X,
                        Y = b.End.Y,
                        Vx = Math.Cos(ang) * spd,
                        Vy = Math.Sin(ang) * spd,
                        Size = 4 + _rng.NextDouble() * 4.5,
                        Life = 0,
                        MaxLife = 0.32 + _rng.NextDouble() * 0.25,
                        Color = k % 2 == 0 ? Colors.White : b.Color,
                        Kind = k % 3 == 0 ? 3 : 0
                    });
                }

                _beams.RemoveAt(i);
                continue;
            }
            _beams[i] = b;
        }

        // Elastic floating text
        for (int i = _popups.Count - 1; i >= 0; i--)
        {
            var f = _popups[i];
            f.Life += dt;
            if (f.Life >= f.MaxLife)
            {
                _popups.RemoveAt(i);
                continue;
            }
            f.Y += f.Vy * dt;
            f.Vy *= 0.93;
            _popups[i] = f;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 40) return;

        double frameHue = (305 + _hueTime * 22 + _levelShiftHue + (_rainbowFrameTimer > 0 ? _clock.Elapsed.TotalSeconds * 260 : 0)) % 360;
        double horizonHue = (frameHue + 155 + Math.Sin(_hueTime * 0.7) * 28 + 360) % 360;
        double gridHue = (frameHue + 225 + Math.Cos(_hueTime * 0.45) * 36 + 360) % 360;

        var frameColor = HsvToColor(frameHue, 0.88, 1.0);
        var horizonColor = HsvToColor(horizonHue, 0.92, 1.0);
        var gridColor = HsvToColor(gridHue, 0.85, 0.95);

        // 1. Deep space backdrop + reactive radial glow
        dc.DrawRectangle(new SolidColorBrush(WpfColor.FromRgb(4, 4, 12)), null, new Rect(0, 0, w, h));
        var ambientGrad = new RadialGradientBrush(
            WpfColor.FromArgb((byte)Math.Clamp(42 + _pulseIntensity * 38, 0, 180), horizonColor.R, horizonColor.G, horizonColor.B),
            WpfColor.FromArgb(0, 4, 4, 12))
        {
            Center = new WpfPoint(0.5, 0.62),
            GradientOrigin = new WpfPoint(0.5, 0.62),
            RadiusX = 0.72,
            RadiusY = 0.56
        };
        dc.DrawRectangle(ambientGrad, null, new Rect(0, 0, w, h));

        // 2. Dynamic 3D Perspective Wireframe Tunnel Grid
        DrawPerspectiveTunnel(dc, w, h, gridColor, horizonColor);

        // 3. Drifting Background Geometric Shards
        DrawBackgroundShards(dc, w, h, frameHue);

        // 4. Layout (1P/2P legacy vs Dynamic optimal 3P/4P multi-slot layout!)
        int activeCount = Math.Clamp(PlayerCount, 1, MaxSlots);
        if (activeCount >= 3 && SlotSnapshotProvider is not null)
        {
            var snaps = new TetrisSnapshot?[activeCount];
            for (int i = 0; i < activeCount; i++) snaps[i] = SlotSnapshotProvider(i);
            ComputeMultiSlotLayout(w, h, snaps, activeCount);

            if (snaps[0]?.IsZoneActive == true)
            {
                byte za = (byte)(28 + Math.Abs(Math.Sin(_clock.Elapsed.TotalSeconds * 4)) * 22);
                dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(za, 255, 215, 70)), null, new Rect(0, 0, w, h));
            }

            // Mirror slot 0 into _leftBoardRect so shared overlay helpers keep working cleanly
            _leftBoardRect = _slotRects[0];
            _leftCellSize = _slotCellSizes[0];
            _rightBoardRect = activeCount > 1 ? _slotRects[1] : Rect.Empty;
            _rightCellSize = activeCount > 1 ? _slotCellSizes[1] : 0;

            for (int i = 0; i < activeCount; i++)
            {
                var snap = snaps[i];
                if (snap is null || _slotRects[i].Width <= 1) continue;
                double sx = (_rng.NextDouble() - 0.5) * _slotShake[i];
                double sy = (_rng.NextDouble() - 0.5) * _slotShake[i];
                var baseCol = i == 0 ? frameColor : SlotBorderColors[i];
                var col = BlendColor(baseCol, WpfColor.FromRgb(255, 35, 70), _slotDanger[i]);
                col = BlendColor(col, Colors.White, _slotClear[i] * 0.5);
                string title = SlotTitleProvider?.Invoke(i) ?? (i == 0 ? LeftTitle : $"AI-{i}");
                string badge = SlotBadgeProvider?.Invoke(i) ?? (i == 0 ? string.Empty : "AI");
                string overlay = SlotOverlayProvider?.Invoke(i) ?? string.Empty;
                bool isCompact = _slotCellSizes[i] < 16;
                DrawBoard(dc, snap, _slotRects[i], _slotCellSizes[i], sx, sy, _slotChromatic[i], col, i == 0 ? horizonColor : baseCol, title, badge, overlay, isCompact, isLeftBoard: i == 0);
            }
        }
        else
        {
            var leftSnap = LeftSnapshotProvider?.Invoke();
            var rightSnap = ShowOpponent ? RightSnapshotProvider?.Invoke() : null;
            ComputeLayout(w, h, leftSnap, rightSnap);

            // Soft aurora tint during Zone time-freeze!
            if (leftSnap?.IsZoneActive == true)
            {
                byte za = (byte)(28 + Math.Abs(Math.Sin(_clock.Elapsed.TotalSeconds * 4)) * 22);
                dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(za, 255, 215, 70)), null, new Rect(0, 0, w, h));
            }

            // Emit soft neon drop-path trails whenever a falling piece steps downward
            TrackActiveDropTrail(isLeft: true, leftSnap, ref _prevLeftActive);
            TrackActiveDropTrail(isLeft: false, rightSnap, ref _prevRightActive);

            // 5. Render Left Board (Self)
            if (leftSnap is not null)
            {
                double sx = (_rng.NextDouble() - 0.5) * _leftShake;
                double sy = (_rng.NextDouble() - 0.5) * _leftShake;
                var leftColor = BlendColor(frameColor, WpfColor.FromRgb(255, 35, 70), _leftDangerFlash);
                leftColor = BlendColor(leftColor, Colors.White, _leftClearFlash * 0.55);
                DrawBoard(dc, leftSnap, _leftBoardRect, _leftCellSize, sx, sy, _leftChromatic, leftColor, horizonColor, LeftTitle, string.Empty, LeftStatusOverlay, isCompact: false, isLeftBoard: true);
            }

            // 6. Render Right Board (Opponent / AI — NEVER hidden when active)
            if (ShowOpponent && rightSnap is not null)
            {
                double sx = (_rng.NextDouble() - 0.5) * _rightShake;
                double sy = (_rng.NextDouble() - 0.5) * _rightShake;
                double oppHue = (frameHue + 185) % 360;
                var oppBase = HsvToColor(oppHue, 0.85, 1.0);
                var rightColor = BlendColor(oppBase, WpfColor.FromRgb(255, 35, 70), _rightDangerFlash);
                rightColor = BlendColor(rightColor, Colors.White, _rightClearFlash * 0.5);
                bool isCompact = LayoutRatio != GameLayoutRatio.Equal || _rightCellSize < 16;
                DrawBoard(dc, rightSnap, _rightBoardRect, _rightCellSize, sx, sy, _rightChromatic, rightColor, frameColor, RightTitle, RightBadge, RightStatusOverlay, isCompact, isLeftBoard: false);
            }
        }

        // 6b. Render active SHIFT rigid-piece animations ON TOP of frames so pieces soar OUTSIDE the entire neon frame!
        if (_leftShiftAnim is not null && _leftBoardRect.Width > 1)
        {
            double bloomPad = _leftCellSize * (6.0 / 36.0);
            DrawShiftFlightBlocks(dc, _leftShiftAnim, _leftBoardRect, w, h, _leftCellSize, _leftCellSize + bloomPad * 2);
        }
        if (_rightShiftAnim is not null && ShowOpponent && _rightBoardRect.Width > 1)
        {
            double bloomPad = _rightCellSize * (6.0 / 36.0);
            DrawShiftFlightBlocks(dc, _rightShiftAnim, _rightBoardRect, w, h, _rightCellSize, _rightCellSize + bloomPad * 2);
        }

        // 7. Impact Pillars (Garbage rise shock columns)
        DrawImpactPillars(dc);

        // 8. Row Laser Sweep Bands
        DrawRowSweeps(dc, w);

        // 9. Expanding Shockwave Rings
        DrawShockwaveRings(dc);

        // 10. Cross-midline Plasma Attack Beams
        DrawAttackBeams(dc);

        // 11. Shatter Particles, Streaks & Z-Axis Glass Shards
        DrawParticles(dc);

        // 12. Elastic Combo / Triple / Tetris Callouts
        DrawPopups(dc);

        // 13. Fever Speed Lines & Supernova Screen Flash (suppressed when ReducedFlashing)
        if (_feverLevel > 0.24 && !ReducedFlashing)
        {
            double cx = w * 0.5, cy = h * 0.52;
            double maxR = Math.Sqrt(cx * cx + cy * cy);
            double str = Math.Clamp((_feverLevel - 0.24) / 0.76, 0, 1);
            for (int i = 0; i < 24; i++)
            {
                double ang = (i / 24.0) * Math.PI * 2.0 + _hueTime * 0.25;
                double phase = (_gridScroll * 1.8 + i * 0.143) % 1.0;
                double r0 = maxR * (0.60 + phase * 0.22);
                double r1 = maxR * (0.94 + phase * 0.24);
                var sc = i % 2 == 0 ? frameColor : horizonColor;
                byte sa = (byte)(str * (1.0 - phase * 0.45) * 110);
                dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb(sa, sc.R, sc.G, sc.B)), 1.2 + str * 1.5),
                    new WpfPoint(cx + Math.Cos(ang) * r0, cy + Math.Sin(ang) * r0),
                    new WpfPoint(cx + Math.Cos(ang) * r1, cy + Math.Sin(ang) * r1));
            }
        }

        if (_globalScreenFlash > 0.01 && !ReducedFlashing)
        {
            byte fa = (byte)Math.Clamp(_globalScreenFlash * 255, 0, 170);
            dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(fa, 255, 248, 255)), null, new Rect(0, 0, w, h));
        }

        // 14. Center Countdown / Global Overlay
        if (!string.IsNullOrEmpty(CenterOverlayText))
        {
            DrawCenterBadge(dc, w * 0.5, h * 0.45, CenterOverlayText, frameColor, horizonColor, Math.Clamp(h * 0.13, 36, 86));
        }
    }

    /// <summary>
    /// Dynamically computes the mathematically largest readable board layout for 3~4 players
    /// based on actual viewport dimensions and board aspect ratio.
    /// In Equal (1:1) mode (default for 3~4P), automatically compares 1xN horizontal row vs 2x2 grid
    /// and selects whichever produces larger cells (e.g. 1x4 at 1280x720 for tall 10x20 boards!).
    /// </summary>
    private void ComputeMultiSlotLayout(double w, double h, TetrisSnapshot?[] snaps, int count)
    {
        for (int i = 0; i < MaxSlots; i++) { _slotRects[i] = Rect.Empty; _slotCellSizes[i] = 0; }
        int cols = snaps[0]?.Width ?? 10;
        int rows = snaps[0]?.Height ?? 20;

        const double topPad = 42;
        const double bottomPad = 20;
        const double sidePad = 18;
        const double gapX = 20;
        const double rowGapY = 36;
        double availH = Math.Max(80, h - topPad - bottomPad);

        if (LayoutRatio == GameLayoutRatio.Equal)
        {
            double previewReserve = w >= 980 ? 86 : 0;

            // Candidate A: 1 x count horizontal row
            double rowAvailW = Math.Max(120, w - sidePad * 2 - previewReserve - gapX * (count - 1));
            double cellRow = Math.Floor(Math.Min(rowAvailW / (cols * count), availH / rows));

            // Candidate B: 2 rows grid (2+1 for 3P, 2x2 for 4P)
            int gridCols = (count + 1) / 2;
            double gridAvailW = Math.Max(120, w - sidePad * 2 - previewReserve - gapX * (gridCols - 1));
            double gridAvailH = Math.Max(80, availH - rowGapY);
            double cellGrid = Math.Floor(Math.Min(gridAvailW / (cols * gridCols), gridAvailH / (rows * 2)));

            if (cellRow >= cellGrid)
            {
                double cell = Math.Max(4, cellRow);
                double bw = cell * cols;
                double bh = cell * rows;
                double totalW = previewReserve + bw * count + gapX * (count - 1);
                double startX = Math.Max(sidePad, (w - totalW) * 0.5) + previewReserve;
                double y = topPad + (availH - bh) * 0.5;
                for (int i = 0; i < count; i++)
                {
                    _slotCellSizes[i] = cell;
                    _slotRects[i] = new Rect(startX + i * (bw + gapX), y, bw, bh);
                }
            }
            else
            {
                double cell = Math.Max(4, cellGrid);
                double bw = cell * cols;
                double bh = cell * rows;
                double totalW = previewReserve + bw * gridCols + gapX * (gridCols - 1);
                double totalH = bh * 2 + rowGapY;
                double startX = Math.Max(sidePad, (w - totalW) * 0.5) + previewReserve;
                double startY = topPad + (availH - totalH) * 0.5;
                for (int i = 0; i < count; i++)
                {
                    int r = i / gridCols;
                    int c = i % gridCols;
                    int rowItems = r == 0 ? gridCols : Math.Max(1, count - gridCols);
                    double rowOffset = r == 1 && rowItems < gridCols ? ((gridCols - rowItems) * (bw + gapX)) * 0.5 : 0;
                    _slotCellSizes[i] = cell;
                    _slotRects[i] = new Rect(startX + rowOffset + c * (bw + gapX), startY + r * (bh + rowGapY), bw, bh);
                }
            }
            return;
        }

        // Focus mode for 3P / 4P: YOU full-height centered, opponents on symmetrical wings (1 left + 1 or 2 right)
        double oppScale = LayoutRatio switch
        {
            GameLayoutRatio.OpponentLarge => 0.68,
            GameLayoutRatio.FocusSelf => 0.54,
            _ => 0.42
        };
        double selfCell = Math.Floor(Math.Min((w * 0.42) / cols, availH / rows));
        selfCell = Math.Max(5, selfCell);
        double selfW = selfCell * cols, selfH = selfCell * rows;
        double selfX = (w - selfW) * 0.5;
        double selfY = topPad + (availH - selfH) * 0.5;
        _slotCellSizes[0] = selfCell;
        _slotRects[0] = new Rect(selfX, selfY, selfW, selfH);

        double leftAvailW = Math.Max(50, selfX - sidePad - gapX);
        double rightAvailW = Math.Max(50, w - (selfX + selfW) - sidePad - gapX);

        // Slot 1 on Left wing
        double c1 = Math.Max(4, Math.Floor(Math.Min(leftAvailW / cols, (availH * oppScale) / rows)));
        double w1 = c1 * cols, h1 = c1 * rows;
        _slotCellSizes[1] = c1;
        _slotRects[1] = new Rect(selfX - gapX - w1, topPad + (availH - h1) * 0.5, w1, h1);

        if (count == 3)
        {
            // Slot 2 on Right wing (symmetrical!)
            double c2 = Math.Max(4, Math.Floor(Math.Min(rightAvailW / cols, (availH * oppScale) / rows)));
            double w2 = c2 * cols, h2 = c2 * rows;
            _slotCellSizes[2] = c2;
            _slotRects[2] = new Rect(selfX + selfW + gapX, topPad + (availH - h2) * 0.5, w2, h2);
        }
        else
        {
            // 4P: Slot 2 & Slot 3 stacked cleanly on Right wing
            double stackH = Math.Max(60, availH - rowGapY);
            double cR = Math.Max(4, Math.Floor(Math.Min(rightAvailW / cols, (stackH * 0.5) / rows)));
            double wR = cR * cols, hR = cR * rows;
            double totalRH = hR * 2 + rowGapY;
            double rx = selfX + selfW + gapX;
            double ry = topPad + (availH - totalRH) * 0.5;
            _slotCellSizes[2] = cR;
            _slotRects[2] = new Rect(rx, ry, wR, hR);
            _slotCellSizes[3] = cR;
            _slotRects[3] = new Rect(rx, ry + hR + rowGapY, wR, hR);
        }
    }

    private void ComputeLayout(double w, double h, TetrisSnapshot? leftSnap, TetrisSnapshot? rightSnap)
    {
        int lw = leftSnap?.Width ?? 10;
        int lh = leftSnap?.Height ?? 20;
        int rw = rightSnap?.Width ?? lw;
        int rh = rightSnap?.Height ?? lh;

        const double topPad = 42;
        const double bottomPad = 24;
        const double sidePad = 22;
        const double gap = 28;
        double availH = Math.Max(80, h - topPad - bottomPad);

        if (!ShowOpponent || rightSnap is null)
        {
            double availW = Math.Max(80, w - sidePad * 2);
            double cell = Math.Floor(Math.Min(availW / lw, availH / lh));
            cell = Math.Max(6, cell);
            double bw = cell * lw;
            double bh = cell * lh;
            _leftCellSize = cell;
            _leftBoardRect = new Rect((w - bw) * 0.5, topPad + (availH - bh) * 0.5, bw, bh);
            _rightBoardRect = Rect.Empty;
            _rightCellSize = 0;
            return;
        }

        if (LayoutRatio == GameLayoutRatio.Equal)
        {
            const double leftPreviewReserve = 98;
            double usableW = Math.Max(160, w - sidePad * 2 - leftPreviewReserve - gap);
            double slotW = usableW * 0.5;
            double cell = Math.Floor(Math.Min(Math.Min((slotW - 18) / lw, (slotW - 18) / rw), availH / Math.Max(lh, rh)));
            cell = Math.Max(5, cell);

            double leftW = cell * lw;
            double leftH = cell * lh;
            double rightW = cell * rw;
            double rightH = cell * rh;
            double totalPairW = leftPreviewReserve + leftW + gap + rightW;
            double startX = (w - totalPairW) * 0.5 + leftPreviewReserve;

            _leftCellSize = cell;
            _leftBoardRect = new Rect(startX, topPad + (availH - leftH) * 0.5, leftW, leftH);
            _rightCellSize = cell;
            _rightBoardRect = new Rect(startX + leftW + gap, topPad + (availH - rightH) * 0.5, rightW, rightH);
            return;
        }

        // Shrunk opponent mode (Large / Medium / Small): keep SELF TRUE-CENTERED at w * 0.5!
        double oppHeightFactor = LayoutRatio switch
        {
            GameLayoutRatio.OpponentLarge => 0.72,
            GameLayoutRatio.FocusSelf => 0.54,
            GameLayoutRatio.CompactOpponent => 0.38,
            _ => 0.54
        };

        double maxSelfW = Math.Max(120, w * 0.62);
        double leftCell = Math.Floor(Math.Min(maxSelfW / lw, availH / lh));
        leftCell = Math.Max(6, leftCell);

        double leftBoardW = leftCell * lw;
        double leftBoardH = leftCell * lh;
        double leftX = (w - leftBoardW) * 0.5;

        double rightAvailW = Math.Max(40, w - (leftX + leftBoardW) - gap - sidePad);
        double targetOppH = availH * oppHeightFactor;
        double rightCell = Math.Floor(Math.Min(rightAvailW / rw, targetOppH / rh));

        const double minReadableOppCell = 5.0;
        if (rightCell < minReadableOppCell)
        {
            rightCell = Math.Max(4.0, Math.Floor(Math.Min((w - sidePad * 2 - gap - leftBoardW) / rw, targetOppH / rh)));
            double neededRightW = rightCell * rw + gap + sidePad;
            double maxLeftX = Math.Max(sidePad, w - leftBoardW - neededRightW);
            leftX = Math.Min(leftX, maxLeftX);

            if (leftX + leftBoardW + gap + rightCell * rw > w - sidePad)
            {
                double tightW = Math.Max(120, w - sidePad * 2 - gap);
                double share = LayoutRatio switch
                {
                    GameLayoutRatio.OpponentLarge => 0.62,
                    GameLayoutRatio.FocusSelf => 0.70,
                    _ => 0.78
                };
                leftCell = Math.Max(5, Math.Floor(Math.Min((tightW * share) / lw, availH / lh)));
                leftBoardW = leftCell * lw;
                leftBoardH = leftCell * lh;
                rightCell = Math.Max(4, Math.Floor(Math.Min((tightW * (1 - share)) / rw, targetOppH / rh)));
                double pairW = leftBoardW + gap + rightCell * rw;
                leftX = Math.Max(sidePad, (w - pairW) * 0.5);
            }
        }

        double rightBoardW = rightCell * rw;
        double rightBoardH = rightCell * rh;

        double rightX = leftX + leftBoardW + gap;
        if (rightX + rightBoardW > w - sidePad)
            rightX = Math.Max(leftX + leftBoardW + 8, w - sidePad - rightBoardW);

        _leftCellSize = leftCell;
        _leftBoardRect = new Rect(leftX, topPad + (availH - leftBoardH) * 0.5, leftBoardW, leftBoardH);
        _rightCellSize = rightCell;
        _rightBoardRect = new Rect(rightX, topPad + (availH - rightBoardH) * 0.5, rightBoardW, rightBoardH);
    }

    private void DrawPerspectiveTunnel(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor horizonColor)
    {
        double cx = w * 0.5;
        double cy = h * 0.58;

        var faintPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)Math.Clamp(62 + _pulseIntensity * 30, 0, 150), gridColor.R, gridColor.G, gridColor.B)), 1.0);
        var strongPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)Math.Clamp(95 + _pulseIntensity * 60, 0, 220), gridColor.R, gridColor.G, gridColor.B)), 1.25);

        const int numRays = 20;
        for (int i = 0; i <= numRays; i++)
        {
            double tx = (double)i / numRays * w;
            dc.DrawLine(faintPen, new WpfPoint(cx, cy), new WpfPoint(tx, 0));
            dc.DrawLine(faintPen, new WpfPoint(cx, cy), new WpfPoint(tx, h));
        }

        const int sideRays = 10;
        for (int i = 0; i <= sideRays; i++)
        {
            double ty = (double)i / sideRays * h;
            dc.DrawLine(faintPen, new WpfPoint(cx, cy), new WpfPoint(0, ty));
            dc.DrawLine(faintPen, new WpfPoint(cx, cy), new WpfPoint(w, ty));
        }

        const int rings = 10;
        for (int i = 0; i < rings; i++)
        {
            double z = (i + _gridScroll) / rings;
            double p = z * z;
            double rx = p * w * 0.58;
            double ryTop = p * cy * 1.12;
            double ryBot = p * (h - cy) * 1.12;
            byte a = (byte)Math.Clamp(p * (125 + _pulseIntensity * 45), 18, 200);
            var ringPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, gridColor.R, gridColor.G, gridColor.B)), 0.8 + p * 0.9);
            dc.DrawRectangle(null, ringPen, new Rect(cx - rx, cy - ryTop, rx * 2, ryTop + ryBot));
        }

        double bandH = 38 + _pulseIntensity * 42;
        var bandBrush = new LinearGradientBrush(
            [
                new GradientStop(WpfColor.FromArgb(0, horizonColor.R, horizonColor.G, horizonColor.B), 0.0),
                new GradientStop(WpfColor.FromArgb((byte)Math.Clamp(110 + _pulseIntensity * 75, 0, 225), horizonColor.R, horizonColor.G, horizonColor.B), 0.48),
                new GradientStop(WpfColor.FromArgb(235, 255, 255, 255), 0.50),
                new GradientStop(WpfColor.FromArgb((byte)Math.Clamp(110 + _pulseIntensity * 75, 0, 225), horizonColor.R, horizonColor.G, horizonColor.B), 0.52),
                new GradientStop(WpfColor.FromArgb(0, horizonColor.R, horizonColor.G, horizonColor.B), 1.0)
            ],
            new WpfPoint(0, 0), new WpfPoint(0, 1));
        dc.DrawRectangle(bandBrush, null, new Rect(0, cy - bandH * 0.5, w, bandH));

        var vPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)Math.Clamp(50 + _pulseIntensity * 40, 0, 180), horizonColor.R, horizonColor.G, horizonColor.B)), 2.5);
        dc.DrawRectangle(null, strongPen, new Rect(3, 3, w - 6, h - 6));
        dc.DrawRectangle(null, vPen, new Rect(8, 8, w - 16, h - 16));
    }

    private void DrawBackgroundShards(DrawingContext dc, double w, double h, double baseHue)
    {
        double cx = w * 0.5;
        double cy = h * 0.56;
        for (int i = 0; i < _shards.Length; i++)
        {
            ref readonly var s = ref _shards[i];
            double invZ = 1.0 / (s.Z + 0.15);
            double px = cx + s.X * w * 0.24 * invZ;
            double py = cy + s.Y * h * 0.22 * invZ;
            if (px < -30 || px > w + 30 || py < -30 || py > h + 30) continue;

            double sz = s.Size * invZ * 0.35;
            double fade = Math.Clamp((1.0 - s.Z) * 1.4, 0, 0.72);
            var col = HsvToColor((baseHue + s.HueOffset) % 360, 0.9, 1.0);
            var brush = new SolidColorBrush(WpfColor.FromArgb((byte)(fade * 175), col.R, col.G, col.B));

            dc.PushTransform(new TranslateTransform(px, py));
            dc.PushTransform(new RotateTransform(s.Rot * 57.2958));
            if (s.Shape == 0)
            {
                dc.DrawRectangle(brush, null, new Rect(-sz * 0.5, -sz * 0.4, sz, sz * 0.8));
            }
            else if (s.Shape == 1)
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new WpfPoint(0, -sz * 0.6), true, true);
                    g.LineTo(new WpfPoint(sz * 0.55, sz * 0.45), true, false);
                    g.LineTo(new WpfPoint(-sz * 0.55, sz * 0.45), true, false);
                }
                dc.DrawGeometry(brush, null, geo);
            }
            else
            {
                dc.DrawRectangle(brush, null, new Rect(-sz * 0.38, -sz * 0.38, sz * 0.76, sz * 0.76));
            }
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawBoard(
        DrawingContext dc,
        TetrisSnapshot snap,
        Rect boardRect,
        double cell,
        double shakeX,
        double shakeY,
        double chromaticOffset,
        WpfColor frameColor,
        WpfColor accentColor,
        string title,
        string badge,
        string statusOverlay,
        bool isCompact,
        bool isLeftBoard)
    {
        dc.PushTransform(new TranslateTransform(shakeX, shakeY));

        double labelY = boardRect.Top - (isCompact ? 24 : 28);
        string meta = isCompact
            ? $"{snap.Score:N0} · {snap.Lines}L"
            : $"SCORE {snap.Score:N0}   LINES {snap.Lines}   LV {snap.Level}" + (snap.Combo > 0 ? $"   ×{snap.Combo + 1}" : string.Empty);

        var titleFt = CreateText(title, isCompact ? 11.5 : 13.5, WpfBrushes.White, HudTypeface);
        dc.DrawText(titleFt, new WpfPoint(boardRect.Left, labelY));

        if (!string.IsNullOrEmpty(badge))
        {
            var badgeFt = CreateText(badge, 10, new SolidColorBrush(accentColor), MonoTypeface);
            dc.DrawText(badgeFt, new WpfPoint(boardRect.Left + titleFt.Width + 6, labelY + 2));
        }

        var metaFt = CreateText(meta, isCompact ? 10.5 : 11.5, new SolidColorBrush(WpfColor.FromRgb(220, 230, 255)), MonoTypeface);
        dc.DrawText(metaFt, new WpfPoint(Math.Max(boardRect.Left + titleFt.Width + 10, boardRect.Right - metaFt.Width), labelY + (isCompact ? 1 : 2)));

        dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(198, 4, 6, 16)), null, boardRect);

        // Optional RGB Chromatic Split ghost frame on Triple/Tetris/Garbage impact!
        double thick = isCompact ? 2.6 : 5.0;
        if (chromaticOffset > 0.3 && !ReducedFlashing)
        {
            var redPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(135, 255, 28, 92)), thick * 0.9);
            var cyanPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(135, 0, 240, 255)), thick * 0.9);
            dc.DrawRectangle(null, redPen, new Rect(boardRect.Left - thick * 0.5 - chromaticOffset, boardRect.Top - thick * 0.5, boardRect.Width + thick, boardRect.Height + thick));
            dc.DrawRectangle(null, cyanPen, new Rect(boardRect.Left - thick * 0.5 + chromaticOffset, boardRect.Top - thick * 0.5, boardRect.Width + thick, boardRect.Height + thick));
        }

        for (int i = 3; i >= 1; i--)
        {
            double inf = i * (isCompact ? 2.0 : 3.2);
            byte alpha = (byte)(i == 3 ? 38 : i == 2 ? 78 : 135);
            var bloomPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(alpha, frameColor.R, frameColor.G, frameColor.B)), isCompact ? 2.5 : 4.2);
            dc.DrawRoundedRectangle(null, bloomPen, new Rect(boardRect.Left - inf, boardRect.Top - inf, boardRect.Width + inf * 2, boardRect.Height + inf * 2), 4, 4);
        }

        var framePen = new WpfPen(new SolidColorBrush(frameColor), thick);
        dc.DrawRectangle(null, framePen, new Rect(boardRect.Left - thick * 0.5, boardRect.Top - thick * 0.5, boardRect.Width + thick, boardRect.Height + thick));
        dc.DrawRectangle(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(180, 255, 255, 255)), 1.0), boardRect);

        var gridPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(30, frameColor.R, frameColor.G, frameColor.B)), 0.75);
        for (int x = 1; x < snap.Width; x++)
        {
            double gx = boardRect.Left + x * cell;
            dc.DrawLine(gridPen, new WpfPoint(gx, boardRect.Top), new WpfPoint(gx, boardRect.Bottom));
        }
        for (int y = 1; y < snap.Height; y++)
        {
            double gy = boardRect.Top + y * cell;
            dc.DrawLine(gridPen, new WpfPoint(boardRect.Left, gy), new WpfPoint(boardRect.Right, gy));
        }

        bool hasHighStack = false;
        for (int y = 0; y < Math.Min(4, snap.Height) && !hasHighStack; y++)
        {
            for (int x = 0; x < snap.Width; x++)
            {
                if (snap.VisibleCells[y * snap.Width + x] != 0) { hasHighStack = true; break; }
            }
        }
        if (hasHighStack)
        {
            double beat = 0.5 + 0.5 * Math.Sin(_clock.Elapsed.TotalSeconds * 6.5);
            byte pulseA = (byte)(40 + beat * 52);
            dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(pulseA, 255, 24, 65)), null,
                new Rect(boardRect.Left, boardRect.Top, boardRect.Width, cell * 3.5));
            if (isLeftBoard) _wasDangerHigh = true;
        }
        else if (isLeftBoard && _wasDangerHigh && !snap.IsGameOver)
        {
            _wasDangerHigh = false;
            TriggerSkillBanner(true, "CLUTCH SAVE!", WpfColor.FromRgb(64, 255, 170));
        }

        // ZONE Time-Freeze cinematic cold-blue filter + floating frozen stardust!
        if (snap.IsZoneActive)
        {
            var zoneGrad = new LinearGradientBrush(
                WpfColor.FromArgb(52, 0, 185, 255),
                WpfColor.FromArgb(32, 110, 60, 255),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRectangle(zoneGrad, null, boardRect);
            double zt = _clock.Elapsed.TotalSeconds;
            for (int zi = 0; zi < 14; zi++)
            {
                double sx = boardRect.Left + ((zi * 73.1 + zt * 11.0) % Math.Max(1, boardRect.Width));
                double sy = boardRect.Top + ((zi * 119.7 + Math.Sin(zt * 1.4 + zi) * 14.0) % Math.Max(1, boardRect.Height));
                if (sy < boardRect.Top) sy += boardRect.Height;
                byte sa = (byte)(120 + 115 * Math.Abs(Math.Sin(zt * 3.0 + zi)));
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(sa, 255, 242, 155)), null, new WpfPoint(sx, sy), 2.1, 2.1);
            }
            dc.DrawRectangle(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(215, 255, 224, 90)), 2.6),
                new Rect(boardRect.Left + 2, boardRect.Top + 2, Math.Max(2, boardRect.Width - 4), Math.Max(2, boardRect.Height - 4)));
        }

        // Fever border energy chaser on player's board!
        if (isLeftBoard && _feverLevel > 0.25 && boardRect.Width > 20 && boardRect.Height > 20)
        {
            double perim = 2 * (boardRect.Width + boardRect.Height);
            for (int orb = 0; orb < 2; orb++)
            {
                double dist = ((_borderChasePhase + orb * 0.5) % 1.0) * perim;
                WpfPoint pt = dist <= boardRect.Width ? new(boardRect.Left + dist, boardRect.Top)
                    : dist <= boardRect.Width + boardRect.Height ? new(boardRect.Right, boardRect.Top + dist - boardRect.Width)
                    : dist <= 2 * boardRect.Width + boardRect.Height ? new(boardRect.Right - (dist - boardRect.Width - boardRect.Height), boardRect.Bottom)
                    : new(boardRect.Left, boardRect.Bottom - (dist - 2 * boardRect.Width - boardRect.Height));
                byte ca = (byte)(_feverLevel * 235);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(ca * 0.5), frameColor.R, frameColor.G, frameColor.B)), null, pt, 8.5, 8.5);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(ca, 255, 255, 255)), null, pt, 3.2, 3.2);
            }
        }

        // Render settled blocks (temporarily hidden during Shift flight animation so blocks glide cleanly!)
        double bloomPad = cell * (6.0 / 36.0);
        double spriteDrawSize = cell + bloomPad * 2;
        var activeShift = isLeftBoard ? _leftShiftAnim : _rightShiftAnim;
        var hdSlides = isLeftBoard ? _leftHardDropSlides : _rightHardDropSlides;
        if (activeShift is null)
        {
            for (int y = 0; y < snap.Height; y++)
            {
                int rowStart = y * snap.Width;
                double py = boardRect.Top + y * cell - bloomPad;
                for (int x = 0; x < snap.Width; x++)
                {
                    int idx = rowStart + x;
                    byte cid = snap.VisibleCells[idx];
                    if (cid == 0) continue;
                    bool hiddenForSlide = false;
                    for (int si = 0; si < hdSlides.Count; si++)
                    {
                        if (hdSlides[si].TargetSet.Contains((x, y))) { hiddenForSlide = true; break; }
                    }
                    if (hiddenForSlide) continue;
                    double px = boardRect.Left + x * cell - bloomPad;
                    if (SpriteCache.TryGetValue(cid, out var sprite))
                        dc.DrawImage(sprite, new Rect(px, py, spriteDrawSize, spriteDrawSize));
                    if (snap.SpecialCells is not null && idx < snap.SpecialCells.Length && snap.SpecialCells[idx] != 0)
                        DrawSpecialIcon(dc, new Rect(boardRect.Left + x * cell, boardRect.Top + y * cell, cell, cell), (SpecialCellKind)snap.SpecialCells[idx]);
                }
            }

            // Render crisp cubic ease-out Hard Drop slides with translucent speed streaks
            if (hdSlides.Count > 0)
            {
                var hdClip = new RectangleGeometry(new Rect(boardRect.Left - bloomPad, boardRect.Top, boardRect.Width + bloomPad * 2, boardRect.Height + bloomPad));
                hdClip.Freeze();
                dc.PushClip(hdClip);
                for (int si = 0; si < hdSlides.Count; si++)
                {
                    var s = hdSlides[si];
                    double u = Math.Clamp(s.ElapsedSec / s.DurationSec, 0, 1);
                    double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
                    double yOffset = -s.DropRows * (1.0 - ease);
                    var hdPal = BlockPalette.GetValueOrDefault(s.ColorId, BlockPalette[(byte)TetrominoKind.I]);
                    byte streakA = (byte)((1.0 - u) * 95);
                    if (streakA > 4)
                    {
                        var streakBrush = new LinearGradientBrush(
                            WpfColor.FromArgb(0, hdPal.Base.R, hdPal.Base.G, hdPal.Base.B),
                            WpfColor.FromArgb(streakA, hdPal.Light.R, hdPal.Light.G, hdPal.Light.B),
                            new WpfPoint(0, 0), new WpfPoint(0, 1));
                        foreach (var (tx, ty) in s.TargetCells)
                        {
                            double topY = boardRect.Top + Math.Max(0, ty - s.DropRows) * cell;
                            double botY = boardRect.Top + (ty + yOffset + 1.0) * cell;
                            if (botY > topY)
                                dc.DrawRectangle(streakBrush, null, new Rect(boardRect.Left + tx * cell + 2, topY, Math.Max(2, cell - 4), botY - topY));
                        }
                    }
                    if (SpriteCache.TryGetValue(s.ColorId, out var hdSprite))
                    {
                        foreach (var (tx, ty) in s.TargetCells)
                        {
                            double dy = ty + yOffset;
                            if (dy <= -1.0 || dy >= snap.Height) continue;
                            dc.DrawImage(hdSprite, new Rect(boardRect.Left + tx * cell - bloomPad, boardRect.Top + dy * cell - bloomPad, spriteDrawSize, spriteDrawSize));
                        }
                    }
                }
                dc.Pop();
            }
        }
        else
        {
            // Draw soft target blueprint inside board while intact pieces soar OUTSIDE the frame!
            double gT = Math.Clamp(activeShift.ElapsedSec / activeShift.TotalSec, 0, 1);
            if (!ReducedFlashing)
            {
                byte bgA = (byte)(Math.Sin(gT * Math.PI) * 58);
                dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(bgA, 0, 215, 255)), null, boardRect);
            }
            if (gT >= 0.20 && gT < 0.94)
            {
                double bpAlpha = gT < 0.38 ? (gT - 0.20) / 0.18 : Math.Clamp((0.94 - gT) / 0.25, 0, 1);
                var bpPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(bpAlpha * 82), 0, 245, 255)), 1.0);
                foreach (var mv in activeShift.Moves)
                {
                    dc.DrawRoundedRectangle(null, bpPen,
                        new Rect(boardRect.Left + mv.ToX * cell + 2, boardRect.Top + mv.ToY * cell + 2, Math.Max(2, cell - 4), Math.Max(2, cell - 4)), 2, 2);
                }
            }
        }

        // Render AI Best-Placement Hint on Left (Self) board ONLY if it matches the current active piece!
        if (isLeftBoard && ShowAiHint && AiHintPlan.HasValue && activeShift is null && snap.Active is not null && !snap.IsGameOver
            && AiHintSourceActiveKind == snap.Active.Kind)
            DrawAiHintOverlay(dc, snap, AiHintPlan.Value, AiHintPieceKind, boardRect, cell);

        // Render neon falling trails behind active pieces so players clearly see drop routes
        DrawDropTrails(dc, isLeftBoard, boardRect, cell, snap.Width, snap.Height);

        if (snap.Active is not null && snap.Active.Kind != TetrominoKind.None)
        {
            var cells = TetrisEngine.GetPieceCells(snap.Active.Kind, snap.Active.Rotation);
            var pal = BlockPalette.GetValueOrDefault((byte)snap.Active.Kind, BlockPalette[(byte)TetrominoKind.I]);

            var ghostPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(145, pal.Light.R, pal.Light.G, pal.Light.B)), Math.Max(1.0, cell * 0.06));
            var ghostFill = new SolidColorBrush(WpfColor.FromArgb(28, pal.Base.R, pal.Base.G, pal.Base.B));
            foreach (var (cx, cy) in cells)
            {
                int gx = snap.Active.X + cx;
                int gy = snap.Active.GhostY + cy;
                if (gx < 0 || gx >= snap.Width || gy < 0 || gy >= snap.Height) continue;
                dc.DrawRoundedRectangle(ghostFill, ghostPen,
                    new Rect(boardRect.Left + gx * cell + 1, boardRect.Top + gy * cell + 1, cell - 2, cell - 2), 2.5, 2.5);
            }

            if (SpriteCache.TryGetValue((byte)snap.Active.Kind, out var activeSprite))
            {
                double fallOffset = TetrisEngine.ComputeActiveFallOffset(snap, Stopwatch.GetTimestamp());
                var clipGeo = new RectangleGeometry(new Rect(
                    boardRect.Left - bloomPad,
                    boardRect.Top,
                    boardRect.Width + bloomPad * 2,
                    boardRect.Height + bloomPad));
                clipGeo.Freeze();
                dc.PushClip(clipGeo);
                for (int ci = 0; ci < cells.Length; ci++)
                {
                    var (cx, cy) = cells[ci];
                    int ax = snap.Active.X + cx;
                    double ay = snap.Active.Y + fallOffset + cy;
                    if (ax < 0 || ax >= snap.Width || ay <= -1.0 || ay >= snap.Height) continue;
                    dc.DrawImage(activeSprite, new Rect(
                        boardRect.Left + ax * cell - bloomPad,
                        boardRect.Top + ay * cell - bloomPad,
                        spriteDrawSize, spriteDrawSize));
                    if (snap.Active.SpecialKind != SpecialCellKind.None && ci == snap.Active.SpecialCellIndex)
                        DrawSpecialIcon(dc, new Rect(boardRect.Left + ax * cell, boardRect.Top + ay * cell, cell, cell), snap.Active.SpecialKind);
                }
                dc.Pop();
            }
        }

        if (snap.PendingGarbage > 0)
        {
            double barW = isCompact ? 5 : 9;
            double jitterX = snap.PendingGarbage >= 4 ? Math.Sin(_clock.Elapsed.TotalSeconds * 42) * 1.6 : 0;
            double barX = boardRect.Left - thick - barW - 4 + jitterX;
            double ratio = Math.Clamp(snap.PendingGarbage / 12.0, 0.08, 1.0);
            double barH = boardRect.Height * ratio;
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(95, 255, 25, 60)), null,
                new Rect(barX, boardRect.Top, barW, boardRect.Height), 3, 3);
            var gGrad = new LinearGradientBrush(
                WpfColor.FromRgb(255, 224, 64),
                WpfColor.FromRgb(255, 16, 65),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            var barRect = new Rect(barX, boardRect.Bottom - barH, barW, barH);
            dc.DrawRoundedRectangle(gGrad, new WpfPen(WpfBrushes.White, snap.PendingGarbage >= 4 ? 1.2 : 0.6), barRect, 3, 3);

            // Animated rising magma bubbles inside liquid garbage gauge!
            if (barH > 14 && !isCompact)
            {
                double bt = _clock.Elapsed.TotalSeconds * 1.8;
                for (int bi = 0; bi < 3; bi++)
                {
                    double bf = (bt + bi * 0.33) % 1.0;
                    double by = boardRect.Bottom - bf * (barH - 4) - 2;
                    dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)((1.0 - bf) * 210), 255, 255, 210)), null,
                        new WpfPoint(barX + barW * (0.35 + (bi % 2) * 0.3), by), 1.8, 1.8);
                }
            }

            var gText = CreateText($"+{snap.PendingGarbage}", isCompact ? 9 : 11, WpfBrushes.White, MonoTypeface);
            dc.DrawText(gText, new WpfPoint(barX - (gText.Width - barW) * 0.5, Math.Max(boardRect.Top - 2, boardRect.Bottom - barH - 16)));
        }

        // Right-edge Energy Meter (glows gold/white at 100% ready for ZONE [E]!)
        if (EnableSkillsUi && (snap.Energy > 0 || snap.IsZoneActive) && !isCompact)
        {
            double eW = 7;
            double eX = boardRect.Right + thick + 5;
            double eRatio = snap.IsZoneActive ? Math.Clamp(snap.ZoneTimeRemainingSec / TetrisEngine.ZoneDurationSec, 0, 1) : Math.Clamp(snap.Energy / 100.0, 0, 1);
            double eH = boardRect.Height * eRatio;
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(75, 0, 210, 255)), null,
                new Rect(eX, boardRect.Top, eW, boardRect.Height), 3, 3);
            var eGrad = snap.Energy >= 100 || snap.IsZoneActive
                ? new LinearGradientBrush(WpfColor.FromRgb(255, 255, 160), WpfColor.FromRgb(255, 180, 0), new WpfPoint(0, 0), new WpfPoint(0, 1))
                : new LinearGradientBrush(WpfColor.FromRgb(0, 240, 255), WpfColor.FromRgb(168, 85, 247), new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRoundedRectangle(eGrad, new WpfPen(WpfBrushes.White, snap.Energy >= 100 ? 1.1 : 0.4),
                new Rect(eX, boardRect.Bottom - eH, eW, eH), 3, 3);
        }

        // Top-of-board live Zone / Debuff indicator strip
        if (!isCompact)
        {
            double tagY = boardRect.Top + 6;
            if (snap.IsZoneActive)
            {
                var zFt = CreateText($"⚡ ZONE {snap.ZoneTimeRemainingSec:0.0}s · BANK ×{snap.ZoneBankedLines}", 12,
                    new SolidColorBrush(WpfColor.FromRgb(255, 232, 95)), HudTypeface);
                dc.DrawText(zFt, new WpfPoint(boardRect.Left + (boardRect.Width - zFt.Width) * 0.5, tagY));
                tagY += 18;
            }
            if (snap.SpeedSpikeSec > 0)
            {
                var sFt = CreateText($"▲ ×3 SPEED {snap.SpeedSpikeSec:0.0}s", 11,
                    new SolidColorBrush(WpfColor.FromRgb(255, 80, 110)), MonoTypeface);
                dc.DrawText(sFt, new WpfPoint(boardRect.Left + (boardRect.Width - sFt.Width) * 0.5, tagY));
                tagY += 16;
            }
            if (snap.HoldLockedSec > 0)
            {
                var hFt = CreateText($"🔒 HOLD {snap.HoldLockedSec:0.0}s", 11,
                    new SolidColorBrush(WpfColor.FromRgb(255, 200, 70)), MonoTypeface);
                dc.DrawText(hFt, new WpfPoint(boardRect.Left + (boardRect.Width - hFt.Width) * 0.5, tagY));
            }
        }

        // Player-only HOLD + NEXT 1-3 neon glass sidebar (skipped in 3-4P Focus mode so left-wing AI isn't overlapped!)
        if (isLeftBoard && ShowOpponent && (PlayerCount <= 2 || LayoutRatio == GameLayoutRatio.Equal))
        {
            double leftReserve = snap.PendingGarbage > 0 ? (isCompact ? 20 : 26) : 12;
            DrawLeftHoldAndNextPanel(dc, boardRect, thick + leftReserve, snap, accentColor);
        }

        if (!string.IsNullOrEmpty(statusOverlay) || snap.IsGameOver || snap.IsPaused)
        {
            string label = !string.IsNullOrEmpty(statusOverlay)
                ? statusOverlay
                : snap.IsGameOver ? "GAME OVER" : "PAUSED";
            bool isWin = label.Contains("WIN", StringComparison.OrdinalIgnoreCase) || label.Contains("勝") || label.Contains("#1");
            bool isPausedLbl = label.Contains("PAUS", StringComparison.OrdinalIgnoreCase) || label.Contains("暫停");
            bool isKo = !isWin && !isPausedLbl;
            dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(isKo ? (byte)190 : (byte)160, 5, 5, 16)), null, boardRect);
            if (isKo)
            {
                double cx = boardRect.Left + boardRect.Width * 0.5, cy = boardRect.Top + boardRect.Height * 0.46;
                double maxR = Math.Sqrt(boardRect.Width * boardRect.Width + boardRect.Height * boardRect.Height) * 0.55;
                var clip = new RectangleGeometry(boardRect); clip.Freeze();
                dc.PushClip(clip);
                var gPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(110, 255, 65, 105)), 3.0);
                var cPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(185, 255, 235, 245)), 1.0);
                double[] angs = [0.25, 0.92, 1.62, 2.34, 3.05, 3.78, 4.48, 5.22, 5.88];
                for (int i = 0; i < angs.Length; i++)
                {
                    var p0 = new WpfPoint(cx, cy);
                    for (int seg = 1; seg <= 3; seg++)
                    {
                        double a = angs[i] + ((i * 29 + seg * 17) % 9 - 4) * 0.04;
                        var p1 = new WpfPoint(cx + Math.Cos(a) * maxR * 0.34 * seg, cy + Math.Sin(a) * maxR * 0.34 * seg);
                        dc.DrawLine(gPen, p0, p1);
                        dc.DrawLine(cPen, p0, p1);
                        p0 = p1;
                    }
                }
                dc.Pop();
            }
            var overCol = isWin
                ? WpfColor.FromRgb(56, 255, 130)
                : isPausedLbl
                    ? accentColor
                    : WpfColor.FromRgb(255, 65, 95);
            DrawCenterBadge(dc, boardRect.Left + boardRect.Width * 0.5, boardRect.Top + boardRect.Height * 0.5,
                label, overCol, Colors.White, Math.Clamp(boardRect.Width * 0.14, 14, 38));
        }

        dc.Pop();
    }

    private void UpdateShiftAnim(ref ActiveShiftAnimation? anim, bool isLeft, double dt)
    {
        if (anim is null) return;
        anim.ElapsedSec += dt;
        double progress = anim.ElapsedSec / anim.TotalSec;

        if (!anim.CompletedBurstDone && progress >= 0.90)
        {
            anim.CompletedBurstDone = true;
            var rect = isLeft ? _leftBoardRect : _rightBoardRect;
            double cell = isLeft ? _leftCellSize : _rightCellSize;
            if (rect.Width > 1 && cell > 1)
            {
                if (isLeft) _leftShake = Math.Min(12, _leftShake + 4.5 * Math.Clamp(ShakeIntensity, 0, 2));
                foreach (int rowY in anim.OpportunityRows)
                {
                    _sweeps.Add(new RowSweepBand
                    {
                        RowRect = new Rect(rect.Left, rect.Top + rowY * cell, rect.Width, cell),
                        Life = 0,
                        MaxLife = 0.48,
                        ColorA = WpfColor.FromRgb(0, 245, 255),
                        ColorB = WpfColor.FromRgb(255, 232, 95),
                        Tier = 3,
                        FullWidthExtend = isLeft
                    });
                }

                for (int i = 0; i < 24 && _particles.Count < MaxParticles; i++)
                {
                    double px = rect.Left + _rng.NextDouble() * rect.Width;
                    double py = rect.Top + rect.Height * (0.45 + _rng.NextDouble() * 0.5);
                    _particles.Add(new Particle
                    {
                        X = px,
                        Y = py,
                        Vx = (_rng.NextDouble() - 0.5) * 180,
                        Vy = -95 - _rng.NextDouble() * 170,
                        Size = 3.5 + _rng.NextDouble() * 4.5,
                        Life = 0,
                        MaxLife = 0.38 + _rng.NextDouble() * 0.28,
                        Color = i % 2 == 0 ? WpfColor.FromRgb(0, 245, 255) : WpfColor.FromRgb(255, 245, 160),
                        Kind = i % 3 == 0 ? 0 : 3
                    });
                }
            }
        }

        if (anim.ElapsedSec >= anim.TotalSec)
            anim = null;
    }

    public void TriggerSlotLineClearEffect(int slot, TetrisClearedLineEvent ev, int boardW, int boardH)
    {
        if (PlayerCount <= 2)
        {
            TriggerLineClearEffect(slot == 0, ev, boardW, boardH);
            return;
        }
        if (slot < 0 || slot >= MaxSlots) return;
        var rect = _slotRects[slot];
        double cell = _slotCellSizes[slot];
        if (rect.Width <= 1 || cell <= 1) return;

        double intensity = Math.Clamp(VfxIntensity, 0.2, 2.0);
        int count = Math.Max(1, ev.LineCount);
        _slotShake[slot] = Math.Min(18, _slotShake[slot] + (2.0 + count * 1.4) * Math.Clamp(ShakeIntensity, 0, 2) * intensity);
        _slotClear[slot] = Math.Min(1.0, _slotClear[slot] + 0.35 + count * 0.14);
        _slotChromatic[slot] = Math.Min(10, _slotChromatic[slot] + (count >= 2 ? count * 2.2 : 1.0) * intensity);
        _pulseIntensity = Math.Min(2.4, _pulseIntensity + 0.3 + count * 0.18);

        for (int r = 0; r < ev.VisibleRows.Length; r++)
        {
            int rowY = ev.VisibleRows[r];
            double cy = rect.Top + (rowY + 0.5) * cell;
            byte[] rowCols = r < ev.RowColors.Length ? ev.RowColors[r] : [];
            var bandCol = SlotBorderColors[slot];
            _sweeps.Add(new RowSweepBand
            {
                RowRect = new Rect(rect.Left, rect.Top + rowY * cell, rect.Width, Math.Max(3, cell)),
                Life = 0,
                MaxLife = 0.24 + count * 0.04,
                ColorA = bandCol,
                ColorB = Colors.White,
                Tier = count,
                FullWidthExtend = false
            });

            int stride = cell < 14 ? 3 : 2;
            for (int x = 0; x < boardW && _particles.Count < MaxParticles; x += stride)
            {
                byte cid = x < rowCols.Length ? rowCols[x] : (byte)1;
                var pal = BlockPalette.GetValueOrDefault(cid, BlockPalette[(byte)TetrominoKind.I]);
                _particles.Add(new Particle
                {
                    X = rect.Left + (x + 0.5) * cell,
                    Y = cy,
                    Vx = (_rng.NextDouble() - 0.5) * 210 * intensity,
                    Vy = (-90 - _rng.NextDouble() * 140) * intensity,
                    Size = Math.Max(2.2, cell * 0.24),
                    Life = 0,
                    MaxLife = 0.34 + _rng.NextDouble() * 0.28,
                    Color = pal.Light,
                    Kind = _rng.Next(2) == 0 ? 0 : 3
                });
            }
        }

        string tag = !string.IsNullOrEmpty(ev.SpecialLabel) ? ev.SpecialLabel : count >= 4 ? "TETRIS!" : count == 3 ? "TRIPLE" : count == 2 ? "DOUBLE" : ev.Combo >= 2 ? $"{ev.Combo} COMBO" : string.Empty;
        if (!string.IsNullOrEmpty(tag))
            TriggerSlotBanner(slot, tag, SlotBorderColors[slot]);
    }

    public void TriggerSlotLockImpact(int slot, TetrisLockEvent ev)
    {
        if (PlayerCount <= 2)
        {
            TriggerLockImpact(slot == 0, ev);
            return;
        }
        if (!ev.WasHardDrop || slot < 0 || slot >= MaxSlots) return;
        var rect = _slotRects[slot];
        double cell = _slotCellSizes[slot];
        if (rect.Width <= 1 || cell <= 1) return;
        _slotShake[slot] = Math.Min(10, _slotShake[slot] + 1.8 * Math.Clamp(ShakeIntensity, 0, 2));
    }

    public void TriggerSlotAttackBeam(int fromSlot, int toSlot, int lines, byte accentColorId)
    {
        if (PlayerCount <= 2)
        {
            TriggerAttackBeam(fromSlot == 0, lines, accentColorId);
            return;
        }
        if (lines <= 0 || fromSlot < 0 || fromSlot >= MaxSlots || toSlot < 0 || toSlot >= MaxSlots) return;
        var src = _slotRects[fromSlot];
        var dst = _slotRects[toSlot];
        if (src.Width <= 1 || dst.Width <= 1) return;

        var beamCol = SlotBorderColors[fromSlot];
        const int maxActiveBeams = 18;
        if (_beams.Count >= maxActiveBeams) return;
        int bolts = Math.Min(Math.Clamp(lines >= 3 ? 2 : 1, 1, 2), maxActiveBeams - _beams.Count);
        for (int i = 0; i < bolts; i++)
        {
            var start = new WpfPoint(src.Left + src.Width * 0.5, src.Top + src.Height * (0.28 + _rng.NextDouble() * 0.44));
            var end = new WpfPoint(dst.Left + dst.Width * (0.25 + _rng.NextDouble() * 0.5), dst.Bottom - 6);
            var ctrl = new WpfPoint((start.X + end.X) * 0.5, Math.Min(start.Y, end.Y) - 65 - _rng.NextDouble() * 55);
            _beams.Add(new AttackBeam
            {
                Start = start,
                Control = ctrl,
                End = end,
                T = -i * 0.055,
                Duration = 0.28 + _rng.NextDouble() * 0.12,
                Color = beamCol,
                Lines = lines,
                TargetIsLeft = toSlot == 0,
                TargetSlot = toSlot
            });
        }
    }

    public void TriggerSlotGarbageFlash(int slot, int lines)
    {
        if (PlayerCount <= 2)
        {
            TriggerGarbageFlash(slot == 0, lines);
            return;
        }
        if (slot < 0 || slot >= MaxSlots) return;
        _slotDanger[slot] = Math.Min(1.0, _slotDanger[slot] + 0.55);
        _slotShake[slot] = Math.Min(14, _slotShake[slot] + (2.0 + lines * 0.9) * Math.Clamp(ShakeIntensity, 0, 2));
    }

    public void TriggerSlotBanner(int slot, string text, WpfColor color)
    {
        if (PlayerCount <= 2)
        {
            TriggerSkillBanner(slot == 0, text, color);
            return;
        }
        if (slot < 0 || slot >= MaxSlots) return;
        var rect = _slotRects[slot];
        double cell = _slotCellSizes[slot];
        if (rect.Width <= 1) return;
        _popups.Add(new FloatingText
        {
            Text = text,
            X = rect.Left + rect.Width * 0.5,
            Y = rect.Top + rect.Height * 0.34,
            Vy = -46,
            Life = 0,
            MaxLife = 1.05,
            Color = color,
            Size = Math.Clamp(cell * 1.05, 11, 28),
            Tier = 2
        });
    }

    private void DrawShiftFlightBlocks(DrawingContext dc, ActiveShiftAnimation anim, Rect boardRect, double canvasW, double canvasH, double cell, double spriteDrawSize)
    {
        double globalT = Math.Clamp(anim.ElapsedSec / anim.TotalSec, 0, 1);
        double boardCx = boardRect.Left + boardRect.Width * 0.5;
        double boardCy = boardRect.Top + boardRect.Height * 0.5;

        // Group moves by GroupId so every intact Tetris piece flies, hovers, and rotates as ONE rigid sculpture!
        var groups = anim.Moves
            .GroupBy(m => m.GroupId)
            .OrderBy(g => g.First().DelayNorm)
            .ToList();

        for (int gi = 0; gi < groups.Count; gi++)
        {
            var groupCells = groups[gi].ToList();
            if (groupCells.Count == 0) continue;
            var rep = groupCells[0];

            // Compute exact rigid source & destination centroids in screen space
            double srcCx = groupCells.Average(m => boardRect.Left + (m.FromX + 0.5) * cell);
            double srcCy = groupCells.Average(m => boardRect.Top + (m.FromY + 0.5) * cell);
            double dstCx = groupCells.Average(m => boardRect.Left + (m.ToX + 0.5) * cell);
            double dstCy = groupCells.Average(m => boardRect.Top + (m.ToY + 0.5) * cell);

            // Dramatic OUTSIDE-FRAME float position across the ENTIRE neon canvas!
            double spreadRadiusX = Math.Max(boardRect.Width * 0.72, Math.Min(canvasW * 0.44, boardRect.Width * 1.15));
            double spreadRadiusY = Math.Max(boardRect.Height * 0.48, canvasH * 0.42);
            double fx = Math.Clamp(boardCx + rep.FloatXNorm * spreadRadiusX, cell * 1.8, canvasW - cell * 1.8);
            double fy = Math.Clamp(boardCy + rep.FloatYNorm * spreadRadiusY, cell * 1.8, canvasH - cell * 1.8);

            // Ensure left/right wing pieces genuinely clear the outer neon board frame when room permits!
            if (Math.Abs(rep.FloatXNorm) >= 0.55 && boardRect.Left > cell * 3.5 && canvasW - boardRect.Right > cell * 3.5)
            {
                if (rep.FloatXNorm < 0)
                    fx = Math.Min(fx, boardRect.Left - cell * 1.9);
                else
                    fx = Math.Max(fx, boardRect.Right + cell * 1.9);
            }

            // Timing: staggered Lift -> Canvas-Wide Hover -> Rapid Sequential Whole-Piece Slam-In!
            double liftStart = (1.0 - rep.DelayNorm) * 0.08;
            double liftEnd = liftStart + 0.20;
            double slamDuration = Math.Clamp(0.26 - groups.Count * 0.002, 0.16, 0.26);
            double slamStart = 0.38 + rep.DelayNorm * Math.Max(0.08, 0.52 - slamDuration);
            double slamEnd = slamStart + slamDuration;

            double cx, cy, scale, rotDeg;
            double targetRot = rep.TargetRotationDeg;
            var pal = BlockPalette.GetValueOrDefault(rep.ColorId, BlockPalette[(byte)TetrominoKind.I]);

            if (globalT < liftStart)
            {
                cx = srcCx;
                cy = srcCy;
                scale = 1.0 + Math.Sin(globalT * 36) * 0.03;
                rotDeg = 0;
            }
            else if (globalT < liftEnd)
            {
                // Act 1: Soar dramatically OUTSIDE the neon frame!
                double u = (globalT - liftStart) / Math.Max(0.01, liftEnd - liftStart);
                double ease = 1 - Math.Pow(1 - u, 3);
                cx = srcCx + (fx - srcCx) * ease;
                cy = srcCy + (fy - srcCy) * ease;
                scale = 1.0 + ease * 0.26;
                rotDeg = ease * rep.ArcOffset * 16.0;
            }
            else if (globalT < slamStart)
            {
                // Act 2: Levitate outside the frame with breathing hover & gentle rigid spin
                double hoverT = globalT - liftEnd;
                cx = fx + Math.Sin(hoverT * 7.5 + gi) * cell * 0.28;
                cy = fy + Math.Cos(hoverT * 6.5 + gi * 0.8) * cell * 0.32;
                scale = 1.26 + Math.Sin(hoverT * 9.0 + gi) * 0.06;
                rotDeg = rep.ArcOffset * 16.0 + Math.Sin(hoverT * 7.0 + gi) * 12.0;
            }
            else if (globalT < slamEnd)
            {
                // Act 3: Whole intact piece dives back through the frame along a blazing curved Bezier arc!
                double u = (globalT - slamStart) / Math.Max(0.01, slamEnd - slamStart);
                double ease = Math.Pow(u * u * (3 - 2 * u), 1.22);

                double ctrlX = (fx + dstCx) * 0.5 + rep.ArcOffset * cell * 1.5;
                double ctrlY = Math.Min(fy, dstCy) - cell * 1.1;
                var pt = EvalQuadBezier(new WpfPoint(fx, fy), new WpfPoint(ctrlX, ctrlY), new WpfPoint(dstCx, dstCy), ease);
                cx = pt.X;
                cy = pt.Y;
                scale = 1.26 - ease * 0.26;
                rotDeg = (1.0 - ease) * rep.ArcOffset * 16.0 + ease * targetRot;

                // Soft glowing motion-blur trail ghost of the WHOLE piece centroid
                double tu = Math.Max(0, u - 0.10);
                double te = Math.Pow(tu * tu * (3 - 2 * tu), 1.22);
                var tpt = EvalQuadBezier(new WpfPoint(fx, fy), new WpfPoint(ctrlX, ctrlY), new WpfPoint(dstCx, dstCy), te);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(62, pal.Light.R, pal.Light.G, pal.Light.B)),
                    null, tpt, cell * 0.95, cell * 0.95);
            }
            else
            {
                // Act 4: Locked intact at exact destination (snap pop!)
                double after = (globalT - slamEnd) / 0.09;
                cx = dstCx;
                cy = dstCy;
                scale = after < 1.0 ? 1.0 + Math.Sin(after * Math.PI) * 0.22 : 1.0;
                rotDeg = targetRot;

                if (after < 0.75 && !ReducedFlashing)
                {
                    byte ringA = (byte)((1.0 - after) * 125);
                    double rad = cell * (0.7 + after * 0.8);
                    dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(ringA, pal.Light.R, pal.Light.G, pal.Light.B)), 1.6),
                        new WpfPoint(dstCx, dstCy), rad, rad);
                }
            }

            // Render every cell of this intact piece rigidly around its centroid!
            bool landed = globalT >= slamEnd;
            if (landed)
            {
                foreach (var mv in groupCells)
                {
                    if (!SpriteCache.TryGetValue(mv.ColorId, out var sprite)) continue;
                    double ox = (boardRect.Left + (mv.ToX + 0.5) * cell) - dstCx;
                    double oy = (boardRect.Top + (mv.ToY + 0.5) * cell) - dstCy;
                    dc.PushTransform(new TranslateTransform(cx + ox * scale, cy + oy * scale));
                    if (Math.Abs(scale - 1.0) > 0.005) dc.PushTransform(new ScaleTransform(scale, scale));
                    dc.DrawImage(sprite, new Rect(-spriteDrawSize * 0.5, -spriteDrawSize * 0.5, spriteDrawSize, spriteDrawSize));
                    if (mv.SpecialKind != SpecialCellKind.None)
                        DrawSpecialIcon(dc, new Rect(-cell * 0.5, -cell * 0.5, cell, cell), mv.SpecialKind);
                    if (Math.Abs(scale - 1.0) > 0.005) dc.Pop();
                    dc.Pop();
                }
            }
            else
            {
                dc.PushTransform(new TranslateTransform(cx, cy));
                if (Math.Abs(rotDeg) > 0.1) dc.PushTransform(new RotateTransform(rotDeg));
                if (Math.Abs(scale - 1.0) > 0.005) dc.PushTransform(new ScaleTransform(scale, scale));

                foreach (var mv in groupCells)
                {
                    if (!SpriteCache.TryGetValue(mv.ColorId, out var sprite)) continue;
                    double ox = (boardRect.Left + (mv.FromX + 0.5) * cell) - srcCx;
                    double oy = (boardRect.Top + (mv.FromY + 0.5) * cell) - srcCy;
                    dc.DrawImage(sprite, new Rect(ox - spriteDrawSize * 0.5, oy - spriteDrawSize * 0.5, spriteDrawSize, spriteDrawSize));
                    if (mv.SpecialKind != SpecialCellKind.None)
                        DrawSpecialIcon(dc, new Rect(ox - cell * 0.5, oy - cell * 0.5, cell, cell), mv.SpecialKind);
                }

                if (Math.Abs(scale - 1.0) > 0.005) dc.Pop();
                if (Math.Abs(rotDeg) > 0.1) dc.Pop();
                dc.Pop();
            }
        }
    }

    private void DrawAiHintOverlay(DrawingContext dc, TetrisSnapshot snap, AiMovePlan hint, TetrominoKind pieceKind, Rect boardRect, double cell)
    {
        // Board outline ALWAYS matches the currently falling piece 100%
        if (pieceKind == TetrominoKind.None) return;
        var cells = TetrisEngine.GetPieceCells(pieceKind, hint.TargetRotation);
        if (cells.Length == 0) return;

        // Separate, crystal-clear visual swap card when pressing Hold is even better!
        if (AiSuggestHold && snap.HoldLockedSec <= 0)
            DrawHoldSuggestionCard(dc, boardRect, cell, pieceKind, AiSuggestHoldKind, AiSuggestHoldDelta);

        int hy = Math.Max(-2, 0);
        while (CanPlaceOnVisibleSnapshot(snap, cells, hint.TargetX, hy + 1))
            hy++;

        bool aligned = snap.Active is not null &&
                       snap.Active.Kind == pieceKind &&
                       snap.Active.Rotation == hint.TargetRotation &&
                       snap.Active.X == hint.TargetX;

        double glowPulse = 0.65 + Math.Abs(Math.Sin(_clock.Elapsed.TotalSeconds * 5.2)) * 0.35;
        var col = aligned
            ? WpfColor.FromRgb(56, 255, 136)   // Emerald confirmation when aligned!
            : WpfColor.FromRgb(255, 220, 64);  // Warm golden guide otherwise

        var fill = new SolidColorBrush(WpfColor.FromArgb((byte)(glowPulse * (aligned ? 58 : 34)), col.R, col.G, col.B));
        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(glowPulse * 245), col.R, col.G, col.B)), Math.Max(1.6, cell * 0.08))
        {
            DashStyle = aligned ? DashStyles.Solid : new DashStyle([3, 2], 0)
        };

        foreach (var (cx, cy) in cells)
        {
            int gx = hint.TargetX + cx;
            int gy = hy + cy;
            if (gx < 0 || gx >= snap.Width || gy < 0 || gy >= snap.Height) continue;
            dc.DrawRoundedRectangle(fill, pen,
                new Rect(boardRect.Left + gx * cell + 1, boardRect.Top + gy * cell + 1, cell - 2, cell - 2), 3, 3);
        }

        if (aligned)
        {
            var okFt = CreateText("✓ PERFECT", Math.Clamp(cell * 0.42, 9, 13), new SolidColorBrush(col), HudTypeface);
            double tx = Math.Clamp(boardRect.Left + (hint.TargetX + 1.5) * cell - okFt.Width * 0.5, boardRect.Left + 4, boardRect.Right - okFt.Width - 4);
            double ty = Math.Max(boardRect.Top + 4, boardRect.Top + hy * cell - okFt.Height - 4);
            dc.DrawText(okFt, new WpfPoint(tx, ty));
        }
    }

    private void DrawHoldSuggestionCard(
        DrawingContext dc,
        Rect boardRect,
        double cell,
        TetrominoKind currentKind,
        TetrominoKind swapToKind,
        double scoreDelta)
    {
        bool strong = scoreDelta >= 1.5;
        double pulse = 0.65 + Math.Abs(Math.Sin(_clock.Elapsed.TotalSeconds * (strong ? 7.0 : 4.5))) * 0.35;
        var accent = strong
            ? WpfColor.FromRgb(255, 196, 40)    // Bright gold when BIG upgrade!
            : WpfColor.FromRgb(232, 121, 249);  // Vivid magenta-violet otherwise

        const double cardW = 136;
        const double cardH = 66;
        // Prefer placing cleanly to the LEFT outside the player's board so it never covers gameplay;
        // fall back inside top-left if window is narrow.
        double cardX = boardRect.Left - cardW - 22;
        double cardY = boardRect.Top + 8;
        if (cardX < 8)
        {
            cardX = boardRect.Left + 8;
            cardY = boardRect.Top + 10;
        }
        var cardRect = new Rect(cardX, cardY, cardW, cardH);

        // Soft outer bloom halo
        for (int i = 2; i >= 1; i--)
        {
            double inf = i * 3.0;
            byte ga = (byte)(pulse * (i == 2 ? 42 : 85));
            dc.DrawRoundedRectangle(null,
                new WpfPen(new SolidColorBrush(WpfColor.FromArgb(ga, accent.R, accent.G, accent.B)), 2.8),
                new Rect(cardRect.Left - inf, cardRect.Top - inf, cardRect.Width + inf * 2, cardRect.Height + inf * 2),
                10 + inf * 0.5, 10 + inf * 0.5);
        }

        // High-contrast dark glassy card body
        dc.DrawRoundedRectangle(
            new SolidColorBrush(WpfColor.FromArgb(232, 22, 12, 38)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(pulse * 255), accent.R, accent.G, accent.B)), 1.8),
            cardRect, 9, 9);

        // Top badge row: "建議 HOLD" + advantage score pill
        string header = strong ? "★ 強烈建議 HOLD" : "建議 HOLD";
        var hFt = CreateText(header, 10.5, new SolidColorBrush(accent), HudTypeface);
        dc.DrawText(hFt, new WpfPoint(cardRect.Left + 9, cardRect.Top + 6));

        var dFt = CreateText($"+{scoreDelta:0.0}", 9.5, WpfBrushes.White, MonoTypeface);
        dc.DrawText(dFt, new WpfPoint(cardRect.Right - dFt.Width - 9, cardRect.Top + 7));

        // Center visual piece swap row: [Current Mini]  ⇄  [Swap-To Mini]
        double miniY = cardRect.Top + 26;
        DrawMiniPieceSprite(dc, currentKind, new Rect(cardRect.Left + 10, miniY, 36, 22), dimmed: true);

        double arrowPulse = Math.Sin(_clock.Elapsed.TotalSeconds * 8.0) * 1.5;
        var arrFt = CreateText("⇄", 15, new SolidColorBrush(accent), HudTypeface);
        dc.DrawText(arrFt, new WpfPoint(cardRect.Left + (cardW - arrFt.Width) * 0.5 + arrowPulse, miniY + 1));

        DrawMiniPieceSprite(dc, swapToKind, new Rect(cardRect.Right - 46, miniY, 36, 22), dimmed: false);

        // Bottom crisp key hint pill
        var kFt = CreateText("按 C / Shift 交換", 9.5, new SolidColorBrush(WpfColor.FromRgb(236, 228, 255)), MonoTypeface);
        dc.DrawText(kFt, new WpfPoint(cardRect.Left + (cardW - kFt.Width) * 0.5, cardRect.Bottom - 16));
    }

    private static void DrawMiniPieceSprite(DrawingContext dc, TetrominoKind kind, Rect box, bool dimmed)
    {
        if (kind == TetrominoKind.None) return;
        var cells = TetrisEngine.GetPieceCells(kind, 0);
        if (cells.Length == 0) return;

        int minX = cells.Min(c => c.X), maxX = cells.Max(c => c.X);
        int minY = cells.Min(c => c.Y), maxY = cells.Max(c => c.Y);
        double pw = maxX - minX + 1, ph = maxY - minY + 1;
        double sz = Math.Floor(Math.Min(box.Width / Math.Max(pw, 2.2), box.Height / Math.Max(ph, 1.8)));
        sz = Math.Max(4, sz);
        double ox = box.Left + (box.Width - pw * sz) * 0.5;
        double oy = box.Top + (box.Height - ph * sz) * 0.5;

        var pal = BlockPalette.GetValueOrDefault((byte)kind, BlockPalette[(byte)TetrominoKind.I]);
        byte a = (byte)(dimmed ? 120 : 250);
        var fill = new SolidColorBrush(WpfColor.FromArgb(a, pal.Base.R, pal.Base.G, pal.Base.B));
        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), dimmed ? 0.6 : 1.1);
        var glow = dimmed ? null : new SolidColorBrush(WpfColor.FromArgb(95, pal.Glow.R, pal.Glow.G, pal.Glow.B));

        foreach (var (cx, cy) in cells)
        {
            double rx = ox + (cx - minX) * sz;
            double ry = oy + (cy - minY) * sz;
            if (glow is not null)
                dc.DrawRoundedRectangle(glow, null, new Rect(rx - 1.5, ry - 1.5, sz + 3, sz + 3), 2, 2);
            dc.DrawRoundedRectangle(fill, pen, new Rect(rx + 0.5, ry + 0.5, sz - 1, sz - 1), 1.5, 1.5);
        }
    }

    private static bool CanPlaceOnVisibleSnapshot(TetrisSnapshot snap, (int X, int Y)[] cells, int x, int y)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            int px = x + cells[i].X;
            int py = y + cells[i].Y;
            if (px < 0 || px >= snap.Width || py >= snap.Height) return false;
            if (py >= 0 && snap.VisibleCells[py * snap.Width + px] != 0) return false;
        }
        return true;
    }

    private void DrawLeftHoldAndNextPanel(DrawingContext dc, Rect boardRect, double rightGap, TetrisSnapshot snap, WpfColor accentColor)
    {
        double availLeft = boardRect.Left - rightGap - 10;
        if (availLeft < 52) return;

        double cardW = Math.Clamp(availLeft, 68, 86);
        double cardX = boardRect.Left - rightGap - cardW;
        double y = boardRect.Top;

        // 1. HOLD Card
        double holdH = Math.Clamp(cardW * 0.72, 50, 62);
        var holdRect = new Rect(cardX, y, cardW, holdH);
        bool suggestHold = AiSuggestHold && snap.HoldLockedSec <= 0;
        var holdBorder = suggestHold
            ? WpfColor.FromRgb(255, 224, 52)
            : snap.HoldLockedSec > 0
                ? WpfColor.FromRgb(255, 95, 115)
                : WpfColor.FromArgb(195, 56, 189, 248);

        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(215, 8, 12, 28)),
            new WpfPen(new SolidColorBrush(holdBorder), suggestHold ? 2.2 : 1.5), holdRect, 8, 8);
        var hLbl = CreateText("HOLD", 10.5, new SolidColorBrush(WpfColor.FromArgb(235, 195, 225, 255)), HudTypeface);
        dc.DrawText(hLbl, new WpfPoint(holdRect.Left + (holdRect.Width - hLbl.Width) * 0.5, holdRect.Top + 4));

        if (snap.HoldLockedSec > 0)
        {
            var lk = CreateText("🔒", 16, WpfBrushes.White, HudTypeface);
            dc.DrawText(lk, new WpfPoint(holdRect.Left + (holdRect.Width - lk.Width) * 0.5, holdRect.Top + 22));
        }
        else if (snap.HoldKind != TetrominoKind.None)
        {
            DrawMiniTetromino(dc, new Rect(holdRect.Left + 8, holdRect.Top + 20, holdRect.Width - 16, holdRect.Height - 25), snap.HoldKind, 1.0, maxBlockSize: 13);
        }

        // 2. NEXT Card (1..3 upcoming pieces!)
        y = holdRect.Bottom + 10;
        int slots = Math.Min(3, snap.NextQueue.Length);
        if (slots <= 0 && snap.BlindNextSec <= 0) return;

        double slotH = Math.Clamp(cardW * 0.56, 38, 48);
        double nextH = 24 + Math.Max(1, slots) * slotH + 6;
        if (y + nextH > boardRect.Bottom + 6)
        {
            slots = Math.Max(1, (int)((boardRect.Bottom + 6 - y - 28) / slotH));
            nextH = 24 + slots * slotH + 6;
        }

        var nextRect = new Rect(cardX, y, cardW, nextH);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(215, 8, 12, 28)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(205, accentColor.R, accentColor.G, accentColor.B)), 1.6), nextRect, 8, 8);
        var nLbl = CreateText("NEXT", 10.5, new SolidColorBrush(WpfColor.FromArgb(245, 240, 210, 255)), HudTypeface);
        dc.DrawText(nLbl, new WpfPoint(nextRect.Left + (nextRect.Width - nLbl.Width) * 0.5, nextRect.Top + 4));

        if (snap.BlindNextSec > 0)
        {
            var bFt = CreateText("???", 15, new SolidColorBrush(WpfColor.FromRgb(240, 171, 252)), HudTypeface);
            dc.DrawText(bFt, new WpfPoint(nextRect.Left + (nextRect.Width - bFt.Width) * 0.5, nextRect.Top + (nextRect.Height - bFt.Height) * 0.5 + 5));
            return;
        }

        for (int i = 0; i < slots; i++)
        {
            var kind = snap.NextQueue[i];
            if (kind == TetrominoKind.None) continue;
            var sRect = new Rect(nextRect.Left + 7, nextRect.Top + 22 + i * slotH, nextRect.Width - 14, slotH - 5);
            if (i == 0)
                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(36, accentColor.R, accentColor.G, accentColor.B)),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(88, accentColor.R, accentColor.G, accentColor.B)), 0.9), sRect, 6, 6);
            DrawMiniTetromino(dc, sRect, kind, i == 0 ? 1.0 : 0.85, maxBlockSize: i == 0 ? 14 : 11);
        }
    }

    private static void DrawMiniTetromino(DrawingContext dc, Rect bounds, TetrominoKind kind, double opacity = 1.0, double maxBlockSize = 14)
    {
        var cells = TetrisEngine.GetPieceCells(kind, 0);
        if (cells.Length == 0) return;
        int minX = cells.Min(c => c.X), maxX = cells.Max(c => c.X);
        int minY = cells.Min(c => c.Y), maxY = cells.Max(c => c.Y);
        double pw = maxX - minX + 1, ph = maxY - minY + 1;
        double sz = Math.Floor(Math.Min(bounds.Width / Math.Max(pw, 3.0), bounds.Height / Math.Max(ph, 2.0)));
        sz = Math.Clamp(sz, 4, maxBlockSize);
        double ox = bounds.Left + (bounds.Width - pw * sz) * 0.5;
        double oy = bounds.Top + (bounds.Height - ph * sz) * 0.5;
        var pal = BlockPalette.GetValueOrDefault((byte)kind, BlockPalette[(byte)TetrominoKind.I]);

        if (opacity < 0.99) dc.PushOpacity(opacity);
        var fill = new SolidColorBrush(WpfColor.FromArgb(240, pal.Base.R, pal.Base.G, pal.Base.B));
        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(230, pal.Light.R, pal.Light.G, pal.Light.B)), 1.0);
        foreach (var (cx, cy) in cells)
        {
            var r = new Rect(ox + (cx - minX) * sz + 0.5, oy + (cy - minY) * sz + 0.5, sz - 1, sz - 1);
            dc.DrawRoundedRectangle(fill, pen, r, 2, 2);
        }
        if (opacity < 0.99) dc.Pop();
    }

    private void DrawSpecialIcon(DrawingContext dc, Rect cellRect, SpecialCellKind kind)
    {
        double pulse = 0.72 + Math.Abs(Math.Sin(_clock.Elapsed.TotalSeconds * 6.5)) * 0.28;
        var (symbol, color) = kind switch
        {
            SpecialCellKind.Bomb3x3 => ("●", WpfColor.FromRgb(255, 65, 95)),
            SpecialCellKind.CrossLaser => ("✚", WpfColor.FromRgb(0, 250, 255)),
            _ => ("✦", WpfColor.FromRgb(110, 255, 165))
        };

        var glowPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(pulse * 225), color.R, color.G, color.B)), Math.Max(1.3, cellRect.Width * 0.08));
        dc.DrawRoundedRectangle(null, glowPen, new Rect(cellRect.Left + 2, cellRect.Top + 2, Math.Max(2, cellRect.Width - 4), Math.Max(2, cellRect.Height - 4)), 3, 3);
        var ft = CreateText(symbol, Math.Clamp(cellRect.Width * 0.56, 8, 20), WpfBrushes.White, HudTypeface);
        dc.DrawText(ft, new WpfPoint(cellRect.Left + (cellRect.Width - ft.Width) * 0.5, cellRect.Top + (cellRect.Height - ft.Height) * 0.5 - 0.5));
    }

    private void TrackActiveDropTrail(bool isLeft, TetrisSnapshot? snap, ref ActivePieceState? prev)
    {
        var cur = snap?.Active;
        if (snap is null || cur is null || cur.Kind == TetrominoKind.None || snap.IsGameOver)
        {
            prev = null;
            return;
        }

        if (prev is not null && prev.Kind == cur.Kind && prev.Rotation == cur.Rotation && prev.X == cur.X && cur.Y > prev.Y)
        {
            var pal = BlockPalette.GetValueOrDefault((byte)cur.Kind, BlockPalette[(byte)TetrominoKind.I]);
            var cells = TetrisEngine.GetPieceCells(cur.Kind, cur.Rotation);
            double life = (isLeft ? 0.24 : 0.34) * Math.Clamp(VfxIntensity, 0.6, 1.4);

            foreach (var (cx, cy) in cells)
            {
                if (_dropTrails.Count >= 160) break;
                int gx = cur.X + cx;
                if (gx < 0 || gx >= snap.Width) continue;
                int fromY = Math.Max(0, prev.Y + cy);
                int toY = Math.Min(snap.Height - 1, cur.Y + cy);
                if (toY < 0 || toY < fromY) continue;

                _dropTrails.Add(new DropTrail
                {
                    IsLeft = isLeft,
                    GridX = gx,
                    FromY = fromY,
                    ToY = toY,
                    BoardW = snap.Width,
                    BoardH = snap.Height,
                    Life = 0,
                    MaxLife = life,
                    Color = pal.Base
                });
            }
        }

        prev = cur;
    }

    private void DrawDropTrails(DrawingContext dc, bool isLeft, Rect boardRect, double cell, int bw, int bh)
    {
        double intensityAlpha = Math.Clamp(VfxIntensity, 0.3, 1.5);
        for (int i = 0; i < _dropTrails.Count; i++)
        {
            var tr = _dropTrails[i];
            if (tr.IsLeft != isLeft || tr.BoardW != bw || tr.BoardH != bh) continue;

            double norm = 1.0 - tr.Life / tr.MaxLife;
            if (norm <= 0) continue;

            double x = boardRect.Left + tr.GridX * cell + 1.5;
            double top = boardRect.Top + tr.FromY * cell;
            double height = Math.Max(cell, (tr.ToY - tr.FromY + 1) * cell);
            byte topA = (byte)Math.Clamp(norm * 22 * intensityAlpha, 0, 120);
            byte botA = (byte)Math.Clamp(norm * 95 * intensityAlpha, 0, 165);

            var grad = new LinearGradientBrush(
                WpfColor.FromArgb(topA, tr.Color.R, tr.Color.G, tr.Color.B),
                WpfColor.FromArgb(botA, tr.Color.R, tr.Color.G, tr.Color.B),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRoundedRectangle(grad, null, new Rect(x, top, Math.Max(2, cell - 3), height), 2, 2);
        }
    }

    private void DrawRowSweeps(DrawingContext dc, double canvasWidth)
    {
        for (int i = 0; i < _sweeps.Count; i++)
        {
            var s = _sweeps[i];
            double t = Math.Clamp(s.Life / s.MaxLife, 0, 1);
            double easeOut = 1 - Math.Pow(1 - t, 3);
            double alpha = (1 - t);

            double x = s.FullWidthExtend ? 0 : s.RowRect.Left;
            double width = s.FullWidthExtend ? canvasWidth : s.RowRect.Width;
            double cx = s.RowRect.Left + s.RowRect.Width * 0.5;
            double halfExpand = (s.FullWidthExtend ? canvasWidth : s.RowRect.Width) * 0.5 * easeOut;

            double drawX = Math.Max(x, cx - halfExpand);
            double drawW = Math.Min(width, halfExpand * 2);
            double bandH = s.RowRect.Height * (0.45 + s.Tier * 0.25) * (1 - t * 0.55);
            double cy = s.RowRect.Top + s.RowRect.Height * 0.5;

            var c = s.Tier >= 2 && (i % 2 == 1) ? s.ColorB : s.ColorA;
            var grad = new LinearGradientBrush(
                [
                    new GradientStop(WpfColor.FromArgb(0, c.R, c.G, c.B), 0.0),
                    new GradientStop(WpfColor.FromArgb((byte)(alpha * 195), c.R, c.G, c.B), 0.30),
                    new GradientStop(WpfColor.FromArgb((byte)(alpha * 255), 255, 255, 255), 0.50),
                    new GradientStop(WpfColor.FromArgb((byte)(alpha * 195), s.ColorB.R, s.ColorB.G, s.ColorB.B), 0.70),
                    new GradientStop(WpfColor.FromArgb(0, s.ColorB.R, s.ColorB.G, s.ColorB.B), 1.0)
                ],
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRectangle(grad, null, new Rect(drawX, cy - bandH * 0.5, drawW, bandH));
        }
    }

    private void DrawShockwaveRings(DrawingContext dc)
    {
        for (int i = 0; i < _rings.Count; i++)
        {
            var r = _rings[i];
            if (r.Life < 0) continue;
            double t = Math.Clamp(r.Life / r.MaxLife, 0, 1);
            double ease = 1 - Math.Pow(1 - t, 2.6);
            double rad = r.StartRadius + (r.EndRadius - r.StartRadius) * ease;
            byte a = (byte)((1 - t) * 210);
            var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, r.Color.R, r.Color.G, r.Color.B)), Math.Max(0.8, r.Thickness * (1 - t * 0.7)));

            if (r.HalfTopOnly)
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new WpfPoint(r.Cx - rad, r.Cy), false, false);
                    g.ArcTo(new WpfPoint(r.Cx + rad, r.Cy), new System.Windows.Size(rad, rad), 0, false, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, pen, geo);
            }
            else
            {
                dc.DrawEllipse(null, pen, new WpfPoint(r.Cx, r.Cy), rad, rad);
            }
        }
    }

    private void DrawImpactPillars(DrawingContext dc)
    {
        for (int i = 0; i < _pillars.Count; i++)
        {
            var p = _pillars[i];
            double t = Math.Clamp(p.Life / p.MaxLife, 0, 1);
            double h = p.MaxHeight * Math.Sin(t * Math.PI);
            byte a = (byte)((1 - t) * 140);
            var brush = new LinearGradientBrush(
                WpfColor.FromArgb(0, p.Color.R, p.Color.G, p.Color.B),
                WpfColor.FromArgb(a, p.Color.R, p.Color.G, p.Color.B),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRectangle(brush, null, new Rect(p.X - p.Width * 0.5, p.BottomY - h, p.Width, h));
        }
    }

    private void DrawAttackBeams(DrawingContext dc)
    {
        for (int i = 0; i < _beams.Count; i++)
        {
            var b = _beams[i];
            if (b.T < 0) continue;

            const int trailSteps = 9;
            for (int s = 0; s < trailSteps; s++)
            {
                double tt = Math.Clamp(b.T - s * 0.036, 0, 1);
                var pt = EvalQuadBezier(b.Start, b.Control, b.End, tt);
                double fade = 1.0 - s / (double)trailSteps;
                double rad = fade * (6.5 + b.Lines * 1.45) * Math.Clamp(VfxIntensity, 0.5, 1.6);
                byte alpha = (byte)(fade * 235);
                var col = s <= 1 ? Colors.White : b.Color;
                dc.DrawEllipse(GetCachedBrush(WpfColor.FromArgb(alpha, col.R, col.G, col.B)), null, pt, rad, rad);
            }
        }
    }

    private void DrawParticles(DrawingContext dc)
    {
        for (int i = 0; i < _particles.Count; i++)
        {
            var p = _particles[i];
            double norm = 1.0 - p.Life / p.MaxLife;
            double t = 1.0 - norm;
            byte a = (byte)(Math.Clamp(norm * 1.15, 0, 1) * 245);
            var col = WpfColor.FromArgb(a, p.Color.R, p.Color.G, p.Color.B);

            if (p.Kind == 2)
            {
                dc.DrawEllipse(GetCachedBrush(col), null, new WpfPoint(p.X, p.Y), p.Size * 0.5, p.Size * 0.5);
                continue;
            }

            if (p.Kind == 3)
            {
                // Velocity-aligned elongated neon spark streak
                var pen = GetCachedPen(col, Math.Max(1.2, p.Size * 0.35), roundCap: true);
                dc.DrawLine(pen, new WpfPoint(p.X, p.Y), new WpfPoint(p.X - p.Vx * 0.042, p.Y - p.Vy * 0.042));
                continue;
            }

            dc.PushTransform(new TranslateTransform(p.X, p.Y));
            dc.PushTransform(new RotateTransform(p.Rot * 57.2958));
            double scale = p.ScaleGrow > 0 ? (1.0 + t * p.ScaleGrow) : (0.55 + norm * 0.45);
            double half = p.Size * 0.5 * scale;
            if (p.Kind == 0 || p.Kind == 4)
            {
                dc.DrawRectangle(
                    GetCachedBrush(col),
                    GetCachedPen(WpfColor.FromArgb(a, 255, 255, 255), p.Kind == 4 ? 1.5 : 0.8),
                    new Rect(-half, -half, half * 2, half * 2));
            }
            else
            {
                dc.DrawRectangle(null, GetCachedPen(col, 1.4), new Rect(-half, -half, half * 2, half * 2));
            }
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawPopups(DrawingContext dc)
    {
        for (int i = 0; i < _popups.Count; i++)
        {
            var f = _popups[i];
            double t = Math.Clamp(f.Life / f.MaxLife, 0, 1);
            double norm = 1.0 - t;
            byte a = (byte)(Math.Clamp(norm * 1.6, 0, 1) * 255);

            // Elastic pop-in bounce scale for Triple / Tetris!
            double popScale = t < 0.14
                ? 0.55 + (t / 0.14) * (f.Tier >= 4 ? 0.72 : 0.58)
                : t < 0.28
                    ? (f.Tier >= 4 ? 1.27 : 1.13) - ((t - 0.14) / 0.14) * (f.Tier >= 4 ? 0.27 : 0.13)
                    : 1.0;

            var glowBrush = new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.65), f.Color.R, f.Color.G, f.Color.B));
            var mainBrush = new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255));
            var ftGlow = CreateText(f.Text, f.Size + 2.5, glowBrush, HudTypeface);
            var ftMain = CreateText(f.Text, f.Size, mainBrush, HudTypeface);

            dc.PushTransform(new TranslateTransform(f.X, f.Y));
            dc.PushTransform(new ScaleTransform(popScale, popScale));
            dc.DrawText(ftGlow, new WpfPoint(-ftGlow.Width * 0.5, -ftGlow.Height * 0.5 + 2));
            dc.DrawText(ftMain, new WpfPoint(-ftMain.Width * 0.5, -ftMain.Height * 0.5));
            dc.Pop();
            dc.Pop();
        }
    }

    private static void DrawCenterBadge(DrawingContext dc, double cx, double cy, string text, WpfColor outerColor, WpfColor innerColor, double size)
    {
        var glow = CreateText(text, size, new SolidColorBrush(WpfColor.FromArgb(145, outerColor.R, outerColor.G, outerColor.B)), HudTypeface);
        var main = CreateText(text, size, new SolidColorBrush(innerColor), HudTypeface);
        dc.DrawText(glow, new WpfPoint(cx - glow.Width * 0.5, cy - glow.Height * 0.5 + 3));
        dc.DrawText(main, new WpfPoint(cx - main.Width * 0.5, cy - main.Height * 0.5));
    }

    private static FormattedText CreateText(string text, double size, WpfBrush brush, Typeface typeface) =>
        new(text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, typeface, Math.Max(8, size), brush, 1.0);

    private static WpfPoint EvalQuadBezier(WpfPoint p0, WpfPoint p1, WpfPoint p2, double t)
    {
        double u = 1 - t;
        return new WpfPoint(
            u * u * p0.X + 2 * u * t * p1.X + t * t * p2.X,
            u * u * p0.Y + 2 * u * t * p1.Y + t * t * p2.Y);
    }

    private static WpfColor BlendColor(WpfColor a, WpfColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return WpfColor.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    private static WpfColor HsvToColor(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return WpfColor.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }
}

/// <summary>
/// Lightweight neon preview widget for HOLD / NEXT tetromino slots in the Games side HUD.
/// </summary>
public sealed class TetrominoPreviewControl : FrameworkElement
{
    public static readonly DependencyProperty PieceProperty = DependencyProperty.Register(
        nameof(Piece), typeof(TetrominoKind), typeof(TetrominoPreviewControl),
        new FrameworkPropertyMetadata(TetrominoKind.None, FrameworkPropertyMetadataOptions.AffectsRender));

    public TetrominoKind Piece
    {
        get => (TetrominoKind)GetValue(PieceProperty);
        set => SetValue(PieceProperty, value);
    }

    private static readonly Dictionary<TetrominoKind, WpfColor> ColorsMap = new()
    {
        [TetrominoKind.I] = WpfColor.FromRgb(0, 224, 255),
        [TetrominoKind.O] = WpfColor.FromRgb(255, 214, 10),
        [TetrominoKind.T] = WpfColor.FromRgb(235, 36, 255),
        [TetrominoKind.S] = WpfColor.FromRgb(58, 255, 78),
        [TetrominoKind.Z] = WpfColor.FromRgb(255, 42, 92),
        [TetrominoKind.J] = WpfColor.FromRgb(78, 108, 255),
        [TetrominoKind.L] = WpfColor.FromRgb(255, 128, 16)
    };

    protected override void OnRender(DrawingContext dc)
    {
        if (Piece == TetrominoKind.None) return;
        var cells = TetrisEngine.GetPieceCells(Piece, 0);
        if (cells.Length == 0) return;

        int minX = cells.Min(c => c.X);
        int maxX = cells.Max(c => c.X);
        int minY = cells.Min(c => c.Y);
        int maxY = cells.Max(c => c.Y);
        double pw = maxX - minX + 1;
        double ph = maxY - minY + 1;

        double w = ActualWidth > 0 ? ActualWidth : 64;
        double h = ActualHeight > 0 ? ActualHeight : 36;
        double cell = Math.Floor(Math.Min((w - 8) / Math.Max(pw, 2.5), (h - 6) / Math.Max(ph, 2)));
        cell = Math.Max(4, cell);

        double ox = (w - pw * cell) * 0.5;
        double oy = (h - ph * cell) * 0.5;
        var col = ColorsMap.GetValueOrDefault(Piece, Colors.Cyan);
        var fill = new SolidColorBrush(WpfColor.FromArgb(230, col.R, col.G, col.B));
        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(240, 255, 255, 255)), 1.0);
        var glow = new SolidColorBrush(WpfColor.FromArgb(65, col.R, col.G, col.B));

        foreach (var (cx, cy) in cells)
        {
            double rx = ox + (cx - minX) * cell;
            double ry = oy + (cy - minY) * cell;
            dc.DrawRoundedRectangle(glow, null, new Rect(rx - 2, ry - 2, cell + 4, cell + 4), 3, 3);
            dc.DrawRoundedRectangle(fill, pen, new Rect(rx + 0.5, ry + 0.5, cell - 1, cell - 1), 2, 2);
        }
    }
}
