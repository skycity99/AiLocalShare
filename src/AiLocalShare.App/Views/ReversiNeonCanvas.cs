using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// High-impact 3D Neon Reversi / Othello stage featuring:
/// - Staggered outward 3D domino coin-flip animations with midpoint color swap &amp; spark bursts
/// - Real-time hover flip preview (ghost disc + glowing rings on all enemy discs to be flipped + "+N" badge)
/// - Corner strike cross-shockwaves, Mega Flip rainbow shake, PASS banners, live tug-of-war score bar,
///   and tactical AI Hint overlay with flip preview and reason badge
/// </summary>
public sealed class ReversiNeonCanvas : NeonStageBase
{
    private sealed class FlipAnim
    {
        public int X, Y;
        public ReversiDisc FromDisc, ToDisc;
        public double Delay, Elapsed, Duration = 0.28;
        public bool Sparked;
    }

    public Func<ReversiSnapshot?>? SnapshotProvider { get; set; }
    public Func<int, int, ReversiCell[]>? HoverFlipsProvider { get; set; }
    public ReversiDisc LocalDisc { get; set; } = ReversiDisc.Black;
    public bool CanLocalMove { get; set; } = true;
    public bool IsAiThinking { get; set; }
    public ReversiMovePlan? AiHintMove { get; set; }

    public event Action<int, int>? CellClicked;

    private readonly List<FlipAnim> _flipAnims = [];
    private double _animTime;
    private int _hoverX = -1, _hoverY = -1;
    private ReversiCell[] _hoverFlips = [];
    private Rect _boardRect;
    private double _cellSize;
    private double _dropPopElapsed = 1.0;
    private ReversiCell? _dropPopCell;

    public ReversiNeonCanvas()
    {
        ShowOpponent = false;
    }

    public new void ResetEffects()
    {
        base.ResetEffects();
        _flipAnims.Clear();
        _hoverX = _hoverY = -1;
        _hoverFlips = [];
        _dropPopCell = null;
    }

    public void TriggerMoveVfx(ReversiMoveRecord rec)
    {
        _dropPopCell = new ReversiCell(rec.X, rec.Y);
        _dropPopElapsed = 0;

        var oldDisc = ReversiEngine.OpponentOf(rec.Disc);
        for (int i = 0; i < rec.Flipped.Length; i++)
        {
            var fc = rec.Flipped[i];
            _flipAnims.RemoveAll(f => f.X == fc.X && f.Y == fc.Y);
            _flipAnims.Add(new FlipAnim
            {
                X = fc.X,
                Y = fc.Y,
                FromDisc = oldDisc,
                ToDisc = rec.Disc,
                Delay = 0.04 + i * 0.038,
                Elapsed = 0,
                Duration = 0.28
            });
        }

        if (_boardRect.Width <= 1 || _cellSize <= 1) return;
        double px = _boardRect.Left + (rec.X + 0.5) * _cellSize;
        double py = _boardRect.Top + (rec.Y + 0.5) * _cellSize;
        var col = DiscBrightColor(rec.Disc);

        Rings.Add(new ShockwaveRing { Cx = px, Cy = py, StartRadius = _cellSize * 0.15, EndRadius = _cellSize * 1.35, Life = 0, MaxLife = 0.36, Thickness = 2.6, Color = col });
        SpawnRadialSparks(px, py, 10, col, 55, 190, kind: 8);

        if (rec.IsCorner)
        {
            BoostFever(0.32);
            SpawnCoolParticleBurst(px, py, 4, Colors.Gold, col, _boardRect.Bottom, includeVortex: true);
            Rings.Add(new ShockwaveRing { Cx = px, Cy = py, StartRadius = 8, EndRadius = _boardRect.Width * 0.55, Life = 0, MaxLife = 0.55, Thickness = 4.0, Color = Colors.Gold, Diamond = true });
            AddScreenImpact(true, 6.5, 0.55, 0.22, 5, 1.2, rainbow: false);
            TriggerBanner(true, "★ CORNER!", Colors.Gold, 28, tier: 3);
        }
        else if (rec.Flipped.Length >= 6)
        {
            BoostFever(0.38);
            SpawnCoolParticleBurst(px, py, 4, col, Colors.White, _boardRect.Bottom, includeVortex: true);
            AddScreenImpact(true, 7.5, 0.65, 0.25, 6, 1.5, rainbow: true);
            TriggerBanner(true, $"⚡ MEGA FLIP +{rec.Flipped.Length}!", col, 28, tier: 3);
        }
        else if (rec.Flipped.Length >= 4)
        {
            BoostFever(0.18);
            AddScreenImpact(true, 3.2, 0.30, 0.12, 0, 0.6, rainbow: false);
        }
    }

