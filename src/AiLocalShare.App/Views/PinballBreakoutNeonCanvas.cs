using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AiLocalShare.Core.Games;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfFlowDirection = System.Windows.FlowDirection;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace AiLocalShare.App.Views;

/// <summary>
/// Ultra-smooth 60-144Hz zero-allocation neon renderer for 1v1 Neon Pinball Breakout.
/// All brushes, pens, gradients, continuous motion-ribbon pens, and power-up glyphs are
/// pre-created and Frozen statically (zero per-frame WPF object allocation / zero GC stutter).
/// Supports Vertical (Top vs Bottom) &amp; Horizontal (Left vs Right) with seamless Host/Client flip.
/// </summary>
public sealed class PinballBreakoutNeonCanvas : NeonStageBase
{
    public Func<PinballSnapshot?>? SnapshotProvider { get; set; }

    /// <summary>0 = Host / Local solo (canonical bottom); 1 = LAN Client (canonical top mirrored to local bottom/left).</summary>
    public int LocalPlayerIndex { get; set; }
    public string LocalPlayerName { get; set; } = "YOU";
    public string OpponentPlayerName { get; set; } = "AI";
    public string StatusOverlay { get; set; } = string.Empty;

    /// <summary>Fired when mouse moves over the arena: parameter is canonical TargetX in [0..600].</summary>
    public event Action<double>? PointerTargetXChanged;
    /// <summary>Fired on left click to trigger Smash / release Magnet / fire Laser.</summary>
    public event Action? PrimaryActionTriggered;

    private WpfRect _boardRect;
    private PinballOrientation _lastOrientation = PinballOrientation.Vertical;
    private double _lastHoverCanonicalX = -1;
    private double _lastPollScreenX = double.NaN;
    private double _lastPollScreenY = double.NaN;
    private double _vortexSpinAngle;
    private int _lastRenderedBallCount = 1;

    protected override bool CompactBackground => true;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    /// <summary>
    /// Synchronously polls the OS hardware cursor &amp; live keyboard state directly on the VSync frame,
    /// completely bypassing WPF DispatcherPriority.Input (5) starvation during heavy brick explosions!
    /// </summary>
    public (bool HasMouseTarget, double CanonicalTargetX, bool HasKeyDir, double ScreenKeyDir) PollHardwareInput()
    {
        if (!IsVisible || _boardRect.Width < 10 || _boardRect.Height < 10)
            return default;

        // 1. Live keyboard state (zero key-repeat queue delay)
        bool negKey = _lastOrientation == PinballOrientation.Vertical
            ? Keyboard.IsKeyDown(Key.Left) || Keyboard.IsKeyDown(Key.A)
            : Keyboard.IsKeyDown(Key.Up) || Keyboard.IsKeyDown(Key.W);
        bool posKey = _lastOrientation == PinballOrientation.Vertical
            ? Keyboard.IsKeyDown(Key.Right) || Keyboard.IsKeyDown(Key.D)
            : Keyboard.IsKeyDown(Key.Down) || Keyboard.IsKeyDown(Key.S);
        double keyDir = (posKey ? 1.0 : 0.0) - (negKey ? 1.0 : 0.0);
        if (Math.Abs(keyDir) > 0.01)
            return (false, 0, true, keyDir);

        // 2. Direct Win32 hardware cursor position (immune to WM_MOUSEMOVE coalescing/starvation!)
        var win = Window.GetWindow(this);
        if (win is not { IsActive: true } || PresentationSource.FromVisual(this) is null)
            return default;

        if (GetCursorPos(out var np))
        {
            WpfPoint localPt;
            try { localPt = PointFromScreen(new WpfPoint(np.X, np.Y)); }
            catch { return default; }

            if (localPt.X >= 0 && localPt.X <= ActualWidth && localPt.Y >= 0 && localPt.Y <= ActualHeight)
            {
                bool moved = double.IsNaN(_lastPollScreenX)
                    || Math.Abs(localPt.X - _lastPollScreenX) > 0.4
                    || Math.Abs(localPt.Y - _lastPollScreenY) > 0.4;
                if (moved)
                {
                    _lastPollScreenX = localPt.X;
                    _lastPollScreenY = localPt.Y;
                    double vx = _lastOrientation == PinballOrientation.Vertical
                        ? (localPt.X - _boardRect.Left) / _boardRect.Width * PinballBreakoutEngine.ArenaWidth
                        : (localPt.Y - _boardRect.Top) / _boardRect.Height * PinballBreakoutEngine.ArenaWidth;
                    vx = Math.Clamp(vx, 0.0, PinballBreakoutEngine.ArenaWidth);
                    double canonicalX = LocalPlayerIndex == 0 ? vx : PinballBreakoutEngine.ArenaWidth - vx;
                    _lastHoverCanonicalX = canonicalX;
                    return (true, canonicalX, false, 0);
                }
            }
        }
        return default;
    }

    // Cached HUD FormattedText (only rebuilt when string changes -> 0 allocations on steady frames!)
    private string _cachedTopText = string.Empty;
    private FormattedText? _cachedTopFt;
    private string _cachedBotText = string.Empty;
    private FormattedText? _cachedBotFt;
    private string _cachedBannerText = string.Empty;
    private FormattedText? _cachedBannerFt;

    // Per-ball ring buffer for continuous laser-ribbon trails
    private sealed class BallTrail
    {
        public readonly WpfPoint[] Pts = new WpfPoint[16];
        public int Count;
        public int Head;
        public int LastSeenFrame;
    }

    private readonly Dictionary<int, BallTrail> _trails = new(32);
    private readonly List<int> _staleTrailIds = new(16);
    private int _frameCounter;
    private int _brickBreakBurstsThisFrame;
    private int _ringsSpawnedThisFrame;

    // ==================== 100% Frozen Static Render Cache (Zero Per-Frame Allocation) ====================

    private static readonly WpfColor[] BrickPalette =
    [
        WpfColor.FromRgb(0, 232, 255),   // 0 Cyan
        WpfColor.FromRgb(255, 58, 178),  // 1 Magenta
        WpfColor.FromRgb(56, 255, 138),  // 2 Emerald
        WpfColor.FromRgb(255, 206, 36),  // 3 Gold
        WpfColor.FromRgb(168, 85, 247),  // 4 Violet
        WpfColor.FromRgb(255, 112, 42)   // 5 Solar Orange
    ];

    private static readonly WpfBrush BoardBgBrush;
    private static readonly WpfPen GridPen;
    private static readonly WpfPen CenterLinePen;
    private static readonly WpfPen FramePen;
    private static readonly WpfPen SuddenFramePen;
    private static readonly WpfBrush HudPillBg;
    private static readonly WpfPen HudTopBorderPen;
    private static readonly WpfPen HudBotBorderPen;
    private static readonly WpfBrush HudTopTextBrush;
    private static readonly WpfBrush HudBotTextBrush;
    private static readonly WpfBrush BannerBgBrush;
    private static readonly WpfPen BannerBorderPen;
    private static readonly WpfPen AimDashPen;

    private static readonly WpfBrush TeamMyGlowBrush;
    private static readonly WpfBrush TeamOppGlowBrush;

    private static readonly WpfBrush VortexOuterBrush;
    private static readonly WpfPen VortexArmPen;
    private static readonly WpfPen VortexCorePen;

    private static readonly WpfPen ShieldGlowLocalPen;
    private static readonly WpfPen ShieldGlowOppPen;
    private static readonly WpfPen ShieldCorePen;
    private static readonly WpfPen ShieldPipLocalPen;
    private static readonly WpfPen ShieldPipOppPen;

    private static readonly WpfPen SlingshotGlowPen;
    private static readonly WpfPen SlingshotGlowHitPen;
    private static readonly WpfPen SlingshotCorePen;
    private static readonly WpfPen SlingshotCoreHitPen;

    private static readonly WpfBrush[] BrickNormalBrushes = new WpfBrush[6];
    private static readonly WpfBrush[] BrickArmorBrushes = new WpfBrush[6];
    private static readonly WpfBrush BrickFlashBrush;
    private static readonly WpfBrush SteelFillBrush;
    private static readonly WpfBrush BombFillBrush;
    private static readonly WpfBrush PrismFillBrush;
    private static readonly WpfBrush MovingFillBrush;
    private static readonly WpfBrush BrickSheenBrush;
    private static readonly WpfPen BrickBorderPen;
    private static readonly WpfPen PowerCoreBorderPen;
    private static readonly WpfPen BombBorderPen;
    private static readonly WpfPen PrismBorderPen;
    private static readonly WpfPen MovingTrackPen;
    private static readonly WpfPen BrickCrackPen;
    private static readonly WpfBrush TurboAuraBrush;
    private static readonly WpfPen TurboOuterPen;
    private static readonly WpfPen TurboInnerPen;
    private static readonly WpfBrush BoostPadBrush;
    private static readonly WpfBrush BoostPadHitBrush;
    private static readonly WpfPen BoostPadPen;
    private static readonly WpfPen PortalOuterPen;
    private static readonly WpfPen PortalInnerPen;
    private static readonly WpfBrush PortalGlowBrush;
    private static readonly FormattedText BombGlyphFt;
    private static readonly FormattedText TurboGlyphFt;

