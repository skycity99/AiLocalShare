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
/// Radiant 3D neon 2048 Battle stage featuring:
/// - 3D extruded bevel crystal tiles (depth scales with tile power: 6px -> 14px!)
/// - 3D board banking (Skew + spring-damped wall recoil!)
/// - 3-stage tactile 3D rhythm animation (220ms):
///   1) Z-lifted parabolic slide + 3D forward skew + luminous motion ribbon trail
///   2) Collision squeeze compression (two colliding tiles physically squash together with plasma seam flash!)
///   3) Molten EaseOutBack bounce burst up off the board into final position + 3D pop-in spawns!
/// </summary>
public sealed class Game2048NeonCanvas : NeonStageBase
{
    public Func<Game2048Snapshot?>? LeftSnapshotProvider { get; set; }
    public Func<Game2048Snapshot?>? RightSnapshotProvider { get; set; }
    public MoveDir2048? AiHintDir { get; set; }
    public Game2048HintPlan? AiHintPlan { get; set; }
    public event Action<MoveDir2048>? DirectionTriggered;
    public event Action? UndoRequested;

    private double _hintFade;
    private Game2048HintPlan? _lastHintPlan;

    // Mouse swipe + 4-edge clickable neon arrows state (coexists seamlessly with keyboard!)
    private bool _isDragging;
    private bool _swipeConsumed;
    private WpfPoint _dragStart;
    private MoveDir2048? _dragPreviewDir;
    private double _dragPreviewProgress;
    private MoveDir2048? _hoveredEdgeDir;
    private MoveDir2048? _pressedEdgeDir;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var pos = e.GetPosition(this);
        _pressedEdgeDir = HitTestEdgeArrow(pos);
        _isDragging = true;
        _swipeConsumed = false;
        _dragStart = pos;
        _dragPreviewDir = null;
        _dragPreviewProgress = 0;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        if (_isDragging)
        {
            if (_swipeConsumed) return;
            double dx = pos.X - _dragStart.X;
            double dy = pos.Y - _dragStart.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double threshold = Math.Clamp(LeftCellSize * 0.36, 26.0, 44.0);
            if (dist >= 10.0) _pressedEdgeDir = null;

            if (dist >= threshold)
            {
                var dir = Math.Abs(dx) >= Math.Abs(dy)
                    ? (dx >= 0 ? MoveDir2048.Right : MoveDir2048.Left)
                    : (dy >= 0 ? MoveDir2048.Down : MoveDir2048.Up);
                _swipeConsumed = true;
                _dragPreviewDir = null;
                _dragPreviewProgress = 0;
                DirectionTriggered?.Invoke(dir);
            }
            else if (dist >= 8.0)
            {
                _dragPreviewDir = Math.Abs(dx) >= Math.Abs(dy)
                    ? (dx >= 0 ? MoveDir2048.Right : MoveDir2048.Left)
                    : (dy >= 0 ? MoveDir2048.Down : MoveDir2048.Up);
                _dragPreviewProgress = Math.Clamp((dist - 8.0) / Math.Max(1.0, threshold - 8.0), 0.0, 1.0);
            }
            else
            {
                _dragPreviewDir = null;
                _dragPreviewProgress = 0;
            }
            return;
        }

        _hoveredEdgeDir = HitTestEdgeArrow(pos);
        Cursor = _hoveredEdgeDir.HasValue ? WpfCursors.Hand : WpfCursors.Arrow;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var pos = e.GetPosition(this);
        if (_isDragging)
        {
            if (!_swipeConsumed && _pressedEdgeDir.HasValue && HitTestEdgeArrow(pos) == _pressedEdgeDir)
                DirectionTriggered?.Invoke(_pressedEdgeDir.Value);
            ResetPointerGesture();
            if (IsMouseCaptured) ReleaseMouseCapture();
            _hoveredEdgeDir = HitTestEdgeArrow(pos);
            Cursor = _hoveredEdgeDir.HasValue ? WpfCursors.Hand : WpfCursors.Arrow;
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        ResetPointerGesture();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_isDragging)
        {
            _hoveredEdgeDir = null;
            Cursor = WpfCursors.Arrow;
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Focus();
        ResetPointerGesture();
        if (IsMouseCaptured) ReleaseMouseCapture();
        UndoRequested?.Invoke();
        e.Handled = true;
    }

    private void ResetPointerGesture()
    {
        _isDragging = false;
        _swipeConsumed = false;
        _dragPreviewDir = null;
        _dragPreviewProgress = 0;
        _pressedEdgeDir = null;
    }

    private Rect GetEdgeArrowRect(Rect board, MoveDir2048 dir)
    {
        if (board.Width < 40 || board.Height < 40) return Rect.Empty;
        double longSide = Math.Clamp(board.Width * 0.24, 46.0, 84.0);
        const double thick = 22.0;
        const double gap = 7.0;
        double maxW = Math.Max(ActualWidth, board.Right + thick + gap + 4);
        double maxH = Math.Max(ActualHeight, board.Bottom + thick + gap + 4);

        return dir switch
        {
            MoveDir2048.Up => new Rect(
                board.Left + (board.Width - longSide) * 0.5,
                Math.Max(4.0, board.Top - thick - gap),
                longSide, thick),
            MoveDir2048.Down => new Rect(
                board.Left + (board.Width - longSide) * 0.5,
                Math.Min(maxH - thick - 4.0, board.Bottom + gap),
                longSide, thick),
            MoveDir2048.Left => new Rect(
                Math.Max(4.0, board.Left - thick - gap),
                board.Top + (board.Height - longSide) * 0.5,
                thick, longSide),
            _ => new Rect(
                Math.Min(maxW - thick - 4.0, board.Right + gap),
                board.Top + (board.Height - longSide) * 0.5,
                thick, longSide)
        };
    }

    private MoveDir2048? HitTestEdgeArrow(WpfPoint pos)
    {
        var left = LeftSnapshotProvider?.Invoke();
        if (left is null || left.IsGameOver || LeftBoardRect.Width < 40) return null;
        MoveDir2048[] dirs = [MoveDir2048.Up, MoveDir2048.Down, MoveDir2048.Left, MoveDir2048.Right];
        foreach (var d in dirs)
        {
            var r = GetEdgeArrowRect(LeftBoardRect, d);
            r.Inflate(4, 4);
            if (r.Contains(pos)) return d;
        }
        return null;
    }

    private sealed class BoardAnimState
    {
        public Game2048MoveAnim? Anim;
        public double Elapsed;
        public double Duration = 0.220;
        public double RecoilX, RecoilY, RecoilVx, RecoilVy;
        public double SkewX, SkewY, SkewVx, SkewVy;
        public double PopPulse;
    }

    private double _pulseTime;
    private double _leftPunch;
    private double _rightPunch;
    private readonly BoardAnimState _leftAnim = new();
    private readonly BoardAnimState _rightAnim = new();
    private readonly HashSet<(int X, int Y)> _prevLeftIce = [];
    private readonly HashSet<(int X, int Y)> _prevRightIce = [];
    private readonly HashSet<(int X, int Y)> _tmpIceSet = [];

