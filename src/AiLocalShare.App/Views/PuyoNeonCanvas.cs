using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// Radiant neon Puyo stage with ultra-bright translucent glass ghosts (zero dark muddy tint),
/// distinct multi-clear VFX tiers (4 / 5-6 / 7-9 / 10+ Supernova) combined with Chain escalation,
/// 5-species cool particle choreography (vortex orbs, ribbon comets, twinkle stars, 3D glass shards,
/// bouncing embers), orthogonal fusion bridges, and exact landing-spot AI Hint overlays.
/// </summary>
public sealed class PuyoNeonCanvas : NeonStageBase
{
    private static readonly Dictionary<byte, (WpfColor Base, WpfColor Light, WpfColor Neon)> Palette = new()
    {
        [(byte)PuyoColor.Red] = (WpfColor.FromRgb(255, 62, 118), WpfColor.FromRgb(255, 210, 226), WpfColor.FromRgb(255, 45, 130)),
        [(byte)PuyoColor.Green] = (WpfColor.FromRgb(56, 255, 138), WpfColor.FromRgb(215, 255, 232), WpfColor.FromRgb(42, 255, 140)),
        [(byte)PuyoColor.Blue] = (WpfColor.FromRgb(0, 228, 255), WpfColor.FromRgb(205, 252, 255), WpfColor.FromRgb(0, 240, 255)),
        [(byte)PuyoColor.Yellow] = (WpfColor.FromRgb(255, 232, 48), WpfColor.FromRgb(255, 252, 198), WpfColor.FromRgb(255, 238, 0)),
        [(byte)PuyoColor.Purple] = (WpfColor.FromRgb(232, 82, 255), WpfColor.FromRgb(252, 208, 255), WpfColor.FromRgb(225, 92, 255)),
        [(byte)PuyoColor.Garbage] = (WpfColor.FromRgb(185, 202, 235), WpfColor.FromRgb(242, 248, 255), WpfColor.FromRgb(165, 210, 255))
    };

    private sealed class HardDropSlideAnim
    {
        public PuyoColor PivotColor, SubColor;
        public int PivotX, PivotToY, SubX, SubToY;
        public double DropRows, ElapsedSec, DurationSec;
    }

    private static readonly Dictionary<byte, BitmapSource> Sprites = [];
    private double _pulseTime;
    private readonly double[] _slotSquash = new double[MaxSlots];
    private readonly List<HardDropSlideAnim>[] _slotHardDropSlides = [new(4), new(4), new(4), new(4)];

    public Func<PuyoSnapshot?>? LeftSnapshotProvider { get; set; }
    public Func<PuyoSnapshot?>? RightSnapshotProvider { get; set; }
    public Func<int, PuyoSnapshot?>? SlotSnapshotProvider { get; set; }
    public PuyoMovePlan? AiHintPlan { get; set; }

    public PuyoNeonCanvas()
    {
        EnsureSprites();
    }