    public void TriggerPassVfx(ReversiDisc passedDisc)
    {
        var col = passedDisc == ReversiDisc.Black ? WpfColor.FromRgb(255, 92, 178) : WpfColor.FromRgb(0, 232, 255);
        TriggerBanner(true, "PASS!", col, 30, tier: 2);
    }

    public void TriggerPreviewVfx(int tier)
    {
        if (_boardRect.Width <= 1) return;
        double cx = _boardRect.Left + _boardRect.Width * 0.5;
        double cy = _boardRect.Top + _boardRect.Height * 0.5;
        SpawnCoolParticleBurst(cx, cy, tier, WpfColor.FromRgb(0, 232, 255), Colors.Gold, _boardRect.Bottom, includeVortex: true);
        AddScreenImpact(true, 4 + tier * 2, 0.5, 0.2, tier >= 3 ? 6 : 0, 1.2, rainbow: tier >= 4);
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdateHover(e.GetPosition(this));
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverX = _hoverY = -1;
        _hoverFlips = [];
        Cursor = WpfCursors.Arrow;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        UpdateHover(e.GetPosition(this));
        if (CanLocalMove && _hoverX >= 0 && _hoverY >= 0 && _hoverFlips.Length > 0)
        {
            CellClicked?.Invoke(_hoverX, _hoverY);
            _hoverFlips = [];
            e.Handled = true;
        }
    }

    private void UpdateHover(WpfPoint pos)
    {
        var snap = SnapshotProvider?.Invoke();
        if (snap is null || snap.IsGameOver || !CanLocalMove || _boardRect.Width <= 1 || !_boardRect.Contains(pos))
        {
            _hoverX = _hoverY = -1;
            _hoverFlips = [];
            Cursor = WpfCursors.Arrow;
            return;
        }
        int gx = Math.Clamp((int)((pos.X - _boardRect.Left) / _cellSize), 0, snap.Size - 1);
        int gy = Math.Clamp((int)((pos.Y - _boardRect.Top) / _cellSize), 0, snap.Size - 1);
        if (gx != _hoverX || gy != _hoverY || _hoverFlips.Length == 0)
        {
            _hoverX = gx;
            _hoverY = gy;
            _hoverFlips = HoverFlipsProvider?.Invoke(gx, gy) ?? [];
        }
        Cursor = _hoverFlips.Length > 0 ? WpfCursors.Hand : WpfCursors.Arrow;
    }