    public void TriggerMoveAnim(bool isLeft, Game2048MoveAnim anim)
    {
        var st = isLeft ? _leftAnim : _rightAnim;
        st.Anim = anim;
        st.Elapsed = 0;
        st.Duration = 0.220;

        var (dx, dy) = anim.Dir switch
        {
            MoveDir2048.Left => (-1.0, 0.0),
            MoveDir2048.Right => (1.0, 0.0),
            MoveDir2048.Up => (0.0, -1.0),
            _ => (0.0, 1.0)
        };
        double kick = anim.MergedCells.Length > 0 ? 128.0 : 82.0;
        st.RecoilVx += dx * kick;
        st.RecoilVy += dy * kick;
        // 3D board banking inertia skew!
        st.SkewVx += dx * -48.0;
        st.SkewVy += dy * -38.0;
    }

    public void TriggerBoardPop(bool isLeft)
    {
        var st = isLeft ? _leftAnim : _rightAnim;
        st.Anim = null;
        st.PopPulse = 1.0;
    }

    public void TriggerMergeVfx(bool isLeft, Game2048MergeEvent ev, int boardSize)
    {
        var rect = isLeft ? LeftBoardRect : RightBoardRect;
        double cell = isLeft ? LeftCellSize : RightCellSize;
        if (rect.Width <= 1 || cell <= 1) return;

        int tier = ev.MaxTileMerged >= 2048 ? 5
                 : ev.MaxTileMerged >= 512 ? 4
                 : ev.MaxTileMerged >= 128 ? 3
                 : ev.MaxTileMerged >= 32 ? 2 : 1;

        if (isLeft) { _leftPunch = 1.0; BoostFever(0.10 + tier * 0.14); }
        else _rightPunch = 1.0;
        WpfColor primaryCol = GetTileColor(ev.MaxTileMerged);

        foreach (var (x, y, val) in ev.MergedCells)
        {
            double px = rect.Left + (x + 0.5) * cell;
            double py = rect.Top + (y + 0.5) * cell;
            var tc = GetTileColor(val);
            Starbursts.Add(new StarburstGlint { Cx = px, Cy = py, MaxRadius = cell * (0.58 + tier * 0.15), Life = 0, MaxLife = 0.38 + tier * 0.05, Rot = Rng.NextDouble() * Math.PI, Color = tc, Points = tier >= 3 ? 8 : 4 });
            SpawnRadialSparks(px, py, 6 + tier * 2, tc, 70, 230 + tier * 42, kind: tier >= 3 ? 9 : 8);
        }

        if (tier >= 3 && ev.MergedCells.Length > 0)
        {
            double cx = rect.Left + ev.MergedCells.Average(m => m.X + 0.5) * cell;
            double cy = rect.Top + ev.MergedCells.Average(m => m.Y + 0.5) * cell;
            SpawnCoolParticleBurst(cx, cy, tier, primaryCol, Colors.White, rect.Bottom, includeVortex: tier >= 4);
            if (tier >= 5) SpawnImplosionParticles(cx, cy, 24, Colors.Gold, cell * 2.5);
            Rings.Add(new ShockwaveRing { Cx = cx, Cy = cy, StartRadius = cell * 0.3, EndRadius = rect.Width * (0.72 + tier * 0.12), Life = 0, MaxLife = 0.56, Thickness = 3.5 + tier, Color = primaryCol, Diamond = true });
        }

        AddScreenImpact(isLeft,
            shake: 1.6 + tier * 2.6,
            pulse: 0.22 + tier * 0.28,
            flash: 0.10 + tier * 0.11,
            chromatic: tier >= 4 ? 7 : 0,
            hueBoostAdd: 0.35 + tier * 0.55,
            rainbow: tier >= 5);

        if (ev.MaxTileMerged >= 128)
        {
            string lbl = ev.MaxTileMerged >= 2048 ? $"{ev.MaxTileMerged}!! LEGENDARY!" : $"{ev.MaxTileMerged}!";
            TriggerBanner(isLeft, lbl, tier >= 5 ? Colors.Gold : primaryCol, Math.Min(38, 20 + tier * 3.5), Math.Min(4, tier));
        }
    }

    public void TriggerPreviewVfx(int tier)
    {
        int val = tier switch { 1 => 32, 2 => 128, 3 => 512, _ => 2048 };
        TriggerMergeVfx(true, new Game2048MergeEvent(val, 2, tier >= 2 ? 1 : 0, [(1, 1, val), (2, 2, val)]), 4);
    }

    protected override void OnGameFrameTick(double dt)
    {
        _pulseTime += dt * 5.0;
        _leftPunch = Math.Max(0, _leftPunch - dt * 5.5);
        _rightPunch = Math.Max(0, _rightPunch - dt * 5.5);
        StepBoardAnim(_leftAnim, dt);
        StepBoardAnim(_rightAnim, dt);

        if (!ReferenceEquals(AiHintPlan, _lastHintPlan))
        {
            _lastHintPlan = AiHintPlan;
            _hintFade = 0;
        }
        if (ShowAiHint && AiHintPlan is not null && _leftAnim.Anim is null)
            _hintFade = Math.Min(1.0, _hintFade + dt * 7.0);
        else
            _hintFade = 0;
    }

    private static void StepBoardAnim(BoardAnimState st, double dt)
    {
        if (st.Anim is not null)
        {
            st.Elapsed += dt;
            if (st.Elapsed >= st.Duration) st.Anim = null;
        }
        st.PopPulse = Math.Max(0, st.PopPulse - dt * 5.2);

        const double k = 340.0, d = 21.0;
        st.RecoilVx += (-st.RecoilX * k - st.RecoilVx * d) * dt;
        st.RecoilVy += (-st.RecoilY * k - st.RecoilVy * d) * dt;
        st.RecoilX += st.RecoilVx * dt;
        st.RecoilY += st.RecoilVy * dt;
        if (Math.Abs(st.RecoilX) < 0.04 && Math.Abs(st.RecoilVx) < 0.4) { st.RecoilX = 0; st.RecoilVx = 0; }
        if (Math.Abs(st.RecoilY) < 0.04 && Math.Abs(st.RecoilVy) < 0.4) { st.RecoilY = 0; st.RecoilVy = 0; }

        const double sk = 290.0, sd = 19.0;
        st.SkewVx += (-st.SkewX * sk - st.SkewVx * sd) * dt;
        st.SkewVy += (-st.SkewY * sk - st.SkewVy * sd) * dt;
        st.SkewX += st.SkewVx * dt;
        st.SkewY += st.SkewVy * dt;
        if (Math.Abs(st.SkewX) < 0.03 && Math.Abs(st.SkewVx) < 0.3) { st.SkewX = 0; st.SkewVx = 0; }
        if (Math.Abs(st.SkewY) < 0.03 && Math.Abs(st.SkewVy) < 0.3) { st.SkewY = 0; st.SkewVy = 0; }
    }

    private static double EaseOutCubic(double t)
    {
        double inv = 1.0 - Math.Clamp(t, 0.0, 1.0);
        return 1.0 - inv * inv * inv;
    }