    private static void EnsureSprites()
    {
        if (Sprites.Count > 0) return;
        const int sz = 56;
        const double c = sz * 0.5;
        foreach (var (id, col) in Palette)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                bool isGarb = id == (byte)PuyoColor.Garbage;
                // Luminous outer aura
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(46, col.Neon.R, col.Neon.G, col.Neon.B)), null, new WpfPoint(c, c), 27, 27);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(88, col.Neon.R, col.Neon.G, col.Neon.B)), null, new WpfPoint(c, c), 23.5, 23.5);

                // Brighter glossy core (no dark muddy rim!)
                var rad = new RadialGradientBrush
                {
                    GradientOrigin = new WpfPoint(0.35, 0.28),
                    Center = new WpfPoint(0.45, 0.42),
                    RadiusX = 0.68,
                    RadiusY = 0.68
                };
                rad.GradientStops.Add(new GradientStop(Colors.White, 0.0));
                rad.GradientStops.Add(new GradientStop(col.Light, 0.28));
                rad.GradientStops.Add(new GradientStop(col.Base, 0.78));
                rad.GradientStops.Add(new GradientStop(WpfColor.FromRgb((byte)(col.Base.R * 0.74), (byte)(col.Base.G * 0.74), (byte)(col.Base.B * 0.74)), 1.0));
                dc.DrawEllipse(rad, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(245, col.Light.R, col.Light.G, col.Light.B)), 1.7), new WpfPoint(c, c), 21, 20);
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(205, 255, 255, 255)), null, new WpfPoint(c - 6.8, c - 8), 5.8, 3.3);

                if (isGarb)
                {
                    var p = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(210, 48, 65, 105)), 2.2);
                    dc.DrawLine(p, new WpfPoint(c - 7, c - 5), new WpfPoint(c + 7, c + 9));
                    dc.DrawLine(p, new WpfPoint(c + 7, c - 5), new WpfPoint(c - 7, c + 9));
                }
                else
                {
                    dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(230, 14, 20, 38)), null, new WpfPoint(c - 6.5, c + 1), 3.1, 3.8);
                    dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(230, 14, 20, 38)), null, new WpfPoint(c + 6.5, c + 1), 3.1, 3.8);
                    dc.DrawEllipse(new SolidColorBrush(Colors.White), null, new WpfPoint(c - 7.5, c - 0.5), 1.35, 1.35);
                    dc.DrawEllipse(new SolidColorBrush(Colors.White), null, new WpfPoint(c + 5.5, c - 0.5), 1.35, 1.35);
                }
            }
            var bmp = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            Sprites[id] = bmp;
        }
    }

    public void TriggerLockBounce(bool isLeft) => TriggerSlotLockBounce(isLeft ? 0 : 1);

    public void TriggerSlotLockBounce(int slot)
    {
        if (slot < 0 || slot >= MaxSlots) return;
        _slotSquash[slot] = 1.0;
        AddSlotImpact(slot, shake: 1.8, pulse: 0.14, flash: 0.05, hueBoostAdd: 0.1);
    }

    public void TriggerHardDropSlide(bool isLeft, PuyoPairState pair) => TriggerSlotHardDropSlide(isLeft ? 0 : 1, pair);

    public void TriggerSlotHardDropSlide(int slot, PuyoPairState pair)
    {
        if (slot < 0 || slot >= MaxSlots) return;
        var (sdx, sdy) = PuyoEngine.GetSubOffset(pair.Rotation);
        double dropRows = Math.Min(pair.GhostPivotY - (pair.PivotY + pair.FallProgress), pair.GhostSubY - (pair.PivotY + sdy + pair.FallProgress));
        if (dropRows < 0.45) return;
        _slotHardDropSlides[slot].Add(new HardDropSlideAnim
        {
            PivotColor = pair.PivotColor,
            SubColor = pair.SubColor,
            PivotX = pair.PivotX,
            PivotToY = pair.GhostPivotY,
            SubX = pair.PivotX + sdx,
            SubToY = pair.GhostSubY,
            DropRows = dropRows,
            ElapsedSec = 0,
            DurationSec = Math.Clamp(0.042 + dropRows * 0.0025, 0.045, 0.080)
        });
    }

    public void TriggerChainPop(bool isLeft, PuyoClearEvent ev, int boardW, int boardH)
        => TriggerSlotChainPop(isLeft ? 0 : 1, ev, boardW, boardH);

    public void TriggerSlotChainPop(int slot, PuyoClearEvent ev, int boardW, int boardH)
    {
        if (slot < 0 || slot >= MaxSlots) return;
        bool isMulti = PlayerCount >= 3;
        bool isLocal = slot == 0;
        var rect = isMulti ? SlotRects[slot] : (isLocal ? LeftBoardRect : RightBoardRect);
        double cell = isMulti ? SlotCellSizes[slot] : (isLocal ? LeftCellSize : RightCellSize);
        if (rect.Width <= 1 || cell <= 1) return;

        // Distinct tier driven by BOTH ClearedCount (multi-pop!) AND ChainNumber!
        int sizeTier = ev.ClearedCount >= 10 ? 4 : ev.ClearedCount >= 7 ? 3 : ev.ClearedCount >= 5 ? 2 : 1;
        int tier = Math.Clamp(Math.Max(sizeTier, ev.ChainNumber) + (ev.ChainNumber >= 2 && ev.ClearedCount >= 6 ? 1 : 0), 1, 5);

        double avgX = rect.Left + rect.Width * 0.5;
        double avgY = rect.Top + rect.Height * 0.5;
        WpfColor primaryCol = isMulti && !isLocal ? SlotBorderColors[slot] : Palette[(byte)PuyoColor.Blue].Neon;
        WpfColor secondaryCol = HsvToColor((HueTime * 55 + 165) % 360, 0.95, 1.0);

        if (ev.VisibleClearedCells.Length > 0)
        {
            double sx = 0, sy = 0;
            foreach (var (x, y, cid) in ev.VisibleClearedCells)
            {
                double px = rect.Left + (x + 0.5) * cell;
                double py = rect.Top + (y + 0.5) * cell;
                sx += px; sy += py;
                var pal = Palette.GetValueOrDefault(cid, Palette[(byte)PuyoColor.Blue]);
                bool isIce = cid == (byte)PuyoColor.Garbage;
                if (!isIce) primaryCol = pal.Neon;

                int sparkCount = isMulti && !isLocal ? (isIce ? 5 : 3 + tier / 2) : (isIce ? 12 : 6 + tier);
                SpawnRadialSparks(px, py, sparkCount, isIce ? WpfColor.FromRgb(210, 248, 255) : pal.Light, 70, 240 + tier * 38, kind: isIce ? 9 : 2);
                if (!isMulti || isLocal || tier >= 2)
                {
                    Starbursts.Add(new StarburstGlint
                    {
                        Cx = px, Cy = py,
                        MaxRadius = cell * (0.85 + tier * 0.22),
                        Life = 0, MaxLife = 0.36 + tier * 0.05,
                        Rot = Rng.NextDouble() * Math.PI,
                        Color = isIce ? Colors.Cyan : pal.Neon,
                        Points = tier >= 3 ? 8 : 4
                    });
                }
            }
            avgX = sx / ev.VisibleClearedCells.Length;
            avgY = sy / ev.VisibleClearedCells.Length;
        }

        if (isLocal) BoostFever(0.16 + tier * 0.14);

        // Escalating chain lightning arcs (3+ chain) & full rainbow pillar (5+ chain)!
        if (ev.ChainNumber >= 3 && (!isMulti || isLocal))
        {
            for (int li = 0; li < Math.Min(4, ev.ChainNumber - 1); li++)
            {
                var p0 = new WpfPoint(rect.Left + Rng.NextDouble() * rect.Width, rect.Top);
                var p1 = new WpfPoint(avgX + (Rng.NextDouble() - 0.5) * cell * 2, avgY + (Rng.NextDouble() - 0.5) * cell * 2);
                Lasers.Add(new LaserLineFx { Start = p0, End = p1, Life = -li * 0.04, MaxLife = 0.44, Thickness = 3.2 + ev.ChainNumber * 0.4, Color = li % 2 == 0 ? primaryCol : secondaryCol, JaggedLightning = true, Seed = Rng.Next(1, 99999) });
            }
            if (ev.ChainNumber >= 5)
            {
                Sweeps.Add(new EnergySweepBand
                {
                    Rect = new Rect(rect.Left - 14, 0, rect.Width + 28, ActualHeight),
                    Life = 0, MaxLife = 0.72,
                    ColorA = Colors.Gold, ColorB = Colors.Magenta, Vertical = true
                });
            }
        }

        // Cool 5-species particle choreography scaled by clear tier!
        if (!isMulti || isLocal || tier >= 3)
            SpawnCoolParticleBurst(avgX, avgY, isMulti && !isLocal ? Math.Max(1, tier - 2) : tier, primaryCol, secondaryCol, rect.Bottom, includeVortex: isLocal && (sizeTier >= 2 || ev.ChainNumber >= 2));
        if (sizeTier >= 4 && (!isMulti || isLocal))
            SpawnImplosionParticles(avgX, avgY, 16, Colors.White, cell * 3.0);

        // Escalating Sweeps & Rings clearly different between 4 / 5-6 / 7-9 / 10+!
        if (EnableSweepAndRings && (!isMulti || isLocal))
        {
            if (tier >= 2)
            {
                double sweepLeft = tier >= 3 && !isMulti ? 0 : rect.Left - 20;
                double sweepW = tier >= 3 && !isMulti ? ActualWidth : rect.Width + 40;
                Sweeps.Add(new EnergySweepBand
                {
                    Rect = new Rect(sweepLeft, avgY - cell * (0.5 + tier * 0.14), sweepW, cell * (1.0 + tier * 0.28)),
                    Life = 0, MaxLife = 0.38 + tier * 0.07,
                    ColorA = primaryCol, ColorB = secondaryCol, Vertical = false
                });
            }
            if (tier >= 3)
            {
                Sweeps.Add(new EnergySweepBand
                {
                    Rect = new Rect(avgX - cell * 0.55, rect.Top - 28, cell * 1.1, rect.Height + 56),
                    Life = 0, MaxLife = 0.42 + tier * 0.06,
                    ColorA = secondaryCol, ColorB = primaryCol, Vertical = true
                });
            }

            int ringCount = Math.Min(4, tier);
            for (int r = 0; r < ringCount; r++)
            {
                Rings.Add(new ShockwaveRing
                {
                    Cx = avgX, Cy = avgY,
                    StartRadius = cell * (0.28 + r * 0.32),
                    EndRadius = Math.Max(rect.Width, rect.Height) * (0.55 + r * 0.36 + tier * 0.09),
                    Life = -r * 0.05,
                    MaxLife = 0.46 + r * 0.12,
                    Thickness = 2.8 + tier * 1.0,
                    Color = r % 2 == 0 ? primaryCol : secondaryCol
                });
            }
        }

        if (tier >= 4 && !ReducedFlashing && (!isMulti || isLocal))
            SpotlightDim = Math.Min(0.42, SpotlightDim + 0.20 + (tier - 4) * 0.10);

        AddSlotImpact(slot,
            shake: 2.8 + tier * 3.1,
            pulse: 0.30 + tier * 0.32,
            flash: 0.16 + tier * 0.13,
            chromatic: tier >= 3 ? (tier - 1) * 3.0 : 0,
            hueBoostAdd: 0.45 + tier * 0.78,
            rainbow: tier >= 4);

        string label = ev.ClearedCount >= 10 ? $"SUPERNOVA ×{ev.ClearedCount}!"
            : ev.ChainNumber >= 4 ? $"{ev.ChainNumber} CHAIN!! FEVER!"
            : ev.ClearedCount >= 7 ? $"MEGA POP ×{ev.ClearedCount}!"
            : ev.ChainNumber >= 2 ? $"{ev.ChainNumber} CHAIN!"
            : ev.ClearedCount >= 5 ? $"BIG POP ×{ev.ClearedCount}!"
            : $"POP ×{ev.ClearedCount}";

        TriggerSlotBanner(slot, label, tier >= 4 ? Colors.Gold : primaryCol, size: Math.Min(isMulti ? 26 : 42, (isMulti ? 13 : 19) + tier * (isMulti ? 2.4 : 4.2)), tier: Math.Min(4, tier));
    }

    public void TriggerPreviewVfx(int tier)
    {
        // Preview 1=4 orbs, 2=6 orbs, 3=8 orbs+2C, 4=12 orbs+4C Supernova!
        int count = tier switch { 1 => 4, 2 => 6, 3 => 8, _ => 12 };
        int chain = tier switch { 1 => 1, 2 => 1, 3 => 2, _ => 4 };
        var cells = new List<(int, int, byte)>();
        for (int i = 0; i < count; i++) cells.Add((i % 6, 6 + (i / 6), (byte)(1 + (i % 5))));
        TriggerChainPop(true, new PuyoClearEvent(chain, count, tier >= 3 ? 2 : 0, tier * 3, 0, cells.ToArray()), 6, 12);
    }

    protected override void OnGameFrameTick(double dt)
    {
        _pulseTime += dt * 7.8;
        for (int s = 0; s < MaxSlots; s++)
        {
            _slotSquash[s] = Math.Max(0, _slotSquash[s] - dt * 5.2);
            var slides = _slotHardDropSlides[s];
            for (int i = slides.Count - 1; i >= 0; i--)
            {
                slides[i].ElapsedSec += dt;
                if (slides[i].ElapsedSec >= slides[i].DurationSec) slides.RemoveAt(i);
            }
        }
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        if (PlayerCount >= 3 && SlotSnapshotProvider is not null)
        {
            int count = Math.Clamp(PlayerCount, 3, MaxSlots);
            var snaps = new PuyoSnapshot?[count];
            for (int i = 0; i < count; i++) snaps[i] = SlotSnapshotProvider(i);
            int mCols = snaps[0]?.Width ?? 6;
            int mRows = snaps[0]?.Height ?? 12;
            ComputeMultiSlotRects(w, h, mCols, mRows, count);
            for (int i = 0; i < count; i++)
            {
                if (snaps[i] is not { } s || SlotRects[i].Width <= 1) continue;
                string title = SlotTitleProvider?.Invoke(i) ?? (i == 0 ? LeftTitle : $"AI-{i}");
                string badge = SlotBadgeProvider?.Invoke(i) ?? $"{s.Score:N0}";
                string overlay = SlotOverlayProvider?.Invoke(i) ?? string.Empty;
                DrawSingleBoard(dc, s, SlotRects[i], SlotCellSizes[i], title, badge, i == 0, SlotBorderColors[i], overlay, _slotSquash[i], slotIdx: i);
            }
            return;
        }

        var left = LeftSnapshotProvider?.Invoke();
        var right = RightSnapshotProvider?.Invoke();
        int cols = left?.Width ?? 6;
        int rows = left?.Height ?? 12;

        LeftBoardRect = ComputeDualRect(w, h, cols, rows, true, out LeftCellSize);
        if (ShowOpponent)
            RightBoardRect = ComputeDualRect(w, h, right?.Width ?? cols, right?.Height ?? rows, false, out RightCellSize);

        if (left is not null)
            DrawSingleBoard(dc, left, LeftBoardRect, LeftCellSize, LeftTitle, $"CHAIN {left.MaxChain} | {left.Score:N0}", true, accentColor, LeftStatusOverlay, _slotSquash[0], slotIdx: 0);
        if (ShowOpponent && right is not null)
            DrawSingleBoard(dc, right, RightBoardRect, RightCellSize, RightTitle, string.IsNullOrEmpty(RightBadge) ? $"{right.Score:N0}" : RightBadge, false, accentColor, RightStatusOverlay, _slotSquash[1], slotIdx: 1);
    }

    private void DrawSingleBoard(DrawingContext dc, PuyoSnapshot snap, Rect rect, double cell, string title, string badge,
        bool isLeft, WpfColor accentColor, string statusOverlay, double squash, int slotIdx = 0)
    {
        bool multiSlot = PlayerCount >= 3;
        double shake = multiSlot ? SlotShake[slotIdx] : (isLeft ? LeftShake : RightShake);
        double sx = shake > 0.2 ? (Rng.NextDouble() - 0.5) * shake * 1.45 : 0;
        double sy = shake > 0.2 ? (Rng.NextDouble() - 0.5) * shake * 1.45 : 0;

        dc.PushTransform(new TranslateTransform(sx, sy));
        DrawBoardFrame(dc, rect, title, badge, isLeft, accentColor, multiSlot ? slotIdx : -1);

        var gridPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(36, 255, 255, 255)), 1.0);
        for (int x = 1; x < snap.Width; x++)
            dc.DrawLine(gridPen, new WpfPoint(rect.Left + x * cell, rect.Top), new WpfPoint(rect.Left + x * cell, rect.Bottom));
        for (int y = 1; y < snap.Height; y++)
            dc.DrawLine(gridPen, new WpfPoint(rect.Left, rect.Top + y * cell), new WpfPoint(rect.Right, rect.Top + y * cell));

        // Subtle KO death cell indicator (col 2, row 0) — pulses crimson only when stacked near top!
        int deathX = Math.Min(2, snap.Width - 1);
        bool nearTop = false;
        int topOccupied = 0;
        for (int yy = 0; yy <= Math.Min(3, snap.Height - 1); yy++)
        {
            if (snap.VisibleCells[yy * snap.Width + deathX] != 0) nearTop = true;
            for (int xx = 0; xx < snap.Width; xx++)
                if (snap.VisibleCells[yy * snap.Width + xx] != 0) topOccupied++;
        }
        if (isLeft && !snap.IsGameOver)
            UpdateDangerState(nearTop ? 0.90 : Math.Clamp(topOccupied / 8.0, 0, 0.75));

        double dx = rect.Left + (deathX + 0.5) * cell, dy = rect.Top + 0.5 * cell;
        double xr = cell * 0.18;
        if (nearTop)
        {
            double wp = 0.55 + 0.45 * Math.Abs(Math.Sin(_pulseTime * 2.1));
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb((byte)(wp * 95), 255, 52, 92)), null, new WpfPoint(dx, dy), cell * 0.44, cell * 0.44);
            var xPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(150 + wp * 105), 255, 75, 110)), 2.4);
            dc.DrawLine(xPen, new WpfPoint(dx - xr, dy - xr), new WpfPoint(dx + xr, dy + xr));
            dc.DrawLine(xPen, new WpfPoint(dx + xr, dy - xr), new WpfPoint(dx - xr, dy + xr));
        }
        else
        {
            var xPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(62, 255, 105, 135)), 1.3);
            dc.DrawLine(xPen, new WpfPoint(dx - xr, dy - xr), new WpfPoint(dx + xr, dy + xr));
            dc.DrawLine(xPen, new WpfPoint(dx + xr, dy - xr), new WpfPoint(dx - xr, dy + xr));
        }

        if (snap.PendingGarbage > 0)
            DrawGarbageTray(dc, rect, cell, snap.PendingGarbage);

        DrawFusionBridges(dc, snap, rect, cell);

        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        double cascadeLag = 1.0 - PuyoEngine.ComputeCascadeProgress(snap, nowTs);
        var hdSlides = _slotHardDropSlides[Math.Clamp(slotIdx, 0, MaxSlots - 1)];
        var boardClip = new RectangleGeometry(new Rect(rect.Left - 8, rect.Top, rect.Width + 16, rect.Height + 8));
        boardClip.Freeze();
        dc.PushClip(boardClip);

        double scaleBounce = squash > 0 ? Math.Sin(squash * Math.PI) * 0.16 : 0;
        var flashingCenters = new List<(WpfPoint Pt, byte Color)>();
        for (int y = 0; y < snap.Height; y++)
        {
            for (int x = 0; x < snap.Width; x++)
            {
                int idx = y * snap.Width + x;
                byte cid = snap.VisibleCells[idx];
                if (cid == 0) continue;
                bool hiddenForSlide = false;
                for (int si = 0; si < hdSlides.Count; si++)
                {
                    var hs = hdSlides[si];
                    if ((hs.PivotX == x && hs.PivotToY == y) || (hs.SubX == x && hs.SubToY == y)) { hiddenForSlide = true; break; }
                }
                if (hiddenForSlide) continue;
                bool isFalling = snap.FallingVisibleMask is not null && idx < snap.FallingVisibleMask.Length && snap.FallingVisibleMask[idx];
                double drawY = isFalling ? (y - cascadeLag) : y;
                bool flashing = snap.FlashingVisibleMask is not null && idx < snap.FlashingVisibleMask.Length && snap.FlashingVisibleMask[idx];
                DrawPuyoOrb(dc, rect, cell, x, drawY, cid, flashing, y >= snap.Height - 2 ? scaleBounce : 0);
                if (flashing) flashingCenters.Add((new WpfPoint(rect.Left + (x + 0.5) * cell, rect.Top + (drawY + 0.5) * cell), cid));
            }
        }

        // Smooth cubic ease-out Hard Drop slide orbs with translucent vertical streaks
        for (int si = 0; si < hdSlides.Count; si++)
        {
            var hs = hdSlides[si];
            double u = Math.Clamp(hs.ElapsedSec / hs.DurationSec, 0, 1);
            double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
            double yOff = -hs.DropRows * (1.0 - ease);
            DrawPuyoHardDropOrb(dc, rect, cell, hs.PivotX, hs.PivotToY, yOff, hs.DropRows, u, (byte)hs.PivotColor);
            DrawPuyoHardDropOrb(dc, rect, cell, hs.SubX, hs.SubToY, yOff, hs.DropRows, u, (byte)hs.SubColor);
        }
        dc.Pop();
        for (int i = 0; i + 1 < flashingCenters.Count; i++)
        {
            var (p1, c1) = flashingCenters[i];
            var (p2, _) = flashingCenters[i + 1];
            if (Math.Abs(p1.X - p2.X) <= cell * 1.4 && Math.Abs(p1.Y - p2.Y) <= cell * 1.4)
            {
                var lc = Palette.GetValueOrDefault(c1, Palette[(byte)PuyoColor.Blue]).Light;
                dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb(230, lc.R, lc.G, lc.B)), 4.2), p1, p2);
                dc.DrawLine(new WpfPen(new SolidColorBrush(Colors.White), 1.8), p1, p2);
            }
        }

        // Exact landing-spot AI HINT with luminous translucent neon spheres
        if (isLeft && ShowAiHint && AiHintPlan is { } hint && snap.Active is { } curAct && !snap.IsGameOver)
        {
            var (sdx, _) = PuyoEngine.GetSubOffset(hint.TargetRotation);
            int pX = hint.TargetX;
            int sX = pX + sdx;
            int gpY = Math.Clamp(hint.GhostPivotVisY, 0, snap.Height - 1);
            int gsY = Math.Clamp(hint.GhostSubVisY, 0, snap.Height - 1);
            double colLeft = rect.Left + Math.Min(pX, sX) * cell;
            double colW = (pX == sX ? 1 : 2) * cell;

            var trackGrad = new LinearGradientBrush(
                WpfColor.FromArgb(0, 255, 232, 48),
                WpfColor.FromArgb(52, 255, 232, 48),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRectangle(trackGrad, null, new Rect(colLeft + 1, rect.Top, colW - 2, (Math.Max(gpY, gsY) + 1) * cell));

            DrawBrightNeonGhostOrb(dc, rect, cell, pX, gpY, (byte)curAct.PivotColor, isHintGold: true);
            DrawBrightNeonGhostOrb(dc, rect, cell, sX, gsY, (byte)curAct.SubColor, isHintGold: true);

            int rotDiff = ((hint.TargetRotation - curAct.Rotation) % 4 + 4) % 4;
            string rotTxt = rotDiff == 0 ? "" : (rotDiff == 3 ? "↺ " : $"↻×{rotDiff} ");
            string chainTxt = hint.ExpectedChain >= 2 ? $"⚡{hint.ExpectedChain}C!" : hint.ExpectedPopped >= 4 ? $"POP×{hint.ExpectedPopped}" : "AI 最佳";
            DrawHintPillBadge(dc, colLeft + colW * 0.5, Math.Max(rect.Top + 14, rect.Top + Math.Min(gpY, gsY) * cell - 14), $"{rotTxt}{chainTxt}",
                hint.ExpectedChain >= 1 ? WpfColor.FromArgb(235, 130, 56, 12) : WpfColor.FromArgb(225, 22, 34, 62),
                hint.ExpectedChain >= 1 ? Colors.Gold : WpfColor.FromRgb(255, 232, 48));
        }

        // Active falling pair + LUMINOUS TRANSLUCENT NEON GHOSTS!
        if (snap.Active is { } pair && !snap.IsGameOver)
        {
            var (sdx, sdy) = PuyoEngine.GetSubOffset(pair.Rotation);
            if (pair.GhostPivotY >= 0 && pair.GhostPivotY < snap.Height)
                DrawBrightNeonGhostOrb(dc, rect, cell, pair.PivotX, pair.GhostPivotY, (byte)pair.PivotColor, isHintGold: false);
            if (pair.GhostSubY >= 0 && pair.GhostSubY < snap.Height)
                DrawBrightNeonGhostOrb(dc, rect, cell, pair.PivotX + sdx, pair.GhostSubY, (byte)pair.SubColor, isHintGold: false);

            double fallOffset = PuyoEngine.ComputeActiveFallOffset(snap, System.Diagnostics.Stopwatch.GetTimestamp());
            var clipGeo = new RectangleGeometry(new Rect(rect.Left - 8, rect.Top, rect.Width + 16, rect.Height + 8));
            clipGeo.Freeze();
            dc.PushClip(clipGeo);
            if (pair.PivotY + fallOffset > -1.0)
                DrawPuyoOrb(dc, rect, cell, pair.PivotX, pair.PivotY + fallOffset, (byte)pair.PivotColor, false, 0);
            if (pair.PivotY + fallOffset + sdy > -1.0)
                DrawPuyoOrb(dc, rect, cell, pair.PivotX + sdx, pair.PivotY + fallOffset + sdy, (byte)pair.SubColor, false, 0);
            dc.Pop();
        }

        // Player-only NEXT 1-3 neon glass card on LEFT outer edge (hidden in 3-4P Focus mode so it never overlaps AI-1)
        if (isLeft && snap.NextQueue.Length > 0 && (PlayerCount <= 2 || LayoutRatio == GameLayoutRatio.Equal))
        {
            double availLeft = rect.Left - 22;
            if (availLeft >= 60)
            {
                double cardW = Math.Clamp(Math.Min(availLeft, cell * 2.35), 76, 134);
                double cardX = rect.Left - cardW - 16;
                int count = Math.Min(3, snap.NextQueue.Length);
                double slotH0 = Math.Clamp(cardW * 0.96, 74, 122);
                double slotHN = Math.Clamp(cardW * 0.78, 60, 98);
                double totalSlotsH = slotH0 + Math.Max(0, count - 1) * slotHN;
                double cardH = 30 + totalSlotsH + 10;
                double scale = cardH > rect.Height ? Math.Max(0.58, (rect.Height - 36) / totalSlotsH) : 1.0;
                slotH0 *= scale;
                slotHN *= scale;
                cardH = Math.Min(rect.Height, 30 + slotH0 + Math.Max(0, count - 1) * slotHN + 10);

                var cardRect = new Rect(cardX, rect.Top, cardW, cardH);
                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(215, 8, 12, 28)),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(210, accentColor.R, accentColor.G, accentColor.B)), 1.8), cardRect, 10, 10);
                var nLbl = CreateText("NEXT", 12.5, new SolidColorBrush(WpfColor.FromArgb(245, 232, 245, 255)), HudTypeface);
                dc.DrawText(nLbl, new WpfPoint(cardRect.Left + (cardRect.Width - nLbl.Width) * 0.5, cardRect.Top + 6));

                double slotTop = cardRect.Top + 28;
                for (int i = 0; i < count; i++)
                {
                    var np = snap.NextQueue[i];
                    double curH = i == 0 ? slotH0 : slotHN;
                    double orbSz = Math.Min(cardW * (i == 0 ? 0.52 : 0.41), curH * 0.47);
                    double cx = cardRect.Left + cardRect.Width * 0.5;
                    double orbY = slotTop + (curH - orbSz * 1.86) * 0.5 + orbSz * 0.5;

                    if (i == 0)
                    {
                        var hiRect = new Rect(cardRect.Left + 8, slotTop + 2, cardRect.Width - 16, curH - 6);
                        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(40, accentColor.R, accentColor.G, accentColor.B)),
                            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(95, accentColor.R, accentColor.G, accentColor.B)), 1.0), hiRect, 8, 8);
                    }
                    if (i > 0) dc.PushOpacity(0.88);
                    DrawPuyoOrbAtPixel(dc, cx, orbY, orbSz, (byte)np.SubColor, false, 0);
                    DrawPuyoOrbAtPixel(dc, cx, orbY + orbSz * 0.88, orbSz, (byte)np.PivotColor, false, 0);
                    if (i > 0) dc.Pop();
                    slotTop += curH;
                }
            }
        }

        if (!string.IsNullOrEmpty(statusOverlay))
            DrawStatusOverlay(dc, rect, statusOverlay, accentColor);

        dc.Pop();
    }

    /// <summary>Draws the exact same Puyo sprite semi-transparently with a soft radiant neon glow halo.</summary>
    private static void DrawBrightNeonGhostOrb(DrawingContext dc, Rect rect, double cell, int x, int y, byte cid, bool isHintGold)
    {
        if (!Sprites.TryGetValue(cid, out var bmp)) return;
        var pal = Palette.GetValueOrDefault(cid, Palette[(byte)PuyoColor.Blue]);
        double cx = rect.Left + (x + 0.5) * cell;
        double cy = rect.Top + (y + 0.5) * cell;
        double sz = cell * 1.08;
        var haloCol = isHintGold ? WpfColor.FromRgb(255, 232, 48) : pal.Neon;

        // 1. Soft multi-layer neon glow halo underneath
        var haloRad = new RadialGradientBrush
        {
            GradientOrigin = new WpfPoint(0.5, 0.5),
            Center = new WpfPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        haloRad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(125, haloCol.R, haloCol.G, haloCol.B), 0.0));
        haloRad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(62, haloCol.R, haloCol.G, haloCol.B), 0.62));
        haloRad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, haloCol.R, haloCol.G, haloCol.B), 1.0));
        dc.DrawEllipse(haloRad, null, new WpfPoint(cx, cy), cell * 0.62, cell * 0.62);

        // 2. Exact same Puyo sprite (including eyes & glossy highlight!) at clean semi-transparency
        dc.PushOpacity(isHintGold ? 0.66 : 0.54);
        dc.DrawImage(bmp, new Rect(cx - sz * 0.5, cy - sz * 0.5, sz, sz));
        dc.Pop();

        // 3. Subtle crisp neon rim (dashed gold for AI Hint, soft bright edge for landing Ghost)
        if (isHintGold)
        {
            var hintPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(235, 255, 232, 48)), 2.1) { DashStyle = DashStyles.Dash };
            dc.DrawEllipse(null, hintPen, new WpfPoint(cx, cy), cell * 0.44, cell * 0.43);
        }
        else
        {
            dc.DrawEllipse(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(170, pal.Light.R, pal.Light.G, pal.Light.B)), 1.5),
                new WpfPoint(cx, cy), cell * 0.41, cell * 0.39);
        }
    }

    private void DrawFusionBridges(DrawingContext dc, PuyoSnapshot snap, Rect rect, double cell)
    {
        for (int y = 0; y < snap.Height; y++)
        {
            for (int x = 0; x < snap.Width; x++)
            {
                byte cid = snap.VisibleCells[y * snap.Width + x];
                if (cid == 0 || cid == (byte)PuyoColor.Garbage) continue;
                if (snap.FallingVisibleMask is not null && snap.FallingVisibleMask[y * snap.Width + x]) continue;
                var pal = Palette.GetValueOrDefault(cid, Palette[(byte)PuyoColor.Blue]);
                var bBrush = new SolidColorBrush(WpfColor.FromArgb(222, pal.Base.R, pal.Base.G, pal.Base.B));
                var hiBrush = new SolidColorBrush(WpfColor.FromArgb(125, 255, 255, 255));

                if (x + 1 < snap.Width && snap.VisibleCells[y * snap.Width + x + 1] == cid
                    && (snap.FallingVisibleMask is null || !snap.FallingVisibleMask[y * snap.Width + x + 1]))
                {
                    dc.DrawRoundedRectangle(bBrush, null, new Rect(rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.24) * cell, cell, cell * 0.52), 4, 4);
                    dc.DrawRoundedRectangle(hiBrush, null, new Rect(rect.Left + (x + 0.58) * cell, rect.Top + (y + 0.29) * cell, cell * 0.84, cell * 0.12), 2, 2);
                }
                if (y + 1 < snap.Height && snap.VisibleCells[(y + 1) * snap.Width + x] == cid
                    && (snap.FallingVisibleMask is null || !snap.FallingVisibleMask[(y + 1) * snap.Width + x]))
                {
                    dc.DrawRoundedRectangle(bBrush, null, new Rect(rect.Left + (x + 0.24) * cell, rect.Top + (y + 0.5) * cell, cell * 0.52, cell), 4, 4);
                    dc.DrawRoundedRectangle(hiBrush, null, new Rect(rect.Left + (x + 0.30) * cell, rect.Top + (y + 0.58) * cell, cell * 0.12, cell * 0.84), 2, 2);
                }
            }
        }
    }

    private void DrawPuyoHardDropOrb(DrawingContext dc, Rect rect, double cell, int x, int toY, double yOff, double dropRows, double u, byte cid)
    {
        var pal = Palette.GetValueOrDefault(cid, Palette[(byte)PuyoColor.Blue]);
        byte streakA = (byte)((1.0 - u) * 95);
        if (streakA > 4)
        {
            var br = new LinearGradientBrush(
                WpfColor.FromArgb(0, pal.Neon.R, pal.Neon.G, pal.Neon.B),
                WpfColor.FromArgb(streakA, pal.Light.R, pal.Light.G, pal.Light.B),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            double topY = rect.Top + Math.Max(0, toY - dropRows) * cell;
            double botY = rect.Top + (toY + yOff + 0.85) * cell;
            if (botY > topY)
                dc.DrawRectangle(br, null, new Rect(rect.Left + x * cell + cell * 0.16, topY, cell * 0.68, botY - topY));
        }
        if (toY + yOff > -1.0)
            DrawPuyoOrb(dc, rect, cell, x, toY + yOff, cid, false, 0);
    }

    private void DrawPuyoOrb(DrawingContext dc, Rect rect, double cell, int x, double y, byte cid, bool flashing, double squash)
        => DrawPuyoOrbAtPixel(dc, rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell, cell, cid, flashing, squash);

    private void DrawPuyoOrbAtPixel(DrawingContext dc, double cx, double cy, double cell, byte cid, bool flashing, double squash)
    {
        if (!Sprites.TryGetValue(cid, out var bmp)) return;
        // Organic soft-jelly breathing squash & stretch + pre-pop swell & tremble!
        double jelly = Math.Sin(_pulseTime * 0.65 + (cx + cy) * 0.035) * 0.024;
        double jitterX = flashing ? Math.Sin(_pulseTime * 11.5 + cx) * cell * 0.055 : 0;
        double jitterY = flashing ? Math.Cos(_pulseTime * 13.0 + cy) * cell * 0.045 : 0;
        double swell = flashing ? (0.18 + 0.16 * Math.Abs(Math.Sin(_pulseTime * 3.8))) : 0;
        double sw = cell * 1.12 * (1.0 + squash + jelly + swell);
        double sh = cell * 1.12 * (1.0 - squash * 0.65 - jelly + swell);
        dc.DrawImage(bmp, new Rect(cx + jitterX - sw * 0.5, cy + jitterY - sh * 0.5, sw, sh));
        if (flashing)
        {
            var pal = Palette.GetValueOrDefault(cid, Palette[(byte)PuyoColor.Blue]);
            byte a = (byte)(155 + 100 * Math.Abs(Math.Sin(_pulseTime * 4.2)));
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)),
                new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, pal.Neon.R, pal.Neon.G, pal.Neon.B)), 2.4),
                new WpfPoint(cx + jitterX, cy + jitterY), sw * 0.42, sh * 0.42);
        }
    }

    private static void DrawGarbageTray(DrawingContext dc, Rect rect, double cell, int pending)
    {
        int big = pending / 6;
        int small = pending % 6;
        double x = rect.Left + rect.Width * 0.5 - ((big + small) * 14) * 0.5;
        double y = rect.Top - 22;
        var brush = new SolidColorBrush(WpfColor.FromRgb(255, 88, 120));
        for (int i = 0; i < Math.Min(big, 8); i++)
        {
            dc.DrawEllipse(brush, new WpfPen(System.Windows.Media.Brushes.White, 1.0), new WpfPoint(x, y), 6.2, 6.2);
            x += 15;
        }
        for (int i = 0; i < Math.Min(small, 6); i++)
        {
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromRgb(210, 220, 245)), null, new WpfPoint(x, y), 3.8, 3.8);
            x += 11;
        }
    }
}
