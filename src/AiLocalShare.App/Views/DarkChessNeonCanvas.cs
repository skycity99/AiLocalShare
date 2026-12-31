using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// Radiant 3D Neon Taiwan Dark Chess (Banqi, 4x8 / 32 pieces) stage featuring:
/// - 8x4 horizontal carved jade-obsidian board with 3D bevelled discs, Hanzi glyphs &amp; micro rank stars
/// - Click-to-flip (3D card reveal), click-select + drag-and-drop move/capture with highlighted legal targets
/// - Electric parabolic Cannon-Shot plasma beams, Giant-Slayer (Pawn kills General) supernova bursts,
///   captured graveyard trays for card counting, threat alerts, and tactical AI Hint overlay
/// </summary>
public sealed class DarkChessNeonCanvas : NeonStageBase
{
    private sealed class SlideAnim
    {
        public int FromX, FromY, ToX, ToY;
        public DarkChessPiece Piece;
        public double Elapsed, Duration = 0.22;
        public bool IsCannon;
    }

    private sealed class RevealAnim
    {
        public int X, Y;
        public DarkChessPiece Piece;
        public double Elapsed, Duration = 0.28;
    }

    private sealed class CannonBeamAnim
    {
        public double X1, Y1, X2, Y2;
        public double Elapsed, Duration = 0.42;
        public WpfColor Color;
    }

    private static readonly Typeface HanziTypeface = new(new System.Windows.Media.FontFamily("Microsoft JhengHei UI, KaiTi, Segoe UI"), FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal);

    public Func<DarkChessSnapshot?>? SnapshotProvider { get; set; }
    public Func<int, int, List<DarkChessMove>>? LegalMovesProvider { get; set; }
    public int LocalSeat { get; set; }
    public bool CanLocalMove { get; set; } = true;
    public bool IsAiThinking { get; set; }
    public bool ShowThreatAlerts { get; set; } = true;
    public double BoardScale { get; set; } = 0.80;
    public DarkChessMovePlan? AiHintMove { get; set; }

    public event Action<DarkChessMove>? MoveRequested;
    public event Action<double>? BoardScaleChanged;

    private readonly List<SlideAnim> _slides = [];
    private readonly List<RevealAnim> _reveals = [];
    private readonly List<CannonBeamAnim> _beams = [];

    private double _animTime;
    private Rect _boardRect;
    private double _cellSize;

    private int _selX = -1, _selY = -1;
    private List<DarkChessMove> _selMoves = [];
    private int _hoverX = -1, _hoverY = -1;
    private bool _draggingPiece;
    private WpfPoint _dragPos;

    public DarkChessNeonCanvas()
    {
        ShowOpponent = false;
    }

    public new void ResetEffects()
    {
        base.ResetEffects();
        _slides.Clear();
        _reveals.Clear();
        _beams.Clear();
        ClearSelection();
    }

    private void ClearSelection()
    {
        _selX = _selY = -1;
        _selMoves = [];
        _draggingPiece = false;
    }