    private static readonly WpfBrush[] BumperAuraBrushes = new WpfBrush[6];
    private static readonly WpfBrush[] BumperAuraHitBrushes = new WpfBrush[6];
    private static readonly WpfBrush[] BumperBodyBrushes = new WpfBrush[6];
    private static readonly WpfBrush BumperHitBodyBrush;
    private static readonly WpfPen[] BumperRingPens = new WpfPen[6];
    private static readonly WpfPen[] BumperRingHitPens = new WpfPen[6];
    private static readonly WpfPen BumperInnerPen;

    private static readonly WpfPen LaserGlowPen;
    private static readonly WpfPen LaserCorePen;
    private static readonly WpfBrush LaserCannonBrush;

    // 4 Themes: 0=LocalCyan, 1=RivalPink, 2=Smash/FlameOrange, 3=MagnetViolet/TitanGold
    private static readonly WpfBrush PaddleShellBrush;
    private static readonly WpfBrush PaddleSmashBarBrush;
    private static readonly WpfBrush[] PaddleHaloBrushes = new WpfBrush[4];
    private static readonly WpfPen[] PaddleBorderPens = new WpfPen[4];
    private static readonly WpfPen[] PaddleSmashBorderPens = new WpfPen[4];
    private static readonly WpfBrush[] PaddleBarBrushes = new WpfBrush[4];

    // Ball themes: 0=LocalCyan, 1=RivalPink, 2=FlameOrange, 3=TitanGold
    private static readonly WpfBrush[] BallHaloBrushes = new WpfBrush[4];
    private static readonly WpfBrush[] BallCoreBrushes = new WpfBrush[4];
    private static readonly WpfPen BallNormalPen;
    private static readonly WpfPen BallTitanPen;
    private const int RibbonSteps = 12;
    private static readonly WpfPen[,] TrailRibbonPens = new WpfPen[4, RibbonSteps];

    // 11 Power-Up kinds (index 1..11)
    private static readonly WpfBrush PowerUpBgBrush;
    private static readonly WpfBrush[] PowerUpAuraBrushes = new WpfBrush[12];
    private static readonly WpfPen[] PowerUpBorderPens = new WpfPen[12];
    private static readonly FormattedText?[] PowerUpGlyphs = new FormattedText?[12];

    private static WpfBrush FreezeBrush(WpfColor c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static WpfPen FreezePen(WpfColor c, double thick, bool roundCap = false)
    {
        var b = FreezeBrush(c);
        var p = new WpfPen(b, thick);
        if (roundCap) { p.StartLineCap = PenLineCap.Round; p.EndLineCap = PenLineCap.Round; }
        p.Freeze();
        return p;
    }

    static PinballBreakoutNeonCanvas()
    {
        var bg = new LinearGradientBrush(
            WpfColor.FromArgb(230, 8, 12, 28),
            WpfColor.FromArgb(235, 14, 10, 34),
            new WpfPoint(0, 0), new WpfPoint(1, 1));
        bg.Freeze();
        BoardBgBrush = bg;

        GridPen = FreezePen(WpfColor.FromArgb(24, 96, 196, 255), 1.0);
        var cl = new WpfPen(FreezeBrush(WpfColor.FromArgb(62, 0, 224, 255)), 1.6) { DashStyle = new DashStyle([6, 6], 0) };
        cl.Freeze();
        CenterLinePen = cl;

        FramePen = FreezePen(WpfColor.FromArgb(210, 0, 224, 255), 2.2);
        SuddenFramePen = FreezePen(WpfColor.FromArgb(235, 255, 56, 96), 3.0);

        HudPillBg = FreezeBrush(WpfColor.FromArgb(190, 10, 14, 30));
        HudTopBorderPen = FreezePen(WpfColor.FromArgb(145, 255, 114, 206), 1.2);
        HudBotBorderPen = FreezePen(WpfColor.FromArgb(145, 103, 232, 249), 1.2);
        HudTopTextBrush = FreezeBrush(WpfColor.FromRgb(255, 146, 218));
        HudBotTextBrush = FreezeBrush(WpfColor.FromRgb(125, 238, 255));
        BannerBgBrush = FreezeBrush(WpfColor.FromArgb(224, 10, 14, 30));
        BannerBorderPen = FreezePen(WpfColor.FromRgb(0, 232, 255), 2.5);

        var aim = new WpfPen(FreezeBrush(WpfColor.FromArgb(200, 192, 132, 252)), 2.0) { DashStyle = new DashStyle([5, 5], 0) };
        aim.Freeze();
        AimDashPen = aim;

        TeamMyGlowBrush = FreezeBrush(WpfColor.FromArgb(28, 0, 232, 255));
        TeamOppGlowBrush = FreezeBrush(WpfColor.FromArgb(28, 255, 58, 178));

        var vOuter = new RadialGradientBrush(WpfColor.FromArgb(185, 124, 58, 237), WpfColor.FromArgb(0, 88, 28, 135));
        vOuter.Freeze();
        VortexOuterBrush = vOuter;
        VortexArmPen = FreezePen(WpfColor.FromArgb(205, 216, 180, 254), 2.2, roundCap: true);
        VortexCorePen = FreezePen(WpfColor.FromRgb(192, 132, 252), 2.0);

        ShieldGlowLocalPen = FreezePen(WpfColor.FromArgb(98, 56, 224, 255), 9.0, roundCap: true);
        ShieldGlowOppPen = FreezePen(WpfColor.FromArgb(98, 244, 114, 182), 9.0, roundCap: true);
        ShieldCorePen = FreezePen(WpfColor.FromArgb(245, 224, 248, 255), 2.6, roundCap: true);
        ShieldPipLocalPen = FreezePen(WpfColor.FromRgb(56, 224, 255), 2.0);
        ShieldPipOppPen = FreezePen(WpfColor.FromRgb(244, 114, 182), 2.0);

        SlingshotGlowPen = FreezePen(WpfColor.FromArgb(145, 34, 211, 238), 7.0, roundCap: true);
        SlingshotGlowHitPen = FreezePen(WpfColor.FromArgb(245, 103, 232, 249), 10.5, roundCap: true);
        SlingshotCorePen = FreezePen(WpfColor.FromRgb(165, 243, 252), 2.6, roundCap: true);
        SlingshotCoreHitPen = FreezePen(Colors.White, 3.2, roundCap: true);

        BrickFlashBrush = FreezeBrush(WpfColor.FromRgb(248, 252, 255));
        SteelFillBrush = FreezeBrush(WpfColor.FromArgb(225, 148, 163, 184));
        BombFillBrush = FreezeBrush(WpfColor.FromArgb(232, 239, 68, 68));
        PrismFillBrush = FreezeBrush(WpfColor.FromArgb(225, 56, 189, 248));
        MovingFillBrush = FreezeBrush(WpfColor.FromArgb(225, 34, 197, 94));
        BrickSheenBrush = FreezeBrush(WpfColor.FromArgb(68, 255, 255, 255));
        BrickBorderPen = FreezePen(WpfColor.FromArgb(230, 235, 248, 255), 1.2);
        PowerCoreBorderPen = FreezePen(WpfColor.FromRgb(255, 250, 180), 2.0);
        BombBorderPen = FreezePen(WpfColor.FromRgb(254, 215, 170), 2.0);
        PrismBorderPen = FreezePen(WpfColor.FromRgb(240, 171, 252), 2.2);
        MovingTrackPen = FreezePen(WpfColor.FromArgb(72, 74, 222, 128), 2.0, roundCap: true);
        BrickCrackPen = FreezePen(WpfColor.FromArgb(220, 15, 23, 42), 1.6);

        TurboAuraBrush = FreezeBrush(WpfColor.FromArgb(88, 255, 130, 24));
        TurboOuterPen = FreezePen(WpfColor.FromRgb(255, 190, 36), 3.4);
        TurboInnerPen = FreezePen(WpfColor.FromRgb(255, 92, 24), 2.0);

        BoostPadBrush = FreezeBrush(WpfColor.FromArgb(42, 34, 211, 238));
        BoostPadHitBrush = FreezeBrush(WpfColor.FromArgb(140, 103, 232, 249));
        BoostPadPen = FreezePen(WpfColor.FromArgb(185, 56, 255, 214), 1.8, roundCap: true);

        PortalOuterPen = FreezePen(WpfColor.FromRgb(168, 85, 247), 2.8);
        PortalInnerPen = FreezePen(WpfColor.FromRgb(56, 232, 255), 1.8, roundCap: true);
        PortalGlowBrush = FreezeBrush(WpfColor.FromArgb(78, 139, 92, 246));

        BombGlyphFt = new FormattedText("✦", CultureInfo.InvariantCulture, WpfFlowDirection.LeftToRight, HudTypeface, 12.0, WpfBrushes.White, 1.0);
        TurboGlyphFt = new FormattedText("⚡", CultureInfo.InvariantCulture, WpfFlowDirection.LeftToRight, HudTypeface, 13.0, FreezeBrush(WpfColor.FromRgb(255, 244, 150)), 1.0);

        var bhHit = new RadialGradientBrush(Colors.White, WpfColor.FromArgb(235, 68, 80, 128));
        bhHit.Freeze();
        BumperHitBodyBrush = bhHit;
        BumperInnerPen = FreezePen(Colors.White, 1.3);

        for (int i = 0; i < 6; i++)
        {
            var c = BrickPalette[i];
            BrickNormalBrushes[i] = FreezeBrush(WpfColor.FromArgb(198, c.R, c.G, c.B));
            BrickArmorBrushes[i] = FreezeBrush(WpfColor.FromArgb(232, c.R, c.G, c.B));
            BumperAuraBrushes[i] = FreezeBrush(WpfColor.FromArgb(52, c.R, c.G, c.B));
            BumperAuraHitBrushes[i] = FreezeBrush(WpfColor.FromArgb(150, c.R, c.G, c.B));
            var bBody = new RadialGradientBrush(WpfColor.FromArgb(220, c.R, c.G, c.B), WpfColor.FromArgb(232, 18, 22, 46));
            bBody.Freeze();
            BumperBodyBrushes[i] = bBody;
            BumperRingPens[i] = FreezePen(c, 2.8);
            BumperRingHitPens[i] = FreezePen(c, 4.6);
        }

        LaserGlowPen = FreezePen(WpfColor.FromArgb(145, 250, 204, 21), 7.0, roundCap: true);
        LaserCorePen = FreezePen(Colors.White, 2.5, roundCap: true);
        LaserCannonBrush = FreezeBrush(WpfColor.FromRgb(250, 204, 21));

        PaddleShellBrush = FreezeBrush(WpfColor.FromArgb(240, 18, 26, 48));
        PaddleSmashBarBrush = FreezeBrush(WpfColor.FromRgb(255, 204, 38));
        WpfColor[] paddleColors =
        [
            WpfColor.FromRgb(0, 232, 255),   // 0 Local Cyan
            WpfColor.FromRgb(255, 64, 178),  // 1 Rival Pink
            WpfColor.FromRgb(255, 168, 36),  // 2 Smash Orange
            WpfColor.FromRgb(192, 132, 252)  // 3 Magnet Violet
        ];
        for (int i = 0; i < 4; i++)
        {
            var c = paddleColors[i];
            PaddleHaloBrushes[i] = FreezeBrush(WpfColor.FromArgb(62, c.R, c.G, c.B));
            PaddleBorderPens[i] = FreezePen(c, 2.2);
            PaddleSmashBorderPens[i] = FreezePen(c, 3.4);
            PaddleBarBrushes[i] = FreezeBrush(c);
        }

        WpfColor[] ballColors =
        [
            WpfColor.FromRgb(0, 238, 255),   // 0 Local Cyan
            WpfColor.FromRgb(255, 72, 188),  // 1 Rival Pink
            WpfColor.FromRgb(255, 112, 24),  // 2 Flame Orange
            WpfColor.FromRgb(255, 215, 48)   // 3 Titan Gold
        ];
        BallNormalPen = FreezePen(Colors.White, 1.4);
        BallTitanPen = FreezePen(Colors.White, 2.2);
        for (int t = 0; t < 4; t++)
        {
            var c = ballColors[t];
            BallCoreBrushes[t] = FreezeBrush(c);
            BallHaloBrushes[t] = FreezeBrush(WpfColor.FromArgb(88, c.R, c.G, c.B));
            for (int s = 0; s < RibbonSteps; s++)
            {
                double frac = (s + 1.0) / RibbonSteps; // 0=tail faintest -> 1=head brightest
                byte alpha = (byte)Math.Clamp(frac * frac * (t == 2 ? 220 : 175), 14, 235);
                double thick = (t == 3 ? 16.0 : t == 2 ? 12.5 : 10.5) * frac;
                TrailRibbonPens[t, s] = FreezePen(WpfColor.FromArgb(alpha, c.R, c.G, c.B), Math.Max(1.6, thick), roundCap: true);
            }
        }

        PowerUpBgBrush = FreezeBrush(WpfColor.FromArgb(228, 14, 18, 36));
        for (int k = 1; k <= 11; k++)
        {
            var kind = (PinballPowerUpKind)k;
            var col = GetPowerUpColor(kind);
            PowerUpAuraBrushes[k] = FreezeBrush(WpfColor.FromArgb(72, col.R, col.G, col.B));
            PowerUpBorderPens[k] = FreezePen(col, 2.4);
            PowerUpGlyphs[k] = new FormattedText(GetPowerUpGlyph(kind), CultureInfo.InvariantCulture,
                WpfFlowDirection.LeftToRight, HudTypeface, 11.5, FreezeBrush(col), 1.0);
        }
    }

    public PinballBreakoutNeonCanvas()
    {
        Cursor = System.Windows.Input.Cursors.None;
        MouseMove += OnMouseMove;
        MouseLeftButtonDown += OnMouseLeftDown;
        MouseLeave += (_, _) => _lastHoverCanonicalX = -1;
    }

    public new void ResetEffects()
    {
        base.ResetEffects();
        _trails.Clear();
        _lastHoverCanonicalX = -1;
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_boardRect.Width < 10 || _boardRect.Height < 10) return;
        var pt = e.GetPosition(this);
        double vx;
        if (_lastOrientation == PinballOrientation.Vertical)
            vx = (pt.X - _boardRect.Left) / _boardRect.Width * PinballBreakoutEngine.ArenaWidth;
        else
            vx = (pt.Y - _boardRect.Top) / _boardRect.Height * PinballBreakoutEngine.ArenaWidth;

        vx = Math.Clamp(vx, 0.0, PinballBreakoutEngine.ArenaWidth);
        double canonicalX = LocalPlayerIndex == 0 ? vx : PinballBreakoutEngine.ArenaWidth - vx;
        if (Math.Abs(canonicalX - _lastHoverCanonicalX) > 0.35)
        {
            _lastHoverCanonicalX = canonicalX;
            PointerTargetXChanged?.Invoke(canonicalX);
        }
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        PrimaryActionTriggered?.Invoke();
    }

