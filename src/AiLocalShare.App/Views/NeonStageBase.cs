using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AiLocalShare.Core.Games;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// Shared 60fps WPF neon rendering base providing 3D perspective tunnel, drifting shards,
/// 3-track HSV color cycling, particle pool, shockwave rings, laser sweep bands,
/// quadratic Bezier attack beams, screen shake, chromatic split, global flash,
/// floating elastic popups, and live VFX tuning properties.
/// </summary>
public abstract class NeonStageBase : FrameworkElement
{
    protected struct BgShard
    {
        public double X, Y, Z;
        public double SpeedZ;
        public double Rot, RotSpeed;
        public double Size;
        public double HueOffset;
        public int Shape;
    }

    protected struct Particle
    {
        public double X, Y;
        public double Vx, Vy;
        public double OriginX, OriginY;
        public double Size;
        public double Life, MaxLife;
        public double Rot, RotSpeed;
        public double ScaleGrow;
        public double BounceFloorY;
        public double SwirlRate;
        public int BouncesLeft;
        public WpfColor Color;
        // 0=solid square, 1=wireframe square, 2=glow dot, 3=streak spark, 4=z-shard quad,
        // 5=diamond shard, 6=vortex orb, 7=ribbon comet, 8=twinkle star, 9=3D glass shard, 10=bouncing ember
        public int Kind;
    }

    protected struct ShockwaveRing
    {
        public double Cx, Cy;
        public double StartRadius, EndRadius;
        public double Life, MaxLife;
        public double Thickness;
        public WpfColor Color;
        public bool Diamond;
    }

    protected struct LaserLineFx
    {
        public WpfPoint Start, End;
        public double Life, MaxLife;
        public double Thickness;
        public WpfColor Color;
        public bool JaggedLightning;
        public int Seed;
    }

    protected struct AttackBeam
    {
        public WpfPoint Start, Control, End;
        public double T, Duration;
        public WpfColor Color;
        public int Power;
        public bool TargetIsLeft;
    }

    protected struct FloatingText
    {
        public string Text;
        public double X, Y, Vy;
        public double Life, MaxLife;
        public WpfColor Color;
        public double Size;
        public int Tier;
    }

    protected struct StarburstGlint
    {
        public double Cx, Cy;
        public double MaxRadius;
        public double Life, MaxLife;
        public double Rot;
        public WpfColor Color;
        public int Points;
    }

    protected struct EnergySweepBand
    {
        public Rect Rect;
        public double Life, MaxLife;
        public WpfColor ColorA, ColorB;
        public bool Vertical;
    }

