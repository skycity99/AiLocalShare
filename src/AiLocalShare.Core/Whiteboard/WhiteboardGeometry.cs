namespace AiLocalShare.Core.Whiteboard;

/// <summary>
/// Real vector geometry helper for world/local coordinate mapping, tight bounding-box fitting,
/// hit-testing rotated objects, and true geometric eraser cutting into independent transformable pieces.
/// </summary>
public static class WhiteboardGeometry
{
    public const double MinBoxSize = 2.0;

    public static (double Cx, double Cy) GetCenter(WhiteboardElement el) =>
        (el.X + el.Width * 0.5, el.Y + el.Height * 0.5);

    public static (double Wx, double Wy) TransformPointToWorld(WhiteboardElement el, double nx, double ny)
    {
        double w = Math.Max(MinBoxSize, el.Width);
        double h = Math.Max(MinBoxSize, el.Height);

        double lx = (el.FlipX ? (1.0 - nx) : nx) * w;
        double ly = (el.FlipY ? (1.0 - ny) : ny) * h;

        double cx = el.X + w * 0.5;
        double cy = el.Y + h * 0.5;
        double dx = (el.X + lx) - cx;
        double dy = (el.Y + ly) - cy;

        if (Math.Abs(el.RotationDeg) < 1e-6)
            return (cx + dx, cy + dy);

        double rad = el.RotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    public static (double Lx, double Ly) TransformWorldToBoxLocal(WhiteboardElement el, double wx, double wy)
    {
        double w = Math.Max(MinBoxSize, el.Width);
        double h = Math.Max(MinBoxSize, el.Height);
        double cx = el.X + w * 0.5;
        double cy = el.Y + h * 0.5;

        double dx = wx - cx;
        double dy = wy - cy;
        if (Math.Abs(el.RotationDeg) >= 1e-6)
        {
            double rad = -el.RotationDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double rx = dx * cos - dy * sin;
            double ry = dx * sin + dy * cos;
            dx = rx;
            dy = ry;
        }

        return (w * 0.5 + dx, h * 0.5 + dy);
    }

    public static List<WhiteboardPoint> GetWorldPolyline(WhiteboardElement el)
    {
        if (el.Kind == WhiteboardElementKind.Stroke)
        {
            var pts = new List<WhiteboardPoint>(el.Points.Count);
            foreach (var p in el.Points)
            {
                var (wx, wy) = TransformPointToWorld(el, p.X, p.Y);
                pts.Add(new WhiteboardPoint(wx, wy, p.P));
            }
            return pts;
        }

        if (el.Kind == WhiteboardElementKind.Line || el.Kind == WhiteboardElementKind.Arrow)
        {
            if (el.Points.Count >= 2)
            {
                var p0 = TransformPointToWorld(el, el.Points[0].X, el.Points[0].Y);
                var p1 = TransformPointToWorld(el, el.Points[^1].X, el.Points[^1].Y);
                return [new(p0.Wx, p0.Wy), new(p1.Wx, p1.Wy)];
            }
            var a = TransformPointToWorld(el, 0, 0);
            var b = TransformPointToWorld(el, 1, 1);
            return [new(a.Wx, a.Wy), new(b.Wx, b.Wy)];
        }

        if (el.Kind == WhiteboardElementKind.Rect)
        {
            var p0 = TransformPointToWorld(el, 0, 0);
            var p1 = TransformPointToWorld(el, 1, 0);
            var p2 = TransformPointToWorld(el, 1, 1);
            var p3 = TransformPointToWorld(el, 0, 1);
            return
            [
                new(p0.Wx, p0.Wy),
                new(p1.Wx, p1.Wy),
                new(p2.Wx, p2.Wy),
                new(p3.Wx, p3.Wy),
                new(p0.Wx, p0.Wy)
            ];
        }

        if (el.Kind == WhiteboardElementKind.Ellipse)
        {
            const int segments = 48;
            var pts = new List<WhiteboardPoint>(segments + 1);
            for (int i = 0; i <= segments; i++)
            {
                double ang = (2.0 * Math.PI * i) / segments;
                double nx = 0.5 + 0.5 * Math.Cos(ang);
                double ny = 0.5 + 0.5 * Math.Sin(ang);
                var (wx, wy) = TransformPointToWorld(el, nx, ny);
                pts.Add(new WhiteboardPoint(wx, wy));
            }
            return pts;
        }

        return [];
    }

    public static WhiteboardElement CreateStrokeFromWorldPoints(
        WhiteboardElement template,
        IReadOnlyList<WhiteboardPoint> worldPoints,
        string? explicitId = null,
        int? explicitZIndex = null)
    {
        if (worldPoints.Count == 0)
            throw new ArgumentException("worldPoints cannot be empty.", nameof(worldPoints));

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var pt in worldPoints)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        double rawW = maxX - minX;
        double rawH = maxY - minY;
        double w = Math.Max(MinBoxSize, rawW);
        double h = Math.Max(MinBoxSize, rawH);

        // Center degenerate horizontal/vertical lines inside MinBoxSize cleanly
        double boxX = rawW < MinBoxSize ? minX - (MinBoxSize - rawW) * 0.5 : minX;
        double boxY = rawH < MinBoxSize ? minY - (MinBoxSize - rawH) * 0.5 : minY;

        var normalized = new List<WhiteboardPoint>(worldPoints.Count);
        foreach (var pt in worldPoints)
        {
            double nx = rawW < 1e-6 ? 0.5 : (pt.X - boxX) / w;
            double ny = rawH < 1e-6 ? 0.5 : (pt.Y - boxY) / h;
            normalized.Add(new WhiteboardPoint(Math.Clamp(nx, 0.0, 1.0), Math.Clamp(ny, 0.0, 1.0), pt.P));
        }

        var el = template.Clone(preserveId: false);
        if (!string.IsNullOrWhiteSpace(explicitId))
            el.Id = explicitId;
        el.Kind = WhiteboardElementKind.Stroke;
        if (explicitZIndex.HasValue)
            el.ZIndex = explicitZIndex.Value;
        el.X = boxX;
        el.Y = boxY;
        el.Width = w;
        el.Height = h;
        el.RotationDeg = 0;
        el.FlipX = false;
        el.FlipY = false;
        el.IsDeleted = false;
        el.FillMode = WhiteboardShapeFill.None;
        el.Points = normalized;
        el.UpdatedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return el;
    }

