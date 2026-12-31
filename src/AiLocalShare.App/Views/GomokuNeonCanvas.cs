using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// High-craft neon Gomoku stage featuring obsidian glass grid, pre-baked glowing cyan/magenta stones,
/// magnetic hover crosshair, overshoot stone placement with double ripple & grid flare,
/// live-3 / open-4 pulsing threat warnings, 5-in-a-row laser sweep celebration,
/// AI thinking radar scan, and click-to-place interactivity.
/// </summary>
public sealed class GomokuNeonCanvas : NeonStageBase
{
    private static readonly WpfColor CyanCore = WpfColor.FromRgb(0, 228, 255);
    private static readonly WpfColor MagentaCore = WpfColor.FromRgb(255, 58, 220);

    private static BitmapSource? _blackSprite;
    private static BitmapSource? _whiteSprite;

    private struct PlacementAnim
    {
        public int X, Y;
        public GomokuStone Stone;
        public double Elapsed;
        public double Duration;
    }

    private readonly List<PlacementAnim> _placements = new(16);
    private Rect _boardRect;
    private double _cellSize;
    private int _hoverX = -1, _hoverY = -1;
    private double _radarProgress;
    private double _threatPulse;
    private double _winSweepProgress = -1;
    private GomokuCell[] _lastWinLine = [];

    public Func<GomokuSnapshot?>? SnapshotProvider { get; set; }
    public GomokuStone LocalStone { get; set; } = GomokuStone.Black;
    public bool CanLocalMove { get; set; }
    public bool IsAiThinking { get; set; }
    public bool ShowThreatAlerts { get; set; } = true;
    public GomokuMovePlan? AiHintMove { get; set; }

    public event Action<int, int>? CellClicked;

    public GomokuNeonCanvas()
    {
        ShowOpponent = false;
        EnsureSprites();
        MouseMove += OnMouseMoveCanvas;
        MouseLeave += (_, _) => { _hoverX = -1; _hoverY = -1; };
        MouseLeftButtonDown += OnMouseDownCanvas;
    }

    private static void EnsureSprites()
    {
        if (_blackSprite is not null && _whiteSprite is not null) return;
        _blackSprite = BakeStoneSprite(CyanCore, WpfColor.FromRgb(180, 252, 255), WpfColor.FromRgb(10, 28, 52));
        _whiteSprite = BakeStoneSprite(MagentaCore, WpfColor.FromRgb(255, 200, 250), WpfColor.FromRgb(56, 12, 52));
    }