    // ==================== Coordinate Mapping (Canonical <-> Screen) ====================

    private WpfPoint ToScreen(double cx, double cy, PinballOrientation orient)
    {
        const double W = PinballBreakoutEngine.ArenaWidth;
        const double H = PinballBreakoutEngine.ArenaHeight;

        double vx = LocalPlayerIndex == 0 ? cx : W - cx;
        double vy = LocalPlayerIndex == 0 ? cy : H - cy;

        if (orient == PinballOrientation.Vertical)
        {
            return new WpfPoint(
                _boardRect.Left + (vx / W) * _boardRect.Width,
                _boardRect.Top + (vy / H) * _boardRect.Height);
        }
        else
        {
            return new WpfPoint(
                _boardRect.Left + ((H - vy) / H) * _boardRect.Width,
                _boardRect.Top + (vx / W) * _boardRect.Height);
        }
    }

    private WpfRect ToScreenRect(double cx, double cy, double cw, double ch, PinballOrientation orient)
    {
        var p1 = ToScreen(cx, cy, orient);
        var p2 = ToScreen(cx + cw, cy + ch, orient);
        return new WpfRect(
            Math.Min(p1.X, p2.X),
            Math.Min(p1.Y, p2.Y),
            Math.Abs(p2.X - p1.X),
            Math.Abs(p2.Y - p1.Y));
    }

    private double ScaleLen(double canonicalLen)
    {
        double sx = _lastOrientation == PinballOrientation.Vertical
            ? _boardRect.Width / PinballBreakoutEngine.ArenaWidth
            : _boardRect.Height / PinballBreakoutEngine.ArenaWidth;
        return canonicalLen * sx;
    }

    // ==================== Event VFX Triggers ====================