    public void TriggerMoveVfx(DarkChessMoveRecord rec)
    {
        ClearSelection();
        if (_boardRect.Width <= 1 || _cellSize <= 1) return;

        double fx = _boardRect.Left + (rec.FromX + 0.5) * _cellSize;
        double fy = _boardRect.Top + (rec.FromY + 0.5) * _cellSize;
        double tx = _boardRect.Left + (rec.ToX + 0.5) * _cellSize;
        double ty = _boardRect.Top + (rec.ToY + 0.5) * _cellSize;
        var col = SideColor(rec.Piece.Side);

        if (rec.Action == DarkChessAction.Flip)
        {
            _reveals.Add(new RevealAnim { X = rec.ToX, Y = rec.ToY, Piece = rec.Piece });
            Rings.Add(new ShockwaveRing { Cx = tx, Cy = ty, StartRadius = _cellSize * 0.12, EndRadius = _cellSize * 1.15, Life = 0, MaxLife = 0.36, Thickness = 2.6, Color = col });
            SpawnRadialSparks(tx, ty, rec.Piece.Rank >= DarkChessRank.Advisor ? 18 : 10, col, 55, 195, kind: 8);
            if (rec.Piece.Rank == DarkChessRank.General)
            {
                Starbursts.Add(new StarburstGlint { Cx = tx, Cy = ty, MaxRadius = _cellSize * 1.2, Life = 0, MaxLife = 0.48, Color = Colors.Gold, Points = 8 });
                AddScreenImpact(true, 4.2, 0.38, 0.15, 0, 0.8, rainbow: false);
            }
            if (rec.SideAssigned != DarkChessSide.None)
            {
                bool localIsRed = (LocalSeat == 0 && rec.SideAssigned == DarkChessSide.Red) || (LocalSeat == 1 && rec.SideAssigned == DarkChessSide.Black);
                string sideLbl = LocalizationService.Instance[localIsRed ? "Games.DcYouAreRed" : "Games.DcYouAreBlack"];
                TriggerBanner(true, sideLbl, localIsRed ? WpfColor.FromRgb(255, 88, 108) : WpfColor.FromRgb(0, 232, 255), 26, tier: 2);
            }
            return;
        }

        _slides.Add(new SlideAnim
        {
            FromX = rec.FromX, FromY = rec.FromY, ToX = rec.ToX, ToY = rec.ToY,
            Piece = rec.Piece, IsCannon = rec.IsCannonShot, Duration = rec.IsCannonShot ? 0.28 : 0.20
        });

        if (rec.Action == DarkChessAction.Capture && rec.CapturedPiece is { } victim)
        {
            var vCol = SideColor(victim.Side);
            if (rec.IsGiantSlayer)
            {
                BoostFever(0.55);
                SpawnImplosionParticles(tx, ty, 22, Colors.Gold, _cellSize * 2.2);
                SpawnCoolParticleBurst(tx, ty, 5, Colors.Gold, col, _boardRect.Bottom, includeVortex: true);
                Rings.Add(new ShockwaveRing { Cx = tx, Cy = ty, StartRadius = 8, EndRadius = _boardRect.Width * 0.52, Life = 0, MaxLife = 0.65, Thickness = 4.8, Color = Colors.Gold, Diamond = true });
                AddScreenImpact(true, 11.0, 1.0, 0.38, 8, 2.2, rainbow: true);
                TriggerBanner(true, LocalizationService.Instance["Games.DcGiantSlayer"], Colors.Gold, 32, tier: 4);
            }
            else if (rec.IsCannonShot)
            {
                BoostFever(0.36);
                _beams.Add(new CannonBeamAnim { X1 = fx, Y1 = fy, X2 = tx, Y2 = ty, Color = col });
                SpawnCoolParticleBurst(tx, ty, 4, col, Colors.Gold, _boardRect.Bottom, includeVortex: true);
                Rings.Add(new ShockwaveRing { Cx = tx, Cy = ty, StartRadius = 6, EndRadius = _cellSize * 2.4, Life = 0, MaxLife = 0.48, Thickness = 3.8, Color = col, Diamond = true });
                AddScreenImpact(true, 7.5, 0.65, 0.24, 6, 1.4, rainbow: false);
                TriggerBanner(true, $"{LocalizationService.Instance["Games.DcCannonKill"]} {victim.GetHanzi()}!", Colors.Gold, 26, tier: 3);
            }
            else
            {
                int tier = victim.Rank >= DarkChessRank.Advisor ? 3 : victim.Rank >= DarkChessRank.Chariot ? 2 : 1;
                BoostFever(0.14 + tier * 0.08);
                SpawnRadialSparks(tx, ty, 12 + tier * 5, vCol, 65, 220, kind: 9);
                Starbursts.Add(new StarburstGlint { Cx = tx, Cy = ty, MaxRadius = _cellSize * 0.9, Life = 0, MaxLife = 0.38, Color = col, Points = 6 });
                Rings.Add(new ShockwaveRing { Cx = tx, Cy = ty, StartRadius = 5, EndRadius = _cellSize * 1.5, Life = 0, MaxLife = 0.38, Thickness = 2.8, Color = col });
                AddScreenImpact(true, 2.8 + tier * 1.8, 0.28 + tier * 0.12, 0.12, tier >= 3 ? 4 : 0, 0.6, rainbow: false);
            }
        }
    }

    public void TriggerPreviewVfx(int tier)
    {
        if (_boardRect.Width <= 1) return;
        double cx = _boardRect.Left + _boardRect.Width * 0.5;
        double cy = _boardRect.Top + _boardRect.Height * 0.5;
        SpawnCoolParticleBurst(cx, cy, tier, WpfColor.FromRgb(255, 88, 108), Colors.Gold, _boardRect.Bottom, includeVortex: true);
        AddScreenImpact(true, 4 + tier * 2, 0.5, 0.2, tier >= 3 ? 6 : 0, 1.2, rainbow: tier >= 4);
    }