    private static BitmapSource BakeStoneSprite(WpfColor glow, WpfColor highlight, WpfColor innerCore)
    {
        const int sz = 64;
        const double c = sz * 0.5;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            for (int i = 3; i >= 1; i--)
            {
                double r = 20 + i * 3.8;
                byte a = (byte)(i == 3 ? 28 : i == 2 ? 56 : 92);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, glow.R, glow.G, glow.B)), null, new WpfPoint(c, c), r, r);
            }

            var rad = new RadialGradientBrush
            {
                GradientOrigin = new WpfPoint(0.34, 0.30),
                Center = new WpfPoint(0.45, 0.42),
                RadiusX = 0.65,
                RadiusY = 0.65
            };
            rad.GradientStops.Add(new GradientStop(Colors.White, 0.0));
            rad.GradientStops.Add(new GradientStop(highlight, 0.22));
            rad.GradientStops.Add(new GradientStop(glow, 0.60));
            rad.GradientStops.Add(new GradientStop(innerCore, 1.0));
            dc.DrawEllipse(rad, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(245, highlight.R, highlight.G, highlight.B)), 1.8), new WpfPoint(c, c), 21, 21);

            // Inner geometric energy ring
            dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(145, 255, 255, 255)), 1.2), new WpfPoint(c, c), 13.5, 13.5);
        }
        var bmp = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    public void TriggerStonePlaced(int x, int y, GomokuStone stone, int boardSize)
    {
        _placements.Add(new PlacementAnim { X = x, Y = y, Stone = stone, Elapsed = 0, Duration = 0.52 });
        if (_boardRect.Width <= 1 || boardSize <= 0) return;
        double cx = _boardRect.Left + (x + 0.5) * _cellSize;
        double cy = _boardRect.Top + (y + 0.5) * _cellSize;
        var col = stone == GomokuStone.Black ? CyanCore : MagentaCore;
        if (EnableSweepAndRings)
        {
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = _cellSize * 0.22, EndRadius = _cellSize * 1.65, Life = 0, MaxLife = 0.42, Thickness = 2.8, Color = col });
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = _cellSize * 0.14, EndRadius = _cellSize * 1.05, Life = -0.05, MaxLife = 0.32, Thickness = 1.6, Color = Colors.White });
            // Crisp cross-line light scan illuminating the stone's row and column!
            Lasers.Add(new LaserLineFx { Start = new WpfPoint(_boardRect.Left, cy), End = new WpfPoint(_boardRect.Right, cy), Life = 0, MaxLife = 0.30, Thickness = 2.2, Color = col });
            Lasers.Add(new LaserLineFx { Start = new WpfPoint(cx, _boardRect.Top), End = new WpfPoint(cx, _boardRect.Bottom), Life = 0, MaxLife = 0.30, Thickness = 2.2, Color = col });
        }
        SpawnRadialSparks(cx, cy, 12, col, 48, 165, kind: 8);
        AddScreenImpact(isLeft: true, shake: 1.8, pulse: 0.18, flash: 0.08, chromatic: 0, hueBoostAdd: 0.15);
    }

    public void TriggerWinLaser(GomokuCell[] winLine, GomokuStone winner)
    {
        _lastWinLine = winLine;
        _winSweepProgress = 0;
        if (winLine.Length < 2 || _boardRect.Width <= 1) return;

        var col = winner == GomokuStone.Black ? CyanCore : MagentaCore;
        var pStart = new WpfPoint(_boardRect.Left + (winLine[0].X + 0.5) * _cellSize, _boardRect.Top + (winLine[0].Y + 0.5) * _cellSize);
        var pEnd = new WpfPoint(_boardRect.Left + (winLine[^1].X + 0.5) * _cellSize, _boardRect.Top + (winLine[^1].Y + 0.5) * _cellSize);
        double vx = pEnd.X - pStart.X, vy = pEnd.Y - pStart.Y;
        double vlen = Math.Max(1, Math.Sqrt(vx * vx + vy * vy));
        var slashStart = new WpfPoint(pStart.X - vx / vlen * _cellSize * 1.2, pStart.Y - vy / vlen * _cellSize * 1.2);
        var slashEnd = new WpfPoint(pEnd.X + vx / vlen * _cellSize * 1.2, pEnd.Y + vy / vlen * _cellSize * 1.2);

        // High-energy lightsaber slash cutting through all 5 winning stones!
        Lasers.Add(new LaserLineFx { Start = slashStart, End = slashEnd, Life = 0, MaxLife = 1.45, Thickness = 10.5, Color = col });
        Lasers.Add(new LaserLineFx { Start = slashStart, End = slashEnd, Life = -0.04, MaxLife = 1.25, Thickness = 4.2, Color = Colors.White, JaggedLightning = true, Seed = Rng.Next(1, 99999) });
        for (int idx = 0; idx < winLine.Length; idx++)
        {
            var cell = winLine[idx];
            double cx = _boardRect.Left + (cell.X + 0.5) * _cellSize;
            double cy = _boardRect.Top + (cell.Y + 0.5) * _cellSize;
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = 4, EndRadius = _cellSize * 2.0, Life = -idx * 0.06, MaxLife = 0.72, Thickness = 3.2, Color = col });
            Starbursts.Add(new StarburstGlint { Cx = cx, Cy = cy, MaxRadius = _cellSize * 1.45, Life = -idx * 0.06, MaxLife = 0.65, Rot = idx * 0.4, Color = Colors.White, Points = 8 });
            SpawnCoolParticleBurst(cx, cy, 3, col, Colors.White, _boardRect.Bottom, includeVortex: false);
        }
        BoostFever(1.0);
        AddScreenImpact(isLeft: true, shake: 14, pulse: 1.7, flash: 0.65, chromatic: 10, hueBoostAdd: 3.5, rainbow: true);
        TriggerBanner(true, "⚔ FIVE IN A ROW!", col, 32, tier: 4);
    }

    public void TriggerPreviewVfx(int tier)
    {
        var snap = SnapshotProvider?.Invoke();
        int sz = snap?.Size ?? 15;
        int mid = sz / 2;
        if (tier <= 2)
        {
            TriggerStonePlaced(mid, mid, GomokuStone.Black, sz);
            TriggerBanner(true, "THREAT ALERT", WpfColor.FromRgb(255, 80, 120), 22, 2);
        }
        else
        {
            GomokuCell[] demo = [new(mid - 2, mid), new(mid - 1, mid), new(mid, mid), new(mid + 1, mid), new(mid + 2, mid)];
            TriggerWinLaser(demo, tier == 3 ? GomokuStone.Black : GomokuStone.White);
        }
    }

    protected override void OnGameFrameTick(double dt)
    {
        _threatPulse += dt * 4.5;
        if (IsAiThinking) _radarProgress = (_radarProgress + dt * 1.4) % 1.0;
        if (_winSweepProgress >= 0) _winSweepProgress = Math.Min(1.0, _winSweepProgress + dt * 1.8);

        for (int i = _placements.Count - 1; i >= 0; i--)
        {
            var a = _placements[i];
            a.Elapsed += dt;
            if (a.Elapsed >= a.Duration) _placements.RemoveAt(i);
            else _placements[i] = a;
        }
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        var snap = SnapshotProvider?.Invoke();
        int size = snap?.Size ?? 15;

        double topMargin = 54, bottomMargin = 32;
        double avail = Math.Max(140, Math.Min(w - 80, h - topMargin - bottomMargin));
        _cellSize = Math.Floor(avail / size);
        double bw = _cellSize * size;
        _boardRect = new Rect((w - bw) * 0.5, topMargin + (h - topMargin - bottomMargin - bw) * 0.5, bw, bw);
        LeftBoardRect = _boardRect;
        LeftCellSize = _cellSize;

        double sx = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.5 : 0;
        double sy = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.5 : 0;
        dc.PushTransform(new TranslateTransform(sx, sy));

        string badge = snap is null ? "" : snap.IsGameOver
            ? (snap.IsDraw ? "DRAW" : (snap.Winner == GomokuStone.Black ? "● CYAN WINS!" : "● MAGENTA WINS!"))
            : IsAiThinking ? "🤖 AI 思考中…"
            : CanLocalMove ? (snap.CurrentTurn == GomokuStone.Black ? "● 你的回合（青）" : "● 你的回合（品紅）")
            : (snap.CurrentTurn == GomokuStone.Black ? "● 等待青方…" : "● 等待品紅方…");

        DrawBoardFrame(dc, _boardRect, LeftTitle, badge, isLeft: true, accentColor);
        DrawGrid(dc, size, gridColor);

        if (snap is not null)
        {
            DrawThreats(dc, snap);
            DrawAiHint(dc, snap);
            DrawHoverCrosshair(dc, snap);
            DrawStones(dc, snap);
            DrawWinHighlight(dc, snap);
        }

        if (IsAiThinking)
        {
            double scanY = _boardRect.Top + _radarProgress * _boardRect.Height;
            var scanGrad = new LinearGradientBrush(
                WpfColor.FromArgb(0, 255, 58, 220),
                WpfColor.FromArgb(95, 255, 58, 220),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRectangle(scanGrad, null, new Rect(_boardRect.Left, Math.Max(_boardRect.Top, scanY - 26), _boardRect.Width, Math.Min(26, scanY - _boardRect.Top)));
            dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb(190, 255, 160, 240)), 1.6),
                new WpfPoint(_boardRect.Left, scanY), new WpfPoint(_boardRect.Right, scanY));
        }

        if (!string.IsNullOrEmpty(LeftStatusOverlay))
            DrawStatusOverlay(dc, _boardRect, LeftStatusOverlay, accentColor);

        dc.Pop();
    }

    private void DrawGrid(DrawingContext dc, int size, WpfColor gridColor)
    {
        var linePen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(88, gridColor.R, gridColor.G, gridColor.B)), 1.0);
        linePen.Freeze();
        double half = _cellSize * 0.5;
        double startX = _boardRect.Left + half;
        double startY = _boardRect.Top + half;
        double endX = _boardRect.Right - half;
        double endY = _boardRect.Bottom - half;

        for (int i = 0; i < size; i++)
        {
            double vx = startX + i * _cellSize;
            double hy = startY + i * _cellSize;
            dc.DrawLine(linePen, new WpfPoint(vx, startY), new WpfPoint(vx, endY));
            dc.DrawLine(linePen, new WpfPoint(startX, hy), new WpfPoint(endX, hy));
        }

        // Star points (hoshi)
        int[] stars = size == 13 ? [3, 6, 9] : size == 19 ? [3, 9, 15] : [3, 7, 11];
        var starBrush = new SolidColorBrush(WpfColor.FromArgb(195, gridColor.R, gridColor.G, gridColor.B));
        foreach (int sx in stars)
        {
            foreach (int sy in stars)
            {
                dc.DrawEllipse(starBrush, null, new WpfPoint(startX + sx * _cellSize, startY + sy * _cellSize), 3.1, 3.1);
            }
        }
    }

    private void DrawThreats(DrawingContext dc, GomokuSnapshot snap)
    {
        if (!ShowThreatAlerts || snap.Threats.Length == 0 || snap.IsGameOver) return;
        double pulse = 0.5 + 0.5 * Math.Sin(_threatPulse * 1.5);
        bool oppAboutToWin = false;
        bool oppLiveThree = false;

        foreach (var th in snap.Threats)
        {
            bool isOpponent = th.Owner != LocalStone;
            bool isFour = th.Severity >= 4;
            if (isOpponent && isFour) oppAboutToWin = true;
            else if (isOpponent && !isFour) oppLiveThree = true;

            var col = isFour
                ? (isOpponent ? WpfColor.FromRgb(255, 52, 88) : WpfColor.FromRgb(0, 240, 255))
                : (isOpponent ? WpfColor.FromRgb(255, 195, 45) : WpfColor.FromRgb(120, 255, 180));

            // Glowing threat line connecting the threatening stones
            if (th.Cells.Length >= 2)
            {
                var p0 = new WpfPoint(_boardRect.Left + (th.Cells[0].X + 0.5) * _cellSize, _boardRect.Top + (th.Cells[0].Y + 0.5) * _cellSize);
                var p1 = new WpfPoint(_boardRect.Left + (th.Cells[^1].X + 0.5) * _cellSize, _boardRect.Top + (th.Cells[^1].Y + 0.5) * _cellSize);
                dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(70 + pulse * 105), col.R, col.G, col.B)), isFour ? 8.5 : 4.5), p0, p1);
            }

            var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(95 + pulse * 145), col.R, col.G, col.B)), isFour ? 2.6 : 1.7);
            foreach (var c in th.Cells)
            {
                double cx = _boardRect.Left + (c.X + 0.5) * _cellSize;
                double cy = _boardRect.Top + (c.Y + 0.5) * _cellSize;
                dc.DrawEllipse(null, pen, new WpfPoint(cx, cy), _cellSize * 0.44 + pulse * 2.2, _cellSize * 0.44 + pulse * 2.2);
            }

            // CRITICAL EMPTY INTERSECTIONS (Exact squares to block or win!)
            if (th.CriticalCells is { Length: > 0 })
            {
                foreach (var cc in th.CriticalCells)
                {
                    double cx = _boardRect.Left + (cc.X + 0.5) * _cellSize;
                    double cy = _boardRect.Top + (cc.Y + 0.5) * _cellSize;
                    double rr = _cellSize * (0.34 + pulse * 0.11);
                    if (isFour)
                    {
                        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(55 + pulse * 70), col.R, col.G, col.B)),
                            new WpfPen(new SolidColorBrush(Colors.White), 2.0), new WpfPoint(cx, cy), rr, rr);
                        // Rotating sci-fi radar Target Reticle brackets!
                        dc.PushTransform(new TranslateTransform(cx, cy));
                        dc.PushTransform(new RotateTransform(_threatPulse * 38.0));
                        var retPen = new WpfPen(new SolidColorBrush(col), 2.8);
                        double br = rr + 5.0, tick = _cellSize * 0.18;
                        for (int q = 0; q < 4; q++)
                        {
                            double a = q * Math.PI * 0.5;
                            double bx = Math.Cos(a) * br, by = Math.Sin(a) * br;
                            dc.DrawLine(retPen, new WpfPoint(bx, by), new WpfPoint(Math.Cos(a) * (br + tick), Math.Sin(a) * (br + tick)));
                        }
                        dc.Pop();
                        dc.Pop();
                        string tag = isOpponent ? "⚠ 必擋!" : "⚡ 絕殺!";
                        DrawHintPillBadge(dc, cx, Math.Max(_boardRect.Top + 14, cy - _cellSize * 0.68), tag,
                            isOpponent ? WpfColor.FromArgb(240, 145, 18, 38) : WpfColor.FromArgb(240, 12, 95, 120),
                            isOpponent ? WpfColor.FromRgb(255, 85, 115) : Colors.Cyan, 10.0);
                    }
                    else if (isOpponent)
                    {
                        bool isKeyFork = th.Cells.Length == 1 && th.Cells[0].X == cc.X && th.Cells[0].Y == cc.Y;
                        var alertCol = isKeyFork ? WpfColor.FromRgb(255, 115, 220) : WpfColor.FromRgb(255, 200, 48);
                        var dash = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(160 + pulse * 85), alertCol.R, alertCol.G, alertCol.B)), isKeyFork ? 2.6 : 1.9) { DashStyle = DashStyles.Dash };
                        dc.DrawEllipse(isKeyFork ? new SolidColorBrush(WpfColor.FromArgb((byte)(35 + pulse * 45), alertCol.R, alertCol.G, alertCol.B)) : null, dash, new WpfPoint(cx, cy), rr * (isKeyFork ? 1.02 : 0.92), rr * (isKeyFork ? 1.02 : 0.92));
                        DrawHintPillBadge(dc, cx, Math.Max(_boardRect.Top + 13, cy - _cellSize * 0.65), isKeyFork ? "關鍵!" : "防",
                            isKeyFork ? WpfColor.FromArgb(235, 115, 22, 95) : WpfColor.FromArgb(220, 92, 62, 12), alertCol, isKeyFork ? 10.2 : 9.5);
                    }
                }
            }
        }

        // High-visibility danger alert banner at top of board when AI is 1 move away from 5-in-a-row!
        UpdateDangerState(oppAboutToWin ? 0.92 : oppLiveThree ? 0.42 : 0.0);
        if (oppAboutToWin)
        {
            LeftDangerFlash = Math.Max(LeftDangerFlash, 0.35 + pulse * 0.35);
            DrawHintPillBadge(dc, _boardRect.Left + _boardRect.Width * 0.5, _boardRect.Top + 20,
                "⚠ 危急！對方即將連五，請堵紅圈",
                WpfColor.FromArgb(240, 155, 18, 42),
                WpfColor.FromRgb(255, 110, 130), 12.0);
        }
        else if (oppLiveThree)
        {
            DrawHintPillBadge(dc, _boardRect.Left + _boardRect.Width * 0.5, _boardRect.Top + 20,
                "⚠ 注意：對方活三連線威脅",
                WpfColor.FromArgb(225, 105, 68, 12),
                WpfColor.FromRgb(255, 210, 65), 11.0);
        }
    }

    private void DrawAiHint(DrawingContext dc, GomokuSnapshot snap)
    {
        if (!ShowAiHint || AiHintMove is null || snap.IsGameOver || !CanLocalMove) return;
        var h = AiHintMove.Value;
        double pulse = 0.5 + 0.5 * Math.Sin(_threatPulse * 1.6);
        double cx = _boardRect.Left + (h.X + 0.5) * _cellSize;
        double cy = _boardRect.Top + (h.Y + 0.5) * _cellSize;
        var col = h.IsWinning ? WpfColor.FromRgb(255, 72, 120)
            : h.IsMustBlock ? WpfColor.FromRgb(255, 165, 35)
            : WpfColor.FromRgb(250, 204, 21);

        var crossPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(130, col.R, col.G, col.B)), 1.4) { DashStyle = DashStyles.Dash };
        dc.DrawLine(crossPen, new WpfPoint(cx - _cellSize * 0.9, cy), new WpfPoint(cx + _cellSize * 0.9, cy));
        dc.DrawLine(crossPen, new WpfPoint(cx, cy - _cellSize * 0.9), new WpfPoint(cx, cy + _cellSize * 0.9));

        var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(170 + pulse * 85), col.R, col.G, col.B)), 2.6);
        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(55 + pulse * 45), col.R, col.G, col.B)), pen,
            new WpfPoint(cx, cy), _cellSize * (0.36 + pulse * 0.09), _cellSize * (0.36 + pulse * 0.09));
        dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(Colors.White), 1.4),
            new WpfPoint(cx, cy), _cellSize * 0.22, _cellSize * 0.22);

        string label = h.IsWinning ? "⚡ 絕殺!" : h.IsMustBlock ? "⚠ 必防!" : "AI 建議";
        DrawHintPillBadge(dc, cx, Math.Max(_boardRect.Top + 14, cy - _cellSize * 0.72), label,
            WpfColor.FromArgb(230, 18, 22, 42), col, 10.5);
    }

    private void DrawHoverCrosshair(DrawingContext dc, GomokuSnapshot snap)
    {
        if (!CanLocalMove || snap.IsGameOver || _hoverX < 0 || _hoverY < 0 || _hoverX >= snap.Size || _hoverY >= snap.Size) return;
        if (snap.Cells[_hoverY * snap.Size + _hoverX] != 0) return;

        var col = LocalStone == GomokuStone.Black ? CyanCore : MagentaCore;
        double cx = _boardRect.Left + (_hoverX + 0.5) * _cellSize;
        double cy = _boardRect.Top + (_hoverY + 0.5) * _cellSize;
        var crossPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(65, col.R, col.G, col.B)), 1.0);
        dc.DrawLine(crossPen, new WpfPoint(_boardRect.Left, cy), new WpfPoint(_boardRect.Right, cy));
        dc.DrawLine(crossPen, new WpfPoint(cx, _boardRect.Top), new WpfPoint(cx, _boardRect.Bottom));
        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(75, col.R, col.G, col.B)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(190, col.R, col.G, col.B)), 1.5),
            new WpfPoint(cx, cy), _cellSize * 0.36, _cellSize * 0.36);
    }

    private void DrawStones(DrawingContext dc, GomokuSnapshot snap)
    {
        double spriteDraw = _cellSize * 1.12;
        HashSet<(int X, int Y)>? winSet = null;
        if (snap.IsGameOver && snap.WinLine.Length >= 5)
        {
            winSet = [];
            foreach (var wc in snap.WinLine) winSet.Add((wc.X, wc.Y));
        }
        for (int y = 0; y < snap.Size; y++)
        {
            for (int x = 0; x < snap.Size; x++)
            {
                var st = (GomokuStone)snap.Cells[y * snap.Size + x];
                if (st == GomokuStone.Empty) continue;
                var bmp = st == GomokuStone.Black ? _blackSprite : _whiteSprite;
                if (bmp is null) continue;

                double scale = 1.0;
                for (int i = 0; i < _placements.Count; i++)
                {
                    if (_placements[i].X == x && _placements[i].Y == y)
                    {
                        double t = Math.Clamp(_placements[i].Elapsed / _placements[i].Duration, 0, 1);
                        scale = 1.0 + 0.30 * Math.Sin((1.0 - t) * Math.PI * 1.6) * (1.0 - t);
                        break;
                    }
                }

                double cx = _boardRect.Left + (x + 0.5) * _cellSize;
                double cy = _boardRect.Top + (y + 0.5) * _cellSize;
                bool dimNonWinner = winSet is not null && !winSet.Contains((x, y));
                if (dimNonWinner) dc.PushOpacity(0.45);
                double s = spriteDraw * scale;
                dc.DrawImage(bmp, new Rect(cx - s * 0.5, cy - s * 0.5, s, s));
                if (dimNonWinner) dc.Pop();
            }
        }

        if (snap.LastMove is { } lm)
        {
            double cx = _boardRect.Left + (lm.X + 0.5) * _cellSize;
            double cy = _boardRect.Top + (lm.Y + 0.5) * _cellSize;
            dc.DrawEllipse(new SolidColorBrush(Colors.White), new WpfPen(new SolidColorBrush(WpfColor.FromArgb(200, 0, 0, 0)), 1.2), new WpfPoint(cx, cy), Math.Max(2.8, _cellSize * 0.11), Math.Max(2.8, _cellSize * 0.11));
        }
    }

    private void DrawWinHighlight(DrawingContext dc, GomokuSnapshot snap)
    {
        var line = snap.WinLine.Length >= 5 ? snap.WinLine : _lastWinLine;
        if (line.Length < 5 || !snap.IsGameOver) return;
        var col = snap.Winner == GomokuStone.Black ? CyanCore : MagentaCore;
        double prog = _winSweepProgress >= 0 ? _winSweepProgress : 1.0;
        var p0 = new WpfPoint(_boardRect.Left + (line[0].X + 0.5) * _cellSize, _boardRect.Top + (line[0].Y + 0.5) * _cellSize);
        var pEndFull = new WpfPoint(_boardRect.Left + (line[^1].X + 0.5) * _cellSize, _boardRect.Top + (line[^1].Y + 0.5) * _cellSize);
        var p1 = new WpfPoint(p0.X + (pEndFull.X - p0.X) * prog, p0.Y + (pEndFull.Y - p0.Y) * prog);
        dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb(165, col.R, col.G, col.B)), 12), p0, p1);
        dc.DrawLine(new WpfPen(new SolidColorBrush(Colors.White), 3.6), p0, p1);
        double litCount = prog * line.Length;
        for (int i = 0; i < line.Length; i++)
        {
            if (i > litCount) break;
            double cx = _boardRect.Left + (line[i].X + 0.5) * _cellSize;
            double cy = _boardRect.Top + (line[i].Y + 0.5) * _cellSize;
            dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(Colors.Gold), 2.4), new WpfPoint(cx, cy), _cellSize * 0.52, _cellSize * 0.52);
        }
    }

    private void OnMouseMoveCanvas(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var snap = SnapshotProvider?.Invoke();
        if (snap is null || _boardRect.Width <= 1 || _cellSize <= 1) return;
        var pt = e.GetPosition(this);
        if (!_boardRect.Contains(pt)) { _hoverX = -1; _hoverY = -1; return; }
        _hoverX = (int)((pt.X - _boardRect.Left) / _cellSize);
        _hoverY = (int)((pt.Y - _boardRect.Top) / _cellSize);
    }

    private void OnMouseDownCanvas(object sender, MouseButtonEventArgs e)
    {
        Focus();
        var snap = SnapshotProvider?.Invoke();
        if (!CanLocalMove || snap is null || snap.IsGameOver || _boardRect.Width <= 1) return;
        var pt = e.GetPosition(this);
        if (!_boardRect.Contains(pt)) return;
        int gx = Math.Clamp((int)((pt.X - _boardRect.Left) / _cellSize), 0, snap.Size - 1);
        int gy = Math.Clamp((int)((pt.Y - _boardRect.Top) / _cellSize), 0, snap.Size - 1);
        CellClicked?.Invoke(gx, gy);
    }
}