    protected override void OnGameFrameTick(double dt)
    {
        _animTime += dt;
        if (_dropPopElapsed < 1.0) _dropPopElapsed = Math.Min(1.0, _dropPopElapsed + dt * 5.2);

        for (int i = _flipAnims.Count - 1; i >= 0; i--)
        {
            var f = _flipAnims[i];
            if (f.Delay > 0)
            {
                f.Delay -= dt;
                continue;
            }
            f.Elapsed += dt;
            if (!f.Sparked && f.Elapsed >= f.Duration * 0.48)
            {
                f.Sparked = true;
                if (_boardRect.Width > 1)
                {
                    double fx = _boardRect.Left + (f.X + 0.5) * _cellSize;
                    double fy = _boardRect.Top + (f.Y + 0.5) * _cellSize;
                    SpawnRadialSparks(fx, fy, 6, DiscBrightColor(f.ToDisc), 40, 145, kind: 8);
                }
            }
            if (f.Elapsed >= f.Duration)
                _flipAnims.RemoveAt(i);
        }
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        var snap = SnapshotProvider?.Invoke();
        int sz = snap?.Size ?? 8;

        const double topHud = 66;
        const double botPad = 24;
        const double sidePad = 28;
        double boardSpan = Math.Max(140, Math.Min(w - sidePad * 2, h - topHud - botPad));
        _cellSize = boardSpan / sz;
        _boardRect = new Rect((w - boardSpan) * 0.5, topHud + (h - topHud - botPad - boardSpan) * 0.5, boardSpan, boardSpan);
        LeftBoardRect = _boardRect;
        LeftCellSize = _cellSize;

        double sx = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.4 : 0;
        double sy = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.4 : 0;
        dc.PushTransform(new TranslateTransform(sx, sy));

        if (snap is not null)
            DrawTopScoreBar(dc, w, snap);

        // Deep emerald-obsidian board backing + neon frame
        var turnAccent = snap?.CurrentTurn == ReversiDisc.White
            ? WpfColor.FromRgb(255, 76, 178)
            : WpfColor.FromRgb(0, 232, 255);
        DrawBoardFrame(dc, _boardRect, LeftTitle, snap is null ? "" : $"{sz}×{sz} · #{snap.MoveCount}", true, turnAccent);

        // Subtle emerald board felt tint
        var feltGrad = new RadialGradientBrush(
            WpfColor.FromArgb(88, 12, 68, 72),
            WpfColor.FromArgb(140, 6, 18, 32));
        dc.DrawRoundedRectangle(feltGrad, null, _boardRect, 6, 6);

        // Grid lines + golden corner marks
        var gridPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(92, 0, 224, 210)), 1.05);
        for (int i = 1; i < sz; i++)
        {
            double gx = _boardRect.Left + i * _cellSize;
            double gy = _boardRect.Top + i * _cellSize;
            dc.DrawLine(gridPen, new WpfPoint(gx, _boardRect.Top), new WpfPoint(gx, _boardRect.Bottom));
            dc.DrawLine(gridPen, new WpfPoint(_boardRect.Left, gy), new WpfPoint(_boardRect.Right, gy));
        }
        DrawCornerHighlights(dc, sz);

        if (snap is not null)
        {
            // Valid move subtle beacons
            if (!snap.IsGameOver && CanLocalMove)
            {
                double p = 0.55 + 0.45 * Math.Sin(_animTime * 4.2);
                var validCol = DiscBrightColor(snap.CurrentTurn);
                var dotFill = new SolidColorBrush(WpfColor.FromArgb((byte)(65 + p * 65), validCol.R, validCol.G, validCol.B));
                var dotPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(120 + p * 90), validCol.R, validCol.G, validCol.B)), 1.3);
                foreach (var vm in snap.ValidMoves)
                {
                    double cx = _boardRect.Left + (vm.X + 0.5) * _cellSize;
                    double cy = _boardRect.Top + (vm.Y + 0.5) * _cellSize;
                    dc.DrawEllipse(dotFill, dotPen, new WpfPoint(cx, cy), _cellSize * 0.14, _cellSize * 0.14);
                }
            }

            // Build lookup for active flip animations
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    var disc = (ReversiDisc)snap.Cells[y * sz + x];
                    if (disc == ReversiDisc.Empty) continue;

                    double cx = _boardRect.Left + (x + 0.5) * _cellSize;
                    double cy = _boardRect.Top + (y + 0.5) * _cellSize;
                    double scaleX = 1.0, scaleY = 1.0;
                    var drawDisc = disc;

                    var anim = _flipAnims.FirstOrDefault(f => f.X == x && f.Y == y);
                    if (anim is not null)
                    {
                        if (anim.Delay > 0)
                        {
                            drawDisc = anim.FromDisc;
                        }
                        else
                        {
                            double t = Math.Clamp(anim.Elapsed / anim.Duration, 0, 1);
                            drawDisc = t < 0.5 ? anim.FromDisc : anim.ToDisc;
                            scaleX = Math.Max(0.06, Math.Abs(Math.Cos(t * Math.PI)));
                            scaleY = 1.0 + Math.Sin(t * Math.PI) * 0.14;
                        }
                    }
                    else if (_dropPopCell.HasValue && _dropPopCell.Value.X == x && _dropPopCell.Value.Y == y && _dropPopElapsed < 1.0)
                    {
                        double pop = 0.65 + 0.35 * Math.Sin(_dropPopElapsed * Math.PI * 0.5) + 0.12 * Math.Sin(_dropPopElapsed * Math.PI);
                        scaleX = scaleY = pop;
                    }

                    bool isLast = snap.LastMove.HasValue && snap.LastMove.Value.X == x && snap.LastMove.Value.Y == y;
                    Draw3DDisc(dc, cx, cy, _cellSize * 0.40, drawDisc, scaleX, scaleY, isLast);
                }
            }

            // Hover flip preview: ghost disc + highlight rings on all enemy discs that will flip + "+N" badge!
            if (CanLocalMove && !snap.IsGameOver && _hoverX >= 0 && _hoverY >= 0 && _hoverFlips.Length > 0)
            {
                var pCol = DiscBrightColor(snap.CurrentTurn);
                double hx = _boardRect.Left + (_hoverX + 0.5) * _cellSize;
                double hy = _boardRect.Top + (_hoverY + 0.5) * _cellSize;
                dc.PushOpacity(0.52);
                Draw3DDisc(dc, hx, hy, _cellSize * 0.39, snap.CurrentTurn, 1.0, 1.0, false);
                dc.Pop();

                var flipRingPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(225, 255, 224, 72)), 2.2)
                {
                    DashStyle = DashStyles.Dash
                };
                foreach (var fc in _hoverFlips)
                {
                    double fx = _boardRect.Left + (fc.X + 0.5) * _cellSize;
                    double fy = _boardRect.Top + (fc.Y + 0.5) * _cellSize;
                    dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(42, pCol.R, pCol.G, pCol.B)), flipRingPen, new WpfPoint(fx, fy), _cellSize * 0.44, _cellSize * 0.44);
                }

                var badgeFt = CreateText($"+{_hoverFlips.Length}", Math.Clamp(_cellSize * 0.28, 11, 16), System.Windows.Media.Brushes.White, HudTypeface);
                double bw = badgeFt.Width + 10, bh = badgeFt.Height + 3;
                var bRect = new Rect(hx - bw * 0.5, hy - bh * 0.5, bw, bh);
                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(225, 8, 14, 32)),
                    new WpfPen(new SolidColorBrush(pCol), 1.5), bRect, bh * 0.5, bh * 0.5);
                dc.DrawText(badgeFt, new WpfPoint(bRect.Left + 5, bRect.Top + 1.5));
            }

            // AI Hint [H] overlay
            if (ShowAiHint && AiHintMove is { } hint && !snap.IsGameOver && CanLocalMove)
            {
                double breathe = 0.55 + 0.45 * Math.Sin(_animTime * 5.2);
                var gold = Colors.Gold;
                double hx = _boardRect.Left + (hint.X + 0.5) * _cellSize;
                double hy = _boardRect.Top + (hint.Y + 0.5) * _cellSize;

                // Preview discs that AI hint would flip
                var hintFlipPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(160 * breathe), 255, 215, 0)), 2.0)
                {
                    DashStyle = DashStyles.Dot
                };
                foreach (var fc in hint.Flipped)
                {
                    double fx = _boardRect.Left + (fc.X + 0.5) * _cellSize;
                    double fy = _boardRect.Top + (fc.Y + 0.5) * _cellSize;
                    dc.DrawEllipse(null, hintFlipPen, new WpfPoint(fx, fy), _cellSize * 0.43, _cellSize * 0.43);
                }

                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(52 * breathe), 255, 215, 0)),
                    new WpfPen(new SolidColorBrush(gold), 2.8), new WpfPoint(hx, hy), _cellSize * (0.40 + 0.05 * breathe), _cellSize * (0.40 + 0.05 * breathe));

                string tag = string.IsNullOrEmpty(hint.ReasonTag) ? $"AI +{hint.FlipCount}" : hint.ReasonTag;
                var ft = CreateText(tag, 10.5, System.Windows.Media.Brushes.White, HudTypeface);
                double pw = ft.Width + 12, ph = ft.Height + 4;
                var pill = new Rect(Math.Clamp(hx - pw * 0.5, _boardRect.Left, _boardRect.Right - pw), Math.Max(_boardRect.Top, hy - _cellSize * 0.55 - ph), pw, ph);
                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(235, 14, 18, 36)),
                    new WpfPen(new SolidColorBrush(gold), 1.6), pill, ph * 0.5, ph * 0.5);
                dc.DrawText(ft, new WpfPoint(pill.Left + 6, pill.Top + 2));
            }
        }

        if (!string.IsNullOrEmpty(LeftStatusOverlay))
            DrawStatusOverlay(dc, _boardRect, LeftStatusOverlay, turnAccent);

        dc.Pop();
    }

    private void DrawTopScoreBar(DrawingContext dc, double w, ReversiSnapshot snap)
    {
        double barW = Math.Clamp(w * 0.52, 260, 520);
        double barH = 14;
        double bx = (w - barW) * 0.5;
        double by = 18;
        int total = Math.Max(1, snap.BlackCount + snap.WhiteCount);
        double frac = Math.Clamp(snap.BlackCount / (double)total, 0.06, 0.94);

        var blackCol = WpfColor.FromRgb(0, 224, 255);
        var whiteCol = WpfColor.FromRgb(255, 76, 178);

        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(190, 10, 14, 30)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(135, 160, 210, 255)), 1.2), new Rect(bx, by, barW, barH), 7, 7);

        double splitX = bx + barW * frac;
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(228, blackCol.R, blackCol.G, blackCol.B)), null,
            new Rect(bx + 1, by + 1, Math.Max(5, splitX - bx - 1), barH - 2), 6, 6);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(228, whiteCol.R, whiteCol.G, whiteCol.B)), null,
            new Rect(splitX, by + 1, Math.Max(5, bx + barW - splitX - 1), barH - 2), 6, 6);
        dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new WpfPoint(splitX, by + barH * 0.5), 5.0, 5.0);

        string bTurn = snap.CurrentTurn == ReversiDisc.Black && !snap.IsGameOver ? "▶ " : "";
        string wTurn = snap.CurrentTurn == ReversiDisc.White && !snap.IsGameOver ? " ◀" : "";
        string bRole = LocalDisc == ReversiDisc.Black ? "YOU" : (IsAiThinking ? "AI…" : "OPP");
        string wRole = LocalDisc == ReversiDisc.White ? "YOU" : (IsAiThinking ? "AI…" : "OPP");

        var lFt = CreateText($"{bTurn}● {bRole} {snap.BlackCount}", 12.5, new SolidColorBrush(blackCol), HudTypeface);
        var rFt = CreateText($"{snap.WhiteCount} {wRole} ○{wTurn}", 12.5, new SolidColorBrush(whiteCol), HudTypeface);
        dc.DrawText(lFt, new WpfPoint(bx - lFt.Width - 12, by - 2));
        dc.DrawText(rFt, new WpfPoint(bx + barW + 12, by - 2));
    }

    private void DrawCornerHighlights(DrawingContext dc, int sz)
    {
        var cornerFill = new SolidColorBrush(WpfColor.FromArgb(26, 255, 215, 0));
        var cornerPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(95, 255, 215, 0)), 1.4);
        (int X, int Y)[] corners = [(0, 0), (sz - 1, 0), (0, sz - 1), (sz - 1, sz - 1)];
        foreach (var (cx, cy) in corners)
        {
            var r = new Rect(_boardRect.Left + cx * _cellSize + 2, _boardRect.Top + cy * _cellSize + 2, _cellSize - 4, _cellSize - 4);
            dc.DrawRoundedRectangle(cornerFill, cornerPen, r, 4, 4);
        }
    }

    private static WpfColor DiscBrightColor(ReversiDisc d) =>
        d == ReversiDisc.Black ? WpfColor.FromRgb(0, 232, 255) : WpfColor.FromRgb(255, 92, 186);

    private static void Draw3DDisc(DrawingContext dc, double cx, double cy, double r, ReversiDisc disc, double scaleX, double scaleY, bool isLast)
    {
        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new ScaleTransform(scaleX, scaleY));

        // Soft contact shadow
        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(125, 0, 0, 0)), null, new WpfPoint(2.5, 4.0), r, r);

        if (disc == ReversiDisc.Black)
        {
            // Deep obsidian core with electric cyan neon rim!
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromRgb(6, 38, 66)), null, new WpfPoint(0, 2.8), r, r);
            var grad = new RadialGradientBrush(WpfColor.FromRgb(32, 82, 124), WpfColor.FromRgb(6, 12, 26))
            {
                GradientOrigin = new WpfPoint(0.32, 0.28), Center = new WpfPoint(0.5, 0.5), RadiusX = 0.65, RadiusY = 0.65
            };
            dc.DrawEllipse(grad, new WpfPen(new SolidColorBrush(WpfColor.FromRgb(0, 232, 255)), 2.2), new WpfPoint(0, 0), r, r);
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(72, 130, 245, 255)), null, new WpfPoint(-r * 0.22, -r * 0.26), r * 0.34, r * 0.22);
        }
        else
        {
            // Luminous pearl-magenta crystal disc!
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromRgb(145, 36, 98)), null, new WpfPoint(0, 2.8), r, r);
            var grad = new RadialGradientBrush(Colors.White, WpfColor.FromRgb(255, 165, 218))
            {
                GradientOrigin = new WpfPoint(0.32, 0.28), Center = new WpfPoint(0.5, 0.5), RadiusX = 0.68, RadiusY = 0.68
            };
            dc.DrawEllipse(grad, new WpfPen(new SolidColorBrush(WpfColor.FromRgb(255, 76, 178)), 2.2), new WpfPoint(0, 0), r, r);
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(145, 255, 255, 255)), null, new WpfPoint(-r * 0.20, -r * 0.26), r * 0.34, r * 0.22);
        }

        if (isLast)
            dc.DrawEllipse(new SolidColorBrush(Colors.Gold), null, new WpfPoint(0, 0), Math.Max(3.2, r * 0.20), Math.Max(3.2, r * 0.20));

        dc.Pop();
        dc.Pop();
    }
}