    public void TriggerPinballEvent(PinballEvent ev)
    {
        if (_boardRect.Width < 10) return;
        var pt = ToScreen(ev.X, ev.Y, _lastOrientation);
        bool isLocal = ev.PlayerIndex == LocalPlayerIndex;
        var accent = isLocal ? WpfColor.FromRgb(0, 232, 255) : WpfColor.FromRgb(255, 64, 178);

        switch (ev.Kind)
        {
            case PinballEventKind.PaddleHit:
                SpawnBurst(pt.X, pt.Y, accent, 10, 170, 0.30, 4.5, kind: 3);
                SpawnRing(pt.X, pt.Y, 6, 40, accent, 0.24, 2.0);
                break;

            case PinballEventKind.WallHit:
                SpawnBurst(pt.X, pt.Y, WpfColor.FromRgb(120, 220, 255), 5, 110, 0.20, 3.0, kind: 2);
                break;

            case PinballEventKind.BrickHit:
            {
                var c = BrickPalette[Math.Abs(ev.Value) % BrickPalette.Length];
                SpawnBurst(pt.X, pt.Y, c, 7, 150, 0.25, 3.8, kind: 3);
                break;
            }

            case PinballEventKind.BrickBreak:
            {
                var c = BrickPalette[Math.Abs(ev.Value) % BrickPalette.Length];
                _brickBreakBurstsThisFrame++;
                // Coalesce massive chain-reaction explosions (e.g. 12 bricks in 1 frame) so visuals look crisp & explosive without saturating particles!
                if (_brickBreakBurstsThisFrame <= 4)
                {
                    SpawnBurst(pt.X, pt.Y, c, 9, 230, 0.38, 5.2, kind: 9);
                    if (_ringsSpawnedThisFrame < 3) { SpawnRing(pt.X, pt.Y, 6, 42, c, 0.25, 2.0); _ringsSpawnedThisFrame++; }
                    AddShake(1.6);
                }
                else if (_brickBreakBurstsThisFrame <= 12)
                {
                    SpawnBurst(pt.X, pt.Y, c, 4, 210, 0.30, 4.5, kind: 3);
                }
                break;
            }

            case PinballEventKind.BumperHit:
            {
                var c = WpfColor.FromRgb(255, 220, 56);
                SpawnBurst(pt.X, pt.Y, c, 14, 280, 0.38, 4.5, kind: 3);
                SpawnRing(pt.X, pt.Y, 16, 76, c, 0.32, 3.0);
                SpawnStarburst(pt.X, pt.Y, 40, c, 0.24, 6);
                AddShake(3.0);
                if (ev.Value >= 3 && ev.Value % 2 == 1)
                    SpawnFloatText($"COMBO ×{ev.Value}!", pt.X, pt.Y - 14, c, 16 + Math.Min(8, ev.Value), 2);
                break;
            }

            case PinballEventKind.TurboBumperHit:
            {
                var fire = WpfColor.FromRgb(255, 142, 28);
                var gold = WpfColor.FromRgb(255, 244, 128);
                SpawnBurst(pt.X, pt.Y, fire, 24, 380, 0.48, 5.4, kind: 3);
                SpawnRing(pt.X, pt.Y, 18, 118, fire, 0.40, 4.2);
                SpawnRing(pt.X, pt.Y, 10, 74, gold, 0.28, 2.6, diamond: true);
                SpawnStarburst(pt.X, pt.Y, 68, gold, 0.32, 8);
                AddShake(6.5);
                SpawnFloatText("TURBO BOOST!!", pt.X, pt.Y - 18, gold, 18, 2);
                break;
            }

            case PinballEventKind.BombExplosion:
            {
                var blast = WpfColor.FromRgb(255, 76, 36);
                var core = WpfColor.FromRgb(255, 236, 128);
                SpawnBurst(pt.X, pt.Y, blast, 36, 440, 0.62, 6.2, kind: 9);
                SpawnBurst(pt.X, pt.Y, core, 18, 300, 0.45, 5.0, kind: 3);
                SpawnRing(pt.X, pt.Y, 12, 160, blast, 0.48, 5.2);
                SpawnStarburst(pt.X, pt.Y, 92, core, 0.35, 8);
                AddShake(10.5);
                TriggerFlash(0.22, blast);
                SpawnFloatText("CHAIN BLAST!!", pt.X, pt.Y - 16, core, 22, 3);
                break;
            }

            case PinballEventKind.PrismSplit:
            {
                var prism = WpfColor.FromRgb(232, 121, 249);
                SpawnBurst(pt.X, pt.Y, prism, 20, 310, 0.46, 4.8, kind: 8);
                SpawnRing(pt.X, pt.Y, 8, 86, WpfColor.FromRgb(56, 232, 255), 0.36, 3.0, diamond: true);
                AddShake(4.0);
                SpawnFloatText($"PRISM SPLIT ×{ev.Value}!", pt.X, pt.Y - 14, WpfColor.FromRgb(245, 208, 254), 17, 2);
                break;
            }

            case PinballEventKind.PortalWarp:
            {
                var dstPt = ToScreen(ev.DirX, ev.DirY, _lastOrientation);
                var violet = WpfColor.FromRgb(192, 132, 252);
                var cyan = WpfColor.FromRgb(56, 232, 255);
                SpawnRing(pt.X, pt.Y, 6, 62, violet, 0.34, 3.0);
                SpawnRing(dstPt.X, dstPt.Y, 6, 78, cyan, 0.38, 3.4);
                SpawnBurst(dstPt.X, dstPt.Y, cyan, 14, 260, 0.36, 4.2, kind: 3);
                Lasers.Add(new LaserLineFx { Start = pt, End = dstPt, Life = 0, MaxLife = 0.28, Thickness = 2.8, Color = violet, JaggedLightning = true, Seed = _frameCounter });
                AddShake(3.2);
                break;
            }

            case PinballEventKind.BoostPadHit:
            {
                var aqua = WpfColor.FromRgb(56, 255, 214);
                SpawnBurst(pt.X, pt.Y, aqua, 12, 260, 0.30, 3.8, kind: 3);
                SpawnRing(pt.X, pt.Y, 8, 64, aqua, 0.28, 2.6, diamond: true);
                break;
            }

            case PinballEventKind.SlingshotHit:
                SpawnBurst(pt.X, pt.Y, WpfColor.FromRgb(56, 255, 214), 12, 240, 0.32, 4.0, kind: 3);
                SpawnRing(pt.X, pt.Y, 6, 48, WpfColor.FromRgb(56, 255, 214), 0.26, 2.4);
                AddShake(2.6);
                break;

            case PinballEventKind.PerfectSmash:
            {
                var fire = WpfColor.FromRgb(255, 118, 24);
                var gold = WpfColor.FromRgb(255, 242, 128);
                SpawnBurst(pt.X, pt.Y, fire, 34, 420, 0.65, 6.2, kind: 3);
                SpawnBurst(pt.X, pt.Y, gold, 18, 280, 0.50, 5.2, kind: 5);
                SpawnRing(pt.X, pt.Y, 12, 135, fire, 0.45, 5.0);
                SpawnRing(pt.X, pt.Y, 6, 90, gold, 0.32, 3.2, diamond: true);
                SpawnStarburst(pt.X, pt.Y, 96, gold, 0.36, 8);
                AddShake(12.0);
                TriggerFlash(0.28, fire);
                TriggerChromatic(0.32);
                SpawnFloatText("PERFECT SMASH!", pt.X, pt.Y - 22, gold, 24, 3);
                break;
            }

            case PinballEventKind.ShieldBlock:
            {
                var sky = WpfColor.FromRgb(56, 189, 248);
                SpawnBurst(pt.X, pt.Y, sky, 22, 280, 0.50, 5.2, kind: 5);
                SpawnRing(pt.X, pt.Y, 10, 88, sky, 0.40, 3.8);
                AddShake(5.0);
                SpawnFloatText("SHIELD BLOCK!", pt.X, pt.Y, sky, 18, 2);
                break;
            }

            case PinballEventKind.PowerUpCollect:
            {
                var puKind = (PinballPowerUpKind)ev.Value;
                var c = GetPowerUpColor(puKind);
                SpawnBurst(pt.X, pt.Y, c, 20, 260, 0.52, 5.0, kind: 8);
                SpawnRing(pt.X, pt.Y, 8, 72, c, 0.38, 3.2);
                SpawnFloatText(GetPowerUpBanner(puKind), pt.X, pt.Y - 18, c, 17, 2);

                if (puKind is PinballPowerUpKind.ShrinkOpponent or PinballPowerUpKind.GravityVortex)
                {
                    var rivalY = ev.PlayerIndex == 0 ? PinballBreakoutEngine.TopPaddleY : PinballBreakoutEngine.BottomPaddleY;
                    var endPt = ToScreen(PinballBreakoutEngine.ArenaWidth * 0.5, rivalY, _lastOrientation);
                    SpawnAttackBeam(pt, endPt, c, power: 4, targetIsLeft: !isLocal);
                }
                break;
            }

            case PinballEventKind.MultiBallSurge:
            {
                var c = ev.Value >= 12 ? WpfColor.FromRgb(255, 72, 232) : WpfColor.FromRgb(0, 242, 255);
                SpawnBurst(pt.X, pt.Y, c, 36, 400, 0.68, 5.6, kind: 8);
                SpawnRing(pt.X, pt.Y, 12, 165, c, 0.52, 4.6);
                SpawnStarburst(pt.X, pt.Y, 110, WpfColor.FromRgb(255, 244, 150), 0.42, 10);
                AddShake(9.5);
                TriggerFlash(0.22, c);
                string label = ev.Value >= 18 ? $"CHAOS STORM ×{ev.Value}!!"
                    : ev.Value >= 9 ? $"MEGA BALLS ×{ev.Value}!"
                    : $"MULTI-BALL ×{ev.Value}!";
                SpawnFloatText(label, pt.X, pt.Y, WpfColor.FromRgb(255, 250, 180), ev.Value >= 12 ? 26 : 21, 3);
                break;
            }

            case PinballEventKind.BallClash:
                if (Particles.Count < MaxParticles - 60)
                    SpawnBurst(pt.X, pt.Y, WpfColor.FromRgb(224, 248, 255), 3, 130, 0.18, 2.8, kind: 2);
                break;

            case PinballEventKind.GoalScored:
            {
                var c = isLocal ? WpfColor.FromRgb(255, 58, 92) : WpfColor.FromRgb(56, 255, 168);
                SpawnBurst(pt.X, pt.Y, c, 32, 360, 0.68, 6.2, kind: 9);
                SpawnRing(pt.X, pt.Y, 10, 145, c, 0.50, 4.5);
                AddShake(11.0);
                TriggerFlash(0.25, c);
                SpawnFloatText(isLocal ? "-1 CORE HP!" : "CORE BREACH!!", pt.X, pt.Y, c, 24, 3);
                break;
            }

            case PinballEventKind.BrickRegenWave:
                SpawnRing(pt.X, pt.Y, 14, 130, WpfColor.FromRgb(74, 255, 138), 0.48, 3.6);
                SpawnFloatText("WALL REGEN!", pt.X, pt.Y, WpfColor.FromRgb(134, 239, 172), 18, 2);
                break;

            case PinballEventKind.VortexSpawn:
                SpawnRing(pt.X, pt.Y, 10, 110, WpfColor.FromRgb(168, 85, 247), 0.50, 4.0);
                SpawnFloatText("GRAVITY VORTEX!", pt.X, pt.Y - 12, WpfColor.FromRgb(216, 180, 254), 19, 2);
                break;

            case PinballEventKind.SuddenDeath:
                TriggerFlash(0.30, WpfColor.FromRgb(255, 42, 85));
                AddShake(10.0);
                SpawnFloatText("SUDDEN DEATH OVERDRIVE!", _boardRect.Left + _boardRect.Width * 0.5, _boardRect.Top + _boardRect.Height * 0.5,
                    WpfColor.FromRgb(255, 92, 128), 26, 3);
                break;
        }
    }

