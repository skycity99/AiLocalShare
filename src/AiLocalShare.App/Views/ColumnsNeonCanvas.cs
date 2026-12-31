using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Games;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace AiLocalShare.App.Views;

/// <summary>
/// Radiant neon Columns stage supporting variable board sizes/shapes & multi-shape pieces.
/// Features ultra-bright translucent polygon-shaped Neon Ghosts (zero muddy navy/grey),
/// distinct multi-clear / multi-axis VFX tiers (3 single / 4-5 long cut / 2-axis Cross / 3+ Storm / Magic Prism),
/// 5-species cool particle choreography, Magic Gem implosion + forked lightning, and exact landing AI Hints.
/// </summary>
public sealed class ColumnsNeonCanvas : NeonStageBase
{
    private static readonly Dictionary<byte, (WpfColor Base, WpfColor Light, WpfColor Deep, WpfColor Glow)> Palette = new()
    {
        [(byte)ColumnsGem.Ruby] = (WpfColor.FromRgb(255, 58, 128), WpfColor.FromRgb(255, 212, 232), WpfColor.FromRgb(204, 18, 88), WpfColor.FromRgb(255, 72, 152)),
        [(byte)ColumnsGem.Sapphire] = (WpfColor.FromRgb(46, 172, 255), WpfColor.FromRgb(208, 245, 255), WpfColor.FromRgb(18, 92, 224), WpfColor.FromRgb(72, 204, 255)),
        [(byte)ColumnsGem.Emerald] = (WpfColor.FromRgb(42, 248, 148), WpfColor.FromRgb(215, 255, 236), WpfColor.FromRgb(14, 170, 102), WpfColor.FromRgb(64, 255, 172)),
        [(byte)ColumnsGem.Topaz] = (WpfColor.FromRgb(255, 218, 38), WpfColor.FromRgb(255, 252, 202), WpfColor.FromRgb(226, 134, 8), WpfColor.FromRgb(255, 234, 64)),
        [(byte)ColumnsGem.Amethyst] = (WpfColor.FromRgb(218, 88, 255), WpfColor.FromRgb(252, 215, 255), WpfColor.FromRgb(142, 32, 222), WpfColor.FromRgb(234, 112, 255)),
        [(byte)ColumnsGem.Aqua] = (WpfColor.FromRgb(24, 242, 255), WpfColor.FromRgb(216, 255, 255), WpfColor.FromRgb(0, 156, 208), WpfColor.FromRgb(64, 248, 255)),
        [(byte)ColumnsGem.Stone] = (WpfColor.FromRgb(138, 148, 174), WpfColor.FromRgb(204, 212, 230), WpfColor.FromRgb(62, 68, 88), WpfColor.FromRgb(118, 128, 158))
    };

    private sealed class HardDropSlideAnim
    {
        public (int X, int ToY, byte Gem)[] Cells = [];
        public double DropRows, ElapsedSec, DurationSec;
    }

    private static readonly Dictionary<byte, BitmapSource> Sprites = [];
    private double _pulseTime;
    private double _leftCycleFlash;
    private readonly List<HardDropSlideAnim>[] _slotHardDropSlides = [new(4), new(4), new(4), new(4)];

    public Func<ColumnsSnapshot?>? LeftSnapshotProvider { get; set; }
    public Func<ColumnsSnapshot?>? RightSnapshotProvider { get; set; }
    public Func<int, ColumnsSnapshot?>? SlotSnapshotProvider { get; set; }
    public ColumnsMovePlan? AiHintPlan { get; set; }

    public ColumnsNeonCanvas()
    {
        EnsureSprites();
    }