    private bool TryHitCell(WpfPoint pos, out int gx, out int gy)
    {
        if (_boardRect.Width > 1 && _boardRect.Contains(pos))
        {
            gx = Math.Clamp((int)((pos.X - _boardRect.Left) / _cellSize), 0, DarkChessEngine.Cols - 1);
            gy = Math.Clamp((int)((pos.Y - _boardRect.Top) / _cellSize), 0, DarkChessEngine.Rows - 1);
            return true;
        }
        gx = gy = -1;
        return false;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        _dragPos = pos;
        if (TryHitCell(pos, out int gx, out int gy))
        {
            _hoverX = gx; _hoverY = gy;
            var snap = SnapshotProvider?.Invoke();
            bool actionable = false;
            if (snap is not null && !snap.IsGameOver && CanLocalMove)
            {
                var cell = snap.Cells[DarkChessEngine.CellIndex(gx, gy)];
                actionable = cell.State == DarkChessCellState.FaceDown
                    || (cell.State == DarkChessCellState.Revealed && cell.Piece.Side == snap.CurrentSide)
                    || _selMoves.Any(m => m.ToX == gx && m.ToY == gy);
            }
            Cursor = actionable ? WpfCursors.Hand : WpfCursors.Arrow;
        }
        else
        {
            _hoverX = _hoverY = -1;
            Cursor = WpfCursors.Arrow;
        }
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverX = _hoverY = -1;
        if (!_draggingPiece) Cursor = WpfCursors.Arrow;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        ClearSelection();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var pos = e.GetPosition(this);
        var snap = SnapshotProvider?.Invoke();
        if (snap is null || snap.IsGameOver || !CanLocalMove || !TryHitCell(pos, out int gx, out int gy))
        {
            ClearSelection();
            return;
        }

        // 1. If a piece is already selected and user clicked one of its legal destinations -> execute immediately!
        if (_selX >= 0)
        {
            var match = _selMoves.FirstOrDefault(m => m.ToX == gx && m.ToY == gy);
            if (match.Action != DarkChessAction.Flip && (match.ToX == gx && match.ToY == gy && _selMoves.Any(m => m.ToX == gx && m.ToY == gy)))
            {
                ClearSelection();
                MoveRequested?.Invoke(match);
                e.Handled = true;
                return;
            }
        }

        var cell = snap.Cells[DarkChessEngine.CellIndex(gx, gy)];
        // 2. Clicking a FaceDown piece flips it immediately!
        if (cell.State == DarkChessCellState.FaceDown)
        {
            ClearSelection();
            MoveRequested?.Invoke(new DarkChessMove(DarkChessAction.Flip, gx, gy, gx, gy));
            e.Handled = true;
            return;
        }

        // 3. Clicking own revealed piece selects it + starts optional drag-and-drop!
        if (cell.State == DarkChessCellState.Revealed && cell.Piece.Side == snap.CurrentSide)
        {
            if (_selX == gx && _selY == gy)
            {
                ClearSelection();
            }
            else
            {
                _selX = gx;
                _selY = gy;
                _selMoves = LegalMovesProvider?.Invoke(gx, gy) ?? [];
                _draggingPiece = true;
                _dragPos = pos;
                CaptureMouse();
            }
            e.Handled = true;
            return;
        }

        ClearSelection();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_draggingPiece) return;
        _draggingPiece = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        var pos = e.GetPosition(this);
        if (_selX >= 0 && TryHitCell(pos, out int gx, out int gy) && (gx != _selX || gy != _selY))
        {
            var match = _selMoves.FirstOrDefault(m => m.ToX == gx && m.ToY == gy);
            if (_selMoves.Any(m => m.ToX == gx && m.ToY == gy))
            {
                ClearSelection();
                MoveRequested?.Invoke(match);
                e.Handled = true;
            }
        }
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _draggingPiece = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            double delta = e.Delta > 0 ? 0.05 : -0.05;
            double next = Math.Clamp(Math.Round(BoardScale + delta, 2), 0.55, 1.00);
            if (Math.Abs(next - BoardScale) > 0.001)
            {
                BoardScale = next;
                BoardScaleChanged?.Invoke(next);
            }
            e.Handled = true;
        }
    }

    protected override void OnGameFrameTick(double dt)
    {
        _animTime += dt;
        for (int i = _slides.Count - 1; i >= 0; i--)
        {
            _slides[i].Elapsed += dt;
            if (_slides[i].Elapsed >= _slides[i].Duration) _slides.RemoveAt(i);
        }
        for (int i = _reveals.Count - 1; i >= 0; i--)
        {
            _reveals[i].Elapsed += dt;
            if (_reveals[i].Elapsed >= _reveals[i].Duration) _reveals.RemoveAt(i);
        }
        for (int i = _beams.Count - 1; i >= 0; i--)
        {
            _beams[i].Elapsed += dt;
            if (_beams[i].Elapsed >= _beams[i].Duration) _beams.RemoveAt(i);
        }
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        var snap = SnapshotProvider?.Invoke();

        const double topHud = 64;
        double botTray = Math.Clamp(h * 0.23, 126, 178);
        const double sidePad = 28;
        double maxCell = Math.Max(34, Math.Min((w - sidePad * 2) / DarkChessEngine.Cols, (h - topHud - botTray) / DarkChessEngine.Rows));
        double scale = Math.Clamp(BoardScale, 0.55, 1.00);
        _cellSize = Math.Max(32, maxCell * scale);
        double bw = _cellSize * DarkChessEngine.Cols;
        double bh = _cellSize * DarkChessEngine.Rows;
        _boardRect = new Rect((w - bw) * 0.5, topHud + (h - topHud - botTray - bh) * 0.5, bw, bh);
        LeftBoardRect = _boardRect;
        LeftCellSize = _cellSize;

        double sx = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.4 : 0;
        double sy = LeftShake > 0.2 ? (Rng.NextDouble() - 0.5) * LeftShake * 1.4 : 0;
        dc.PushTransform(new TranslateTransform(sx, sy));

        var turnAccent = snap is null || snap.CurrentSide == DarkChessSide.None
            ? Colors.Gold
            : SideColor(snap.CurrentSide);

        if (snap is not null)
            DrawTopHud(dc, w, snap);

        DrawBoardFrame(dc, _boardRect, LeftTitle, snap is null ? "4×8" : $"{LocalizationService.Instance["Games.DcHiddenCount"]} {snap.FaceDownCount} · #{snap.MoveCount}", true, turnAccent);

        // Warm obsidian-jade board surface + engraved grid
        var boardGrad = new LinearGradientBrush(WpfColor.FromArgb(145, 28, 22, 18), WpfColor.FromArgb(175, 10, 14, 28), new WpfPoint(0, 0), new WpfPoint(1, 1));
        dc.DrawRoundedRectangle(boardGrad, null, _boardRect, 6, 6);

        var linePen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(105, 232, 192, 110)), 1.2);
        for (int x = 1; x < DarkChessEngine.Cols; x++)
            dc.DrawLine(linePen, new WpfPoint(_boardRect.Left + x * _cellSize, _boardRect.Top), new WpfPoint(_boardRect.Left + x * _cellSize, _boardRect.Bottom));
        for (int y = 1; y < DarkChessEngine.Rows; y++)
            dc.DrawLine(linePen, new WpfPoint(_boardRect.Left, _boardRect.Top + y * _cellSize), new WpfPoint(_boardRect.Right, _boardRect.Top + y * _cellSize));

        if (snap is not null)
        {
            // Last move subtle highlight cells
            if (snap.LastMove is { } lm)
            {
                var lmFill = new SolidColorBrush(WpfColor.FromArgb(34, 255, 215, 0));
                dc.DrawRectangle(lmFill, null, new Rect(_boardRect.Left + lm.FromX * _cellSize + 2, _boardRect.Top + lm.FromY * _cellSize + 2, _cellSize - 4, _cellSize - 4));
                dc.DrawRectangle(lmFill, null, new Rect(_boardRect.Left + lm.ToX * _cellSize + 2, _boardRect.Top + lm.ToY * _cellSize + 2, _cellSize - 4, _cellSize - 4));
            }

            // Highlight legal destinations for selected piece!
            if (_selX >= 0 && _selMoves.Count > 0 && CanLocalMove && !snap.IsGameOver)
            {
                double pulse = 0.55 + 0.45 * Math.Sin(_animTime * 6.0);
                var selCell = snap.Cells[DarkChessEngine.CellIndex(_selX, _selY)];
                bool isCannon = selCell.State == DarkChessCellState.Revealed && selCell.Piece.Rank == DarkChessRank.Cannon;
                foreach (var mv in _selMoves)
                {
                    var r = new Rect(_boardRect.Left + mv.ToX * _cellSize + 4, _boardRect.Top + mv.ToY * _cellSize + 4, _cellSize - 8, _cellSize - 8);
                    if (mv.Action == DarkChessAction.Move)
                    {
                        var gCol = WpfColor.FromRgb(56, 248, 152);
                        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(38 + 30 * pulse), gCol.R, gCol.G, gCol.B)),
                            new WpfPen(new SolidColorBrush(gCol), 2.0), r, 8, 8);
                    }
                    else if (mv.Action == DarkChessAction.Capture)
                    {
                        var cCol = isCannon ? Colors.Gold : WpfColor.FromRgb(255, 72, 108);
                        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(58 + 42 * pulse), cCol.R, cCol.G, cCol.B)),
                            new WpfPen(new SolidColorBrush(cCol), 2.6), r, 8, 8);
                        if (isCannon)
                        {
                            double sx0 = _boardRect.Left + (_selX + 0.5) * _cellSize;
                            double sy0 = _boardRect.Top + (_selY + 0.5) * _cellSize;
                            double tx0 = _boardRect.Left + (mv.ToX + 0.5) * _cellSize;
                            double ty0 = _boardRect.Top + (mv.ToY + 0.5) * _cellSize;
                            DrawParabolicArc(dc, sx0, sy0, tx0, ty0, Colors.Gold, 2.2, dashed: true);
                        }
                    }
                }
            }

            // Threatened piece alerts (for current player's endangered pieces)
            var threatSet = ShowThreatAlerts && CanLocalMove && !snap.IsGameOver ? new HashSet<int>(snap.ThreatenedCells) : null;

            // Draw all 32 cells
            for (int y = 0; y < DarkChessEngine.Rows; y++)
            {
                for (int x = 0; x < DarkChessEngine.Cols; x++)
                {
                    int idx = DarkChessEngine.CellIndex(x, y);
                    var cell = snap.Cells[idx];
                    if (cell.State == DarkChessCellState.Empty) continue;
                    // Skip static draw while piece is actively sliding into this cell
                    if (_slides.Any(s => s.ToX == x && s.ToY == y)) continue;
                    // Skip static draw while user is actively dragging this piece
                    if (_draggingPiece && _selX == x && _selY == y) continue;

                    double cx = _boardRect.Left + (x + 0.5) * _cellSize;
                    double cy = _boardRect.Top + (y + 0.5) * _cellSize;
                    bool isSel = _selX == x && _selY == y;
                    bool isHover = _hoverX == x && _hoverY == y && CanLocalMove && !snap.IsGameOver;

                    if (cell.State == DarkChessCellState.FaceDown)
                    {
                        DrawFaceDownDisc(dc, cx, cy, _cellSize * 0.41, isHover);
                    }
                    else
                    {
                        double scaleX = 1.0;
                        bool showBack = false;
                        var rev = _reveals.FirstOrDefault(r => r.X == x && r.Y == y);
                        if (rev is not null)
                        {
                            double t = Math.Clamp(rev.Elapsed / rev.Duration, 0, 1);
                            showBack = t < 0.45;
                            scaleX = Math.Max(0.06, Math.Abs(Math.Cos(t * Math.PI)));
                        }

                        if (showBack)
                        {
                            dc.PushTransform(new TranslateTransform(cx, cy));
                            dc.PushTransform(new ScaleTransform(scaleX, 1.0));
                            DrawFaceDownDisc(dc, 0, 0, _cellSize * 0.41, false);
                            dc.Pop(); dc.Pop();
                        }
                        else
                        {
                            bool threatened = threatSet is not null && threatSet.Contains(idx);
                            DrawRevealedDisc(dc, cx, cy - (isSel ? 5.0 : 0), _cellSize * 0.41, cell.Piece, scaleX, isSel, threatened);
                        }
                    }
                }
            }

            // Active sliding / leaping pieces
            foreach (var sl in _slides)
            {
                double t = Math.Clamp(sl.Elapsed / sl.Duration, 0, 1);
                double ease = 1.0 - Math.Pow(1.0 - t, 3);
                double x0 = _boardRect.Left + (sl.FromX + 0.5) * _cellSize;
                double y0 = _boardRect.Top + (sl.FromY + 0.5) * _cellSize;
                double x1 = _boardRect.Left + (sl.ToX + 0.5) * _cellSize;
                double y1 = _boardRect.Top + (sl.ToY + 0.5) * _cellSize;
                double cx = x0 + (x1 - x0) * ease;
                double cy = y0 + (y1 - y0) * ease - Math.Sin(t * Math.PI) * (sl.IsCannon ? _cellSize * 0.55 : _cellSize * 0.16);
                DrawRevealedDisc(dc, cx, cy, _cellSize * 0.42, sl.Piece, 1.0, isSelected: true, isThreatened: false);
            }

            // Active Cannon plasma beams!
            foreach (var bm in _beams)
            {
                double fade = Math.Clamp(1.0 - bm.Elapsed / bm.Duration, 0, 1);
                DrawParabolicArc(dc, bm.X1, bm.Y1, bm.X2, bm.Y2, WpfColor.FromArgb((byte)(235 * fade), bm.Color.R, bm.Color.G, bm.Color.B), 9.0 * fade, dashed: false);
                DrawParabolicArc(dc, bm.X1, bm.Y1, bm.X2, bm.Y2, WpfColor.FromArgb((byte)(255 * fade), 255, 255, 255), 3.0 * fade, dashed: false);
            }

            // Dragged piece floating smoothly under cursor
            if (_draggingPiece && _selX >= 0)
            {
                var sc = snap.Cells[DarkChessEngine.CellIndex(_selX, _selY)];
                if (sc.State == DarkChessCellState.Revealed)
                    DrawRevealedDisc(dc, _dragPos.X, _dragPos.Y - 6, _cellSize * 0.44, sc.Piece, 1.0, isSelected: true, isThreatened: false);
            }

            // AI Hint [H] overlay
            if (ShowAiHint && AiHintMove is { } hint && CanLocalMove && !snap.IsGameOver)
                DrawAiHintOverlay(dc, hint);

            // Bottom Captured Graveyard Trays (large 2x8 3D discs for effortless card counting!)
            DrawCapturedTrays(dc, w, h, snap);
        }

        if (!string.IsNullOrEmpty(LeftStatusOverlay))
            DrawStatusOverlay(dc, _boardRect, LeftStatusOverlay, turnAccent);

        dc.Pop();
    }

    private void DrawTopHud(DrawingContext dc, double w, DarkChessSnapshot snap)
    {
        var mySide = LocalSeat == 0 ? snap.Seat0Side : snap.Seat1Side;
        var oppSide = DarkChessEngine.OpponentOf(mySide);
        bool myTurn = snap.CurrentSeat == LocalSeat && !snap.IsGameOver;
        bool oppTurn = snap.CurrentSeat != LocalSeat && !snap.IsGameOver;

        var loc = LocalizationService.Instance;
        string redName = loc["Games.DcRedSide"];
        string blkName = loc["Games.DcBlackSide"];
        string unass = loc["Games.DcUnassigned"];
        string rem = loc["Games.DcRemain"];

        string myLabel = mySide == DarkChessSide.None ? $"★ YOU ({unass})"
            : mySide == DarkChessSide.Red ? $"★ YOU · {redName} ({rem} {16 - snap.RedCaptured.Length})"
            : $"★ YOU · {blkName} ({rem} {16 - snap.BlackCaptured.Length})";
        string oppLabel = oppSide == DarkChessSide.None ? (IsAiThinking ? "AI…" : $"OPP ({unass})")
            : oppSide == DarkChessSide.Red ? $"{(IsAiThinking ? "AI…" : "OPP")} · {redName} ({rem} {16 - snap.RedCaptured.Length})"
            : $"{(IsAiThinking ? "AI…" : "OPP")} · {blkName} ({rem} {16 - snap.BlackCaptured.Length})";

        var myCol = mySide == DarkChessSide.None ? Colors.Gold : SideColor(mySide);
        var oppCol = oppSide == DarkChessSide.None ? WpfColor.FromRgb(160, 175, 205) : SideColor(oppSide);

        double cy = 22;
        double hudSpan = Math.Clamp(Math.Max(_boardRect.Width, Math.Min(w - 56, 780)), 420, w - 36);
        double hudLeft = (w - hudSpan) * 0.5;
        double hudRight = hudLeft + hudSpan;
        DrawHudPill(dc, hudLeft, cy, (myTurn ? "▶ " : "") + myLabel, myCol, myTurn);

        // Center 50-ply draw meter (warns clearly when nearing draw)
        string midText = snap.NoProgressPlies >= 30
            ? $"⚠ {loc["Games.DcDrawCountdown"]} {snap.MaxNoProgressPlies - snap.NoProgressPlies} {loc["Games.DcSteps"]}"
            : $"{loc["Games.DcHiddenCount"]} {snap.FaceDownCount} / 32";
        var midCol = snap.NoProgressPlies >= 35 ? WpfColor.FromRgb(255, 168, 42) : WpfColor.FromRgb(180, 210, 240);
        var mFt = CreateText(midText, 11.5, new SolidColorBrush(midCol), HudTypeface);
        dc.DrawText(mFt, new WpfPoint(w * 0.5 - mFt.Width * 0.5, cy - mFt.Height * 0.5));

        var oppFt = CreateText(oppLabel + (oppTurn ? " ◀" : ""), 11.5, new SolidColorBrush(oppCol), HudTypeface);
        double oppPillW = oppFt.Width + 18;
        DrawHudPill(dc, hudRight - oppPillW, cy, oppLabel + (oppTurn ? " ◀" : ""), oppCol, oppTurn);
    }

    private void DrawHudPill(DrawingContext dc, double x, double cy, string text, WpfColor col, bool active)
    {
        var ft = CreateText(text, 11.5, System.Windows.Media.Brushes.White, HudTypeface);
        double pw = ft.Width + 18, ph = ft.Height + 6;
        var rect = new Rect(x, cy - ph * 0.5, pw, ph);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(active ? (byte)215 : (byte)145, 12, 16, 32)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(active ? (byte)245 : (byte)110, col.R, col.G, col.B)), active ? 2.0 : 1.1),
            rect, ph * 0.5, ph * 0.5);
        dc.DrawText(ft, new WpfPoint(rect.Left + 9, rect.Top + 3));
    }

    private void DrawCapturedTrays(DrawingContext dc, double stageW, double stageH, DarkChessSnapshot snap)
    {
        double availBottom = Math.Max(104, stageH - _boardRect.Bottom - 18);
        double trayH = Math.Clamp(availBottom - 10, 102, 152);
        double top = Math.Min(_boardRect.Bottom + 16, stageH - trayH - 10);
        double gap = 16;
        // Keep tray comfortably wide even if user shrinks board scale to 55-70%
        double totalW = Math.Clamp(Math.Max(_boardRect.Width, Math.Min(stageW - 56, 780)), 420, stageW - 36);
        double left = (stageW - totalW) * 0.5;
        double halfW = (totalW - gap) * 0.5;
        DrawSingleTray(dc, new Rect(left, top, halfW, trayH), LocalizationService.Instance["Games.DcRedLost"], snap.RedCaptured, DarkChessSide.Red);
        DrawSingleTray(dc, new Rect(left + halfW + gap, top, halfW, trayH), LocalizationService.Instance["Games.DcBlackLost"], snap.BlackCaptured, DarkChessSide.Black);
    }

    private void DrawSingleTray(DrawingContext dc, Rect r, string label, DarkChessPiece[] lost, DarkChessSide side)
    {
        var col = SideColor(side);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(192, 10, 14, 28)),
            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(125, col.R, col.G, col.B)), 1.4), r, 10, 10);

        var lFt = CreateText($"{label} ({lost.Length}/16)", 12.0, new SolidColorBrush(col), HudTypeface);
        dc.DrawText(lFt, new WpfPoint(r.Left + 12, r.Top + 6));

        if (lost.Length == 0) return;

        var sorted = lost.OrderByDescending(p => (int)p.Rank).ToArray();
        // Clean 2x8 grid fits all 16 possible captured pieces with large, crystal-clear 3D discs!
        const int cols = 8;
        const int rows = 2;
        double headerH = 26.0;
        double padX = 12.0;
        double padBot = 8.0;
        double innerW = Math.Max(40, r.Width - padX * 2);
        double innerH = Math.Max(40, r.Height - headerH - padBot);
        double slotW = innerW / cols;
        double slotH = innerH / rows;
        double chipR = Math.Clamp(Math.Min(slotW, slotH) * 0.44, 15.0, 25.0);

        var baseRim = side == DarkChessSide.Red ? WpfColor.FromRgb(124, 18, 36) : WpfColor.FromRgb(12, 66, 94);
        var faceGrad = side == DarkChessSide.Red
            ? new RadialGradientBrush(WpfColor.FromRgb(94, 22, 36), WpfColor.FromRgb(32, 8, 16))
            : new RadialGradientBrush(WpfColor.FromRgb(22, 62, 86), WpfColor.FromRgb(8, 20, 34));
        faceGrad.GradientOrigin = new WpfPoint(0.32, 0.28);
        faceGrad.Freeze();
        var borderPen = GetFrozenPen(235, col.R, col.G, col.B, 1.8);
        var innerPen = GetFrozenPen(105, 255, 255, 255, 0.9);
        var shadowBrush = GetFrozenBrush(120, 0, 0, 0);
        var rimBrush = GetFrozenBrush(235, baseRim.R, baseRim.G, baseRim.B);
        var glyphBrush = side == DarkChessSide.Red
            ? GetFrozenBrush(255, 255, 232, 205)
            : GetFrozenBrush(255, 218, 248, 255);
        double fontSize = Math.Clamp(chipR * 1.02, 15.0, 24.0);

        for (int i = 0; i < sorted.Length && i < cols * rows; i++)
        {
            int c = i % cols;
            int row = i / cols;
            double cx = r.Left + padX + (c + 0.5) * slotW;
            double cy = r.Top + headerH + (row + 0.5) * slotH;

            dc.DrawEllipse(shadowBrush, null, new WpfPoint(cx + 1.8, cy + 3.0), chipR, chipR);
            dc.DrawEllipse(rimBrush, null, new WpfPoint(cx, cy + 2.2), chipR, chipR);
            dc.DrawEllipse(faceGrad, borderPen, new WpfPoint(cx, cy), chipR, chipR);
            dc.DrawEllipse(null, innerPen, new WpfPoint(cx, cy), chipR * 0.78, chipR * 0.78);

            var hFt = CreateText(sorted[i].GetHanzi(), fontSize, glyphBrush, HanziTypeface);
            dc.DrawText(hFt, new WpfPoint(cx - hFt.Width * 0.5, cy - hFt.Height * 0.52));
        }
    }

    private void DrawAiHintOverlay(DrawingContext dc, DarkChessMovePlan hint)
    {
        double breathe = 0.55 + 0.45 * Math.Sin(_animTime * 5.4);
        var gold = Colors.Gold;
        double fx = _boardRect.Left + (hint.Move.FromX + 0.5) * _cellSize;
        double fy = _boardRect.Top + (hint.Move.FromY + 0.5) * _cellSize;
        double tx = _boardRect.Left + (hint.Move.ToX + 0.5) * _cellSize;
        double ty = _boardRect.Top + (hint.Move.ToY + 0.5) * _cellSize;

        if (hint.Move.Action == DarkChessAction.Flip)
        {
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(48 * breathe), 255, 215, 0)),
                new WpfPen(new SolidColorBrush(gold), 3.0), new WpfPoint(fx, fy), _cellSize * (0.43 + 0.04 * breathe), _cellSize * (0.43 + 0.04 * breathe));
        }
        else
        {
            dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(gold), 2.6), new WpfPoint(fx, fy), _cellSize * 0.44, _cellSize * 0.44);
            var dstCol = hint.IsCannonShot ? Colors.Gold : hint.Move.Action == DarkChessAction.Capture ? WpfColor.FromRgb(255, 80, 120) : WpfColor.FromRgb(72, 248, 165);
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(55 * breathe), dstCol.R, dstCol.G, dstCol.B)),
                new WpfPen(new SolidColorBrush(dstCol), 2.8), new WpfPoint(tx, ty), _cellSize * 0.43, _cellSize * 0.43);
            DrawParabolicArc(dc, fx, fy, tx, ty, gold, 3.0, dashed: true);
        }

        string tag = string.IsNullOrEmpty(hint.ReasonTag) ? "AI" : hint.ReasonTag;
        var ft = CreateText(tag, 10.5, System.Windows.Media.Brushes.White, HudTypeface);
        double pw = ft.Width + 12, ph = ft.Height + 4;
        var pill = new Rect(Math.Clamp(tx - pw * 0.5, _boardRect.Left, _boardRect.Right - pw), Math.Max(_boardRect.Top, ty - _cellSize * 0.56 - ph), pw, ph);
        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(238, 12, 16, 34)),
            new WpfPen(new SolidColorBrush(gold), 1.6), pill, ph * 0.5, ph * 0.5);
        dc.DrawText(ft, new WpfPoint(pill.Left + 6, pill.Top + 2));
    }

    private static void DrawParabolicArc(DrawingContext dc, double x1, double y1, double x2, double y2, WpfColor col, double thickness, bool dashed)
    {
        double mx = (x1 + x2) * 0.5;
        double my = (y1 + y2) * 0.5 - Math.Clamp(Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1)) * 0.28, 16, 56);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new WpfPoint(x1, y1), false, false);
            ctx.QuadraticBezierTo(new WpfPoint(mx, my), new WpfPoint(x2, y2), true, false);
        }
        geo.Freeze();
        var pen = new WpfPen(new SolidColorBrush(col), thickness)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
            DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid
        };
        dc.DrawGeometry(null, pen, geo);
    }

    private void DrawFaceDownDisc(DrawingContext dc, double cx, double cy, double r, bool hover)
    {
        double lift = hover ? -3.0 : 0.0;
        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(135, 0, 0, 0)), null, new WpfPoint(cx + 2.5, cy + 4.5), r, r);
        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromRgb(16, 26, 52)), null, new WpfPoint(cx, cy + lift + 3.2), r, r);

        var grad = new RadialGradientBrush(WpfColor.FromRgb(38, 56, 102), WpfColor.FromRgb(12, 18, 38))
        {
            GradientOrigin = new WpfPoint(0.35, 0.30), Center = new WpfPoint(0.5, 0.5), RadiusX = 0.65, RadiusY = 0.65
        };
        var rimCol = hover ? Colors.Gold : WpfColor.FromRgb(168, 140, 82);
        dc.DrawEllipse(grad, new WpfPen(new SolidColorBrush(rimCol), hover ? 2.5 : 1.8), new WpfPoint(cx, cy + lift), r, r);
        dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(115, rimCol.R, rimCol.G, rimCol.B)), 1.1), new WpfPoint(cx, cy + lift), r * 0.72, r * 0.72);

        // Engraved diamond rune in center
        double d = r * 0.28;
        var rune = new StreamGeometry();
        using (var g = rune.Open())
        {
            g.BeginFigure(new WpfPoint(cx, cy + lift - d), true, true);
            g.LineTo(new WpfPoint(cx + d, cy + lift), true, false);
            g.LineTo(new WpfPoint(cx, cy + lift + d), true, false);
            g.LineTo(new WpfPoint(cx - d, cy + lift), true, false);
        }
        rune.Freeze();
        dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb(hover ? (byte)155 : (byte)85, 255, 215, 110)), null, rune);
    }

    private void DrawRevealedDisc(DrawingContext dc, double cx, double cy, double r, DarkChessPiece piece, double scaleX, bool isSelected, bool isThreatened)
    {
        var col = SideColor(piece.Side);
        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new ScaleTransform(scaleX, 1.0));

        if (isSelected)
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(75, 255, 215, 0)), new WpfPen(new SolidColorBrush(Colors.Gold), 2.8), new WpfPoint(0, 0), r * 1.16, r * 1.16);
        else if (isThreatened)
        {
            double tp = 0.55 + 0.45 * Math.Sin(_animTime * 8.0);
            dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(145 + 110 * tp), 255, 45, 75)), 2.5), new WpfPoint(0, 0), r * 1.12, r * 1.12);
        }

        // Contact shadow + 3D jade bevel rim
        dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(140, 0, 0, 0)), null, new WpfPoint(2.5, 4.5), r, r);
        var baseRim = piece.Side == DarkChessSide.Red ? WpfColor.FromRgb(128, 18, 36) : WpfColor.FromRgb(12, 68, 96);
        dc.DrawEllipse(new SolidColorBrush(baseRim), null, new WpfPoint(0, 3.2), r, r);

        var faceGrad = piece.Side == DarkChessSide.Red
            ? new RadialGradientBrush(WpfColor.FromRgb(92, 22, 36), WpfColor.FromRgb(34, 8, 16))
            : new RadialGradientBrush(WpfColor.FromRgb(22, 62, 86), WpfColor.FromRgb(8, 20, 34));
        faceGrad.GradientOrigin = new WpfPoint(0.32, 0.28);
        dc.DrawEllipse(faceGrad, new WpfPen(new SolidColorBrush(col), isSelected ? 2.8 : 2.1), new WpfPoint(0, 0), r, r);
        dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(115, 255, 255, 255)), 1.0), new WpfPoint(0, 0), r * 0.80, r * 0.80);

        // Crisp Hanzi glyph
        var glyphCol = piece.Side == DarkChessSide.Red ? WpfColor.FromRgb(255, 232, 205) : WpfColor.FromRgb(218, 248, 255);
        var ft = CreateText(piece.GetHanzi(), Math.Max(15, r * 0.96), new SolidColorBrush(glyphCol), HanziTypeface);
        dc.DrawText(ft, new WpfPoint(-ft.Width * 0.5, -ft.Height * 0.56));

        // Micro rank tag at bottom arc ("7".."1" or "炮") so players immediately know capture hierarchy!
        string rankTag = piece.Rank == DarkChessRank.Cannon ? "⚡炮" : $"Lv.{(int)piece.Rank}";
        var rFt = CreateText(rankTag, Math.Clamp(r * 0.30, 8.0, 10.5), new SolidColorBrush(WpfColor.FromArgb(205, col.R, col.G, col.B)), MonoTypeface);
        dc.DrawText(rFt, new WpfPoint(-rFt.Width * 0.5, r * 0.36));

        dc.Pop();
        dc.Pop();
    }

    private static WpfColor SideColor(DarkChessSide side) =>
        side == DarkChessSide.Red ? WpfColor.FromRgb(255, 88, 108) : WpfColor.FromRgb(0, 224, 255);
}