    protected static readonly Typeface HudTypeface = new(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    protected static readonly Typeface MonoTypeface = new(new System.Windows.Media.FontFamily("Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    protected const int MaxParticles = 1800;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastSeconds;
    private double _nextFrameSec;
    private TimeSpan _lastRenderTime = TimeSpan.MinValue;
    private bool _hooked;

    protected readonly Random Rng = new();
    protected readonly BgShard[] Shards = new BgShard[54];
    protected readonly List<Particle> Particles = new(1024);
    protected readonly List<ShockwaveRing> Rings = new(32);
    protected readonly List<LaserLineFx> Lasers = new(32);
    protected readonly List<AttackBeam> Beams = new(24);
    protected readonly List<FloatingText> Popups = new(28);
    protected readonly List<StarburstGlint> Starbursts = new(48);
    protected readonly List<EnergySweepBand> Sweeps = new(24);

    protected double HueTime;
    protected double GridScroll;
    protected double PulseIntensity;
    protected double HueBoost;
    protected double LeftShake;
    protected double RightShake;
    protected double LeftClearFlash;
    protected double RightClearFlash;
    protected double LeftDangerFlash;
    protected double RightDangerFlash;
    protected double LeftChromatic;
    protected double RightChromatic;
    protected double GlobalScreenFlash;
    protected double SpotlightDim;
    protected double RainbowFrameTimer;
    protected double LevelShiftHue;

    protected Rect LeftBoardRect;
    protected Rect RightBoardRect;
    protected double LeftCellSize;
    protected double RightCellSize;

    // Live shared HUD / VFX properties
    public bool ShowOpponent { get; set; } = true;
    public GameLayoutRatio LayoutRatio { get; set; } = GameLayoutRatio.FocusSelf;
    public string LeftTitle { get; set; } = "YOU";
    public string RightTitle { get; set; } = "OPPONENT";
    public string RightBadge { get; set; } = string.Empty;
    public string CenterOverlayText { get; set; } = string.Empty;
    public string LeftStatusOverlay { get; set; } = string.Empty;
    public string RightStatusOverlay { get; set; } = string.Empty;

    public bool ColorCycleEnabled { get; set; } = true;
    public double ColorCycleSpeed { get; set; } = 1.0;
    public bool ReducedFlashing { get; set; }
    public double VfxIntensity { get; set; } = 1.0;
    public double ShakeIntensity { get; set; } = 1.0;
    public bool EnableSweepAndRings { get; set; } = true;
    public bool EnableChromaticSplit { get; set; } = true;
    public bool EnableZAxisShards { get; set; } = true;
    public GameVfxPreset VfxPreset { get; set; } = GameVfxPreset.NeonOverdrive;
    public bool ShowAiHint { get; set; }
    public int TargetFps { get; set; } = 60;

    protected NeonStageBase()
    {
        ClipToBounds = true;
        Focusable = true;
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
        for (int i = 0; i < Shards.Length; i++)
        {
            Shards[i] = new BgShard
            {
                X = Rng.NextDouble() * 2.2 - 1.1,
                Y = Rng.NextDouble() * 2.0 - 1.0,
                Z = Rng.NextDouble() * 0.9 + 0.1,
                SpeedZ = 0.042 + Rng.NextDouble() * 0.07,
                Rot = Rng.NextDouble() * Math.PI * 2,
                RotSpeed = (Rng.NextDouble() - 0.5) * 2.2,
                Size = 6 + Rng.NextDouble() * 14,
                HueOffset = Rng.NextDouble() * 360,
                Shape = Rng.Next(3)
            };
        }
    }

    public virtual void TriggerBanner(bool isLeft, string text, WpfColor color, double size = 24, int tier = 3)
    {
        var rect = isLeft ? LeftBoardRect : RightBoardRect;
        if (rect.Width <= 1) return;
        Popups.Add(new FloatingText
        {
            Text = text,
            X = rect.Left + rect.Width * 0.5,
            Y = rect.Top + rect.Height * 0.34,
            Vy = -42,
            Life = 0,
            MaxLife = tier >= 4 ? 1.5 : 1.15,
            Color = color,
            Size = size,
            Tier = tier
        });
    }

    public void TriggerAttackBeam(bool fromLeftToRight, int power, WpfColor color)
    {
        if (!ShowOpponent || LeftBoardRect.Width <= 1 || RightBoardRect.Width <= 1) return;
        var src = fromLeftToRight ? LeftBoardRect : RightBoardRect;
        var dst = fromLeftToRight ? RightBoardRect : LeftBoardRect;
        var p0 = new WpfPoint(src.Left + src.Width * 0.5, src.Top + src.Height * 0.45);
        var p2 = new WpfPoint(dst.Left + dst.Width * 0.5, dst.Top + dst.Height * 0.22);
        var p1 = new WpfPoint((p0.X + p2.X) * 0.5, Math.Min(p0.Y, p2.Y) - 95 - Rng.NextDouble() * 40);
        Beams.Add(new AttackBeam
        {
            Start = p0,
            Control = p1,
            End = p2,
            T = 0,
            Duration = 0.42,
            Color = color,
            Power = power,
            TargetIsLeft = !fromLeftToRight
        });
    }

    public void TriggerOffsetClash(WpfColor colorA, WpfColor colorB)
    {
        double cx = (LeftBoardRect.Right + RightBoardRect.Left) * 0.5;
        double cy = LeftBoardRect.Top + LeftBoardRect.Height * 0.4;
        if (cx <= 0) { cx = ActualWidth * 0.5; cy = ActualHeight * 0.45; }
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 8, EndRadius = 110, Life = 0, MaxLife = 0.42, Thickness = 5, Color = Colors.White });
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 12, EndRadius = 160, Life = -0.05, MaxLife = 0.52, Thickness = 3.5, Color = colorA });
        SpawnRadialSparks(cx, cy, 26, colorA, 220, 420);
        SpawnRadialSparks(cx, cy, 26, colorB, 220, 420);
        Popups.Add(new FloatingText { Text = "OFFSET!", X = cx, Y = cy - 16, Vy = -38, Life = 0, MaxLife = 0.95, Color = Colors.Cyan, Size = 22, Tier = 3 });
    }

    protected void SpawnRadialSparks(double cx, double cy, int count, WpfColor color, double minSpeed, double maxSpeed, int kind = 3)
    {
        double intensity = Math.Clamp(VfxIntensity, 0.2, 2.0);
        int n = Math.Clamp((int)Math.Round(count * intensity), 2, 160);
        for (int i = 0; i < n && Particles.Count < MaxParticles; i++)
        {
            double ang = Rng.NextDouble() * Math.PI * 2;
            double spd = minSpeed + Rng.NextDouble() * (maxSpeed - minSpeed);
            Particles.Add(new Particle
            {
                X = cx,
                Y = cy,
                OriginX = cx,
                OriginY = cy,
                Vx = Math.Cos(ang) * spd,
                Vy = Math.Sin(ang) * spd,
                Size = kind == 9 ? 5.0 + Rng.NextDouble() * 6.5 : 2.5 + Rng.NextDouble() * 4.5,
                Life = 0,
                MaxLife = kind == 8 ? 0.95 + Rng.NextDouble() * 0.65 : 0.35 + Rng.NextDouble() * 0.50,
                Rot = ang,
                RotSpeed = (Rng.NextDouble() - 0.5) * 11,
                ScaleGrow = EnableZAxisShards && (kind == 4 || kind == 9) ? 1.6 + Rng.NextDouble() * 1.9 : 0,
                Color = color,
                Kind = kind
            });
        }
    }

    protected void SpawnCoolParticleBurst(double cx, double cy, int tier, WpfColor primary, WpfColor secondary, double floorY, bool includeVortex = true)
    {
        double intensity = Math.Clamp(VfxIntensity, 0.2, 2.0);
        // 1. Ribbon Comets (fast glowing meteors)
        int comets = Math.Clamp((int)Math.Round((2 + tier * 2) * intensity), 2, 18);
        for (int i = 0; i < comets && Particles.Count < MaxParticles; i++)
        {
            double ang = Rng.NextDouble() * Math.PI * 2;
            double spd = 210 + Rng.NextDouble() * (160 + tier * 55);
            Particles.Add(new Particle
            {
                X = cx, Y = cy, OriginX = cx, OriginY = cy,
                Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd,
                Size = 2.6 + Rng.NextDouble() * 2.2,
                Life = 0, MaxLife = 0.38 + Rng.NextDouble() * 0.28,
                Rot = ang, Color = i % 2 == 0 ? primary : Colors.White, Kind = 7
            });
        }

        // 2. Twinkle 4-Point Stars (float softly for long afterglow!)
        int stars = Math.Clamp((int)Math.Round((2 + tier * 2) * intensity), 2, 20);
        for (int i = 0; i < stars && Particles.Count < MaxParticles; i++)
        {
            double ang = Rng.NextDouble() * Math.PI * 2;
            double spd = 35 + Rng.NextDouble() * (85 + tier * 25);
            Particles.Add(new Particle
            {
                X = cx, Y = cy, OriginX = cx, OriginY = cy,
                Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd - 35,
                Size = 4.2 + Rng.NextDouble() * (4.0 + tier * 0.8),
                Life = 0, MaxLife = 0.85 + Rng.NextDouble() * 0.65,
                Rot = Rng.NextDouble() * Math.PI, RotSpeed = (Rng.NextDouble() - 0.5) * 4.5,
                Color = i % 3 == 0 ? Colors.White : (i % 2 == 0 ? secondary : primary), Kind = 8
            });
        }

        // 3. Vortex Orbs (spiral outward on tier >= 2!)
        if (includeVortex && tier >= 2)
        {
            int vortex = Math.Clamp((int)Math.Round((2 + tier) * intensity), 2, 12);
            for (int i = 0; i < vortex && Particles.Count < MaxParticles; i++)
            {
                double ang = (i / (double)vortex) * Math.PI * 2 + Rng.NextDouble() * 0.4;
                double spd = 95 + Rng.NextDouble() * 110;
                Particles.Add(new Particle
                {
                    X = cx, Y = cy, OriginX = cx, OriginY = cy,
                    Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd,
                    Size = 3.8 + Rng.NextDouble() * 2.5,
                    Life = 0, MaxLife = 0.62 + Rng.NextDouble() * 0.35,
                    SwirlRate = (i % 2 == 0 ? 1 : -1) * (4.2 + Rng.NextDouble() * 2.6),
                    Color = i % 2 == 0 ? primary : secondary, Kind = 6
                });
            }
        }

        // 4. Bouncing Embers (bounce off bottom frame on tier >= 2!)
        if (tier >= 2 && floorY > cy)
        {
            int embers = Math.Clamp((int)Math.Round((2 + tier) * intensity), 2, 12);
            for (int i = 0; i < embers && Particles.Count < MaxParticles; i++)
            {
                double vx = (Rng.NextDouble() - 0.5) * 260;
                double vy = -120 - Rng.NextDouble() * 190;
                Particles.Add(new Particle
                {
                    X = cx, Y = cy, Vx = vx, Vy = vy,
                    BounceFloorY = floorY - 3, BouncesLeft = 2,
                    Size = 2.6 + Rng.NextDouble() * 2.2,
                    Life = 0, MaxLife = 0.95 + Rng.NextDouble() * 0.45,
                    Color = i % 2 == 0 ? WpfColor.FromRgb(255, 240, 120) : primary, Kind = 10
                });
            }
        }

        // 5. 3D Translucent Glass Shards (zoom toward screen on tier >= 3!)
        if (tier >= 3 && EnableZAxisShards)
        {
            int shards = Math.Clamp((int)Math.Round(tier * intensity), 1, 10);
            for (int i = 0; i < shards && Particles.Count < MaxParticles; i++)
            {
                double ang = Rng.NextDouble() * Math.PI * 2;
                double spd = 130 + Rng.NextDouble() * 190;
                Particles.Add(new Particle
                {
                    X = cx, Y = cy, Vx = Math.Cos(ang) * spd, Vy = Math.Sin(ang) * spd,
                    Size = 6.0 + Rng.NextDouble() * 6.0,
                    Life = 0, MaxLife = 0.55 + Rng.NextDouble() * 0.35,
                    Rot = Rng.NextDouble() * Math.PI, RotSpeed = (Rng.NextDouble() - 0.5) * 14,
                    ScaleGrow = 1.8 + Rng.NextDouble() * 1.6,
                    Color = i % 2 == 0 ? primary : secondary, Kind = 9
                });
            }
        }
    }

    protected void SpawnImplosionParticles(double targetX, double targetY, int count, WpfColor color, double startRadius)
    {
        for (int i = 0; i < count && Particles.Count < MaxParticles; i++)
        {
            double ang = Rng.NextDouble() * Math.PI * 2;
            double r = startRadius * (0.7 + Rng.NextDouble() * 0.6);
            double sx = targetX + Math.Cos(ang) * r;
            double sy = targetY + Math.Sin(ang) * r;
            double life = 0.28 + Rng.NextDouble() * 0.14;
            Particles.Add(new Particle
            {
                X = sx, Y = sy,
                Vx = (targetX - sx) / life,
                Vy = (targetY - sy) / life,
                Size = 3.2 + Rng.NextDouble() * 2.8,
                Life = 0, MaxLife = life,
                Color = i % 2 == 0 ? Colors.White : color, Kind = 7
            });
        }
    }

    protected void AddScreenImpact(bool isLeft, double shake, double pulse, double flash, double chromatic = 0, double hueBoostAdd = 0.4, bool rainbow = false)
    {
        double intensity = Math.Clamp(VfxIntensity, 0.2, 2.0);
        double flashScale = ReducedFlashing ? 0.2 : 1.0;
        double shakeMult = Math.Clamp(ShakeIntensity, 0.0, 2.0) * intensity;

        PulseIntensity = Math.Min(2.4, PulseIntensity + pulse * intensity * flashScale);
        HueBoost = Math.Min(5.0, HueBoost + hueBoostAdd * intensity);

        if (isLeft)
        {
            LeftShake = Math.Min(24, LeftShake + shake * shakeMult);
            LeftClearFlash = Math.Min(1.0, LeftClearFlash + flash * intensity * flashScale);
            if (EnableChromaticSplit && !ReducedFlashing && chromatic > 0)
                LeftChromatic = Math.Min(14, LeftChromatic + chromatic * intensity);
        }
        else
        {
            RightShake = Math.Min(18, RightShake + shake * shakeMult * 0.72);
            RightClearFlash = Math.Min(1.0, RightClearFlash + flash * intensity * flashScale * 0.85);
            if (EnableChromaticSplit && !ReducedFlashing && chromatic > 0)
                RightChromatic = Math.Min(10, RightChromatic + chromatic * intensity * 0.75);
        }

        if (rainbow)
        {
            RainbowFrameTimer = Math.Max(RainbowFrameTimer, 1.05 * Math.Clamp(intensity, 0.6, 1.5));
            if (!ReducedFlashing)
                GlobalScreenFlash = Math.Min(0.55, GlobalScreenFlash + 0.28 * intensity);
        }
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
        double dt = Math.Clamp(now - _lastSeconds, 0, 0.05);
        _lastSeconds = now;

        double cycleMult = ColorCycleEnabled ? Math.Clamp(ColorCycleSpeed, 0.3, 2.5) : 0;
        HueTime += dt * (cycleMult + HueBoost * 0.9);
        GridScroll = (GridScroll + dt * (0.28 + PulseIntensity * 0.55)) % 1.0;

        PulseIntensity = Math.Max(0, PulseIntensity - dt * 1.9);
        HueBoost = Math.Max(0, HueBoost - dt * 3.0);
        LeftShake = Math.Max(0, LeftShake - dt * 32);
        RightShake = Math.Max(0, RightShake - dt * 28);
        LeftClearFlash = Math.Max(0, LeftClearFlash - dt * 2.8);
        RightClearFlash = Math.Max(0, RightClearFlash - dt * 2.8);
        LeftDangerFlash = Math.Max(0, LeftDangerFlash - dt * 2.2);
        RightDangerFlash = Math.Max(0, RightDangerFlash - dt * 2.2);
        LeftChromatic = Math.Max(0, LeftChromatic - dt * 28);
        RightChromatic = Math.Max(0, RightChromatic - dt * 24);
        GlobalScreenFlash = Math.Max(0, GlobalScreenFlash - dt * 2.6);
        SpotlightDim = Math.Max(0, SpotlightDim - dt * 1.9);
        RainbowFrameTimer = Math.Max(0, RainbowFrameTimer - dt);

        double speedBoost = 1.0 + PulseIntensity * 2.4;
        for (int i = 0; i < Shards.Length; i++)
        {
            ref var s = ref Shards[i];
            s.Z -= s.SpeedZ * speedBoost * dt;
            s.Rot += s.RotSpeed * dt;
            if (s.Z <= 0.05)
            {
                s.Z = 1.0;
                s.X = Rng.NextDouble() * 2.2 - 1.1;
                s.Y = Rng.NextDouble() * 2.0 - 1.0;
                s.HueOffset = Rng.NextDouble() * 360;
            }
        }

        for (int i = Particles.Count - 1; i >= 0; i--)
        {
            var p = Particles[i];
            p.Life += dt;
            if (p.Life >= p.MaxLife) { Particles.RemoveAt(i); continue; }

            if (p.Kind == 6) // Vortex Orb: spiral swirl velocity rotation!
            {
                double cs = Math.Cos(p.SwirlRate * dt);
                double sn = Math.Sin(p.SwirlRate * dt);
                double nvx = p.Vx * cs - p.Vy * sn;
                double nvy = p.Vx * sn + p.Vy * cs;
                p.Vx = nvx * 1.015;
                p.Vy = nvy * 1.015;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
            }
            else if (p.Kind == 8) // Twinkle Star: ultra-low gravity, graceful float
            {
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Vx *= 0.94;
                p.Vy = p.Vy * 0.94 + 24 * dt;
                p.Rot += p.RotSpeed * dt;
            }
            else if (p.Kind == 10) // Bouncing Ember: rebounds off board bottom!
            {
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Vy += 520 * dt;
                if (p.BouncesLeft > 0 && p.Y >= p.BounceFloorY && p.Vy > 0)
                {
                    p.Y = p.BounceFloorY;
                    p.Vy = -p.Vy * 0.58;
                    p.Vx *= 0.78;
                    p.BouncesLeft--;
                }
            }
            else
            {
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Vy += (p.Kind == 4 || p.Kind == 9 ? 110 : p.Kind == 7 ? 180 : 340) * dt;
                p.Vx *= p.Kind == 3 || p.Kind == 7 ? 0.96 : 0.985;
                p.Rot += p.RotSpeed * dt;
            }
            Particles[i] = p;
        }

        for (int i = Rings.Count - 1; i >= 0; i--)
        {
            var r = Rings[i];
            r.Life += dt;
            if (r.Life >= r.MaxLife) { Rings.RemoveAt(i); continue; }
            Rings[i] = r;
        }

        for (int i = Lasers.Count - 1; i >= 0; i--)
        {
            var l = Lasers[i];
            l.Life += dt;
            if (l.Life >= l.MaxLife) { Lasers.RemoveAt(i); continue; }
            Lasers[i] = l;
        }

        for (int i = Beams.Count - 1; i >= 0; i--)
        {
            var b = Beams[i];
            b.T += dt / b.Duration;
            if (b.T >= 1.0)
            {
                if (b.TargetIsLeft) { LeftDangerFlash = Math.Min(1, LeftDangerFlash + 0.55); LeftShake = Math.Min(16, LeftShake + 5 * ShakeIntensity); }
                else { RightDangerFlash = Math.Min(1, RightDangerFlash + 0.55); RightShake = Math.Min(16, RightShake + 4 * ShakeIntensity); }
                SpawnRadialSparks(b.End.X, b.End.Y, 14, b.Color, 80, 260);
                Beams.RemoveAt(i);
                continue;
            }
            Beams[i] = b;
        }

        for (int i = Popups.Count - 1; i >= 0; i--)
        {
            var f = Popups[i];
            f.Life += dt;
            if (f.Life >= f.MaxLife) { Popups.RemoveAt(i); continue; }
            f.Y += f.Vy * dt;
            f.Vy *= 0.94;
            Popups[i] = f;
        }

        for (int i = Starbursts.Count - 1; i >= 0; i--)
        {
            var g = Starbursts[i];
            g.Life += dt;
            if (g.Life >= g.MaxLife) { Starbursts.RemoveAt(i); continue; }
            g.Rot += dt * 1.6;
            Starbursts[i] = g;
        }

        for (int i = Sweeps.Count - 1; i >= 0; i--)
        {
            var sw = Sweeps[i];
            sw.Life += dt;
            if (sw.Life >= sw.MaxLife) { Sweeps.RemoveAt(i); continue; }
            Sweeps[i] = sw;
        }

        OnGameFrameTick(dt);
        InvalidateVisual();
    }

    protected virtual void OnGameFrameTick(double dt) { }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        double bgHue = (228 + HueTime * 11 + LevelShiftHue) % 360;
        double gridHue = (195 + HueTime * 20 + LevelShiftHue) % 360;
        double accentHue = (305 + HueTime * 24 + LevelShiftHue) % 360;

        var topBg = HsvToColor(bgHue, 0.72, 0.085);
        var midBg = HsvToColor((bgHue + 28) % 360, 0.65, 0.035);
        var gridColor = HsvToColor(gridHue, 0.85, 0.55 + PulseIntensity * 0.25);
        var accentColor = HsvToColor(accentHue, 0.92, 0.95);

        // Background tunnel
        var bgGrad = new LinearGradientBrush(topBg, midBg, new WpfPoint(0, 0), new WpfPoint(0, 1));
        dc.DrawRectangle(bgGrad, null, new Rect(0, 0, w, h));
        DrawPerspectiveTunnel(dc, w, h, gridColor, accentColor);
        DrawBackgroundShards(dc, w, h, accentHue);

        // Compute dual-board or solo layout
        ComputeBoardLayout(w, h, out double leftTargetW, out double rightTargetW);
        OnRenderStage(dc, w, h, gridColor, accentColor, leftTargetW, rightTargetW);

        if (SpotlightDim > 0.01)
        {
            dc.DrawRectangle(
                new SolidColorBrush(WpfColor.FromArgb((byte)(Math.Clamp(SpotlightDim, 0, 0.52) * 255), 3, 2, 12)),
                null, new Rect(0, 0, w, h));
        }

        // Shared overlay VFX
        DrawSweeps(dc);
        DrawLasers(dc);
        DrawShockwaveRings(dc);
        DrawStarbursts(dc);
        DrawAttackBeams(dc);
        DrawParticles(dc);
        DrawPopups(dc);

        if (GlobalScreenFlash > 0.01)
        {
            dc.DrawRectangle(
                new SolidColorBrush(WpfColor.FromArgb((byte)(Math.Clamp(GlobalScreenFlash, 0, 0.65) * 255), 255, 255, 255)),
                null, new Rect(0, 0, w, h));
        }

        if (!string.IsNullOrEmpty(CenterOverlayText))
        {
            DrawCenterBadge(dc, w * 0.5, h * 0.5, CenterOverlayText, accentColor, Colors.White, 68);
        }
    }

    private void ComputeBoardLayout(double w, double h, out double leftAreaW, out double rightAreaW)
    {
        if (!ShowOpponent)
        {
            leftAreaW = w;
            rightAreaW = 0;
            return;
        }
        switch (LayoutRatio)
        {
            case GameLayoutRatio.Equal:
                leftAreaW = w * 0.5;
                rightAreaW = w * 0.5;
                break;
            case GameLayoutRatio.OpponentLarge:
                leftAreaW = w * 0.58;
                rightAreaW = w * 0.42;
                break;
            case GameLayoutRatio.CompactOpponent:
                leftAreaW = w * 0.72;
                rightAreaW = w * 0.28;
                break;
            default:
                leftAreaW = w * 0.64;
                rightAreaW = w * 0.36;
                break;
        }
    }

    protected Rect ComputeDualRect(double w, double h, int cols, int rows, bool isLeft, out double cellSize)
    {
        double topMargin = 48;
        double bottomMargin = 28;
        double availH = Math.Max(100, h - topMargin - bottomMargin);

        const double leftPreviewReserve = 148;
        if (!ShowOpponent)
        {
            double availW = Math.Max(120, w - leftPreviewReserve - 60);
            cellSize = Math.Floor(Math.Min(availW / cols, availH / rows));
            cellSize = Math.Max(8, cellSize);
            double bw = cellSize * cols;
            double bh = cellSize * rows;
            return new Rect((w - bw) * 0.5, topMargin + (availH - bh) * 0.5, bw, bh);
        }

        double maxCellFull = Math.Floor(Math.Min((w * 0.44) / cols, availH / rows));
        maxCellFull = Math.Max(8, maxCellFull);

        double oppScale = LayoutRatio switch
        {
            GameLayoutRatio.Equal => 1.0,
            GameLayoutRatio.OpponentLarge => 0.76,
            GameLayoutRatio.CompactOpponent => 0.42,
            _ => 0.58
        };

        if (LayoutRatio == GameLayoutRatio.Equal)
        {
            double gap = Math.Clamp(w * 0.06, 28, 76);
            double singleMaxW = Math.Max(100, (w - leftPreviewReserve - gap - 48) * 0.5);
            double cell = Math.Floor(Math.Min(singleMaxW / cols, availH / rows));
            cell = Math.Max(8, cell);
            double bw = cell * cols;
            double bh = cell * rows;
            double totalW = leftPreviewReserve + bw * 2 + gap;
            double startX = (w - totalW) * 0.5 + leftPreviewReserve;
            double y = topMargin + (availH - bh) * 0.5;
            cellSize = cell;
            return isLeft ? new Rect(startX, y, bw, bh) : new Rect(startX + bw + gap, y, bw, bh);
        }

        // Self centered; opponent neatly placed on the right wing
        double selfCell = Math.Floor(Math.Min((w * 0.50) / cols, availH / rows));
        selfCell = Math.Max(8, selfCell);
        double selfW = selfCell * cols;
        double selfH = selfCell * rows;
        double selfX = (w - selfW) * 0.5;
        double selfY = topMargin + (availH - selfH) * 0.5;

        double rightSpace = Math.Max(80, w - (selfX + selfW) - 36);
        double oppCell = Math.Floor(Math.Min(selfCell * oppScale, Math.Min(rightSpace / cols, availH * oppScale / rows)));
        oppCell = Math.Max(5, oppCell);
        double oppW = oppCell * cols;
        double oppH = oppCell * rows;
        double oppX = selfX + selfW + Math.Max(18, (rightSpace - oppW) * 0.5);
        double oppY = topMargin + (availH - oppH) * 0.5;

        // If right side was tight, shift self slightly left so both fit cleanly
        if (oppX + oppW > w - 16)
        {
            double shift = oppX + oppW - (w - 16);
            selfX = Math.Max(16, selfX - shift);
            oppX = selfX + selfW + 18;
        }

        if (isLeft) { cellSize = selfCell; return new Rect(selfX, selfY, selfW, selfH); }
        cellSize = oppCell;
        return new Rect(oppX, oppY, oppW, oppH);
    }

    protected abstract void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW);

    protected void DrawBoardFrame(DrawingContext dc, Rect rect, string title, string badge, bool isLeft, WpfColor defaultAccent)
    {
        WpfColor borderColor = RainbowFrameTimer > 0
            ? HsvToColor((HueTime * 280 + (isLeft ? 0 : 120)) % 360, 0.95, 1.0)
            : isLeft ? defaultAccent : HsvToColor((HueTime * 24 + 165) % 360, 0.9, 0.95);

        double danger = isLeft ? LeftDangerFlash : RightDangerFlash;
        if (danger > 0.05) borderColor = BlendColor(borderColor, WpfColor.FromRgb(255, 35, 70), danger);

        // Dark translucent glass board backing
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(228, 7, 10, 24)), null, rect, 6, 6);

        // Outer neon glow layers
        for (int i = 3; i >= 1; i--)
        {
            double inf = i * 3.0;
            byte a = (byte)(i == 3 ? 24 : i == 2 ? 48 : 82);
            dc.DrawRoundedRectangle(null,
                new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, borderColor.R, borderColor.G, borderColor.B)), 2.2),
                new Rect(rect.Left - inf, rect.Top - inf, rect.Width + inf * 2, rect.Height + inf * 2),
                6 + inf * 0.4, 6 + inf * 0.4);
        }

        // Sharp inner border
        dc.DrawRoundedRectangle(null,
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(245, borderColor.R, borderColor.G, borderColor.B)), 2.0),
            rect, 6, 6);

        // Flash overlay
        double flash = isLeft ? LeftClearFlash : RightClearFlash;
        if (flash > 0.02)
        {
            dc.DrawRoundedRectangle(
                new SolidColorBrush(WpfColor.FromArgb((byte)(Math.Clamp(flash * 0.35, 0, 0.4) * 255), borderColor.R, borderColor.G, borderColor.B)),
                null, rect, 6, 6);
        }

        // Header title + badge
        double titleSize = Math.Clamp(rect.Width * 0.055, 11, 15.5);
        var titleFt = CreateText(title, titleSize, new SolidColorBrush(WpfColor.FromArgb(245, 240, 248, 255)), HudTypeface);
        dc.DrawText(titleFt, new WpfPoint(rect.Left + 2, rect.Top - titleFt.Height - 7));

        if (!string.IsNullOrEmpty(badge))
        {
            var badgeFt = CreateText(badge, Math.Max(9.5, titleSize - 2), new SolidColorBrush(borderColor), HudTypeface);
            dc.DrawText(badgeFt, new WpfPoint(rect.Right - badgeFt.Width - 2, rect.Top - badgeFt.Height - 7));
        }
    }

    protected void DrawStatusOverlay(DrawingContext dc, Rect rect, string text, WpfColor accent)
    {
        if (string.IsNullOrEmpty(text)) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(175, 4, 6, 16)), null, rect, 6, 6);
        double sz = Math.Clamp(rect.Width * 0.14, 16, 44);
        DrawCenterBadge(dc, rect.Left + rect.Width * 0.5, rect.Top + rect.Height * 0.5, text, accent, Colors.White, sz);
    }

    private void DrawPerspectiveTunnel(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor)
    {
        double vx = w * 0.5;
        double vy = h * 0.46;
        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(48 + PulseIntensity * 28), gridColor.R, gridColor.G, gridColor.B)), 1.0);
        pen.Freeze();

        int rays = 14;
        for (int i = 0; i <= rays; i++)
        {
            double tx = (i / (double)rays) * w;
            dc.DrawLine(pen, new WpfPoint(vx, vy), new WpfPoint(tx, h));
            dc.DrawLine(pen, new WpfPoint(vx, vy), new WpfPoint(tx, 0));
        }

        int rings = 8;
        for (int i = 0; i < rings; i++)
        {
            double t = ((i / (double)rings) + GridScroll) % 1.0;
            double depth = t * t;
            double rw = w * 0.10 + depth * w * 0.92;
            double rh = h * 0.08 + depth * h * 0.94;
            byte a = (byte)(Math.Clamp(depth * 0.72, 0.06, 0.72) * (65 + PulseIntensity * 35));
            var rPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, accentColor.R, accentColor.G, accentColor.B)), 0.8 + depth * 1.1);
            dc.DrawRectangle(null, rPen, new Rect(vx - rw * 0.5, vy - rh * 0.5, rw, rh));
        }
    }

    private void DrawBackgroundShards(DrawingContext dc, double w, double h, double baseHue)
    {
        double cx = w * 0.5;
        double cy = h * 0.46;
        for (int i = 0; i < Shards.Length; i++)
        {
            var s = Shards[i];
            double invZ = 1.0 / Math.Max(0.12, s.Z);
            double sx = cx + s.X * w * 0.36 * invZ;
            double sy = cy + s.Y * h * 0.36 * invZ;
            if (sx < -40 || sx > w + 40 || sy < -40 || sy > h + 40) continue;
            double sz = Math.Clamp(s.Size * invZ * 0.45, 2, 26);
            byte a = (byte)(Math.Clamp((1.0 - s.Z) * 0.75, 0.05, 0.42) * 255);
            var col = HsvToColor((baseHue + s.HueOffset * 0.35) % 360, 0.85, 1.0);
            var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, col.R, col.G, col.B)), 1.0);
            dc.PushTransform(new TranslateTransform(sx, sy));
            dc.PushTransform(new RotateTransform(s.Rot * 180 / Math.PI));
            if (s.Shape == 0)
                dc.DrawRectangle(null, pen, new Rect(-sz * 0.5, -sz * 0.5, sz, sz));
            else
                dc.DrawEllipse(null, pen, new WpfPoint(0, 0), sz * 0.5, sz * 0.5);
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawLasers(DrawingContext dc)
    {
        for (int i = 0; i < Lasers.Count; i++)
        {
            var l = Lasers[i];
            if (l.Life < 0) continue;
            double t = Math.Clamp(l.Life / l.MaxLife, 0, 1);
            double alpha = Math.Pow(1.0 - t, 1.25);
            double w = l.Thickness * (1.0 - t * 0.45);

            var glowColor = WpfColor.FromArgb((byte)(alpha * 155), l.Color.R, l.Color.G, l.Color.B);
            var coreColor = WpfColor.FromArgb((byte)(alpha * 255), 255, 255, 255);

            if (l.JaggedLightning)
            {
                var rng = new Random(l.Seed + (int)(t * 10));
                int segs = 7;
                var pts = new WpfPoint[segs + 1];
                pts[0] = l.Start;
                pts[segs] = l.End;
                double dx = l.End.X - l.Start.X;
                double dy = l.End.Y - l.Start.Y;
                double len = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                double nx = -dy / len, ny = dx / len;
                for (int s = 1; s < segs; s++)
                {
                    double frac = s / (double)segs;
                    double jitter = (rng.NextDouble() - 0.5) * 28;
                    pts[s] = new WpfPoint(l.Start.X + dx * frac + nx * jitter, l.Start.Y + dy * frac + ny * jitter);
                }
                var glowPen = new WpfPen(new SolidColorBrush(glowColor), w * 2.4);
                var corePen = new WpfPen(new SolidColorBrush(coreColor), Math.Max(1.2, w * 0.8));
                for (int s = 0; s < segs; s++)
                {
                    dc.DrawLine(glowPen, pts[s], pts[s + 1]);
                    dc.DrawLine(corePen, pts[s], pts[s + 1]);
                }
            }
            else
            {
                dc.DrawLine(new WpfPen(new SolidColorBrush(glowColor), w * 3.0), l.Start, l.End);
                dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(alpha * 220), l.Color.R, l.Color.G, l.Color.B)), w * 1.4), l.Start, l.End);
                dc.DrawLine(new WpfPen(new SolidColorBrush(coreColor), Math.Max(1.5, w * 0.65)), l.Start, l.End);
            }
        }
    }

    private void DrawShockwaveRings(DrawingContext dc)
    {
        for (int i = 0; i < Rings.Count; i++)
        {
            var r = Rings[i];
            if (r.Life < 0) continue;
            double t = Math.Clamp(r.Life / r.MaxLife, 0, 1);
            double ease = 1.0 - Math.Pow(1.0 - t, 3);
            double radius = r.StartRadius + (r.EndRadius - r.StartRadius) * ease;
            byte a = (byte)((1.0 - t) * 230);
            var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, r.Color.R, r.Color.G, r.Color.B)), Math.Max(0.8, r.Thickness * (1.0 - t * 0.6)));
            if (r.Diamond)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new WpfPoint(r.Cx, r.Cy - radius), false, true);
                    ctx.LineTo(new WpfPoint(r.Cx + radius, r.Cy), true, false);
                    ctx.LineTo(new WpfPoint(r.Cx, r.Cy + radius), true, false);
                    ctx.LineTo(new WpfPoint(r.Cx - radius, r.Cy), true, false);
                }
                dc.DrawGeometry(null, pen, geo);
            }
            else
            {
                dc.DrawEllipse(null, pen, new WpfPoint(r.Cx, r.Cy), radius, radius);
            }
        }
    }

    private void DrawAttackBeams(DrawingContext dc)
    {
        for (int i = 0; i < Beams.Count; i++)
        {
            var b = Beams[i];
            var cur = EvalQuadBezier(b.Start, b.Control, b.End, b.T);
            var prev = EvalQuadBezier(b.Start, b.Control, b.End, Math.Max(0, b.T - 0.14));
            var tailPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(190, b.Color.R, b.Color.G, b.Color.B)), 5.5);
            dc.DrawLine(tailPen, prev, cur);
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(110, b.Color.R, b.Color.G, b.Color.B)), null, cur, 14, 14);
            dc.DrawEllipse(new SolidColorBrush(Colors.White), null, cur, 5.5, 5.5);
        }
    }

    private void DrawParticles(DrawingContext dc)
    {
        for (int i = 0; i < Particles.Count; i++)
        {
            var p = Particles[i];
            double t = Math.Clamp(p.Life / p.MaxLife, 0, 1);
            byte a = (byte)(Math.Pow(1.0 - t, 1.35) * 255);
            double sz = p.Size * (p.ScaleGrow > 0 ? 1.0 + t * p.ScaleGrow : 1.0 - t * 0.35);
            var col = WpfColor.FromArgb(a, p.Color.R, p.Color.G, p.Color.B);
            var brush = new SolidColorBrush(col);

            if (p.Kind == 7) // Ribbon Comet (multi-segment fading meteor tail!)
            {
                double spd = Math.Max(1, Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy));
                double ux = p.Vx / spd, uy = p.Vy / spd;
                double tailLen = Math.Min(42, sz * 4.8 + spd * 0.055);
                for (int seg = 3; seg >= 1; seg--)
                {
                    double f0 = (seg - 1) / 3.0;
                    double f1 = seg / 3.0;
                    byte sa = (byte)(a * (1.0 - f0 * 0.75) * 0.85);
                    var spen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(sa, p.Color.R, p.Color.G, p.Color.B)), Math.Max(1.0, sz * (1.0 - f0 * 0.55)));
                    dc.DrawLine(spen, new WpfPoint(p.X - ux * tailLen * f0, p.Y - uy * tailLen * f0),
                        new WpfPoint(p.X - ux * tailLen * f1, p.Y - uy * tailLen * f1));
                }
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), null, new WpfPoint(p.X, p.Y), Math.Max(1.5, sz * 0.52), Math.Max(1.5, sz * 0.52));
            }
            else if (p.Kind == 6) // Vortex Orb (bright glowing halo + white core)
            {
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.45), p.Color.R, p.Color.G, p.Color.B)), null, new WpfPoint(p.X, p.Y), sz * 1.45, sz * 1.45);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), null, new WpfPoint(p.X, p.Y), sz * 0.52, sz * 0.52);
            }
            else if (p.Kind == 8) // Twinkle 4-Point Star (breathing shimmer!)
            {
                double twinkle = 0.45 + 0.55 * Math.Abs(Math.Sin(t * Math.PI * 5.0));
                double sr = sz * twinkle;
                dc.PushTransform(new TranslateTransform(p.X, p.Y));
                dc.PushTransform(new RotateTransform(p.Rot * 180 / Math.PI));
                var starPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(a * twinkle), p.Color.R, p.Color.G, p.Color.B)), Math.Max(1.2, sr * 0.28));
                dc.DrawLine(starPen, new WpfPoint(-sr, 0), new WpfPoint(sr, 0));
                dc.DrawLine(starPen, new WpfPoint(0, -sr), new WpfPoint(0, sr));
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(a * twinkle), 255, 255, 255)), null, new WpfPoint(0, 0), Math.Max(1.1, sr * 0.28), Math.Max(1.1, sr * 0.28));
                dc.Pop();
                dc.Pop();
            }
            else if (p.Kind == 9) // 3D Translucent Glass Shard (rotating crystal quad + crisp white rim!)
            {
                dc.PushTransform(new TranslateTransform(p.X, p.Y));
                dc.PushTransform(new RotateTransform(p.Rot * 180 / Math.PI));
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new WpfPoint(0, -sz * 0.9), true, true);
                    ctx.LineTo(new WpfPoint(sz * 0.65, -sz * 0.15), true, false);
                    ctx.LineTo(new WpfPoint(sz * 0.25, sz * 0.85), true, false);
                    ctx.LineTo(new WpfPoint(-sz * 0.72, sz * 0.2), true, false);
                }
                dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.42), p.Color.R, p.Color.G, p.Color.B)),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), 1.3), geo);
                dc.Pop();
                dc.Pop();
            }
            else if (p.Kind == 10) // Bouncing Ember
            {
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.5), p.Color.R, p.Color.G, p.Color.B)), null, new WpfPoint(p.X, p.Y), sz * 1.25, sz * 1.25);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), null, new WpfPoint(p.X, p.Y), Math.Max(1.1, sz * 0.48), Math.Max(1.1, sz * 0.48));
            }
            else if (p.Kind == 3)
            {
                double len = sz * 2.4;
                double spd = Math.Max(1, Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy));
                double dx = p.Vx / spd * len, dy = p.Vy / spd * len;
                dc.DrawLine(new WpfPen(brush, Math.Max(1.2, sz * 0.42)), new WpfPoint(p.X - dx, p.Y - dy), new WpfPoint(p.X, p.Y));
            }
            else if (p.Kind == 2)
            {
                dc.DrawEllipse(brush, null, new WpfPoint(p.X, p.Y), sz * 0.6, sz * 0.6);
            }
            else
            {
                dc.PushTransform(new TranslateTransform(p.X, p.Y));
                dc.PushTransform(new RotateTransform(p.Rot * 180 / Math.PI));
                if (p.Kind == 5)
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(new WpfPoint(0, -sz), true, true);
                        ctx.LineTo(new WpfPoint(sz * 0.72, 0), true, false);
                        ctx.LineTo(new WpfPoint(0, sz), true, false);
                        ctx.LineTo(new WpfPoint(-sz * 0.72, 0), true, false);
                    }
                    dc.DrawGeometry(brush, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), 0.7), geo);
                }
                else if (p.Kind == 1)
                {
                    dc.DrawRectangle(null, new WpfPen(brush, 1.3), new Rect(-sz * 0.5, -sz * 0.5, sz, sz));
                }
                else
                {
                    dc.DrawRectangle(brush, null, new Rect(-sz * 0.5, -sz * 0.5, sz, sz));
                }
                dc.Pop();
                dc.Pop();
            }
        }
    }

    private void DrawPopups(DrawingContext dc)
    {
        for (int i = 0; i < Popups.Count; i++)
        {
            var f = Popups[i];
            double t = Math.Clamp(f.Life / f.MaxLife, 0, 1);
            byte a = (byte)(Math.Clamp((1.0 - t) * 1.6, 0, 1) * 255);
            double popScale = t < 0.14
                ? 0.55 + (t / 0.14) * (f.Tier >= 4 ? 0.72 : 0.55)
                : t < 0.28
                    ? (f.Tier >= 4 ? 1.27 : 1.10) - ((t - 0.14) / 0.14) * (f.Tier >= 4 ? 0.27 : 0.10)
                    : 1.0;

            var glowBrush = new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.7), f.Color.R, f.Color.G, f.Color.B));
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

    protected void DrawSweeps(DrawingContext dc)
    {
        for (int i = 0; i < Sweeps.Count; i++)
        {
            var sw = Sweeps[i];
            double t = Math.Clamp(sw.Life / sw.MaxLife, 0, 1);
            double ease = 1.0 - Math.Pow(1.0 - t, 3);
            byte a = (byte)((1.0 - t) * 215);
            var grad = sw.Vertical
                ? new LinearGradientBrush(
                    WpfColor.FromArgb(0, sw.ColorA.R, sw.ColorA.G, sw.ColorA.B),
                    WpfColor.FromArgb(a, 255, 255, 255),
                    new WpfPoint(0, 0), new WpfPoint(1, 0))
                : new LinearGradientBrush(
                    WpfColor.FromArgb(0, sw.ColorA.R, sw.ColorA.G, sw.ColorA.B),
                    WpfColor.FromArgb(a, 255, 255, 255),
                    new WpfPoint(0, 0), new WpfPoint(0, 1));
            grad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(a, sw.ColorB.R, sw.ColorB.G, sw.ColorB.B), 0.5));
            grad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, sw.ColorA.R, sw.ColorA.G, sw.ColorA.B), 1.0));

            double scale = 1.0 + ease * 0.65;
            Rect r = sw.Vertical
                ? new Rect(sw.Rect.Left + sw.Rect.Width * (1 - scale) * 0.5, sw.Rect.Top, sw.Rect.Width * scale, sw.Rect.Height)
                : new Rect(sw.Rect.Left, sw.Rect.Top + sw.Rect.Height * (1 - scale) * 0.5, sw.Rect.Width, sw.Rect.Height * scale);
            dc.DrawRectangle(grad, null, r);
        }
    }

    protected void DrawStarbursts(DrawingContext dc)
    {
        for (int i = 0; i < Starbursts.Count; i++)
        {
            var g = Starbursts[i];
            if (g.Life < 0) continue;
            double t = Math.Clamp(g.Life / g.MaxLife, 0, 1);
            double rad = g.MaxRadius * (t < 0.25 ? t / 0.25 : 1.0 - (t - 0.25) / 0.75 * 0.4);
            byte a = (byte)(Math.Pow(1.0 - t, 1.2) * 245);
            if (rad <= 1 || a <= 2) continue;

            var outerPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.65), g.Color.R, g.Color.G, g.Color.B)), 4.2);
            var corePen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), 1.7);

            dc.PushTransform(new TranslateTransform(g.Cx, g.Cy));
            dc.PushTransform(new RotateTransform(g.Rot * 180 / Math.PI));
            int rays = Math.Max(4, g.Points);
            for (int r = 0; r < rays; r++)
            {
                double ang = r * Math.PI * 2 / rays;
                double len = r % 2 == 0 ? rad : rad * 0.55;
                var p1 = new WpfPoint(Math.Cos(ang) * len, Math.Sin(ang) * len);
                dc.DrawLine(outerPen, new WpfPoint(0, 0), p1);
                dc.DrawLine(corePen, new WpfPoint(0, 0), p1);
            }
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), null, new WpfPoint(0, 0), Math.Max(2, rad * 0.16), Math.Max(2, rad * 0.16));
            dc.Pop();
            dc.Pop();
        }
    }

    protected static void DrawHintPillBadge(DrawingContext dc, double cx, double cy, string text, WpfColor bg, WpfColor border, double fontSize = 10.5)
    {
        var ft = CreateText(text, fontSize, new SolidColorBrush(Colors.White), HudTypeface);
        double pw = ft.Width + 14;
        double ph = ft.Height + 6;
        var rect = new Rect(cx - pw * 0.5, cy - ph * 0.5, pw, ph);
        dc.DrawRoundedRectangle(new SolidColorBrush(bg), new WpfPen(new SolidColorBrush(border), 1.4), rect, ph * 0.5, ph * 0.5);
        dc.DrawText(ft, new WpfPoint(rect.Left + 7, rect.Top + 3));
    }

    protected static void DrawCenterBadge(DrawingContext dc, double cx, double cy, string text, WpfColor outerColor, WpfColor innerColor, double size)
    {
        var glow = CreateText(text, size, new SolidColorBrush(WpfColor.FromArgb(155, outerColor.R, outerColor.G, outerColor.B)), HudTypeface);
        var main = CreateText(text, size, new SolidColorBrush(innerColor), HudTypeface);
        dc.DrawText(glow, new WpfPoint(cx - glow.Width * 0.5, cy - glow.Height * 0.5 + 3));
        dc.DrawText(main, new WpfPoint(cx - main.Width * 0.5, cy - main.Height * 0.5));
    }

    protected static FormattedText CreateText(string text, double size, WpfBrush brush, Typeface typeface) =>
        new(text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, typeface, Math.Max(8, size), brush, 1.0);

    protected static WpfPoint EvalQuadBezier(WpfPoint p0, WpfPoint p1, WpfPoint p2, double t)
    {
        double u = 1 - t;
        return new WpfPoint(
            u * u * p0.X + 2 * u * t * p1.X + t * t * p2.X,
            u * u * p0.Y + 2 * u * t * p1.Y + t * t * p2.Y);
    }

    protected static WpfColor BlendColor(WpfColor a, WpfColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return WpfColor.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    protected static WpfColor HsvToColor(double h, double s, double v)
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