    private static void EnsureSprites()
    {
        if (Sprites.Count > 0) return;
        const int sz = 96;
        const double c = sz * 0.5;
        const double r = 34.5;

        foreach (var (id, col) in Palette)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                bool isStone = id == (byte)ColumnsGem.Stone;

                // 1. Soft feathered radial glow aura (ZERO hard flat circle!)
                if (!isStone)
                {
                    var aura = new RadialGradientBrush
                    {
                        GradientOrigin = new WpfPoint(0.5, 0.5),
                        Center = new WpfPoint(0.5, 0.5),
                        RadiusX = 0.5,
                        RadiusY = 0.5
                    };
                    aura.GradientStops.Add(new GradientStop(WpfColor.FromArgb(128, col.Glow.R, col.Glow.G, col.Glow.B), 0.0));
                    aura.GradientStops.Add(new GradientStop(WpfColor.FromArgb(62, col.Glow.R, col.Glow.G, col.Glow.B), 0.52));
                    aura.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, col.Glow.R, col.Glow.G, col.Glow.B), 1.0));
                    dc.DrawEllipse(aura, null, new WpfPoint(c, c), 45, 45);
                }

                // 2. Main juicy jewel silhouette with rich radial luster gradient
                var body = BuildGemGeometry(id, c, r);
                if (isStone)
                {
                    var stGrad = new LinearGradientBrush(col.Light, col.Deep, new WpfPoint(0, 0), new WpfPoint(1, 1));
                    stGrad.GradientStops.Add(new GradientStop(col.Base, 0.45));
                    dc.DrawGeometry(stGrad, new WpfPen(new SolidColorBrush(col.Light), 2.4), body);
                    var crack = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(205, 30, 34, 46)), 3.0);
                    dc.DrawLine(crack, new WpfPoint(c - 16, c - 14), new WpfPoint(c + 3, c + 2));
                    dc.DrawLine(crack, new WpfPoint(c + 3, c + 2), new WpfPoint(c + 18, c - 10));
                    dc.DrawLine(crack, new WpfPoint(c + 3, c + 2), new WpfPoint(c - 7, c + 21));
                    dc.DrawLine(new WpfPen(new SolidColorBrush(WpfColor.FromArgb(100, 255, 255, 255)), 1.6),
                        new WpfPoint(c - 22, c - 26), new WpfPoint(c + 20, c - 26));
                }
                else
                {
                    var bodyGrad = new RadialGradientBrush
                    {
                        GradientOrigin = new WpfPoint(0.36, 0.28),
                        Center = new WpfPoint(0.48, 0.48),
                        RadiusX = 0.68,
                        RadiusY = 0.68
                    };
                    bodyGrad.GradientStops.Add(new GradientStop(Colors.White, 0.0));
                    bodyGrad.GradientStops.Add(new GradientStop(col.Light, 0.24));
                    bodyGrad.GradientStops.Add(new GradientStop(col.Base, 0.66));
                    bodyGrad.GradientStops.Add(new GradientStop(col.Deep, 1.0));
                    dc.DrawGeometry(bodyGrad, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(245, col.Light.R, col.Light.G, col.Light.B)), 2.5), body);

                    // 3. Multi-faceted crystal pavilion slices (gives true Bejeweled depth!)
                    dc.PushClip(body);
                    DrawCrystalFacets(dc, c, r, col.Light, col.Deep);

                    // Glossy jelly-glass curved highlight arc at upper-left
                    var sheenGrad = new LinearGradientBrush(
                        WpfColor.FromArgb(225, 255, 255, 255),
                        WpfColor.FromArgb(0, 255, 255, 255),
                        new WpfPoint(0, 0), new WpfPoint(0, 1));
                    dc.DrawEllipse(sheenGrad, null, new WpfPoint(c - 9, c - 14), 17, 10.5);

                    // Warm bounce-light crescent along bottom rim (makes gem look translucent & glowing!)
                    var bounceGrad = new LinearGradientBrush(
                        WpfColor.FromArgb(0, col.Light.R, col.Light.G, col.Light.B),
                        WpfColor.FromArgb(145, 255, 255, 255),
                        new WpfPoint(0, 0), new WpfPoint(0, 1));
                    dc.DrawEllipse(bounceGrad, null, new WpfPoint(c + 4, c + 21), 22, 10);
                    dc.Pop();

                    // 4. Inner gleaming crystal table facet + cute specular star sparkle
                    var innerTable = BuildGemGeometry(id, c, r * 0.50);
                    dc.DrawGeometry(new SolidColorBrush(WpfColor.FromArgb(52, 255, 255, 255)),
                        new WpfPen(new SolidColorBrush(WpfColor.FromArgb(165, 255, 255, 255)), 1.6), innerTable);

                    DrawTinySparkle(dc, c - 11, c - 13, 8.5, Colors.White);
                    DrawTinySparkle(dc, c + 12, c - 8, 5.2, col.Light);
                    dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(230, 255, 255, 255)), null, new WpfPoint(c - 17, c - 4), 2.6, 2.6);
                }
            }
            var bmp = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            Sprites[id] = bmp;
        }
    }

    private static void DrawCrystalFacets(DrawingContext dc, double c, double r, WpfColor light, WpfColor deep)
    {
        const int slices = 8;
        for (int i = 0; i < slices; i++)
        {
            double a0 = -Math.PI / 2 + i * (Math.PI * 2 / slices);
            double a1 = a0 + (Math.PI * 2 / slices);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new WpfPoint(c, c), true, true);
                ctx.LineTo(new WpfPoint(c + Math.Cos(a0) * r * 1.25, c + Math.Sin(a0) * r * 1.25), true, false);
                ctx.LineTo(new WpfPoint(c + Math.Cos(a1) * r * 1.25, c + Math.Sin(a1) * r * 1.25), true, false);
            }
            var brush = (i % 2 == 0)
                ? new SolidColorBrush(WpfColor.FromArgb(i < 4 ? (byte)64 : (byte)28, light.R, light.G, light.B))
                : new SolidColorBrush(WpfColor.FromArgb(i >= 4 ? (byte)68 : (byte)22, deep.R, deep.G, deep.B));
            dc.DrawGeometry(brush, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(46, 255, 255, 255)), 1.0), geo);
        }
    }

    private static void DrawTinySparkle(DrawingContext dc, double cx, double cy, double rad, WpfColor col)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new WpfPoint(cx, cy - rad), true, true);
            ctx.LineTo(new WpfPoint(cx + rad * 0.24, cy - rad * 0.24), true, false);
            ctx.LineTo(new WpfPoint(cx + rad, cy), true, false);
            ctx.LineTo(new WpfPoint(cx + rad * 0.24, cy + rad * 0.24), true, false);
            ctx.LineTo(new WpfPoint(cx, cy + rad), true, false);
            ctx.LineTo(new WpfPoint(cx - rad * 0.24, cy + rad * 0.24), true, false);
            ctx.LineTo(new WpfPoint(cx - rad, cy), true, false);
            ctx.LineTo(new WpfPoint(cx - rad * 0.24, cy - rad * 0.24), true, false);
        }
        dc.DrawGeometry(new SolidColorBrush(col), null, geo);
    }

    private static Geometry BuildGemGeometry(byte id, double c, double r)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        switch ((ColumnsGem)id)
        {
            case ColumnsGem.Ruby: // Cute plump Crystal Heart!
                ctx.BeginFigure(new WpfPoint(c, c + r * 0.94), true, true);
                ctx.BezierTo(new WpfPoint(c - r * 1.18, c + r * 0.26), new WpfPoint(c - r * 1.08, c - r * 0.92), new WpfPoint(c, c - r * 0.36), true, false);
                ctx.BezierTo(new WpfPoint(c + r * 1.08, c - r * 0.92), new WpfPoint(c + r * 1.18, c + r * 0.26), new WpfPoint(c, c + r * 0.94), true, false);
                break;
            case ColumnsGem.Sapphire: // Brilliant Cushion Diamond!
                ctx.BeginFigure(new WpfPoint(c, c - r * 1.00), true, true);
                ctx.BezierTo(new WpfPoint(c + r * 0.38, c - r * 0.62), new WpfPoint(c + r * 0.68, c - r * 0.32), new WpfPoint(c + r * 0.98, c), true, false);
                ctx.BezierTo(new WpfPoint(c + r * 0.68, c + r * 0.32), new WpfPoint(c + r * 0.38, c + r * 0.62), new WpfPoint(c, c + r * 1.00), true, false);
                ctx.BezierTo(new WpfPoint(c - r * 0.38, c + r * 0.62), new WpfPoint(c - r * 0.68, c + r * 0.32), new WpfPoint(c - r * 0.98, c), true, false);
                ctx.BezierTo(new WpfPoint(c - r * 0.68, c - r * 0.32), new WpfPoint(c - r * 0.38, c - r * 0.62), new WpfPoint(c, c - r * 1.00), true, false);
                break;
            case ColumnsGem.Emerald: // Rounded Cushion Emerald Cut!
                ctx.BeginFigure(new WpfPoint(c - r * 0.50, c - r * 0.88), true, true);
                ctx.LineTo(new WpfPoint(c + r * 0.50, c - r * 0.88), true, false);
                ctx.QuadraticBezierTo(new WpfPoint(c + r * 0.88, c - r * 0.88), new WpfPoint(c + r * 0.88, c - r * 0.50), true, false);
                ctx.LineTo(new WpfPoint(c + r * 0.88, c + r * 0.50), true, false);
                ctx.QuadraticBezierTo(new WpfPoint(c + r * 0.88, c + r * 0.88), new WpfPoint(c + r * 0.50, c + r * 0.88), true, false);
                ctx.LineTo(new WpfPoint(c - r * 0.50, c + r * 0.88), true, false);
                ctx.QuadraticBezierTo(new WpfPoint(c - r * 0.88, c + r * 0.88), new WpfPoint(c - r * 0.88, c + r * 0.50), true, false);
                ctx.LineTo(new WpfPoint(c - r * 0.88, c - r * 0.50), true, false);
                ctx.QuadraticBezierTo(new WpfPoint(c - r * 0.88, c - r * 0.88), new WpfPoint(c - r * 0.50, c - r * 0.88), true, false);
                break;
            case ColumnsGem.Topaz: // Cute Plump Sunburst Hexagon (honey amber jewel!)
                DrawRoundedRegularPoly(ctx, c, r * 0.98, 6, -Math.PI / 2, 0.22);
                break;
            case ColumnsGem.Amethyst: // Cute Plump 5-Point Star Jewel!
                for (int i = 0; i < 10; i++)
                {
                    double ang = -Math.PI / 2 + i * Math.PI / 5;
                    double rad = i % 2 == 0 ? r * 1.05 : r * 0.62;
                    var pt = new WpfPoint(c + Math.Cos(ang) * rad, c + Math.Sin(ang) * rad);
                    if (i == 0) ctx.BeginFigure(pt, true, true);
                    else ctx.LineTo(pt, true, false);
                }
                break;
            case ColumnsGem.Aqua: // Glossy Crystal Raindrop!
                ctx.BeginFigure(new WpfPoint(c, c - r * 1.00), true, true);
                ctx.BezierTo(new WpfPoint(c + r * 0.82, c - r * 0.14), new WpfPoint(c + r * 0.98, c + r * 0.62), new WpfPoint(c, c + r * 0.96), true, false);
                ctx.BezierTo(new WpfPoint(c - r * 0.98, c + r * 0.62), new WpfPoint(c - r * 0.82, c - r * 0.14), new WpfPoint(c, c - r * 1.00), true, false);
                break;
            default: // Chiseled Stone Block
                ctx.BeginFigure(new WpfPoint(c - r * 0.90, c - r * 0.86), true, true);
                ctx.LineTo(new WpfPoint(c + r * 0.90, c - r * 0.86), true, false);
                ctx.LineTo(new WpfPoint(c + r * 0.90, c + r * 0.86), true, false);
                ctx.LineTo(new WpfPoint(c - r * 0.90, c + r * 0.86), true, false);
                break;
        }
        geo.Freeze();
        return geo;
    }

    private static void DrawRoundedRegularPoly(StreamGeometryContext ctx, double c, double r, int sides, double startAngle, double roundness)
    {
        var pts = new WpfPoint[sides];
        for (int i = 0; i < sides; i++)
        {
            double ang = startAngle + i * (Math.PI * 2 / sides);
            pts[i] = new WpfPoint(c + Math.Cos(ang) * r, c + Math.Sin(ang) * r);
        }
        for (int i = 0; i < sides; i++)
        {
            var prev = pts[(i - 1 + sides) % sides];
            var cur = pts[i];
            var next = pts[(i + 1) % sides];
            var start = new WpfPoint(cur.X + (prev.X - cur.X) * roundness, cur.Y + (prev.Y - cur.Y) * roundness);
            var end = new WpfPoint(cur.X + (next.X - cur.X) * roundness, cur.Y + (next.Y - cur.Y) * roundness);
            if (i == 0) ctx.BeginFigure(start, true, true);
            else ctx.LineTo(start, true, false);
            ctx.QuadraticBezierTo(cur, end, true, false);
        }
    }

    public void TriggerCycleRibbon(bool isLeft)
    {
        if (isLeft) _leftCycleFlash = 1.0;
    }

    public void TriggerMatchClear(bool isLeft, ColumnsClearEvent ev, int boardW, int boardH)
        => TriggerSlotMatchClear(isLeft ? 0 : 1, ev, boardW, boardH);

    public void TriggerSlotMatchClear(int slot, ColumnsClearEvent ev, int boardW, int boardH)
    {
        if (slot < 0 || slot >= MaxSlots) return;
        bool isMulti = PlayerCount >= 3;
        bool isLocal = slot == 0;
        var rect = isMulti ? SlotRects[slot] : (isLocal ? LeftBoardRect : RightBoardRect);
        double cell = isMulti ? SlotCellSizes[slot] : (isLocal ? LeftCellSize : RightCellSize);
        if (rect.Width <= 1 || cell <= 1) return;

        // Distinct tier driven by MatchLines count, ClearedCount, ChainNumber & MagicGem!
        int sizeTier = ev.WasMagicGem ? 5
            : (ev.MatchLines.Length >= 3 || ev.ClearedCount >= 7) ? 4
            : (ev.MatchLines.Length == 2 || ev.ClearedCount >= 5) ? 3
            : ev.ClearedCount >= 4 ? 2 : 1;
        int tier = Math.Clamp(Math.Max(sizeTier, ev.ChainNumber), 1, 5);

        WpfColor primaryCol = isMulti && !isLocal ? SlotBorderColors[slot] : Palette[(byte)ColumnsGem.Aqua].Base;
        WpfColor secondaryCol = HsvToColor((HueTime * 55 + 150) % 360, 0.95, 1.0);

        if (isLocal) BoostFever(0.18 + tier * 0.14);

        if (ev.WasMagicGem)
        {
            if (!ReducedFlashing && (!isMulti || isLocal)) SpotlightDim = Math.Min(0.50, SpotlightDim + 0.36);
            var origin = new WpfPoint(rect.Left + (ev.MagicOrigin.X + 0.5) * cell, rect.Top + (ev.MagicOrigin.Y + 0.5) * cell);
            if (!isMulti || isLocal) SpawnImplosionParticles(origin.X, origin.Y, 22, Colors.Cyan, cell * 3.8);
            Starbursts.Add(new StarburstGlint { Cx = origin.X, Cy = origin.Y, MaxRadius = cell * 3.6, Life = 0, MaxLife = 0.72, Rot = 0, Color = Colors.Cyan, Points = 8 });

            foreach (var (x, y, cid) in ev.VisibleClearedCells)
            {
                var target = new WpfPoint(rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell);
                var col = Palette.GetValueOrDefault(cid, Palette[(byte)ColumnsGem.Aqua]).Base;
                primaryCol = col;
                Lasers.Add(new LaserLineFx { Start = origin, End = target, Life = 0, MaxLife = 0.66, Thickness = isMulti && !isLocal ? 2.8 : 4.4, Color = col, JaggedLightning = true, Seed = Rng.Next(1, 99999) });
                if (!isMulti || isLocal)
                    Lasers.Add(new LaserLineFx { Start = origin, End = target, Life = -0.05, MaxLife = 0.58, Thickness = 2.6, Color = Colors.White, JaggedLightning = true, Seed = Rng.Next(1, 99999) });
                SpawnRadialSparks(target.X, target.Y, isMulti && !isLocal ? 4 : 10, col, 95, 300, kind: 9);
                if (!isMulti || isLocal)
                    Starbursts.Add(new StarburstGlint { Cx = target.X, Cy = target.Y, MaxRadius = cell * 1.4, Life = 0, MaxLife = 0.48, Rot = Rng.NextDouble() * Math.PI, Color = col, Points = 6 });
            }
            if (!isMulti || isLocal)
            {
                SpawnCoolParticleBurst(origin.X, origin.Y, 5, primaryCol, Colors.Magenta, rect.Bottom, includeVortex: true);
                Sweeps.Add(new EnergySweepBand { Rect = new Rect(isMulti ? rect.Left - 10 : 0, origin.Y - cell, isMulti ? rect.Width + 20 : ActualWidth, cell * 2), Life = 0, MaxLife = 0.58, ColorA = Colors.Cyan, ColorB = Colors.Magenta, Vertical = false });
            }
            TriggerSlotBanner(slot, "MAGIC PRISM!!", Colors.Cyan, isMulti ? 20 : 38, 4);
        }
        else
        {
            foreach (var ln in ev.MatchLines)
            {
                var p1 = new WpfPoint(rect.Left + (ln.X1 + 0.5) * cell, rect.Top + (ln.Y1 + 0.5) * cell);
                var p2 = new WpfPoint(rect.Left + (ln.X2 + 0.5) * cell, rect.Top + (ln.Y2 + 0.5) * cell);
                double vx = p2.X - p1.X, vy = p2.Y - p1.Y;
                double len = Math.Max(1, Math.Sqrt(vx * vx + vy * vy));
                double ext = cell * (isMulti && !isLocal ? 0.5 : (tier >= 4 ? 5.0 : tier >= 2 ? 2.4 : 1.0));
                var col = Palette.GetValueOrDefault(ln.ColorId, Palette[(byte)ColumnsGem.Aqua]).Base;
                primaryCol = col;
                Lasers.Add(new LaserLineFx
                {
                    Start = new WpfPoint(p1.X - vx / len * ext, p1.Y - vy / len * ext),
                    End = new WpfPoint(p2.X + vx / len * ext, p2.Y + vy / len * ext),
                    Life = 0, MaxLife = 0.52 + tier * 0.06, Thickness = (isMulti && !isLocal ? 3.2 : 5.5) + tier * 0.9, Color = col
                });
            }

            double avgX = rect.Left + rect.Width * 0.5, avgY = rect.Top + rect.Height * 0.5;
            if (ev.VisibleClearedCells.Length > 0)
            {
                avgX = rect.Left + ev.VisibleClearedCells.Average(c => c.X + 0.5) * cell;
                avgY = rect.Top + ev.VisibleClearedCells.Average(c => c.Y + 0.5) * cell;
                foreach (var (x, y, cid) in ev.VisibleClearedCells)
                {
                    double px = rect.Left + (x + 0.5) * cell;
                    double py = rect.Top + (y + 0.5) * cell;
                    bool isStone = cid == (byte)ColumnsGem.Stone;
                    var col = Palette.GetValueOrDefault(cid, Palette[(byte)ColumnsGem.Aqua]).Base;
                    int sparkCount = isMulti && !isLocal ? (isStone ? 5 : 3 + tier / 2) : (isStone ? 12 : 6 + tier);
                    SpawnRadialSparks(px, py, sparkCount, isStone ? WpfColor.FromRgb(255, 165, 130) : col, 75, 285 + tier * 35, kind: isStone ? 10 : 9);
                    if (!isMulti || isLocal || tier >= 2)
                        Starbursts.Add(new StarburstGlint { Cx = px, Cy = py, MaxRadius = cell * (0.85 + tier * 0.2), Life = 0, MaxLife = 0.44, Rot = Rng.NextDouble() * Math.PI, Color = isStone ? Colors.OrangeRed : col, Points = tier >= 3 ? 8 : 4 });
                }
            }

            if (!isMulti || isLocal || tier >= 3)
                SpawnCoolParticleBurst(avgX, avgY, isMulti && !isLocal ? Math.Max(1, tier - 2) : tier, primaryCol, secondaryCol, rect.Bottom, includeVortex: isLocal && tier >= 2);

            if (tier >= 3 && !ReducedFlashing && (!isMulti || isLocal))
                SpotlightDim = Math.Min(0.38, SpotlightDim + 0.16 + (tier - 3) * 0.08);

            string label = ev.MatchLines.Length >= 3 || ev.ClearedCount >= 7 ? $"PRISM STORM ×{ev.ClearedCount}!"
                : ev.MatchLines.Length == 2 && ev.ChainNumber >= 2 ? $"CROSS ×{ev.ChainNumber} CHAIN!"
                : ev.MatchLines.Length == 2 ? "CROSS PRISM!"
                : ev.ClearedCount >= 4 ? $"LONG CUT ×{ev.ClearedCount}!"
                : ev.ChainNumber >= 2 ? $"{ev.ChainNumber} CHAIN!"
                : $"MATCH ×{ev.ClearedCount}";
            TriggerSlotBanner(slot, label, tier >= 3 ? Colors.Gold : primaryCol, Math.Min(isMulti ? 24 : 38, (isMulti ? 12.5 : 19) + tier * (isMulti ? 2.2 : 3.8)), Math.Min(4, tier));
        }

        if (EnableSweepAndRings && ev.VisibleClearedCells.Length > 0 && (!isMulti || isLocal))
        {
            double cx = rect.Left + ev.VisibleClearedCells.Average(c => c.X + 0.5) * cell;
            double cy = rect.Top + ev.VisibleClearedCells.Average(c => c.Y + 0.5) * cell;
            int rings = Math.Min(4, tier);
            for (int r = 0; r < rings; r++)
            {
                Rings.Add(new ShockwaveRing
                {
                    Cx = cx, Cy = cy,
                    StartRadius = cell * (0.3 + r * 0.3),
                    EndRadius = Math.Max(rect.Width, rect.Height) * (0.62 + r * 0.36),
                    Life = -r * 0.055, MaxLife = 0.52 + r * 0.1,
                    Thickness = 3.2 + tier * 0.85,
                    Color = r % 2 == 0 ? primaryCol : secondaryCol,
                    Diamond = true
                });
            }
        }

        AddSlotImpact(slot,
            shake: 2.8 + tier * 3.0,
            pulse: 0.32 + tier * 0.30,
            flash: 0.16 + tier * 0.12,
            chromatic: tier >= 3 ? (tier - 1) * 2.8 : 0,
            hueBoostAdd: 0.45 + tier * 0.72,
            rainbow: ev.WasMagicGem || tier >= 4);
    }

    public void TriggerStoneRise(bool isLeft, int rows) => TriggerSlotStoneRise(isLeft ? 0 : 1, rows);

    public void TriggerSlotStoneRise(int slot, int rows)
    {
        if (slot < 0 || slot >= MaxSlots) return;
        bool isMulti = PlayerCount >= 3;
        var rect = isMulti ? SlotRects[slot] : (slot == 0 ? LeftBoardRect : RightBoardRect);
        if (rect.Width <= 1) return;
        int burstLoops = isMulti && slot != 0 ? 8 : 20;
        for (int i = 0; i < burstLoops; i++)
            SpawnRadialSparks(rect.Left + Rng.NextDouble() * rect.Width, rect.Bottom - 8, 2, WpfColor.FromRgb(215, 195, 215), 40, 145, kind: 10);
        AddSlotImpact(slot, shake: 5.5 + rows * 2, pulse: 0.25, flash: 0.14, hueBoostAdd: 0.15);
        TriggerSlotBanner(slot, $"+{rows} STONE!", WpfColor.FromRgb(255, 95, 120), isMulti ? 15 : 22, 2);
    }

    public void TriggerPreviewVfx(int tier)
    {
        var snap = LeftSnapshotProvider?.Invoke();
        int bw = snap?.Width ?? 6, bh = snap?.Height ?? 13;
        int mx = bw / 2, my = bh / 2;
        if (tier == 1)
        {
            TriggerMatchClear(true, new ColumnsClearEvent(1, 3, 0, 0, false, (0, 0),
                [new(Math.Max(0, mx - 1), my, Math.Min(bw - 1, mx + 1), my, 3)],
                [(Math.Max(0, mx - 1), my, 3), (mx, my, 3), (Math.Min(bw - 1, mx + 1), my, 3)]), bw, bh);
        }
        else if (tier == 2)
        {
            TriggerMatchClear(true, new ColumnsClearEvent(1, 4, 0, 0, false, (0, 0),
                [new(mx, Math.Max(0, my - 2), mx, Math.Min(bh - 1, my + 1), 2)],
                [(mx, Math.Max(0, my - 2), 2), (mx, Math.Max(0, my - 1), 2), (mx, my, 2), (mx, Math.Min(bh - 1, my + 1), 2)]), bw, bh);
        }
        else if (tier == 3)
        {
            ColumnsMatchLine[] lines = [new(Math.Max(0, mx - 1), my + 1, Math.Min(bw - 1, mx + 1), my - 1, 1), new(Math.Max(0, mx - 1), my - 1, Math.Min(bw - 1, mx + 1), my + 1, 4)];
            TriggerMatchClear(true, new ColumnsClearEvent(2, 5, 1, 1, false, (0, 0), lines,
                [(Math.Max(0, mx - 1), my + 1, 1), (mx, my, 1), (Math.Min(bw - 1, mx + 1), my - 1, 1), (Math.Max(0, mx - 1), my - 1, 4), (Math.Min(bw - 1, mx + 1), my + 1, 4)]), bw, bh);
        }
        else
        {
            var targets = new List<(int, int, byte)>();
            for (int i = 0; i < Math.Min(9, bw * 2); i++) targets.Add((Rng.Next(0, bw), Rng.Next(2, bh), 6));
            TriggerMatchClear(true, new ColumnsClearEvent(1, targets.Count, 0, 1, true, (mx, my), [], targets.ToArray()), bw, bh);
        }
    }

    protected override void OnGameFrameTick(double dt)
    {
        _pulseTime += dt * 7.5;
        _leftCycleFlash = Math.Max(0, _leftCycleFlash - dt * 4.5);
        for (int s = 0; s < MaxSlots; s++)
        {
            var slides = _slotHardDropSlides[s];
            for (int i = slides.Count - 1; i >= 0; i--)
            {
                slides[i].ElapsedSec += dt;
                if (slides[i].ElapsedSec >= slides[i].DurationSec) slides.RemoveAt(i);
            }
        }
    }

    public void TriggerHardDropSlide(bool isLeft, ColumnsPieceState act) => TriggerSlotHardDropSlide(isLeft ? 0 : 1, act);

    public void TriggerSlotHardDropSlide(int slot, ColumnsPieceState act)
    {
        if (slot < 0 || slot >= MaxSlots) return;
        double dropRows = act.GhostBottomY - (act.BottomY + act.FallProgress);
        if (dropRows < 0.45) return;
        var cells = new (int X, int ToY, byte Gem)[act.Cells.Length];
        for (int i = 0; i < act.Cells.Length; i++)
            cells[i] = (act.X + act.Cells[i].Dx, act.GhostBottomY + act.Cells[i].Dy, (byte)act.Cells[i].Gem);
        _slotHardDropSlides[slot].Add(new HardDropSlideAnim
        {
            Cells = cells,
            DropRows = dropRows,
            ElapsedSec = 0,
            DurationSec = Math.Clamp(0.042 + dropRows * 0.0025, 0.045, 0.080)
        });
    }

    protected override void OnRenderStage(DrawingContext dc, double w, double h, WpfColor gridColor, WpfColor accentColor, double leftAreaW, double rightAreaW)
    {
        if (PlayerCount >= 3 && SlotSnapshotProvider is not null)
        {
            int count = Math.Clamp(PlayerCount, 3, MaxSlots);
            var snaps = new ColumnsSnapshot?[count];
            for (int i = 0; i < count; i++) snaps[i] = SlotSnapshotProvider(i);
            int mCols = snaps[0]?.Width ?? 6;
            int mRows = snaps[0]?.Height ?? 13;
            ComputeMultiSlotRects(w, h, mCols, mRows, count);
            for (int i = 0; i < count; i++)
            {
                if (snaps[i] is not { } s || SlotRects[i].Width <= 1) continue;
                string title = SlotTitleProvider?.Invoke(i) ?? (i == 0 ? LeftTitle : $"AI-{i}");
                string badge = SlotBadgeProvider?.Invoke(i) ?? $"{s.Score:N0}";
                string overlay = SlotOverlayProvider?.Invoke(i) ?? string.Empty;
                DrawSingleBoard(dc, s, SlotRects[i], SlotCellSizes[i], title, badge, i == 0, SlotBorderColors[i], overlay, slotIdx: i);
            }
            return;
        }

        var left = LeftSnapshotProvider?.Invoke();
        var right = RightSnapshotProvider?.Invoke();
        int cols = left?.Width ?? 6;
        int rows = left?.Height ?? 13;

        LeftBoardRect = ComputeDualRect(w, h, cols, rows, true, out LeftCellSize);
        if (ShowOpponent)
            RightBoardRect = ComputeDualRect(w, h, right?.Width ?? cols, right?.Height ?? rows, false, out RightCellSize);

        if (left is not null)
            DrawSingleBoard(dc, left, LeftBoardRect, LeftCellSize, LeftTitle, $"{left.Width}×{left.Height} | CHAIN {left.MaxChain} | {left.Score:N0}", true, accentColor, LeftStatusOverlay, slotIdx: 0);
        if (ShowOpponent && right is not null)
            DrawSingleBoard(dc, right, RightBoardRect, RightCellSize, RightTitle, string.IsNullOrEmpty(RightBadge) ? $"{right.Score:N0}" : RightBadge, false, accentColor, RightStatusOverlay, slotIdx: 1);
    }

    private void DrawSingleBoard(DrawingContext dc, ColumnsSnapshot snap, Rect rect, double cell, string title, string badge,
        bool isLeft, WpfColor accentColor, string statusOverlay, int slotIdx = 0)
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

        if (snap.PendingGarbageRows > 0)
        {
            double warnPulse = 0.45 + 0.55 * Math.Abs(Math.Sin(_pulseTime * 1.4));
            dc.DrawRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(warnPulse * 235), 255, 65, 85)), null, new Rect(rect.Left, rect.Bottom - 6, rect.Width, 6));
            var txt = CreateText($"▲ STONE +{snap.PendingGarbageRows}", 10.5, System.Windows.Media.Brushes.White, HudTypeface);
            dc.DrawText(txt, new WpfPoint(rect.Left + (rect.Width - txt.Width) * 0.5, rect.Bottom + 4));
        }

        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        double cascadeLag = 1.0 - ColumnsEngine.ComputeCascadeProgress(snap, nowTs);
        if (isLeft && !snap.IsGameOver)
        {
            int topFilled = 0;
            for (int yy = 0; yy < Math.Min(3, snap.Height); yy++)
                for (int xx = 0; xx < snap.Width; xx++)
                    if (snap.VisibleCells[yy * snap.Width + xx] != 0) topFilled++;
            UpdateDangerState(Math.Clamp(topFilled / Math.Max(3.0, snap.Width * 0.8), 0, 1.0));
        }

        // Diagonal specular facet shimmer wave sweeping across the jewel board every ~2.6s!
        double shimmerPos = ((_pulseTime * 0.38) % 3.2) * (snap.Width + snap.Height) - 3.0;
        var hdSlides = _slotHardDropSlides[Math.Clamp(slotIdx, 0, MaxSlots - 1)];
        var boardClip = new RectangleGeometry(new Rect(rect.Left - 8, rect.Top, rect.Width + 16, rect.Height + 8));
        boardClip.Freeze();
        dc.PushClip(boardClip);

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
                    for (int ci = 0; ci < hs.Cells.Length; ci++)
                    {
                        if (hs.Cells[ci].X == x && hs.Cells[ci].ToY == y) { hiddenForSlide = true; break; }
                    }
                    if (hiddenForSlide) break;
                }
                if (hiddenForSlide) continue;
                bool isFalling = snap.FallingVisibleMask is not null && idx < snap.FallingVisibleMask.Length && snap.FallingVisibleMask[idx];
                double drawY = isFalling ? (y - cascadeLag) : y;
                bool flashing = snap.FlashingVisibleMask is not null && idx < snap.FlashingVisibleMask.Length && snap.FlashingVisibleMask[idx];
                DrawGem(dc, rect, cell, x, drawY, cid, flashing);

                // Diagonal facet shimmer sweep + ambient sparkle glint dancing across jewels!
                if (!isFalling && !flashing && cid >= 1 && cid <= 6)
                {
                    double diagDist = Math.Abs((x + y) - shimmerPos);
                    if (diagDist < 1.35)
                    {
                        double sheen = Math.Pow(1.0 - diagDist / 1.35, 1.6);
                        double gx0 = rect.Left + (x + 0.14) * cell;
                        double gy0 = rect.Top + (y + 0.14) * cell;
                        var sheenPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(sheen * 215), 255, 255, 255)), Math.Max(1.6, cell * 0.08));
                        dc.DrawLine(sheenPen, new WpfPoint(gx0, gy0 + cell * 0.52), new WpfPoint(gx0 + cell * 0.52, gy0));
                        DrawTinySparkle(dc, rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell, cell * 0.28 * sheen, WpfColor.FromArgb((byte)(sheen * 245), 255, 255, 255));
                    }
                    else
                    {
                        double phase = (_pulseTime * 0.48 + (x * 1.7 + y * 2.3)) % 6.8;
                        if (phase < 0.72)
                        {
                            double tw = Math.Sin(phase / 0.72 * Math.PI);
                            double sx2 = rect.Left + (x + 0.30) * cell;
                            double sy2 = rect.Top + (y + 0.28) * cell;
                            DrawTinySparkle(dc, sx2, sy2, cell * 0.22 * tw, WpfColor.FromArgb((byte)(tw * 235), 255, 255, 255));
                        }
                    }
                }
            }
        }

        // Smooth cubic ease-out Hard Drop slide gems with translucent vertical streaks
        for (int si = 0; si < hdSlides.Count; si++)
        {
            var hs = hdSlides[si];
            double u = Math.Clamp(hs.ElapsedSec / hs.DurationSec, 0, 1);
            double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
            double yOff = -hs.DropRows * (1.0 - ease);
            byte streakA = (byte)((1.0 - u) * 90);
            for (int ci = 0; ci < hs.Cells.Length; ci++)
            {
                var (tx, ty, gem) = hs.Cells[ci];
                if (streakA > 4)
                {
                    var gp = Palette.GetValueOrDefault(gem, Palette[(byte)ColumnsGem.Sapphire]);
                    var br = new LinearGradientBrush(
                        WpfColor.FromArgb(0, gp.Glow.R, gp.Glow.G, gp.Glow.B),
                        WpfColor.FromArgb(streakA, gp.Light.R, gp.Light.G, gp.Light.B),
                        new WpfPoint(0, 0), new WpfPoint(0, 1));
                    double topY = rect.Top + Math.Max(0, ty - hs.DropRows) * cell;
                    double botY = rect.Top + (ty + yOff + 0.85) * cell;
                    if (botY > topY)
                        dc.DrawRectangle(br, null, new Rect(rect.Left + tx * cell + cell * 0.18, topY, cell * 0.64, botY - topY));
                }
                if (ty + yOff > -1.0)
                    DrawGem(dc, rect, cell, tx, ty + yOff, gem, false, 1.0);
            }
        }
        dc.Pop();

        // Exact landing-spot AI HINT with luminous translucent neon gems
        if (isLeft && ShowAiHint && AiHintPlan is { } hint && hint.LandingCells.Length > 0 && !snap.IsGameOver)
        {
            int minDx = hint.LandingCells.Min(c => c.Dx);
            int maxDx = hint.LandingCells.Max(c => c.Dx);
            int minY = hint.LandingCells.Min(c => c.Dy);
            int maxY = hint.LandingCells.Max(c => c.Dy);
            double hx = rect.Left + (hint.TargetX + minDx) * cell;
            double hw = (maxDx - minDx + 1) * cell;
            var trackGrad = new LinearGradientBrush(
                WpfColor.FromArgb(0, 255, 232, 48),
                WpfColor.FromArgb(52, 255, 232, 48),
                new WpfPoint(0, 0), new WpfPoint(0, 1));
            dc.DrawRectangle(trackGrad, null, new Rect(hx + 1, rect.Top, hw - 2, (maxY + 1) * cell));

            foreach (var c in hint.LandingCells)
            {
                int gx = hint.TargetX + c.Dx;
                if (c.Dy < 0 || c.Dy >= snap.Height) continue;
                DrawBrightNeonGhostGem(dc, rect, cell, gx, c.Dy, (byte)c.Gem, isHintGold: true);
            }

            string stratTxt = hint.Strategy switch
            {
                ColumnsAiStrategy.BuildBig => "🔥蓄勢 ",
                ColumnsAiStrategy.Survive => "🛡清盤 ",
                _ => ""
            };
            string rotTxt = hint.TargetRotation == 0 ? "" : $"↻×{hint.TargetRotation} ";
            string cycTxt = hint.Cycles == 0 ? "" : $"C×{hint.Cycles} ";
            string resTxt = hint.ExpectedChain >= 2 ? $"⚡{hint.ExpectedChain}C!" : hint.ExpectedCleared >= 3 ? $"×{hint.ExpectedCleared}" : "AI 最佳";
            DrawHintPillBadge(dc, hx + hw * 0.5, Math.Max(rect.Top + 14, rect.Top + minY * cell - 14), $"{stratTxt}{rotTxt}{cycTxt}{resTxt}",
                hint.ExpectedCleared >= 5 || hint.ExpectedChain >= 2 ? WpfColor.FromArgb(235, 130, 56, 12) : WpfColor.FromArgb(225, 22, 34, 62),
                hint.ExpectedCleared >= 5 || hint.ExpectedChain >= 2 ? Colors.Gold : WpfColor.FromRgb(255, 232, 48));
        }

        // Active falling shape + LUMINOUS TRANSLUCENT POLYGON NEON GHOSTS!
        if (snap.Active is { } act && !snap.IsGameOver)
        {
            foreach (var c in act.Cells)
            {
                int gx = act.X + c.Dx;
                int gy = act.GhostBottomY + c.Dy;
                if (gy >= 0 && gy < snap.Height)
                    DrawBrightNeonGhostGem(dc, rect, cell, gx, gy, (byte)c.Gem, isHintGold: false);
            }

            double fallOffset = ColumnsEngine.ComputeActiveFallOffset(snap, System.Diagnostics.Stopwatch.GetTimestamp());
            var clipGeo = new RectangleGeometry(new Rect(rect.Left - 8, rect.Top, rect.Width + 16, rect.Height + 8));
            clipGeo.Freeze();
            dc.PushClip(clipGeo);

            if (isLeft && _leftCycleFlash > 0.05)
            {
                foreach (var c in act.Cells)
                {
                    int ax = act.X + c.Dx;
                    double ay = act.BottomY + fallOffset + c.Dy;
                    if (ay > -1.0 && ay < snap.Height)
                        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb((byte)(_leftCycleFlash * 135), 255, 255, 255)), null,
                            new Rect(rect.Left + ax * cell + 2, rect.Top + ay * cell + 2, cell - 4, cell - 4), 4, 4);
                }
            }

            foreach (var c in act.Cells)
            {
                int ax = act.X + c.Dx;
                double ay = act.BottomY + fallOffset + c.Dy;
                if (ay > -1.0 && ay < snap.Height)
                {
                    // Prismatic rainbow comet tail rising behind falling Magic Gem!
                    if (c.Gem == ColumnsGem.Magic)
                    {
                        var rCol = HsvToColor((_pulseTime * 160 + ay * 28) % 360, 0.95, 1.0);
                        var tailGrad = new LinearGradientBrush(
                            WpfColor.FromArgb(0, rCol.R, rCol.G, rCol.B),
                            WpfColor.FromArgb(145, rCol.R, rCol.G, rCol.B),
                            new WpfPoint(0, 0), new WpfPoint(0, 1));
                        double tailTop = Math.Max(rect.Top, rect.Top + (ay - 2.4) * cell);
                        double tailBot = rect.Top + (ay + 0.5) * cell;
                        if (tailBot > tailTop)
                            dc.DrawRectangle(tailGrad, null, new Rect(rect.Left + ax * cell + cell * 0.16, tailTop, cell * 0.68, tailBot - tailTop));
                    }
                    DrawGem(dc, rect, cell, ax, ay, (byte)c.Gem, false, 1.0);
                }
            }
            dc.Pop();
        }

        // Player-only NEXT 1-3 neon glass card on LEFT outer edge (hidden in 3-4P Focus mode so it never overlaps AI-1)
        if (isLeft && snap.NextQueue.Length > 0 && (PlayerCount <= 2 || LayoutRatio == GameLayoutRatio.Equal))
        {
            double availLeft = rect.Left - 22;
            if (availLeft >= 60)
            {
                double cardW = Math.Clamp(Math.Min(availLeft, cell * 2.55), 80, 140);
                double cardX = rect.Left - cardW - 16;
                int count = Math.Min(3, snap.NextQueue.Length);
                double slotH0 = Math.Clamp(cardW * 1.12, 96, 148);
                double slotHN = Math.Clamp(cardW * 0.90, 78, 120);
                double totalSlotsH = slotH0 + Math.Max(0, count - 1) * slotHN;
                double cardH = 30 + totalSlotsH + 10;
                double scale = cardH > rect.Height ? Math.Max(0.55, (rect.Height - 36) / totalSlotsH) : 1.0;
                slotH0 *= scale;
                slotHN *= scale;
                cardH = Math.Min(rect.Height, 30 + slotH0 + Math.Max(0, count - 1) * slotHN + 10);

                var cardRect = new Rect(cardX, rect.Top, cardW, cardH);
                bool nextIsMagic = snap.NextQueue[0].Kind == ColumnsPieceKind.MagicBar;
                var borderCol = nextIsMagic
                    ? HsvToColor((_pulseTime * 90) % 360, 0.95, 1.0)
                    : WpfColor.FromArgb(210, accentColor.R, accentColor.G, accentColor.B);

                dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(215, 8, 12, 28)),
                    new WpfPen(new SolidColorBrush(borderCol), nextIsMagic ? 2.4 : 1.8), cardRect, 10, 10);
                var nLbl = CreateText(nextIsMagic ? "MAGIC!" : "NEXT", 12.5,
                    new SolidColorBrush(nextIsMagic ? Colors.Cyan : WpfColor.FromArgb(245, 232, 245, 255)), HudTypeface);
                dc.DrawText(nLbl, new WpfPoint(cardRect.Left + (cardRect.Width - nLbl.Width) * 0.5, cardRect.Top + 6));

                double slotTop = cardRect.Top + 28;
                for (int i = 0; i < count; i++)
                {
                    var np = snap.NextQueue[i];
                    var pCells = ColumnsEngine.BuildShapeCells(np.Kind, np.Gems, 0);
                    if (pCells.Length == 0) continue;

                    double curH = i == 0 ? slotH0 : slotHN;
                    int minDx = pCells.Min(c => c.Dx), maxDx = pCells.Max(c => c.Dx);
                    int minDy = pCells.Min(c => c.Dy), maxDy = pCells.Max(c => c.Dy);
                    double pw = maxDx - minDx + 1, ph = maxDy - minDy + 1;
                    var sRect = new Rect(cardRect.Left + 8, slotTop + 2, cardRect.Width - 16, curH - 6);
                    if (i == 0)
                        dc.DrawRoundedRectangle(new SolidColorBrush(WpfColor.FromArgb(40, borderCol.R, borderCol.G, borderCol.B)),
                            new WpfPen(new SolidColorBrush(WpfColor.FromArgb(95, borderCol.R, borderCol.G, borderCol.B)), 1.0), sRect, 8, 8);

                    double maxGem = i == 0 ? 40 : 31;
                    double gSz = Math.Floor(Math.Min((sRect.Width - 8) / Math.Max(pw, 1.35), (sRect.Height - 8) / Math.Max(ph, 2.75)));
                    gSz = Math.Max(14, Math.Min(gSz, maxGem));
                    double ox = sRect.Left + (sRect.Width - pw * gSz) * 0.5;
                    double oy = sRect.Top + (sRect.Height - ph * gSz) * 0.5;
                    double op = i == 0 ? 1.0 : 0.88;

                    foreach (var pc in pCells)
                        DrawGemAtPixel(dc, ox + (pc.Dx - minDx + 0.5) * gSz, oy + (pc.Dy - minDy + 0.5) * gSz, gSz, (byte)pc.Gem, false, op);
                    slotTop += curH;
                }
            }
        }

        if (!string.IsNullOrEmpty(statusOverlay))
            DrawStatusOverlay(dc, rect, statusOverlay, accentColor);

        dc.Pop();
    }

    /// <summary>Draws the exact same Columns gem sprite semi-transparently with a soft radiant neon glow halo.</summary>
    private void DrawBrightNeonGhostGem(DrawingContext dc, Rect rect, double cell, int x, int y, byte cid, bool isHintGold)
    {
        double cx = rect.Left + (x + 0.5) * cell;
        double cy = rect.Top + (y + 0.5) * cell;

        WpfColor haloCol = isHintGold
            ? WpfColor.FromRgb(255, 232, 48)
            : cid == (byte)ColumnsGem.Magic
                ? HsvToColor((_pulseTime * 95 + cx + cy) % 360, 0.95, 1.0)
                : Palette.GetValueOrDefault(cid, Palette[(byte)ColumnsGem.Aqua]).Base;

        // 1. Soft radial neon glow halo underneath
        var haloRad = new RadialGradientBrush
        {
            GradientOrigin = new WpfPoint(0.5, 0.5),
            Center = new WpfPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        haloRad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(128, haloCol.R, haloCol.G, haloCol.B), 0.0));
        haloRad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(62, haloCol.R, haloCol.G, haloCol.B), 0.62));
        haloRad.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, haloCol.R, haloCol.G, haloCol.B), 1.0));
        dc.DrawEllipse(haloRad, null, new WpfPoint(cx, cy), cell * 0.62, cell * 0.62);

        // 2. Exact same gem sprite at clean semi-transparency
        DrawGemAtPixel(dc, cx, cy, cell, cid, false, isHintGold ? 0.66 : 0.56);

        // 3. Matching polygon neon rim
        byte shapeId = cid == (byte)ColumnsGem.Magic ? (byte)ColumnsGem.Sapphire : cid;
        var poly = BuildGemGeometry(shapeId, 0, cell * 0.38);
        dc.PushTransform(new TranslateTransform(cx, cy));
        if (isHintGold)
        {
            var hintPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(235, 255, 232, 48)), 2.1) { DashStyle = DashStyles.Dash };
            dc.DrawGeometry(null, hintPen, poly);
        }
        else
        {
            var lightCol = Palette.GetValueOrDefault(cid, Palette[(byte)ColumnsGem.Aqua]).Light;
            dc.DrawGeometry(null, new WpfPen(new SolidColorBrush(WpfColor.FromArgb(175, lightCol.R, lightCol.G, lightCol.B)), 1.4), poly);
        }
        dc.Pop();
    }

    private void DrawGem(DrawingContext dc, Rect rect, double cell, int x, double y, byte cid, bool flashing, double opacity = 1.0)
        => DrawGemAtPixel(dc, rect.Left + (x + 0.5) * cell, rect.Top + (y + 0.5) * cell, cell, cid, flashing, opacity);

    private void DrawGemAtPixel(DrawingContext dc, double cx, double cy, double cell, byte cid, bool flashing, double opacity)
    {
        if (opacity < 0.99) dc.PushOpacity(opacity);

        if (cid == (byte)ColumnsGem.Magic)
        {
            var col = HsvToColor((_pulseTime * 95 + cx + cy) % 360, 0.95, 1.0);
            double r = cell * 0.44;
            dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(145, col.R, col.G, col.B)), null, new WpfPoint(cx, cy), r * 1.32, r * 1.32);
            var geo = BuildGemGeometry((byte)ColumnsGem.Sapphire, 0, r);
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(_pulseTime * 28));
            dc.DrawGeometry(new SolidColorBrush(Colors.White), new WpfPen(new SolidColorBrush(col), 2.5), geo);
            dc.Pop();
            dc.Pop();
        }
        else if (Sprites.TryGetValue(cid, out var bmp))
        {
            double jx = flashing ? Math.Sin(_pulseTime * 12.0 + cx) * cell * 0.05 : 0;
            double jy = flashing ? Math.Cos(_pulseTime * 14.0 + cy) * cell * 0.05 : 0;
            double s = cell * (flashing ? 1.26 : 1.12);
            dc.DrawImage(bmp, new Rect(cx + jx - s * 0.5, cy + jy - s * 0.5, s, s));
            if (flashing)
            {
                byte a = (byte)(165 + 90 * Math.Abs(Math.Sin(_pulseTime * 4.2)));
                var col = Palette.GetValueOrDefault(cid, Palette[(byte)ColumnsGem.Aqua]).Glow;
                dc.DrawEllipse(new SolidColorBrush(WpfColor.FromArgb(a, 255, 255, 255)),
                    new WpfPen(new SolidColorBrush(WpfColor.FromArgb(a, col.R, col.G, col.B)), 2.5),
                    new WpfPoint(cx + jx, cy + jy), s * 0.36, s * 0.36);
                DrawTinySparkle(dc, cx + jx, cy + jy, s * 0.44, WpfColor.FromArgb(a, 255, 255, 255));
            }
        }

        if (opacity < 0.99) dc.Pop();
    }
}
