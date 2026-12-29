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

    private struct AttackBeam
    {
        public WpfPoint Start, Control, End;
        public double T;
        public double Duration;
        public WpfColor Color;
        public int Lines;
        public bool TargetIsLeft;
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

    private ActivePieceState? _prevLeftActive;
    private ActivePieceState? _prevRightActive;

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
    private double _levelShiftHue;

    private Rect _leftBoardRect;
    private Rect _rightBoardRect;
    private double _leftCellSize;
    private double _rightCellSize;

    // Live state pulled each frame via delegate
    public Func<TetrisSnapshot?>? LeftSnapshotProvider { get; set; }
    public Func<TetrisSnapshot?>? RightSnapshotProvider { get; set; }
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

    public TetrisNeonCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        EnsureSpritesBaked();
        InitShards();
        Loaded += (_, _) => StartLoop();
        Unloaded += (_, _) => StopLoop();
    }

    private void StartLoop()
    {
        if (_hooked) return;
        _lastSeconds = _clock.Elapsed.TotalSeconds;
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
                TargetIsLeft = !fromLeftToRight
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

    private void OnFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;

        double cycleMult = ColorCycleEnabled ? Math.Clamp(ColorCycleSpeed, 0.2, 3.0) : 0.0;
        _hueTime += dt * cycleMult * (1.0 + _hueBoost);
        _hueBoost = Math.Max(0, _hueBoost - dt * 1.45);
        _gridScroll = (_gridScroll + dt * (0.28 + _pulseIntensity * 0.65)) % 1.0;
        _pulseIntensity = Math.Max(0, _pulseIntensity - dt * 1.55);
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
                if (b.TargetIsLeft) _leftDangerFlash = Math.Min(1.0, _leftDangerFlash + 0.4);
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

        // 4. Layout (Equal 1:1 vs Self Centered with Shrunk Opponent!)
        var leftSnap = LeftSnapshotProvider?.Invoke();
        var rightSnap = ShowOpponent ? RightSnapshotProvider?.Invoke() : null;
        ComputeLayout(w, h, leftSnap, rightSnap);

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

        // 13. Supernova Screen Flash (Tetris / Triple, suppressed when ReducedFlashing)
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
            double usableW = Math.Max(160, w - sidePad * 2 - gap);
            double slotW = usableW * 0.5;
            double cell = Math.Floor(Math.Min(Math.Min((slotW - 18) / lw, (slotW - 18) / rw), availH / Math.Max(lh, rh)));
            cell = Math.Max(5, cell);

            double leftW = cell * lw;
            double leftH = cell * lh;
            double rightW = cell * rw;
            double rightH = cell * rh;
            double totalPairW = leftW + gap + rightW;
            double startX = (w - totalPairW) * 0.5;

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
            byte pulseA = (byte)(36 + Math.Abs(Math.Sin(_clock.Elapsed.TotalSeconds * 6)) * 45);
            dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(pulseA, 255, 30, 65)), null,
                new Rect(boardRect.Left, boardRect.Top, boardRect.Width, cell * 3));
        }

        double bloomPad = cell * (6.0 / 36.0);
        double spriteDrawSize = cell + bloomPad * 2;
        for (int y = 0; y < snap.Height; y++)
        {
            int rowStart = y * snap.Width;
            double py = boardRect.Top + y * cell - bloomPad;
            for (int x = 0; x < snap.Width; x++)
            {
                byte cid = snap.VisibleCells[rowStart + x];
                if (cid == 0) continue;
                if (SpriteCache.TryGetValue(cid, out var sprite))
                    dc.DrawImage(sprite, new Rect(boardRect.Left + x * cell - bloomPad, py, spriteDrawSize, spriteDrawSize));
            }
        }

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
                foreach (var (cx, cy) in cells)
                {
                    int ax = snap.Active.X + cx;
                    int ay = snap.Active.Y + cy;
                    if (ax < 0 || ax >= snap.Width || ay < 0 || ay >= snap.Height) continue;
                    dc.DrawImage(activeSprite, new Rect(
                        boardRect.Left + ax * cell - bloomPad,
                        boardRect.Top + ay * cell - bloomPad,
                        spriteDrawSize, spriteDrawSize));
                }
            }
        }

        if (snap.PendingGarbage > 0)
        {
            double barW = isCompact ? 5 : 8;
            double barX = boardRect.Left - thick - barW - 4;
            double ratio = Math.Clamp(snap.PendingGarbage / 12.0, 0.08, 1.0);
            double barH = boardRect.Height * ratio;
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(90, 255, 25, 60)), null,
                new Rect(barX, boardRect.Top, barW, boardRect.Height), 3, 3);
            var gGrad = new LinearGradientBrush(
                WpfColor.FromRgb(255, 210, 40),
                WpfColor.FromRgb(255, 20, 70),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRoundedRectangle(gGrad, new WpfPen(WpfBrushes.White, 0.6),
                new Rect(barX, boardRect.Bottom - barH, barW, barH), 3, 3);

            var gText = CreateText($"+{snap.PendingGarbage}", isCompact ? 9 : 11, WpfBrushes.White, MonoTypeface);
            dc.DrawText(gText, new WpfPoint(barX - (gText.Width - barW) * 0.5, Math.Max(boardRect.Top - 2, boardRect.Bottom - barH - 16)));
        }

        if (!string.IsNullOrEmpty(statusOverlay) || snap.IsGameOver || snap.IsPaused)
        {
            string label = !string.IsNullOrEmpty(statusOverlay)
                ? statusOverlay
                : snap.IsGameOver ? "GAME OVER" : "PAUSED";
            dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb(165, 5, 5, 16)), null, boardRect);
            var overCol = label.Contains("WIN", StringComparison.OrdinalIgnoreCase) || label.Contains("勝")
                ? WpfColor.FromRgb(56, 255, 130)
                : label.Contains("PAUS", StringComparison.OrdinalIgnoreCase) || label.Contains("暫停")
                    ? accentColor
                    : WpfColor.FromRgb(255, 65, 95);
            DrawCenterBadge(dc, boardRect.Left + boardRect.Width * 0.5, boardRect.Top + boardRect.Height * 0.5,
                label, overCol, Colors.White, Math.Clamp(boardRect.Width * 0.14, 14, 38));
        }

        dc.Pop();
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
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(alpha, col.R, col.G, col.B)), null, pt, rad, rad);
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
                dc.DrawEllipse(new SolidColorBrush(col), null, new WpfPoint(p.X, p.Y), p.Size * 0.5, p.Size * 0.5);
                continue;
            }

            if (p.Kind == 3)
            {
                // Velocity-aligned elongated neon spark streak
                var pen = new WpfPen(new SolidColorBrush(col), Math.Max(1.2, p.Size * 0.35))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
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
                    new SolidColorBrush(col),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), p.Kind == 4 ? 1.5 : 0.8),
                    new Rect(-half, -half, half * 2, half * 2));
            }
            else
            {
                dc.DrawRectangle(null, new WpfPen(new SolidColorBrush(col), 1.4), new Rect(-half, -half, half * 2, half * 2));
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