    private static double EaseOutBack(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        const double c1 = 2.05;
        const double c3 = c1 + 1.0;
        double u = t - 1.0;
        return 1.0 + c3 * u * u * u + c1 * u * u;
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        var left = LeftSnapshotProvider?.Invoke();
        var right = RightSnapshotProvider?.Invoke();
        int sz = left?.Size ?? 4;

        LeftBoardRect = ComputeDualRect(w, h, sz, sz, true, out LeftCellSize);
        if (ShowOpponent)
            RightBoardRect = ComputeDualRect(w, h, right?.Size ?? sz, right?.Size ?? sz, false, out RightCellSize);

        if (left is not null)
        {
            DrawSingleBoard(dc, left, LeftBoardRect, LeftCellSize, LeftTitle, $"MAX {left.MaxTile} | {left.Score:N0}", true, accentColor, LeftStatusOverlay, _leftPunch);
            if (!left.IsGameOver)
            {
                DrawEdgeControlArrows(dc, LeftBoardRect, accentColor);
                DrawSwipePreviewOverlay(dc, LeftBoardRect, accentColor);
            }
        }
        if (ShowOpponent && right is not null)
        {
            DrawSingleBoard(dc, right, RightBoardRect, RightCellSize, RightTitle, string.IsNullOrEmpty(RightBadge) ? $"{right.Score:N0}" : RightBadge, false, accentColor, RightStatusOverlay, _rightPunch);
            if (left is not null) DrawBattleRaceBar(dc, w, left, right, accentColor);
        }
    }