    /// <summary>
    /// Computes the world-space axis-aligned bounding box of a (possibly rotated) element.
    /// </summary>
    public static (double MinX, double MinY, double MaxX, double MaxY) GetWorldAabb(WhiteboardElement el)
    {
        var c0 = TransformPointToWorld(el, 0, 0);
        var c1 = TransformPointToWorld(el, 1, 0);
        var c2 = TransformPointToWorld(el, 1, 1);
        var c3 = TransformPointToWorld(el, 0, 1);

        double minX = Math.Min(Math.Min(c0.Wx, c1.Wx), Math.Min(c2.Wx, c3.Wx));
        double maxX = Math.Max(Math.Max(c0.Wx, c1.Wx), Math.Max(c2.Wx, c3.Wx));
        double minY = Math.Min(Math.Min(c0.Wy, c1.Wy), Math.Min(c2.Wy, c3.Wy));
        double maxY = Math.Max(Math.Max(c0.Wy, c1.Wy), Math.Max(c2.Wy, c3.Wy));
        return (minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Real geometric eraser cutter: analytically cuts strokes, lines, and unfilled outline shapes against
    /// every eraser circle (interpolated cleanly between consecutive eraser samples).
    /// Returns ReplacementFragments each re-fitted to a tight bounding box so every cut piece can be
    /// moved, resized, rotated, and re-styled independently.
    /// </summary>
    public static (bool WasModified, List<WhiteboardElement> ReplacementFragments) CutElementByEraserPath(
        WhiteboardElement el,
        IReadOnlyList<(double X, double Y)> eraserSamples,
        double eraserRadius,
        string authorDeviceId)
    {
        if (el.IsDeleted || el.IsLocked || eraserSamples.Count == 0)
            return (false, []);

        // Only vector strokes & unfilled outline shapes (Line / Rect / Ellipse) are split geometrically;
        // filled shapes, callouts, text boxes, and images stay untouched in Cut mode (or removed in Whole-Object mode).
        bool isCuttable = el.Kind == WhiteboardElementKind.Stroke ||
                          el.Kind == WhiteboardElementKind.Line ||
                          (el.Kind is WhiteboardElementKind.Rect or WhiteboardElementKind.Ellipse && el.FillMode == WhiteboardShapeFill.None);

        if (!isCuttable)
            return (false, []);

        var worldPts = GetWorldPolyline(el);
        if (worldPts.Count == 0)
            return (false, []);

        // Inflate slightly for stroke radius when comparing, or use exact eraserRadius cleanly
        double r = Math.Max(2.0, eraserRadius);

        // Quick AABB reject against eraser path bounds
        double eMinX = double.MaxValue, eMinY = double.MaxValue;
        double eMaxX = double.MinValue, eMaxY = double.MinValue;
        foreach (var e in eraserSamples)
        {
            if (e.X < eMinX) eMinX = e.X;
            if (e.Y < eMinY) eMinY = e.Y;
            if (e.X > eMaxX) eMaxX = e.X;
            if (e.Y > eMaxY) eMaxY = e.Y;
        }
        var (aMinX, aMinY, aMaxX, aMaxY) = GetWorldAabb(el);
        if (aMaxX < eMinX - r || aMinX > eMaxX + r || aMaxY < eMinY - r || aMinY > eMaxY + r)
            return (false, []);

        // Interpolate dense eraser discs along fast mouse drags so no gap is ever missed
        var discs = InterpolateEraserDiscs(eraserSamples, Math.Max(2.0, r * 0.4));

        // Single-point dot stroke
        if (worldPts.Count == 1)
        {
            var pt = worldPts[0];
            foreach (var d in discs)
            {
                if (DistSq(pt.X, pt.Y, d.X, d.Y) <= r * r)
                    return (true, []);
            }
            return (false, []);
        }

        // Start with all original segments, sequentially subtracting each eraser disc
        var activePolylines = new List<List<WhiteboardPoint>> { worldPts };
        bool anyCut = false;

        foreach (var disc in discs)
        {
            var nextPolylines = new List<List<WhiteboardPoint>>(activePolylines.Count);
            foreach (var poly in activePolylines)
            {
                var (cutHere, split) = CutPolylineByCircle(poly, disc.X, disc.Y, r);
                if (cutHere) anyCut = true;
                nextPolylines.AddRange(split);
            }
            activePolylines = nextPolylines;
            if (activePolylines.Count == 0)
                break;
        }

        if (!anyCut)
            return (false, []);

        var fragments = new List<WhiteboardElement>(activePolylines.Count);
        foreach (var poly in activePolylines)
        {
            if (poly.Count == 0) continue;
            if (poly.Count == 1)
                poly.Add(new WhiteboardPoint(poly[0].X + 0.5, poly[0].Y + 0.5, poly[0].P));

            // Discard microscopic dust (< 1.5px total arc length) left at graze boundaries
            if (ComputeArcLength(poly) < 1.5)
                continue;

            var frag = CreateStrokeFromWorldPoints(el, poly, explicitZIndex: el.ZIndex);
            frag.AuthorDeviceId = string.IsNullOrWhiteSpace(authorDeviceId) ? el.AuthorDeviceId : authorDeviceId;
            fragments.Add(frag);
        }

        return (true, fragments);
    }

    private static (bool Cut, List<List<WhiteboardPoint>> Output) CutPolylineByCircle(
        List<WhiteboardPoint> poly,
        double cx,
        double cy,
        double radius)
    {
        if (poly.Count < 2)
            return (false, poly.Count == 0 ? [] : [poly]);

        // Quick bound check on this polyline
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in poly)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        if (maxX < cx - radius || minX > cx + radius || maxY < cy - radius || minY > cy + radius)
            return (false, [poly]);

        bool cut = false;
        double r2 = radius * radius;
        var pieces = new List<List<WhiteboardPoint>>();
        List<WhiteboardPoint>? current = null;

        void AppendPoint(WhiteboardPoint p)
        {
            current ??= [];
            if (current.Count == 0 || DistSq(current[^1].X, current[^1].Y, p.X, p.Y) > 0.04)
                current.Add(p);
        }

        void CloseCurrent()
        {
            if (current is not null && current.Count >= 2)
                pieces.Add(current);
            current = null;
        }

        for (int i = 0; i < poly.Count - 1; i++)
        {
            var a = poly[i];
            var b = poly[i + 1];

            // Compute normalized parameters inside circle: returns empty or [tEnter, tExit] in [0, 1]
            if (!TryIntersectSegmentCircle(a.X, a.Y, b.X, b.Y, cx, cy, radius, r2, out double t0, out double t1))
            {
                // Entire segment [a -> b] is outside eraser circle
                AppendPoint(a.Clone());
                AppendPoint(b.Clone());
                continue;
            }

            cut = true;

            // Keep outer prefix [0 -> t0] if non-trivial
            if (t0 > 1e-4)
            {
                AppendPoint(a.Clone());
                AppendPoint(LerpPoint(a, b, t0));
            }
            else if (current is not null && current.Count > 0 && DistSq(a.X, a.Y, cx, cy) <= r2)
            {
                // Segment entered immediately at a; close existing streak
            }

            // Gap inside eraser [t0 -> t1] breaks continuity
            CloseCurrent();

            // Keep outer suffix [t1 -> 1] if non-trivial
            if (t1 < 1.0 - 1e-4)
            {
                AppendPoint(LerpPoint(a, b, t1));
                AppendPoint(b.Clone());
            }
        }

        CloseCurrent();
        return (cut, pieces);
    }

    private static bool TryIntersectSegmentCircle(
        double ax, double ay, double bx, double by,
        double cx, double cy, double r, double r2,
        out double tEnter, out double tExit)
    {
        double dx = bx - ax;
        double dy = by - ay;
        double fx = ax - cx;
        double fy = ay - cy;

        double a = dx * dx + dy * dy;
        if (a < 1e-8)
        {
            bool inside = fx * fx + fy * fy <= r2;
            tEnter = 0;
            tExit = 1;
            return inside;
        }

        double b = 2.0 * (fx * dx + fy * dy);
        double c = fx * fx + fy * fy - r2;
        double disc = b * b - 4.0 * a * c;

        if (disc <= 0)
        {
            tEnter = tExit = 0;
            return false;
        }

        double sqrtD = Math.Sqrt(disc);
        double raw0 = (-b - sqrtD) / (2.0 * a);
        double raw1 = (-b + sqrtD) / (2.0 * a);

        if (raw1 <= 0 || raw0 >= 1)
        {
            tEnter = tExit = 0;
            return false;
        }

        tEnter = Math.Clamp(raw0, 0.0, 1.0);
        tExit = Math.Clamp(raw1, 0.0, 1.0);
        return tExit - tEnter > 1e-6 || c <= 0;
    }

    private static List<(double X, double Y)> InterpolateEraserDiscs(
        IReadOnlyList<(double X, double Y)> samples,
        double step)
    {
        var result = new List<(double X, double Y)>(samples.Count * 2) { samples[0] };
        for (int i = 1; i < samples.Count; i++)
        {
            var prev = samples[i - 1];
            var next = samples[i];
            double dist = Math.Sqrt(DistSq(prev.X, prev.Y, next.X, next.Y));
            int steps = Math.Max(1, (int)Math.Ceiling(dist / step));
            for (int s = 1; s <= steps; s++)
            {
                double t = (double)s / steps;
                result.Add((prev.X + (next.X - prev.X) * t, prev.Y + (next.Y - prev.Y) * t));
            }
        }
        return result;
    }

    public static bool HitTestElement(WhiteboardElement el, double wx, double wy, double tolerance = 8.0)
    {
        if (el.IsDeleted) return false;

        double pad = Math.Max(tolerance, el.StrokeWidth * 0.65);

        if (el.Kind is WhiteboardElementKind.Image or WhiteboardElementKind.Text or WhiteboardElementKind.Callout ||
            (el.Kind is WhiteboardElementKind.Rect or WhiteboardElementKind.Ellipse && el.FillMode != WhiteboardShapeFill.None))
        {
            var (lx, ly) = TransformWorldToBoxLocal(el, wx, wy);
            return lx >= -pad && lx <= el.Width + pad && ly >= -pad && ly <= el.Height + pad;
        }

        if (el.Kind == WhiteboardElementKind.Arrow)
        {
            var pts = GetWorldPolyline(el);
            if (pts.Count >= 2 && PointToSegmentDistSq(wx, wy, pts[0].X, pts[0].Y, pts[1].X, pts[1].Y) <= pad * pad)
                return true;
            // Also hit-test arrowhead tip
            var head = pts.Count >= 2 ? pts[1] : new WhiteboardPoint(el.X + el.Width, el.Y + el.Height);
            return DistSq(wx, wy, head.X, head.Y) <= (pad + 14) * (pad + 14);
        }

        var poly = GetWorldPolyline(el);
        if (poly.Count == 1)
            return DistSq(wx, wy, poly[0].X, poly[0].Y) <= pad * pad;

        double padSq = pad * pad;
        for (int i = 0; i < poly.Count - 1; i++)
        {
            if (PointToSegmentDistSq(wx, wy, poly[i].X, poly[i].Y, poly[i + 1].X, poly[i + 1].Y) <= padSq)
                return true;
        }
        return false;
    }

    public static double PointToSegmentDistSq(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax;
        double dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-8) return DistSq(px, py, ax, ay);
        double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
        double projX = ax + t * dx;
        double projY = ay + t * dy;
        return DistSq(px, py, projX, projY);
    }

    private static WhiteboardPoint LerpPoint(WhiteboardPoint a, WhiteboardPoint b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.P + (b.P - a.P) * t);

    private static double DistSq(double x1, double y1, double x2, double y2) =>
        (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);

    private static double ComputeArcLength(IReadOnlyList<WhiteboardPoint> pts)
    {
        double len = 0;
        for (int i = 1; i < pts.Count; i++)
            len += Math.Sqrt(DistSq(pts[i - 1].X, pts[i - 1].Y, pts[i].X, pts[i].Y));
        return len;
    }
}