    public void TriggerPreviewVfx(int tier)
    {
        double cx = ActualWidth * 0.5, cy = ActualHeight * 0.5;
        if (cx < 20) return;
        var c = tier >= 3 ? WpfColor.FromRgb(255, 120, 32) : WpfColor.FromRgb(0, 232, 255);
        SpawnBurst(cx, cy, c, 24 + tier * 10, 360, 0.65, 5.5, kind: 3);
        SpawnRing(cx, cy, 12, 120 + tier * 25, c, 0.45, 4.0);
        AddShake(6.0 + tier * 2.5);
    }

    private void SpawnBurst(double cx, double cy, WpfColor col, int count, double speed, double life, double size, int kind = 3)
    {
        _ = life;
        _ = size;
        // Adaptive particle budget keeps UI thread < 2ms even during 20-ball + multi-bomb explosions!
        int cap = _lastRenderedBallCount >= 8 ? 95 : 165;
        if (Particles.Count >= cap) return;
        int allowed = Math.Min(count, cap - Particles.Count);
        SpawnRadialSparks(cx, cy, allowed, col, speed * 0.35, speed, kind);
    }

    private void SpawnRing(double cx, double cy, double r0, double r1, WpfColor col, double life, double thick, bool diamond = false)
    {
        if (!EnableSweepAndRings || Rings.Count >= 18) return;
        Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = r0, EndRadius = r1, Life = 0, MaxLife = life, Thickness = thick, Color = col, Diamond = diamond });
    }

    private void SpawnStarburst(double cx, double cy, double maxR, WpfColor col, double life, int points)
    {
        if (Starbursts.Count >= 16) return;
        Starbursts.Add(new StarburstGlint { Cx = cx, Cy = cy, MaxRadius = maxR, Life = 0, MaxLife = life, Rot = Rng.NextDouble() * Math.PI, Color = col, Points = points });
    }

    private void SpawnFloatText(string text, double x, double y, WpfColor col, double size, int tier)
    {
        if (Popups.Count >= 10) Popups.RemoveAt(0);
        Popups.Add(new FloatingText { Text = text, X = x, Y = y, Vy = -58, Life = 0, MaxLife = 0.85, Color = col, Size = size, Tier = tier });
    }

    private void SpawnAttackBeam(WpfPoint start, WpfPoint end, WpfColor col, int power, bool targetIsLeft)
    {
        var ctrl = new WpfPoint((start.X + end.X) * 0.5 + (Rng.NextDouble() - 0.5) * 90, (start.Y + end.Y) * 0.5);
        Beams.Add(new AttackBeam { Start = start, Control = ctrl, End = end, T = 0, Duration = 0.42, Color = col, Power = power, TargetIsLeft = targetIsLeft, TargetSlot = targetIsLeft ? 0 : 1 });
    }

    private void AddShake(double amount) => AddScreenImpact(true, amount, amount * 0.05, 0, 0, 0.25);

    private void TriggerFlash(double amount, WpfColor col)
    {
        _ = col;
        GlobalScreenFlash = Math.Min(1.0, GlobalScreenFlash + amount);
    }

    private void TriggerChromatic(double amount)
    {
        if (EnableChromaticSplit) LeftChromatic = Math.Min(1.0, LeftChromatic + amount);
    }

    // ==================== Main Zero-Alloc Render Pass ====================

    protected override void OnGameFrameTick(double dt)
    {
        _vortexSpinAngle += dt * 3.8;
        _brickBreakBurstsThisFrame = 0;
        _ringsSpawnedThisFrame = 0;
    }

    protected override void OnRenderStage(DrawingContext dc, double width, double height, WpfColor primaryAccent, WpfColor secondaryAccent, double leftAreaW, double rightAreaW)
    {
        _ = primaryAccent;
        _ = secondaryAccent;
        _ = leftAreaW;
        _ = rightAreaW;
        _frameCounter++;

        var snap = SnapshotProvider?.Invoke();
        if (snap is null) return;

        // Show OS cursor on match end / countdown overlay so player can easily click Rematch / Leave!
        var desiredCursor = snap.IsGameOver || !string.IsNullOrEmpty(StatusOverlay)
            ? System.Windows.Input.Cursors.Arrow
            : System.Windows.Input.Cursors.None;
        if (Cursor != desiredCursor) Cursor = desiredCursor;

        _lastOrientation = snap.Orientation;

        const double hudPadV = 46.0;
        const double hudPadH = 18.0;
        double availW = Math.Max(120, width - hudPadH * 2);
        double availH = Math.Max(120, height - hudPadV * 2);

        double targetAspect = snap.Orientation == PinballOrientation.Vertical
            ? PinballBreakoutEngine.ArenaWidth / PinballBreakoutEngine.ArenaHeight
            : PinballBreakoutEngine.ArenaHeight / PinballBreakoutEngine.ArenaWidth;

        double bw, bh;
        if (availW / availH > targetAspect)
        {
            bh = availH;
            bw = bh * targetAspect;
        }
        else
        {
            bw = availW;
            bh = bw / targetAspect;
        }

        _boardRect = new WpfRect((width - bw) * 0.5, (height - bh) * 0.5, bw, bh);

        DrawArenaBackdrop(dc, snap);
        DrawBoostPads(dc, snap);
        DrawVortexes(dc, snap);
        DrawPortals(dc, snap);
        DrawEnergyShields(dc, snap);
        DrawSlingshots(dc, snap);
        DrawBumpers(dc, snap);
        DrawBricks(dc, snap);
        DrawPowerUps(dc, snap);
        DrawLasers(dc, snap);
        DrawPaddle(dc, snap.BottomPaddle, isPlayer0: true, snap);
        DrawPaddle(dc, snap.TopPaddle, isPlayer0: false, snap);
        DrawBallsAndRibbonTrails(dc, snap);
        DrawHudOverlay(dc, snap, width, height);

        if (!string.IsNullOrEmpty(StatusOverlay))
            DrawCenterBanner(dc, StatusOverlay, width, height);
    }

    private void DrawArenaBackdrop(DrawingContext dc, PinballSnapshot snap)
    {
        dc.DrawRoundedRectangle(BoardBgBrush, snap.IsSuddenDeath ? SuddenFramePen : FramePen, _boardRect, 12, 12);

        int cols = snap.Orientation == PinballOrientation.Vertical ? 8 : 12;
        int rows = snap.Orientation == PinballOrientation.Vertical ? 12 : 8;
        for (int i = 1; i < cols; i++)
        {
            double x = _boardRect.Left + _boardRect.Width * i / cols;
            dc.DrawLine(GridPen, new WpfPoint(x, _boardRect.Top + 4), new WpfPoint(x, _boardRect.Bottom - 4));
        }
        for (int j = 1; j < rows; j++)
        {
            double y = _boardRect.Top + _boardRect.Height * j / rows;
            dc.DrawLine(GridPen, new WpfPoint(_boardRect.Left + 4, y), new WpfPoint(_boardRect.Right - 4, y));
        }

        double midX = _boardRect.Left + _boardRect.Width * 0.5;
        double midY = _boardRect.Top + _boardRect.Height * 0.5;
        if (snap.Orientation == PinballOrientation.Vertical)
            dc.DrawLine(CenterLinePen, new WpfPoint(_boardRect.Left + 8, midY), new WpfPoint(_boardRect.Right - 8, midY));
        else
            dc.DrawLine(CenterLinePen, new WpfPoint(midX, _boardRect.Top + 8), new WpfPoint(midX, _boardRect.Bottom - 8));

        double ringR = ScaleLen(58.0);
        dc.DrawEllipse(null, CenterLinePen, new WpfPoint(midX, midY), ringR, ringR);

        if (snap.Orientation == PinballOrientation.Vertical)
        {
            dc.DrawRectangle(TeamMyGlowBrush, null, new WpfRect(_boardRect.Left + 2, _boardRect.Bottom - 26, _boardRect.Width - 4, 24));
            dc.DrawRectangle(TeamOppGlowBrush, null, new WpfRect(_boardRect.Left + 2, _boardRect.Top + 2, _boardRect.Width - 4, 24));
        }
        else
        {
            dc.DrawRectangle(TeamMyGlowBrush, null, new WpfRect(_boardRect.Left + 2, _boardRect.Top + 2, 26, _boardRect.Height - 4));
            dc.DrawRectangle(TeamOppGlowBrush, null, new WpfRect(_boardRect.Right - 28, _boardRect.Top + 2, 26, _boardRect.Height - 4));
        }
    }

    private void DrawVortexes(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.Vortexes.Length; i++)
        {
            var v = snap.Vortexes[i];
            var pt = ToScreen(v.X, v.Y, snap.Orientation);
            double r = ScaleLen(v.Radius);
            double pulse = 0.88 + 0.12 * Math.Sin(_vortexSpinAngle * 2.5);

            dc.DrawEllipse(VortexOuterBrush, null, pt, r * 1.45 * pulse, r * 1.45 * pulse);

            for (int arm = 0; arm < 4; arm++)
            {
                double baseA = _vortexSpinAngle + arm * Math.PI * 0.5;
                var pA = new WpfPoint(pt.X + Math.Cos(baseA) * r * 0.25, pt.Y + Math.Sin(baseA) * r * 0.25);
                var pB = new WpfPoint(pt.X + Math.Cos(baseA + 0.9) * r * 0.85, pt.Y + Math.Sin(baseA + 0.9) * r * 0.85);
                dc.DrawLine(VortexArmPen, pA, pB);
            }

            dc.DrawEllipse(WpfBrushes.Black, VortexCorePen, pt, r * 0.28, r * 0.28);
        }
    }

    private void DrawEnergyShields(DrawingContext dc, PinballSnapshot snap)
    {
        DrawSingleShield(dc, snap.BottomPaddle, canonicalY: PinballBreakoutEngine.ArenaHeight - 6, snap.Orientation, isLocal: LocalPlayerIndex == 0);
        DrawSingleShield(dc, snap.TopPaddle, canonicalY: 6, snap.Orientation, isLocal: LocalPlayerIndex == 1);
    }

    private void DrawSingleShield(DrawingContext dc, PinballPaddleState pad, double canonicalY, PinballOrientation orient, bool isLocal)
    {
        if (pad.ShieldCharges <= 0) return;
        var a = ToScreen(10, canonicalY, orient);
        var b = ToScreen(PinballBreakoutEngine.ArenaWidth - 10, canonicalY, orient);
        dc.DrawLine(isLocal ? ShieldGlowLocalPen : ShieldGlowOppPen, a, b);
        dc.DrawLine(ShieldCorePen, a, b);

        var pipPen = isLocal ? ShieldPipLocalPen : ShieldPipOppPen;
        for (int i = 0; i < pad.ShieldCharges; i++)
        {
            double t = (i + 1.0) / (pad.ShieldCharges + 1.0);
            var pip = new WpfPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            dc.DrawEllipse(WpfBrushes.White, pipPen, pip, 4.5, 4.5);
        }
    }

    private void DrawSlingshots(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.Slingshots.Length; i++)
        {
            var sl = snap.Slingshots[i];
            var a = ToScreen(sl.X1, sl.Y1, snap.Orientation);
            var b = ToScreen(sl.X2, sl.Y2, snap.Orientation);
            bool hit = sl.Pulse > 0.22;
            dc.DrawLine(hit ? SlingshotGlowHitPen : SlingshotGlowPen, a, b);
            dc.DrawLine(hit ? SlingshotCoreHitPen : SlingshotCorePen, a, b);
        }
    }

    private void DrawBoostPads(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.BoostPads.Length; i++)
        {
            var bp = snap.BoostPads[i];
            var rect = ToScreenRect(bp.X, bp.Y, bp.Width, bp.Height, snap.Orientation);
            dc.DrawRoundedRectangle(bp.Pulse > 0.2 ? BoostPadHitBrush : BoostPadBrush, BoostPadPen, rect, 6, 6);

            // Animated neon chevron lines inside boost pad
            double cx = rect.Left + rect.Width * 0.5;
            double cy = rect.Top + rect.Height * 0.5;
            double s = Math.Min(rect.Width, rect.Height) * 0.26;
            dc.DrawLine(BoostPadPen, new WpfPoint(cx - s, cy + s * 0.4), new WpfPoint(cx, cy - s * 0.5));
            dc.DrawLine(BoostPadPen, new WpfPoint(cx, cy - s * 0.5), new WpfPoint(cx + s, cy + s * 0.4));
            dc.DrawLine(BoostPadPen, new WpfPoint(cx - s, cy - s * 0.2), new WpfPoint(cx, cy - s * 1.1));
            dc.DrawLine(BoostPadPen, new WpfPoint(cx, cy - s * 1.1), new WpfPoint(cx + s, cy - s * 0.2));
        }
    }

    private void DrawPortals(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.Portals.Length; i++)
        {
            var ptObj = snap.Portals[i];
            var pt = ToScreen(ptObj.X, ptObj.Y, snap.Orientation);
            double r = ScaleLen(ptObj.Radius) * (1.0 + ptObj.Pulse * 0.30);

            dc.DrawEllipse(PortalGlowBrush, null, pt, r * 1.42, r * 1.42);
            dc.DrawEllipse(WpfBrushes.Black, PortalOuterPen, pt, r, r);

            // Counter-rotating wormhole arcs
            for (int arm = 0; arm < 3; arm++)
            {
                double a = -_vortexSpinAngle * 1.4 + arm * (Math.PI * 2.0 / 3.0);
                var p1 = new WpfPoint(pt.X + Math.Cos(a) * r * 0.30, pt.Y + Math.Sin(a) * r * 0.30);
                var p2 = new WpfPoint(pt.X + Math.Cos(a + 0.75) * r * 0.85, pt.Y + Math.Sin(a + 0.75) * r * 0.85);
                dc.DrawLine(PortalInnerPen, p1, p2);
            }
        }
    }

    private void DrawBumpers(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.Bumpers.Length; i++)
        {
            var bm = snap.Bumpers[i];
            var pt = ToScreen(bm.X, bm.Y, snap.Orientation);
            double r = ScaleLen(bm.Radius) * (1.0 + bm.Pulse * 0.36);
            int ci = bm.ColorIdx % 6;
            bool hit = bm.Pulse > 0.25;

            if (bm.Kind == PinballBumperKind.Turbo)
            {
                // Turbo Hyper-Booster Circle (fiery double ring + electric bolt core!)
                dc.DrawEllipse(hit ? BumperAuraHitBrushes[5] : TurboAuraBrush, null, pt, r * 1.62, r * 1.62);
                dc.DrawEllipse(hit ? BumperHitBodyBrush : BumperBodyBrushes[5], TurboOuterPen, pt, r, r);
                dc.DrawEllipse(null, TurboInnerPen, pt, r * 0.68, r * 0.68);
                dc.DrawText(TurboGlyphFt, new WpfPoint(pt.X - TurboGlyphFt.Width * 0.5, pt.Y - TurboGlyphFt.Height * 0.5));
            }
            else
            {
                if (bm.Kind == PinballBumperKind.Orbiting)
                {
                    var railA = ToScreen(170, bm.Y, snap.Orientation);
                    var railB = ToScreen(PinballBreakoutEngine.ArenaWidth - 170, bm.Y, snap.Orientation);
                    dc.DrawLine(MovingTrackPen, railA, railB);
                }
                dc.DrawEllipse(hit ? BumperAuraHitBrushes[ci] : BumperAuraBrushes[ci], null, pt, r * 1.46, r * 1.46);
                dc.DrawEllipse(hit ? BumperHitBodyBrush : BumperBodyBrushes[ci],
                    hit ? BumperRingHitPens[ci] : BumperRingPens[ci], pt, r, r);
                dc.DrawEllipse(null, BumperInnerPen, pt, r * 0.56, r * 0.56);
            }
        }
    }

    private void DrawBricks(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.Bricks.Length; i++)
        {
            var br = snap.Bricks[i];
            var rect = ToScreenRect(br.X, br.Y, br.Width, br.Height, snap.Orientation);
            int ci = br.ColorIdx % 6;

            if (br.Kind == PinballBrickKind.Moving)
            {
                var trA = ToScreen(90, br.Y + br.Height * 0.5, snap.Orientation);
                var trB = ToScreen(PinballBreakoutEngine.ArenaWidth - 90, br.Y + br.Height * 0.5, snap.Orientation);
                dc.DrawLine(MovingTrackPen, trA, trB);
            }

            WpfBrush fill = br.HitFlash > 0.25 ? BrickFlashBrush
                : br.Kind == PinballBrickKind.Bomb ? BombFillBrush
                : br.Kind == PinballBrickKind.Prism ? PrismFillBrush
                : br.Kind == PinballBrickKind.Moving ? MovingFillBrush
                : br.Kind == PinballBrickKind.Steel ? SteelFillBrush
                : br.Kind == PinballBrickKind.Armor ? BrickArmorBrushes[ci]
                : BrickNormalBrushes[ci];

            WpfPen border = br.Kind == PinballBrickKind.PowerCore ? PowerCoreBorderPen
                : br.Kind == PinballBrickKind.Bomb ? BombBorderPen
                : br.Kind == PinballBrickKind.Prism ? PrismBorderPen
                : BrickBorderPen;

            dc.DrawRoundedRectangle(fill, border, rect, 4, 4);

            var sheenRect = new WpfRect(rect.Left + 2, rect.Top + 2, Math.Max(1, rect.Width - 4), Math.Max(1, rect.Height * 0.30));
            dc.DrawRoundedRectangle(BrickSheenBrush, null, sheenRect, 2, 2);

            if (br.Kind == PinballBrickKind.PowerCore)
            {
                double cx = rect.Left + rect.Width * 0.5;
                double cy = rect.Top + rect.Height * 0.5;
                double d = Math.Min(rect.Width, rect.Height) * (0.28 + 0.08 * Math.Sin(_vortexSpinAngle * 3.0));
                dc.DrawEllipse(WpfBrushes.White, null, new WpfPoint(cx, cy), d, d);
            }
            else if (br.Kind == PinballBrickKind.Bomb)
            {
                double cx = rect.Left + rect.Width * 0.5;
                double cy = rect.Top + rect.Height * 0.5;
                dc.DrawText(BombGlyphFt, new WpfPoint(cx - BombGlyphFt.Width * 0.5, cy - BombGlyphFt.Height * 0.5));
            }
            else if (br.Kind == PinballBrickKind.Prism)
            {
                double cx = rect.Left + rect.Width * 0.5;
                double cy = rect.Top + rect.Height * 0.5;
                double d = Math.Min(rect.Width, rect.Height) * 0.30;
                dc.DrawLine(PrismBorderPen, new WpfPoint(cx - d, cy), new WpfPoint(cx, cy - d));
                dc.DrawLine(PrismBorderPen, new WpfPoint(cx, cy - d), new WpfPoint(cx + d, cy));
                dc.DrawLine(PrismBorderPen, new WpfPoint(cx + d, cy), new WpfPoint(cx, cy + d));
                dc.DrawLine(PrismBorderPen, new WpfPoint(cx, cy + d), new WpfPoint(cx - d, cy));
            }
            else if (br.Hp < br.MaxHp)
            {
                dc.DrawLine(BrickCrackPen,
                    new WpfPoint(rect.Left + rect.Width * 0.25, rect.Top + 2),
                    new WpfPoint(rect.Left + rect.Width * 0.55, rect.Top + rect.Height * 0.55));
                dc.DrawLine(BrickCrackPen,
                    new WpfPoint(rect.Left + rect.Width * 0.55, rect.Top + rect.Height * 0.55),
                    new WpfPoint(rect.Left + rect.Width * 0.78, rect.Bottom - 2));
            }
        }
    }

    private void DrawPowerUps(DrawingContext dc, PinballSnapshot snap)
    {
        double r = ScaleLen(14.5);
        for (int i = 0; i < snap.PowerUps.Length; i++)
        {
            var pu = snap.PowerUps[i];
            int k = Math.Clamp((int)pu.Kind, 1, 11);
            var pt = ToScreen(pu.X, pu.Y, snap.Orientation);
            double pulse = 1.0 + 0.10 * Math.Sin(_vortexSpinAngle * 4.0 + pu.Id);

            dc.DrawEllipse(PowerUpAuraBrushes[k], null, pt, r * 1.52 * pulse, r * 1.52 * pulse);
            dc.DrawEllipse(PowerUpBgBrush, PowerUpBorderPens[k], pt, r, r);

            if (PowerUpGlyphs[k] is { } ft)
                dc.DrawText(ft, new WpfPoint(pt.X - ft.Width * 0.5, pt.Y - ft.Height * 0.5));
        }
    }

    private void DrawLasers(DrawingContext dc, PinballSnapshot snap)
    {
        for (int i = 0; i < snap.Lasers.Length; i++)
        {
            var l = snap.Lasers[i];
            var p1 = ToScreen(l.X, l.Y - 11, snap.Orientation);
            var p2 = ToScreen(l.X, l.Y + 11, snap.Orientation);
            dc.DrawLine(LaserGlowPen, p1, p2);
            dc.DrawLine(LaserCorePen, p1, p2);
        }
    }

    private void DrawPaddle(DrawingContext dc, PinballPaddleState pad, bool isPlayer0, PinballSnapshot snap)
    {
        bool isLocal = (isPlayer0 && LocalPlayerIndex == 0) || (!isPlayer0 && LocalPlayerIndex == 1);
        double py = pad.Y + pad.LungeOffset;
        var rect = ToScreenRect(pad.X - pad.HalfWidth, py - pad.HalfHeight, pad.HalfWidth * 2, pad.HalfHeight * 2, snap.Orientation);

        int theme = pad.SmashWindowTimer > 0 ? 2
            : pad.MagnetTimer > 0 ? 3
            : isLocal ? 0 : 1;

        var halo = new WpfRect(rect.Left - 4, rect.Top - 4, rect.Width + 8, rect.Height + 8);
        dc.DrawRoundedRectangle(PaddleHaloBrushes[theme], null, halo, 8, 8);
        dc.DrawRoundedRectangle(PaddleShellBrush,
            pad.SmashWindowTimer > 0 ? PaddleSmashBorderPens[theme] : PaddleBorderPens[theme], rect, 6, 6);

        double energyFrac = Math.Clamp(pad.SmashEnergy / 100.0, 0, 1);
        var barBrush = pad.SmashEnergy >= 35.0 ? PaddleSmashBarBrush : PaddleBarBrushes[theme];
        if (snap.Orientation == PinballOrientation.Vertical)
        {
            double bw = Math.Max(2, (rect.Width - 10) * energyFrac);
            var barRect = new WpfRect(rect.Left + (rect.Width - bw) * 0.5, rect.Top + rect.Height * 0.32, bw, Math.Max(3, rect.Height * 0.36));
            dc.DrawRoundedRectangle(barBrush, null, barRect, 2, 2);
        }
        else
        {
            double bh = Math.Max(2, (rect.Height - 10) * energyFrac);
            var barRect = new WpfRect(rect.Left + rect.Width * 0.32, rect.Top + (rect.Height - bh) * 0.5, Math.Max(3, rect.Width * 0.36), bh);
            dc.DrawRoundedRectangle(barBrush, null, barRect, 2, 2);
        }

        if (pad.LaserTimer > 0)
        {
            var pL = ToScreen(pad.X - pad.HalfWidth * 0.78, py + (isPlayer0 ? -11 : 11), snap.Orientation);
            var pR = ToScreen(pad.X + pad.HalfWidth * 0.78, py + (isPlayer0 ? -11 : 11), snap.Orientation);
            dc.DrawEllipse(LaserCannonBrush, null, pL, 4.2, 4.2);
            dc.DrawEllipse(LaserCannonBrush, null, pR, 4.2, 4.2);
        }

        int pIdx = isPlayer0 ? 0 : 1;
        for (int i = 0; i < snap.Balls.Length; i++)
        {
            var b = snap.Balls[i];
            if (b.StuckToPlayer != pIdx) continue;
            double offset = Math.Clamp(b.StuckOffsetX / Math.Max(1.0, pad.HalfWidth), -0.85, 0.85);
            double ang = offset * 0.85;
            double dx = Math.Sin(ang) * 140.0;
            double dy = (isPlayer0 ? -1.0 : 1.0) * Math.Cos(ang) * 140.0;
            dc.DrawLine(AimDashPen, ToScreen(b.X, b.Y, snap.Orientation), ToScreen(b.X + dx, b.Y + dy, snap.Orientation));
        }
    }

    private void DrawBallsAndRibbonTrails(DrawingContext dc, PinballSnapshot snap)
    {
        int ballCount = snap.Balls.Length;
        _lastRenderedBallCount = ballCount;
        int maxSegs = ballCount > 10 ? 3 : ballCount > 5 ? 6 : 9;

        for (int i = 0; i < ballCount; i++)
        {
            var b = snap.Balls[i];
            var pt = ToScreen(b.X, b.Y, snap.Orientation);
            double r = ScaleLen(b.Radius);

            bool isFlame = b.FlameTimer > 0;
            bool isTitan = b.TitanTimer > 0;
            int theme = isFlame ? 2 : isTitan ? 3 : (b.LastOwner == LocalPlayerIndex ? 0 : 1);

            if (!_trails.TryGetValue(b.Id, out var tr))
            {
                tr = new BallTrail();
                _trails[b.Id] = tr;
            }
            tr.LastSeenFrame = _frameCounter;
            tr.Pts[tr.Head] = pt;
            tr.Head = (tr.Head + 1) % tr.Pts.Length;
            if (tr.Count < tr.Pts.Length) tr.Count++;

            // Continuous glowing motion ribbon connecting sequential interpolated positions (zero strobing!)
            int segs = Math.Min(tr.Count - 1, maxSegs);
            for (int k = segs; k >= 1; k--)
            {
                int idxA = (tr.Head - 1 - k + tr.Pts.Length) % tr.Pts.Length;
                int idxB = (tr.Head - k + tr.Pts.Length) % tr.Pts.Length;
                var pA = tr.Pts[idxA];
                var pB = tr.Pts[idxB];
                double dx = pB.X - pA.X, dy = pB.Y - pA.Y;
                if (dx * dx + dy * dy > 150 * 150) continue; // skip teleports
                int penIdx = Math.Clamp((int)((1.0 - (double)(k - 1) / Math.Max(1, segs)) * (RibbonSteps - 1)), 0, RibbonSteps - 1);
                dc.DrawLine(TrailRibbonPens[theme, penIdx], pA, pB);
            }

            if (isFlame && (_frameCounter % 3 == 0) && Particles.Count < MaxParticles - 60)
                SpawnBurst(pt.X, pt.Y, WpfColor.FromRgb(255, 112, 24), 1, 70, 0.22, 3.2, kind: 2);

            dc.DrawEllipse(BallHaloBrushes[theme], null, pt, r * 1.72, r * 1.72);
            dc.DrawEllipse(BallCoreBrushes[theme], isTitan ? BallTitanPen : BallNormalPen, pt, r, r);
            dc.DrawEllipse(WpfBrushes.White, null, new WpfPoint(pt.X - r * 0.26, pt.Y - r * 0.26), r * 0.34, r * 0.34);
        }

        if (_frameCounter % 15 == 0 && _trails.Count > ballCount)
        {
            _staleTrailIds.Clear();
            foreach (var kv in _trails)
                if (_frameCounter - kv.Value.LastSeenFrame > 10) _staleTrailIds.Add(kv.Key);
            for (int i = 0; i < _staleTrailIds.Count; i++) _trails.Remove(_staleTrailIds[i]);
        }
    }

    private void DrawHudOverlay(DrawingContext dc, PinballSnapshot snap, double width, double height)
    {
        var myPad = LocalPlayerIndex == 0 ? snap.BottomPaddle : snap.TopPaddle;
        var oppPad = LocalPlayerIndex == 0 ? snap.TopPaddle : snap.BottomPaddle;

        string oppHearts = BuildHpBar(oppPad.Hp, oppPad.MaxHp);
        string myHearts = BuildHpBar(myPad.Hp, myPad.MaxHp);
        string ballBadge = snap.Balls.Length >= 3 ? $"  ● ×{snap.Balls.Length}" : "";
        int sec = (int)snap.ElapsedSeconds;
        string clock = $"{sec / 60:00}:{sec % 60:00}" + (snap.IsSuddenDeath ? " OVERDRIVE" : "");

        string topText = $"{OpponentPlayerName}  {oppHearts}   PTS {oppPad.Score:N0}" +
                         (oppPad.Combo >= 2 ? $"  ×{oppPad.Combo}" : "") +
                         $"     ⏱ {clock}{ballBadge}";
        if (!string.Equals(topText, _cachedTopText, StringComparison.Ordinal))
        {
            _cachedTopText = topText;
            _cachedTopFt = new FormattedText(topText, CultureInfo.InvariantCulture, WpfFlowDirection.LeftToRight,
                MonoTypeface, 12.5, HudTopTextBrush, 1.0);
        }
        if (_cachedTopFt is not null)
            DrawCachedHudPill(dc, _cachedTopFt, width * 0.5, 22, HudTopBorderPen);

        int energyPct = (int)(myPad.SmashEnergy / 5) * 5; // quantize to 5% so HUD doesn't rebuild every frame!
        string smashTag = myPad.SmashEnergy >= 35.0 ? $"⚡SMASH {energyPct}%" : $"CHARGE {energyPct}%";
        string botText = $"{LocalPlayerName}  {myHearts}   PTS {myPad.Score:N0}" +
                         (myPad.Combo >= 2 ? $"  COMBO ×{myPad.Combo}" : "") +
                         $"     {smashTag}";
        if (!string.Equals(botText, _cachedBotText, StringComparison.Ordinal))
        {
            _cachedBotText = botText;
            _cachedBotFt = new FormattedText(botText, CultureInfo.InvariantCulture, WpfFlowDirection.LeftToRight,
                MonoTypeface, 12.5, HudBotTextBrush, 1.0);
        }
        if (_cachedBotFt is not null)
            DrawCachedHudPill(dc, _cachedBotFt, width * 0.5, height - 22, HudBotBorderPen);
    }

    private static void DrawCachedHudPill(DrawingContext dc, FormattedText ft, double cx, double cy, WpfPen borderPen)
    {
        double pw = ft.Width + 28;
        const double ph = 28;
        var rect = new WpfRect(cx - pw * 0.5, cy - ph * 0.5, pw, ph);
        dc.DrawRoundedRectangle(HudPillBg, borderPen, rect, 14, 14);
        dc.DrawText(ft, new WpfPoint(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
    }

    private void DrawCenterBanner(DrawingContext dc, string text, double width, double height)
    {
        if (!string.Equals(text, _cachedBannerText, StringComparison.Ordinal))
        {
            _cachedBannerText = text;
            _cachedBannerFt = new FormattedText(text, CultureInfo.InvariantCulture, WpfFlowDirection.LeftToRight,
                HudTypeface, 28, WpfBrushes.White, 1.0);
        }
        if (_cachedBannerFt is null) return;
        double pw = _cachedBannerFt.Width + 56;
        double ph = _cachedBannerFt.Height + 28;
        var rect = new WpfRect((width - pw) * 0.5, (height - ph) * 0.5, pw, ph);
        dc.DrawRoundedRectangle(BannerBgBrush, BannerBorderPen, rect, 14, 14);
        dc.DrawText(_cachedBannerFt, new WpfPoint((width - _cachedBannerFt.Width) * 0.5, (height - _cachedBannerFt.Height) * 0.5));
    }

    private static string BuildHpBar(int hp, int maxHp)
    {
        int clamped = Math.Clamp(hp, 0, maxHp);
        return new string('♥', clamped) + new string('♡', Math.Max(0, maxHp - clamped));
    }

    private static WpfColor GetPowerUpColor(PinballPowerUpKind kind) => kind switch
    {
        PinballPowerUpKind.MultiBall => WpfColor.FromRgb(0, 240, 255),
        PinballPowerUpKind.FlameSurge => WpfColor.FromRgb(255, 104, 32),
        PinballPowerUpKind.ExpandPaddle => WpfColor.FromRgb(56, 255, 142),
        PinballPowerUpKind.ShrinkOpponent => WpfColor.FromRgb(255, 58, 178),
        PinballPowerUpKind.EnergyShield => WpfColor.FromRgb(56, 189, 248),
        PinballPowerUpKind.BrickRegen => WpfColor.FromRgb(163, 230, 53),
        PinballPowerUpKind.TwinLaser => WpfColor.FromRgb(250, 204, 21),
        PinballPowerUpKind.MagnetCatch => WpfColor.FromRgb(192, 132, 252),
        PinballPowerUpKind.GravityVortex => WpfColor.FromRgb(139, 92, 246),
        PinballPowerUpKind.TitanBall => WpfColor.FromRgb(255, 215, 48),
        PinballPowerUpKind.ChaosStorm => WpfColor.FromRgb(255, 72, 232),
        _ => Colors.White
    };

    private static string GetPowerUpGlyph(PinballPowerUpKind kind) => kind switch
    {
        PinballPowerUpKind.MultiBall => "×3+",
        PinballPowerUpKind.FlameSurge => "🔥",
        PinballPowerUpKind.ExpandPaddle => "↔",
        PinballPowerUpKind.ShrinkOpponent => "⇥⇤",
        PinballPowerUpKind.EnergyShield => "🛡",
        PinballPowerUpKind.BrickRegen => "▦",
        PinballPowerUpKind.TwinLaser => "⚡",
        PinballPowerUpKind.MagnetCatch => "U",
        PinballPowerUpKind.GravityVortex => "◎",
        PinballPowerUpKind.TitanBall => "★",
        PinballPowerUpKind.ChaosStorm => "20",
        _ => "?"
    };

    private static string GetPowerUpBanner(PinballPowerUpKind kind) => kind switch
    {
        PinballPowerUpKind.MultiBall => "MULTI-BALL!",
        PinballPowerUpKind.FlameSurge => "FLAME SURGE!",
        PinballPowerUpKind.ExpandPaddle => "EXPAND!",
        PinballPowerUpKind.ShrinkOpponent => "SHRINK RIVAL!",
        PinballPowerUpKind.EnergyShield => "ENERGY SHIELD!",
        PinballPowerUpKind.BrickRegen => "BRICK REGEN!",
        PinballPowerUpKind.TwinLaser => "TWIN LASER!",
        PinballPowerUpKind.MagnetCatch => "MAGNET CATCH!",
        PinballPowerUpKind.GravityVortex => "GRAVITY VORTEX!",
        PinballPowerUpKind.TitanBall => "TITAN BALL!",
        PinballPowerUpKind.ChaosStorm => "CHAOS STORM!!",
        _ => "POWER UP!"
    };
}