    private void DrawBattleRaceBar(DrawingContext dc, double w, Game2048Snapshot left, Game2048Snapshot right, WpfColor accent)
    {
        double barW = Math.Clamp(w * 0.42, 220, 460);
        double barH = 12;
        double bx = (w - barW) * 0.5;
        double by = 10;
        double total = Math.Max(1.0, left.Score + right.Score);
        double frac = left.Score == right.Score ? 0.5 : Math.Clamp(left.Score / total, 0.08, 0.92);

        var trackRect = new Rect(bx, by, barW, barH);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(180, 10, 14, 30)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(130, 160, 210, 255)), 1.0), trackRect, 6, 6);

        double splitX = bx + barW * frac;
        var leftCol = left.MaxTile >= 1024 ? Colors.Gold : WpfColor.FromRgb(0, 224, 255);
        var rightCol = right.MaxTile >= 1024 ? Colors.Gold : WpfColor.FromRgb(255, 62, 156);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(220, leftCol.R, leftCol.G, leftCol.B)), null,
            new Rect(bx + 1, by + 1, Math.Max(4, splitX - bx - 1), barH - 2), 5, 5);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(220, rightCol.R, rightCol.G, rightCol.B)), null,
            new Rect(splitX, by + 1, Math.Max(4, bx + barW - splitX - 1), barH - 2), 5, 5);
        dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new WpfPoint(splitX, by + barH * 0.5), 4.5, 4.5);

        var lFt = CreateText($"YOU {left.MaxTile}", 10, new SolidColorBrush(leftCol), HudTypeface);
        var rFt = CreateText($"{right.MaxTile} OPP", 10, new SolidColorBrush(rightCol), HudTypeface);
        dc.DrawText(lFt, new WpfPoint(bx - lFt.Width - 8, by - 1));
        dc.DrawText(rFt, new WpfPoint(bx + barW + 8, by - 1));
    }

    private void DrawSingleBoard(DrawingContext dc, Game2048Snapshot snap, Rect rect, double cell, string title, string badge,
        bool isLeft, WpfColor accentColor, string statusOverlay, double punch)
    {
        var animState = isLeft ? _leftAnim : _rightAnim;
        double shake = isLeft ? LeftShake : RightShake;
        double sx = (shake > 0.2 ? (Rng.NextDouble() - 0.5) * shake * 1.4 : 0) + Math.Clamp(animState.RecoilX, -8, 8);
        double sy = (shake > 0.2 ? (Rng.NextDouble() - 0.5) * shake * 1.4 : 0) + Math.Clamp(animState.RecoilY, -8, 8);
        double dragSkewX = 0, dragSkewY = 0;
        if (isLeft && !snap.IsGameOver && _dragPreviewDir.HasValue && _dragPreviewProgress > 0.01)
        {
            double p = _dragPreviewProgress;
            switch (_dragPreviewDir.Value)
            {
                case MoveDir2048.Left: sx -= 5.5 * p; dragSkewX = 2.4 * p; break;
                case MoveDir2048.Right: sx += 5.5 * p; dragSkewX = -2.4 * p; break;
                case MoveDir2048.Up: sy -= 5.5 * p; dragSkewY = 2.0 * p; break;
                case MoveDir2048.Down: sy += 5.5 * p; dragSkewY = -2.0 * p; break;
            }
        }
        double bcx = rect.Left + rect.Width * 0.5;
        double bcy = rect.Top + rect.Height * 0.5;

        // 3D board banking inertia transform (Skew around center!)
        dc.PushTransform(new TranslateTransform(sx, sy));
        dc.PushTransform(new SkewTransform(Math.Clamp(animState.SkewX + dragSkewX, -4.5, 4.5), Math.Clamp(animState.SkewY + dragSkewY, -3.8, 3.8), bcx, bcy));

        if (snap.MaxTile >= 2048) RainbowFrameTimer = Math.Max(RainbowFrameTimer, 0.2);
        DrawBoardFrame(dc, rect, title, badge, isLeft, accentColor);

        // Detect melted ice bricks -> burst frosty ice crystal shards & MELT! badge (zero per-frame HashSet alloc)
        var prevIce = isLeft ? _prevLeftIce : _prevRightIce;
        _tmpIceSet.Clear();
        int emptyCells = 0;
        for (int iy = 0; iy < snap.Size; iy++)
        {
            for (int ix = 0; ix < snap.Size; ix++)
            {
                int v = snap.Cells[iy * snap.Size + ix];
                if (v == -1) _tmpIceSet.Add((ix, iy));
                else if (v == 0) emptyCells++;
            }
        }
        if (isLeft)
            UpdateDangerState(snap.IsGameOver ? 0.0 : (emptyCells <= 1 ? 0.92 : emptyCells == 2 ? 0.55 : 0.0));

        if (snap.Moves > 0 && prevIce.Count > 0)
        {
            bool anyMelted = false;
            foreach (var (mx, my) in prevIce)
            {
                if (!_tmpIceSet.Contains((mx, my)))
                {
                    anyMelted = true;
                    double px = rect.Left + (mx + 0.5) * cell;
                    double py = rect.Top + (my + 0.5) * cell;
                    SpawnRadialSparks(px, py, 14, WpfColor.FromRgb(185, 245, 255), 75, 235, kind: 9);
                    SpawnRadialSparks(px, py, 8, Colors.White, 35, 110, kind: 2);
                    Rings.Add(new ShockwaveRing { Cx = px, Cy = py, StartRadius = 4, EndRadius = cell * 1.15, Life = 0, MaxLife = 0.38, Thickness = 2.6, Color = WpfColor.FromRgb(160, 240, 255) });
                }
            }
            if (anyMelted) TriggerBanner(isLeft, "❄ MELT!", WpfColor.FromRgb(165, 245, 255), 18, tier: 2);
        }
        prevIce.Clear();
        foreach (var ic in _tmpIceSet) prevIce.Add(ic);

        double pad = Math.Max(4.5, cell * 0.09);
        double tileSz = cell - pad * 2;

        // Recessed 3D slot tray grid
        for (int y = 0; y < snap.Size; y++)
        {
            for (int x = 0; x < snap.Size; x++)
            {
                var slotRect = new Rect(rect.Left + x * cell + pad, rect.Top + y * cell + pad, tileSz, tileSz);
                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(130, 12, 18, 38)),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(62, 100, 148, 225)), 1.0), slotRect, 8, 8);
            }
        }

        var actAnim = animState.Anim;
        if (actAnim is not null)
        {
            const double slideEnd = 0.105;
            const double squeezeEnd = 0.142;
            bool isHoriz = actAnim.Dir is MoveDir2048.Left or MoveDir2048.Right;
            double dirSign = actAnim.Dir is MoveDir2048.Right or MoveDir2048.Down ? 1.0 : -1.0;

            // Static anchored ice bricks
            for (int y = 0; y < snap.Size; y++)
            {
                for (int x = 0; x < snap.Size; x++)
                {
                    if (snap.Cells[y * snap.Size + x] != -1) continue;
                    if (actAnim.SpawnedIce is { } si && si.X == x && si.Y == y) continue;
                    Draw3DIceTile(dc, rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell, tileSz, 1.0, 0.0);
                }
            }

            if (animState.Elapsed < squeezeEnd)
            {
                bool inSqueeze = animState.Elapsed >= slideEnd;
                double tSlide = EaseOutCubic(animState.Elapsed / slideEnd);
                double slideArcBell = Math.Sin(Math.Clamp(animState.Elapsed / slideEnd, 0, 1) * Math.PI);
                double sqPhase = inSqueeze ? Math.Sin(Math.Clamp((animState.Elapsed - slideEnd) / (squeezeEnd - slideEnd), 0, 1) * Math.PI) : 0;

                foreach (var sl in actAnim.Slides)
                {
                    double fx = sl.FromX + (sl.ToX - sl.FromX) * tSlide;
                    double fy = sl.FromY + (sl.ToY - sl.FromY) * tSlide;
                    double cx = rect.Left + (fx + 0.5) * cell;
                    double cy = rect.Top + (fy + 0.5) * cell;
                    int dist = Math.Abs(sl.ToX - sl.FromX) + Math.Abs(sl.ToY - sl.FromY);

                    // Stage 1: Z-lift parabolic hop + 3D forward skew!
                    double zLift = dist > 0 ? slideArcBell * (5.5 + Math.Min(3, dist) * 2.4) : 0;
                    double skewAng = dist > 0 ? dirSign * slideArcBell * (sl.MergedAway ? 10.5 : 7.5) : 0;
                    double sX = 1.0, sY = 1.0;

                    if (dist > 0 && !inSqueeze)
                    {
                        double stretchAmt = Math.Min(0.14, 0.06 + dist * 0.025) * slideArcBell;
                        sX = isHoriz ? 1.0 + stretchAmt : 1.0 - stretchAmt * 0.55;
                        sY = isHoriz ? 1.0 - stretchAmt * 0.55 : 1.0 + stretchAmt;

                        // Luminous 3D ribbon motion trail
                        if (slideArcBell > 0.14)
                        {
                            double backT = Math.Max(0, tSlide - 0.26);
                            double bx = rect.Left + (sl.FromX + (sl.ToX - sl.FromX) * backT + 0.5) * cell;
                            double by = rect.Top + (sl.FromY + (sl.ToY - sl.FromY) * backT + 0.5) * cell;
                            var tc = GetTileColor(sl.Value);
                            dc.PushOpacity(0.32 * slideArcBell);
                            dc.DrawRoundedRectangle(new SolidColorBrush(tc), null,
                                new Rect(bx - tileSz * 0.44, by - tileSz * 0.44 - zLift * 0.4, tileSz * 0.88, tileSz * 0.88), 8, 8);
                            dc.Pop();
                        }
                    }

                    // Stage 2: Tactile HEAD-ON SQUEEZE COMPRESSION!
                    if (inSqueeze)
                    {
                        if (sl.MergedAway)
                        {
                            double squeezeAmt = 0.36 * sqPhase; // squishes down to 0.64 along axis!
                            double bulgeAmt = 0.24 * sqPhase;   // bulges out to 1.24 perp!
                            sX = isHoriz ? 1.0 - squeezeAmt : 1.0 + bulgeAmt;
                            sY = isHoriz ? 1.0 + bulgeAmt : 1.0 - squeezeAmt;
                            zLift = -1.5 * sqPhase;
                        }
                        else if (dist > 0)
                        {
                            double wallSq = 0.14 * sqPhase;
                            sX = isHoriz ? 1.0 - wallSq : 1.0 + wallSq * 0.65;
                            sY = isHoriz ? 1.0 + wallSq * 0.65 : 1.0 - wallSq;
                        }
                    }

                    Draw3DCrystalTile(dc, cx, cy, rect, tileSz, sl.Value, sX, sY, zLift,
                        isHoriz ? skewAng : 0, isHoriz ? 0 : skewAng);
                }

                // White-hot plasma seam flash at colliding merge point!
                if (inSqueeze && sqPhase > 0.25)
                {
                    foreach (var m in actAnim.MergedCells)
                    {
                        double mx = rect.Left + (m.X + 0.5) * cell;
                        double my = rect.Top + (m.Y + 0.5) * cell;
                        var flashCol = GetTileColor(m.Value);
                        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(210 * sqPhase), 255, 255, 255)),
                            new WpfPen(new SolidColorBrush(flashCol), 3.0),
                            new WpfPoint(mx, my),
                            isHoriz ? tileSz * 0.16 * sqPhase : tileSz * 0.65 * sqPhase,
                            isHoriz ? tileSz * 0.65 * sqPhase : tileSz * 0.16 * sqPhase);
                    }
                }
            }
            else
            {
                // Stage 3: Molten EaseOutBack bounce burst upward off the board!
                double mergeT = Math.Clamp((animState.Elapsed - squeezeEnd) / Math.Max(0.01, animState.Duration - squeezeEnd), 0, 1);
                for (int y = 0; y < snap.Size; y++)
                {
                    for (int x = 0; x < snap.Size; x++)
                    {
                        int val = snap.Cells[y * snap.Size + x];
                        if (val <= 0) continue;
                        if (actAnim.SpawnedTile is { } sp && sp.X == x && sp.Y == y) continue;

                        bool isMerged = false;
                        foreach (var m in actAnim.MergedCells)
                            if (m.X == x && m.Y == y) { isMerged = true; break; }

                        if (isMerged)
                        {
                            double popScale = 0.78 + 0.22 * EaseOutBack(mergeT) + 0.14 * Math.Sin(mergeT * Math.PI);
                            double lift = Math.Sin(mergeT * Math.PI) * 12.5;
                            Draw3DCrystalTile(dc, rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell, rect, tileSz, val, popScale, popScale, lift, 0, 0);
                        }
                        else
                        {
                            double idleS = 1.0 + (punch > 0 ? Math.Sin(punch * Math.PI) * 0.03 : 0);
                            Draw3DCrystalTile(dc, rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell, rect, tileSz, val, idleS, idleS, 0, 0, 0);
                        }
                    }
                }
            }

            // Spawned 3D tile rises smoothly up from beneath the board
            if (animState.Elapsed >= 0.115)
            {
                double popT = Math.Clamp((animState.Elapsed - 0.115) / 0.105, 0.0, 1.0);
                double popScale = Math.Max(0.14, EaseOutBack(popT));
                double lift = (1.0 - popT) * -6.0;
                if (actAnim.SpawnedTile is { } sp)
                    Draw3DCrystalTile(dc, rect.Left + (sp.X + 0.5) * cell, rect.Top + (sp.Y + 0.5) * cell, rect, tileSz, sp.Value, popScale, popScale, lift, 0, 0);
                if (actAnim.SpawnedIce is { } si)
                    Draw3DIceTile(dc, rect.Left + (si.X + 0.5) * cell, rect.Top + (si.Y + 0.5) * cell, tileSz, popScale, lift);
            }
        }
        else
        {
            double popMul = animState.PopPulse > 0 ? 1.0 + Math.Sin(animState.PopPulse * Math.PI) * 0.11 : 1.0;
            for (int y = 0; y < snap.Size; y++)
            {
                for (int x = 0; x < snap.Size; x++)
                {
                    int val = snap.Cells[y * snap.Size + x];
                    if (val == 0) continue;
                    double cx = rect.Left + (x + 0.5) * cell;
                    double cy = rect.Top + (y + 0.5) * cell;
                    if (val == -1)
                        Draw3DIceTile(dc, cx, cy, tileSz, popMul, 0);
                    else
                    {
                        double pScale = popMul * (1.0 + (punch > 0 ? Math.Sin(punch * Math.PI) * 0.045 : 0));
                        Draw3DCrystalTile(dc, cx, cy, rect, tileSz, val, pScale, pScale, punch > 0 ? punch * 3.0 : 0, 0, 0);
                    }
                }
            }
        }

        if (isLeft && ShowAiHint && !snap.IsGameOver && animState.Anim is null && _hintFade > 0.02)
        {
            var plan = AiHintPlan;
            if (plan is not null)
                DrawRichAiHintOverlay(dc, rect, cell, pad, tileSz, plan, _hintFade);
        }

        if (snap.PendingIce > 0)
            DrawHintPillBadge(dc, rect.Left + rect.Width * 0.5, rect.Top + 18, $"❄ ICE +{snap.PendingIce}",
                WpfColor.FromArgb(225, 22, 68, 128), Colors.Cyan, 10.5);

        if (!string.IsNullOrEmpty(statusOverlay))
            DrawStatusOverlay(dc, rect, statusOverlay, accentColor);

        dc.Pop(); // end banking skew
        dc.Pop(); // end recoil translate
    }

    private void DrawRichAiHintOverlay(DrawingContext dc, Rect rect, double cell, double pad, double tileSz, Game2048HintPlan plan, double fade)
    {
        double breathe = 0.65 + 0.35 * Math.Sin(_pulseTime * 1.15);
        var goldCol = WpfColor.FromRgb(255, 230, 56);
        var cyanCol = WpfColor.FromRgb(42, 238, 255);
        var accent = plan.MaxMerged >= 512 ? HsvToColor((_pulseTime * 36) % 360, 0.92, 1.0)
                   : plan.MaxMerged >= 128 ? cyanCol
                   : goldCol;

        dc.PushOpacity(fade);

        // 1. In-board directional slide flow streaks + merge source/target preview
        var boardClip = new RectangleGeometry(rect);
        boardClip.Freeze();
        dc.PushClip(boardClip);

        foreach (var sl in plan.Slides)
        {
            int dist = Math.Abs(sl.ToX - sl.FromX) + Math.Abs(sl.ToY - sl.FromY);
            if (dist > 0)
            {
                double x1 = rect.Left + (sl.FromX + 0.5) * cell;
                double y1 = rect.Top + (sl.FromY + 0.5) * cell;
                double x2 = rect.Left + (sl.ToX + 0.5) * cell;
                double y2 = rect.Top + (sl.ToY + 0.5) * cell;
                var streakGrad = new LinearGradientBrush(
                    WpfColor.FromArgb(0, accent.R, accent.G, accent.B),
                    WpfColor.FromArgb((byte)(108 * breathe), accent.R, accent.G, accent.B),
                    new WpfPoint(x1, y1), new WpfPoint(x2, y2)) { MappingMode = BrushMappingMode.Absolute };
                var streakPen = new WpfPen(streakGrad, Math.Max(4.0, cell * 0.14))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                dc.DrawLine(streakPen, new WpfPoint(x1, y1), new WpfPoint(x2, y2));

                // Travelling luminous pulse dot moving along each slide track
                double flowT = (_pulseTime * 0.36 + (sl.FromX * 0.11 + sl.FromY * 0.13)) % 1.0;
                double px = x1 + (x2 - x1) * flowT;
                double py = y1 + (y2 - y1) * flowT;
                double dotR = Math.Max(2.8, cell * 0.065);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(210 * Math.Sin(flowT * Math.PI)), 255, 255, 255)),
                    null, new WpfPoint(px, py), dotR, dotR);
            }

            if (sl.MergedAway)
            {
                var srcRect = new Rect(rect.Left + sl.FromX * cell + pad - 1.5, rect.Top + sl.FromY * cell + pad - 1.5, tileSz + 3, tileSz + 3);
                dc.DrawRoundedRectangle(null,
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(170 + 75 * breathe), goldCol.R, goldCol.G, goldCol.B)), 2.3),
                    srcRect, 9, 9);
            }
        }

        // Merged target highlight ring + compact numeric preview chip (e.g. "→64", "→128❄", "→512★")
        foreach (var m in plan.MergedCells)
        {
            var mCol = m.Value >= 512 ? HsvToColor((_pulseTime * 42) % 360, 0.95, 1.0)
                     : m.Value >= 128 ? cyanCol
                     : goldCol;
            var tgtRect = new Rect(rect.Left + m.X * cell + pad - 2, rect.Top + m.Y * cell + pad - 2, tileSz + 4, tileSz + 4);
            var dashPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(195 + 60 * breathe), mCol.R, mCol.G, mCol.B)), 2.5)
            {
                DashStyle = DashStyles.Dash
            };
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(34 * breathe), mCol.R, mCol.G, mCol.B)),
                dashPen, tgtRect, 10, 10);

            string tag = m.Value >= 512 ? $"→{m.Value}★" : m.Value >= 128 ? $"→{m.Value}❄" : $"→{m.Value}";
            var ft = CreateText(tag, Math.Clamp(tileSz * 0.19, 9.5, 13.0), System.Windows.Media.Brushes.White, MonoTypeface);
            double chipW = ft.Width + 10;
            double chipH = ft.Height + 3;
            var chipRect = new Rect(tgtRect.Right - chipW - 1, tgtRect.Bottom - chipH - 1, chipW, chipH);
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(228, 10, 16, 36)),
                new WpfPen(new SolidColorBrush(mCol), 1.3), chipRect, chipH * 0.5, chipH * 0.5);
            dc.DrawText(ft, new WpfPoint(chipRect.Left + 5, chipRect.Top + 1.5));
        }

        dc.Pop(); // end boardClip

        // 2. Recommended edge breathing glow bar + 3 flowing animated neon chevrons
        DrawEdgeFlowChevrons(dc, rect, plan.BestDir, accent, breathe);

        // 3. Compact 4-direction neon confidence compass (zero text!)
        DrawConfidenceCompass(dc, rect, plan, accent, breathe);

        dc.Pop(); // end hintFade opacity
    }

    private void DrawEdgeFlowChevrons(DrawingContext dc, Rect rect, MoveDir2048 dir, WpfColor col, double breathe)
    {
        double barGlow = 5.5 + 3.0 * breathe;
        var glowPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(95 + 75 * breathe), col.R, col.G, col.B)), barGlow)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        var corePen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(245, 255, 255, 255)), 2.2)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };

        WpfPoint e1, e2, mid;
        double ux, uy;
        switch (dir)
        {
            case MoveDir2048.Left:
                e1 = new WpfPoint(rect.Left - 2, rect.Top + 12);
                e2 = new WpfPoint(rect.Left - 2, rect.Bottom - 12);
                mid = new WpfPoint(rect.Left - 14, rect.Top + rect.Height * 0.5);
                ux = -1; uy = 0;
                break;
            case MoveDir2048.Right:
                e1 = new WpfPoint(rect.Right + 2, rect.Top + 12);
                e2 = new WpfPoint(rect.Right + 2, rect.Bottom - 12);
                mid = new WpfPoint(rect.Right + 14, rect.Top + rect.Height * 0.5);
                ux = 1; uy = 0;
                break;
            case MoveDir2048.Up:
                e1 = new WpfPoint(rect.Left + 12, rect.Top - 2);
                e2 = new WpfPoint(rect.Right - 12, rect.Top - 2);
                mid = new WpfPoint(rect.Left + rect.Width * 0.5, rect.Top - 13);
                ux = 0; uy = -1;
                break;
            default:
                e1 = new WpfPoint(rect.Left + 12, rect.Bottom + 2);
                e2 = new WpfPoint(rect.Right - 12, rect.Bottom + 2);
                mid = new WpfPoint(rect.Left + rect.Width * 0.5, rect.Bottom + 13);
                ux = 0; uy = 1;
                break;
        }

        dc.DrawLine(glowPen, e1, e2);
        dc.DrawLine(corePen, e1, e2);

        // 3 cascading neon chevrons pulsing along (ux, uy)
        double px = -uy, py = ux;
        double sz = Math.Clamp(rect.Width * 0.042, 9.0, 15.0);
        for (int i = 0; i < 3; i++)
        {
            double wave = (_pulseTime * 0.65 - i * 0.30) % 1.0;
            if (wave < 0) wave += 1.0;
            double alpha = Math.Sin(wave * Math.PI);
            double shift = (i * 0.85 + wave * 1.15) * (sz * 0.85);
            double cx = mid.X + ux * shift;
            double cy = mid.Y + uy * shift;
            var pTip = new WpfPoint(cx + ux * sz * 0.55, cy + uy * sz * 0.55);
            var pL = new WpfPoint(cx - ux * sz * 0.45 + px * sz * 0.95, cy - uy * sz * 0.45 + py * sz * 0.95);
            var pR = new WpfPoint(cx - ux * sz * 0.45 - px * sz * 0.95, cy - uy * sz * 0.45 - py * sz * 0.95);

            byte a = (byte)(Math.Clamp(alpha, 0.15, 1.0) * 240);
            var cGlow = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.55), col.R, col.G, col.B)), 6.0)
            {
                LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            var cCore = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)), 2.5)
            {
                LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(pL, false, false);
                g.LineTo(pTip, true, false);
                g.LineTo(pR, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, cGlow, geo);
            dc.DrawGeometry(null, cCore, geo);
        }
    }

    private void DrawConfidenceCompass(DrawingContext dc, Rect rect, Game2048HintPlan plan, WpfColor accent, double breathe)
    {
        // Place neatly on left wing when room exists (never clipped!), otherwise slim bottom strip.
        if (rect.Left >= 112)
        {
            const double cardW = 92;
            const double cardH = 114;
            double cx = rect.Left - cardW * 0.5 - 22;
            double cy = rect.Top + rect.Height * 0.5;
            var cardRect = new Rect(cx - cardW * 0.5, cy - cardH * 0.5, cardW, cardH);

            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(205, 8, 12, 28)),
                new WpfPen(new SolidColorBrush(WpfColor.FromArgb(145, accent.R, accent.G, accent.B)), 1.5),
                cardRect, 12, 12);

            double dpadCx = cx;
            double dpadCy = cardRect.Top + 46;
            const double off = 25;
            DrawCompassCell(dc, dpadCx, dpadCy - off, MoveDir2048.Up, plan, accent, breathe, 24);
            DrawCompassCell(dc, dpadCx, dpadCy + off, MoveDir2048.Down, plan, accent, breathe, 24);
            DrawCompassCell(dc, dpadCx - off, dpadCy, MoveDir2048.Left, plan, accent, breathe, 24);
            DrawCompassCell(dc, dpadCx + off, dpadCy, MoveDir2048.Right, plan, accent, breathe, 24);

            // Center glowing AI core dot
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(150 + 95 * breathe), accent.R, accent.G, accent.B)),
                null, new WpfPoint(dpadCx, dpadCy), 4.0 + breathe * 1.4, 4.0 + breathe * 1.4);

            // Pure numeric gain chip (language-independent)
            if (plan.ScoreGain > 0)
            {
                string gainStr = $"+{plan.ScoreGain}";
                var gFt = CreateText(gainStr, 11.5, new SolidColorBrush(accent), MonoTypeface);
                dc.DrawText(gFt, new WpfPoint(cx - gFt.Width * 0.5, cardRect.Bottom - gFt.Height - 6));
            }
            else
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(90, 148, 163, 184)), null,
                    new Rect(cx - 14, cardRect.Bottom - 13, 28, 3), 1.5, 1.5);
            }
        }
        else
        {
            double stripY = Math.Min(ActualHeight - 16, rect.Bottom + 16);
            double startX = rect.Left + rect.Width * 0.5 - 51;
            MoveDir2048[] order = [MoveDir2048.Left, MoveDir2048.Up, MoveDir2048.Down, MoveDir2048.Right];
            for (int i = 0; i < 4; i++)
                DrawCompassCell(dc, startX + i * 34, stripY, order[i], plan, accent, breathe, 26);
        }
    }

    private static void DrawCompassCell(DrawingContext dc, double cx, double cy, MoveDir2048 dir, Game2048HintPlan plan, WpfColor accent, double breathe, double boxSz)
    {
        int idx = (int)dir;
        bool isBest = plan.BestDir == dir;
        bool isLegal = plan.DirLegal[idx];
        double conf = isLegal ? Math.Clamp(plan.DirNormScores[idx], 0.15, 1.0) : 0.0;

        double sz = isBest ? boxSz + 2.5 * breathe : boxSz;
        var box = new Rect(cx - sz * 0.5, cy - sz * 0.5, sz, sz);

        WpfColor fillCol = isBest
            ? WpfColor.FromArgb((byte)(170 + 70 * breathe), accent.R, accent.G, accent.B)
            : isLegal
                ? WpfColor.FromArgb((byte)(25 + conf * 72), 110, 195, 255)
                : WpfColor.FromArgb(24, 90, 100, 120);
        WpfColor borderCol = isBest
            ? Colors.White
            : isLegal
                ? WpfColor.FromArgb((byte)(65 + conf * 140), 140, 215, 255)
                : WpfColor.FromArgb(46, 120, 130, 150);

        dc.DrawRoundedRectangle(new SolidColorBrush(fillCol), new WpfPen(new SolidColorBrush(borderCol), isBest ? 2.0 : 1.0), box, 6, 6);

        // Mini confidence fill bar along the bottom edge for non-best legal directions
        if (isLegal && !isBest)
        {
            double barW = (box.Width - 6) * conf;
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(145 * conf + 50), 96, 224, 255)), null,
                new Rect(box.Left + 3, box.Bottom - 4, Math.Max(2, barW), 2.2), 1, 1);
        }

        // Crisp vector direction arrow (zero font/locale dependency!)
        double aSz = sz * 0.25;
        double ux = dir == MoveDir2048.Left ? -1 : dir == MoveDir2048.Right ? 1 : 0;
        double uy = dir == MoveDir2048.Up ? -1 : dir == MoveDir2048.Down ? 1 : 0;
        double px = -uy, py = ux;
        var tip = new WpfPoint(cx + ux * aSz, cy + uy * aSz);
        var bL = new WpfPoint(cx - ux * aSz * 0.75 + px * aSz * 0.95, cy - uy * aSz * 0.75 + py * aSz * 0.95);
        var bR = new WpfPoint(cx - ux * aSz * 0.75 - px * aSz * 0.95, cy - uy * aSz * 0.75 - py * aSz * 0.95);

        WpfColor arrowCol = isBest
            ? WpfColor.FromRgb(12, 16, 34)
            : isLegal
                ? WpfColor.FromArgb((byte)(110 + conf * 140), 235, 248, 255)
                : WpfColor.FromArgb(65, 160, 175, 195);

        var tri = new StreamGeometry();
        using (var g = tri.Open())
        {
            g.BeginFigure(tip, true, true);
            g.LineTo(bL, true, false);
            g.LineTo(bR, true, false);
        }
        tri.Freeze();
        dc.DrawGeometry(new SolidColorBrush(arrowCol), null, tri);
    }

    private static double GetTileDepth(int val) => val switch
    {
        <= 4 => 6.0,
        <= 32 => 8.0,
        <= 256 => 10.0,
        <= 512 => 12.0,
        _ => 14.0
    };

    private void Draw3DIceTile(DrawingContext dc, double cx, double cy, double tileSz, double scale, double zLift)
    {
        double half = tileSz * 0.5;
        double depth = 9.0;
        dc.PushTransform(new TranslateTransform(cx, cy - zLift));
        dc.PushTransform(new ScaleTransform(scale, scale));
        // Extruded base
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromRgb(42, 82, 138)), null,
            new Rect(-half, -half + depth, tileSz, tileSz), 8, 8);
        var iceGrad = new LinearGradientBrush(WpfColor.FromRgb(198, 242, 255), WpfColor.FromRgb(82, 145, 208), new WpfPoint(0, 0), new WpfPoint(1, 1));
        dc.DrawRoundedRectangle(iceGrad, new WpfPen(System.Windows.Media.Brushes.White, 1.8),
            new Rect(-half, -half, tileSz, tileSz), 8, 8);
        var ft = CreateText("❄", Math.Max(14, tileSz * 0.42), System.Windows.Media.Brushes.White, HudTypeface);
        dc.DrawText(ft, new WpfPoint(-ft.Width * 0.5, -ft.Height * 0.5));
        dc.Pop();
        dc.Pop();
    }

    private void Draw3DCrystalTile(DrawingContext dc, double cx, double cy, Rect boardRect, double tileSz, int val,
        double scaleX, double scaleY, double zLift, double skewX, double skewY)
    {
        var tc = GetTileColor(val);
        double depth = GetTileDepth(val);
        double half = tileSz * 0.5;

        // Subtle perspective side extrusion vector based on tile offset from board center!
        double normX = Math.Clamp((cx - (boardRect.Left + boardRect.Width * 0.5)) / Math.Max(1, boardRect.Width * 0.5), -1, 1);
        double sideOffX = -normX * 3.8;
        double sideOffY = depth * 0.65;

        // 1. Grounded contact shadow (expands & softens as tile lifts in Z!)
        double shOff = 4.0 + Math.Max(0, zLift) * 0.7;
        byte shAlpha = (byte)Math.Clamp(115 - zLift * 4.2, 32, 125);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(shAlpha, 0, 0, 0)), null,
            new Rect(cx - half + shOff * 0.3, cy - half + sideOffY + shOff * 0.55, tileSz * scaleX, tileSz * scaleY), 9, 9);

        // 2. Main 3D lifted & skewed crystal block
        dc.PushTransform(new TranslateTransform(cx, cy - zLift));
        if (Math.Abs(skewX) > 0.05 || Math.Abs(skewY) > 0.05)
            dc.PushTransform(new SkewTransform(skewX, skewY));
        dc.PushTransform(new ScaleTransform(scaleX, scaleY));

        var baseRect = new Rect(-half + sideOffX, -half + sideOffY, tileSz, tileSz);
        var frontRect = new Rect(-half, -half, tileSz, tileSz);

        // 3D extruded bevel base/side walls (darker rich shade)
        var sideBrush = new SolidColorBrush(BlendColor(tc, WpfColor.FromRgb(10, 14, 30), 0.48));
        dc.DrawRoundedRectangle(sideBrush, new WpfPen(new SolidColorBrush(BlendColor(tc, Colors.White, 0.15)), 0.9), baseRect, 8, 8);

        // Tiered Material Evolution:
        // 64..256: animated inner energy diamond + glowing rim
        // 512..1024: molten plasma halo + rising inner embers
        // 2048+: holographic rainbow aura + golden crown + orbiting starlight satellites!
        if (val >= 512)
        {
            double mp = 0.55 + 0.45 * Math.Sin(_pulseTime * 2.6 + cx * 0.03);
            var auraCol = val >= 2048 ? HsvToColor((_pulseTime * 110 + cx) % 360, 0.95, 1.0) : tc;
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(70 + mp * 65), auraCol.R, auraCol.G, auraCol.B)), null,
                new Rect(frontRect.Left - 6, frontRect.Top - 6, frontRect.Width + 12, frontRect.Height + 12), 12, 12);
        }
        else if (val >= 128)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(80, tc.R, tc.G, tc.B)), null,
                new Rect(frontRect.Left - 3.5, frontRect.Top - 3.5, frontRect.Width + 7, frontRect.Height + 7), 10, 10);
        }

        // Front translucent crystal face
        var fill = val >= 2048
            ? new LinearGradientBrush(
                HsvToColor((_pulseTime * 95) % 360, 0.72, 1.0),
                HsvToColor((_pulseTime * 95 + 115) % 360, 0.85, 0.88),
                new WpfPoint(0, 0), new WpfPoint(1, 1))
            : new LinearGradientBrush(
                BlendColor(tc, Colors.White, 0.40),
                BlendColor(tc, WpfColor.FromRgb(18, 22, 42), 0.20),
                new WpfPoint(0, 0), new WpfPoint(1, 1));
        var border = val >= 2048 ? HsvToColor((_pulseTime * 140) % 360, 0.95, 1.0) : BlendColor(tc, Colors.White, 0.62);
        dc.DrawRoundedRectangle(fill, new WpfPen(new SolidColorBrush(border), val >= 512 ? 2.6 : 1.7), frontRect, 8, 8);

        // Tier 2 (64+): subtle rotating internal geometric diamond shimmer
        if (val >= 64)
        {
            double dr = half * 0.66;
            dc.PushTransform(new RotateTransform(_pulseTime * (val >= 512 ? 32 : 16) + val));
            dc.DrawRectangle(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(val >= 512 ? (byte)115 : (byte)65, 255, 255, 255)), 1.1),
                new Rect(-dr * 0.65, -dr * 0.65, dr * 1.3, dr * 1.3));
            dc.Pop();
        }

        // Tier 3 (512+): live rising ember sparks inside tile face!
        if (val >= 512)
        {
            for (int ei = 0; ei < 3; ei++)
            {
                double ef = (_pulseTime * 0.75 + ei * 0.33 + cx * 0.01) % 1.0;
                double ex = Math.Sin(_pulseTime * 2.4 + ei * 2.1) * half * 0.55;
                double ey = half * 0.65 - ef * tileSz * 0.72;
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)((1.0 - ef) * 215), 255, 250, 190)), null,
                    new WpfPoint(ex, ey), 2.0, 2.0);
            }
        }

        // Specular glossy glass bevel sheen
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(92, 255, 255, 255)), null,
            new Rect(frontRect.Left + 5, frontRect.Top + 4, frontRect.Width - 10, frontRect.Height * 0.30), 5, 5);

        // Tier 4 (2048+): orbiting holographic starlight satellites + golden crown!
        if (val >= 2048)
        {
            for (int oi = 0; oi < 3; oi++)
            {
                double ang = _pulseTime * 2.6 + oi * (Math.PI * 2.0 / 3.0);
                double ox = Math.Cos(ang) * half * 0.86;
                double oy = Math.Sin(ang) * half * 0.86;
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(235, 255, 255, 255)), null, new WpfPoint(ox, oy), 2.8, 2.8);
            }
            var crown = CreateText("♛", Math.Max(9, tileSz * 0.17), new SolidColorBrush(WpfColor.FromRgb(255, 248, 160)), HudTypeface);
            dc.DrawText(crown, new WpfPoint(-crown.Width * 0.5, -half + 2));
        }

        string num = val.ToString();
        double fontSz = num.Length >= 4 ? tileSz * 0.28 : num.Length == 3 ? tileSz * 0.34 : tileSz * 0.42;
        var nFt = CreateText(num, Math.Max(11, fontSz), System.Windows.Media.Brushes.White, HudTypeface);
        dc.DrawText(nFt, new WpfPoint(-nFt.Width * 0.5, -nFt.Height * 0.5));

        dc.Pop(); // scale
        if (Math.Abs(skewX) > 0.05 || Math.Abs(skewY) > 0.05) dc.Pop(); // skew
        dc.Pop(); // translate
    }

    private void DrawEdgeControlArrows(DrawingContext dc, Rect board, WpfColor accent)
    {
        MoveDir2048[] dirs = [MoveDir2048.Up, MoveDir2048.Down, MoveDir2048.Left, MoveDir2048.Right];
        foreach (var d in dirs)
        {
            var r = GetEdgeArrowRect(board, d);
            if (r.IsEmpty) continue;
            bool isHot = _hoveredEdgeDir == d || _pressedEdgeDir == d || _dragPreviewDir == d;
            double boost = _dragPreviewDir == d ? (0.45 + 0.55 * _dragPreviewProgress) : (isHot ? 1.0 : 0.0);

            byte bgA = (byte)(68 + boost * 110);
            byte bdA = (byte)(85 + boost * 165);
            byte icA = (byte)(135 + boost * 120);
            var fill = new SolidColorBrush(WpfColor.FromArgb(bgA, (byte)(10 + accent.R * 0.22 * boost), (byte)(16 + accent.G * 0.22 * boost), (byte)(36 + accent.B * 0.22 * boost)));
            var pen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(bdA, accent.R, accent.G, accent.B)), isHot ? 1.8 : 1.0);
            dc.DrawRoundedRectangle(fill, pen, r, 7, 7);

            double cx = r.Left + r.Width * 0.5;
            double cy = r.Top + r.Height * 0.5;
            double sz = isHot ? 5.8 : 4.8;
            var (ux, uy) = d switch
            {
                MoveDir2048.Up => (0.0, -1.0),
                MoveDir2048.Down => (0.0, 1.0),
                MoveDir2048.Left => (-1.0, 0.0),
                _ => (1.0, 0.0)
            };
            double px = -uy, py = ux;
            var tip = new WpfPoint(cx + ux * sz * 0.72, cy + uy * sz * 0.72);
            var pL = new WpfPoint(cx - ux * sz * 0.58 + px * sz * 1.15, cy - uy * sz * 0.58 + py * sz * 1.15);
            var pR = new WpfPoint(cx - ux * sz * 0.58 - px * sz * 1.15, cy - uy * sz * 0.58 - py * sz * 1.15);

            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(tip, true, true);
                g.LineTo(pL, true, false);
                g.LineTo(pR, true, false);
            }
            tri.Freeze();
            var icCol = isHot ? Colors.White : accent;
            dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb(icA, icCol.R, icCol.G, icCol.B)), null, tri);
        }
    }

    private void DrawSwipePreviewOverlay(DrawingContext dc, Rect board, WpfColor accent)
    {
        if (!_dragPreviewDir.HasValue || _dragPreviewProgress <= 0.02 || board.Width < 40) return;
        double p = _dragPreviewProgress;
        var (ux, uy) = _dragPreviewDir.Value switch
        {
            MoveDir2048.Up => (0.0, -1.0),
            MoveDir2048.Down => (0.0, 1.0),
            MoveDir2048.Left => (-1.0, 0.0),
            _ => (1.0, 0.0)
        };
        double px = -uy, py = ux;
        double cx = board.Left + board.Width * 0.5 + ux * (14.0 + 26.0 * p);
        double cy = board.Top + board.Height * 0.5 + uy * (14.0 + 26.0 * p);
        double sz = Math.Clamp(board.Width * 0.095, 22.0, 38.0) * (0.85 + 0.30 * p);

        var pTip = new WpfPoint(cx + ux * sz * 0.65, cy + uy * sz * 0.65);
        var pL = new WpfPoint(cx - ux * sz * 0.45 + px * sz * 0.85, cy - uy * sz * 0.45 + py * sz * 0.85);
        var pR = new WpfPoint(cx - ux * sz * 0.45 - px * sz * 0.85, cy - uy * sz * 0.45 - py * sz * 0.85);
        var chev = new StreamGeometry();
        using (var g = chev.Open())
        {
            g.BeginFigure(pL, false, false);
            g.LineTo(pTip, true, false);
            g.LineTo(pR, true, false);
        }
        chev.Freeze();

        byte glowA = (byte)(85 + p * 125);
        byte coreA = (byte)(120 + p * 130);
        dc.DrawGeometry(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(glowA, accent.R, accent.G, accent.B)), 10.0)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        }, chev);
        dc.DrawGeometry(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(coreA, 255, 255, 255)), 3.6)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        }, chev);
    }

    private static WpfColor GetTileColor(int v) => v switch
    {
        2 => WpfColor.FromRgb(56, 152, 255),
        4 => WpfColor.FromRgb(42, 224, 198),
        8 => WpfColor.FromRgb(42, 248, 118),
        16 => WpfColor.FromRgb(185, 245, 38),
        32 => WpfColor.FromRgb(255, 208, 28),
        64 => WpfColor.FromRgb(255, 118, 28),
        128 => WpfColor.FromRgb(255, 58, 128),
        256 => WpfColor.FromRgb(235, 52, 220),
        512 => WpfColor.FromRgb(172, 62, 255),
        1024 => WpfColor.FromRgb(0, 232, 255),
        _ => WpfColor.FromRgb(255, 232, 68)
    };
}
