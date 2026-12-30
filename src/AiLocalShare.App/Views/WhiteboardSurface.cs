using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Whiteboard;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace AiLocalShare.App.Views;

public enum TransformHandleKind
{
    None,
    Body,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
    Rotate
}

public sealed class LaserStrokeTrail
{
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
    public string ColorHex { get; set; } = "#EF4444";
    public List<WpfPoint> Points { get; } = [];
}

/// <summary>
/// Vector retained-mode whiteboard canvas supporting infinite pan/zoom, DPI-sharp paths,
/// all brush styles, rotated selection/8-handle resize/360-rotation adorners, and crisp PNG export.
/// </summary>
public sealed class WhiteboardSurface : FrameworkElement
{
    private readonly Dictionary<string, BitmapSource> _imageCache = new(StringComparer.OrdinalIgnoreCase);

    public WhiteboardDocument? Document { get; set; }
    public List<WhiteboardElement> LivePreviewElements { get; } = [];
    public List<LaserStrokeTrail> LaserTrails { get; } = [];

    public HashSet<string> SelectedIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? EditingTextElementId { get; set; }
    public string? HoveredEraseId { get; set; }
    public Rect? MarqueeWorldRect { get; set; }
    public bool IsMosaicMarquee { get; set; }

    public double Zoom { get; set; } = 1.0;
    public double PanX { get; set; }
    public double PanY { get; set; }

    public WpfPoint? CursorWorldPos { get; set; }
    public bool ShowEraserReticle { get; set; }
    public bool ShowBrushReticle { get; set; }
    public double ReticleWorldRadius { get; set; } = 12.0;
    public string ReticleColorHex { get; set; } = "#EF4444";

    public bool ShowRotationPill { get; set; }
    public double RotationPillDegrees { get; set; }
    public WpfPoint RotationPillWorldPos { get; set; }

    public bool RemoteCursorVisible { get; set; }
    public WpfPoint RemoteCursorWorldPos { get; set; }
    public string RemotePeerName { get; set; } = string.Empty;
    public string RemoteCursorColorHex { get; set; } = "#3B82F6";

    public WhiteboardSurface()
    {
        ClipToBounds = true;
    }

    public WpfPoint ScreenToWorld(WpfPoint screenPt) =>
        new((screenPt.X - PanX) / Zoom, (screenPt.Y - PanY) / Zoom);

    public WpfPoint WorldToScreen(WpfPoint worldPt) =>
        new(worldPt.X * Zoom + PanX, worldPt.Y * Zoom + PanY);

    public void Redraw() => InvalidateVisual();

    public void ClearImageCache() => _imageCache.Clear();

    public BitmapSource? ResolveImage(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId) || Document is null)
            return null;
        if (_imageCache.TryGetValue(assetId, out var cached))
            return cached;

        byte[]? bytes = Document.GetAsset(assetId);
        if (bytes is null || bytes.Length == 0)
            return null;

        try
        {
            using var ms = new MemoryStream(bytes);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            _imageCache[assetId] = bi;
            return bi;
        }
        catch
        {
            return null;
        }
    }

    public WpfColor? SamplePixelColor(WpfPoint screenPt)
    {
        try
        {
            int w = Math.Max(1, (int)Math.Ceiling(ActualWidth));
            int h = Math.Max(1, (int)Math.Ceiling(ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(this);

            int px = Math.Clamp((int)Math.Round(screenPt.X), 0, w - 1);
            int py = Math.Clamp((int)Math.Round(screenPt.Y), 0, h - 1);
            byte[] buf = new byte[4];
            rtb.CopyPixels(new Int32Rect(px, py, 1, 1), buf, 4, 0);
            return WpfColor.FromRgb(buf[2], buf[1], buf[0]);
        }
        catch
        {
            return null;
        }
    }

    public byte[] RenderExportPng()
    {
        var live = Document?.GetLiveElements() ?? [];
        var dpi = VisualTreeHelper.GetDpi(this);
        double scale = Math.Clamp(dpi.DpiScaleX, 1.0, 2.0);

        Rect exportWorldBounds;
        if (live.Count == 0)
        {
            exportWorldBounds = new Rect(ScreenToWorld(new WpfPoint(0, 0)),
                new WpfSize(Math.Max(800, ActualWidth / Zoom), Math.Max(500, ActualHeight / Zoom)));
        }
        else
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var el in live)
            {
                var (x0, y0, x1, y1) = WhiteboardGeometry.GetWorldAabb(el);
                double pad = Math.Max(12, el.StrokeWidth * 2);
                minX = Math.Min(minX, x0 - pad);
                minY = Math.Min(minY, y0 - pad);
                maxX = Math.Max(maxX, x1 + pad);
                maxY = Math.Max(maxY, y1 + pad);
            }
            exportWorldBounds = new Rect(minX, minY, Math.Max(64, maxX - minX), Math.Max(64, maxY - minY));
        }

        // Clamp huge export dimensions gently so large zoomed drawings never OOM
        double fitScale = Math.Min(1.0, 3200.0 / Math.Max(exportWorldBounds.Width, exportWorldBounds.Height)) * scale;
        int pixelW = Math.Max(64, (int)Math.Ceiling(exportWorldBounds.Width * fitScale));
        int pixelH = Math.Max(64, (int)Math.Ceiling(exportWorldBounds.Height * fitScale));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bgColor = GetPaperBackgroundColor(Document?.PaperStyle ?? WhiteboardPaperStyle.LightPaper);
            var bgBrush = new SolidColorBrush(bgColor);
            bgBrush.Freeze();
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, pixelW, pixelH));

            dc.PushTransform(new ScaleTransform(fitScale, fitScale));
            dc.PushTransform(new TranslateTransform(-exportWorldBounds.X, -exportWorldBounds.Y));
            foreach (var el in live)
                DrawElement(dc, el, dpi.PixelsPerDip);
            dc.Pop();
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(pixelW, pixelH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Captures the exact whiteboard world rectangle (paper background + all live elements)
    /// and applies crisp block-averaging pixelation using the specified block size.
    /// Returned PNG is committed as a normal WhiteboardElementKind.Image for zero-protocol sync & Undo/Redo.
    /// </summary>
    public (byte[] PngBytes, int PixelWidth, int PixelHeight)? CaptureMosaicRegionPng(Rect worldRect, int blockSize)
    {
        int pixelW = Math.Clamp((int)Math.Ceiling(worldRect.Width), 6, 2400);
        int pixelH = Math.Clamp((int)Math.Ceiling(worldRect.Height), 6, 2400);
        if (pixelW < 6 || pixelH < 6) return null;

        var dpi = VisualTreeHelper.GetDpi(this);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bgColor = GetPaperBackgroundColor(Document?.PaperStyle ?? WhiteboardPaperStyle.LightPaper);
            var bgBrush = new SolidColorBrush(bgColor);
            bgBrush.Freeze();
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, pixelW, pixelH));

            if (Document is not null)
            {
                dc.PushTransform(new ScaleTransform(pixelW / worldRect.Width, pixelH / worldRect.Height));
                dc.PushTransform(new TranslateTransform(-worldRect.X, -worldRect.Y));
                foreach (var el in Document.GetLiveElements())
                    DrawElement(dc, el, dpi.PixelsPerDip);
                dc.Pop();
                dc.Pop();
            }
        }

        var rtb = new RenderTargetBitmap(pixelW, pixelH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);

        int stride = pixelW * 4;
        byte[] pixels = new byte[stride * pixelH];
        rtb.CopyPixels(pixels, stride, 0);

        int step = Math.Clamp(blockSize, 4, 64);
        for (int by = 0; by < pixelH; by += step)
        {
            int bh = Math.Min(step, pixelH - by);
            for (int bx = 0; bx < pixelW; bx += step)
            {
                int bw = Math.Min(step, pixelW - bx);
                long sumB = 0, sumG = 0, sumR = 0, count = 0;
                for (int y = by; y < by + bh; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = bx; x < bx + bw; x++)
                    {
                        int idx = rowOffset + x * 4;
                        sumB += pixels[idx];
                        sumG += pixels[idx + 1];
                        sumR += pixels[idx + 2];
                        count++;
                    }
                }
                byte avgB = (byte)(sumB / Math.Max(1, count));
                byte avgG = (byte)(sumG / Math.Max(1, count));
                byte avgR = (byte)(sumR / Math.Max(1, count));

                for (int y = by; y < by + bh; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = bx; x < bx + bw; x++)
                    {
                        int idx = rowOffset + x * 4;
                        pixels[idx] = avgB;
                        pixels[idx + 1] = avgG;
                        pixels[idx + 2] = avgR;
                        pixels[idx + 3] = 255;
                    }
                }
            }
        }

        var outBmp = BitmapSource.Create(pixelW, pixelH, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(outBmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return (ms.ToArray(), pixelW, pixelH);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var dpiInfo = VisualTreeHelper.GetDpi(this);
        double pixelsPerDip = dpiInfo.PixelsPerDip;

        double viewW = ActualWidth;
        double viewH = ActualHeight;
        if (viewW <= 0 || viewH <= 0) return;

        var paper = Document?.PaperStyle ?? WhiteboardPaperStyle.LightPaper;
        DrawPaperBackground(dc, paper, viewW, viewH);

        // World Transform
        dc.PushTransform(new TranslateTransform(PanX, PanY));
        dc.PushTransform(new ScaleTransform(Zoom, Zoom));

        var elements = Document?.GetLiveElements() ?? [];
        foreach (var el in elements)
        {
            if (string.Equals(el.Id, EditingTextElementId, StringComparison.OrdinalIgnoreCase))
                continue;
            DrawElement(dc, el, pixelsPerDip);
        }

        foreach (var preview in LivePreviewElements)
            DrawElement(dc, preview, pixelsPerDip);

        // Hover highlight during Whole-Object Erase
        if (!string.IsNullOrWhiteSpace(HoveredEraseId))
        {
            var hovered = elements.FirstOrDefault(e => string.Equals(e.Id, HoveredEraseId, StringComparison.OrdinalIgnoreCase));
            if (hovered is not null)
                DrawHoverEraseOutline(dc, hovered);
        }

        // Laser pointer decaying trails
        DrawLaserTrails(dc);

        // Selected objects transform box (supports multi-select & every split stroke fragment)
        var selected = elements.Where(e => SelectedIds.Contains(e.Id)).ToList();
        if (selected.Count == 1)
            DrawSingleSelectionAdorner(dc, selected[0], pixelsPerDip);
        else if (selected.Count > 1)
            DrawMultiSelectionAdorner(dc, selected, pixelsPerDip);

        // Marquee drag box
        if (MarqueeWorldRect is { Width: > 1, Height: > 1 } mRect)
        {
            var fill = new SolidColorBrush(IsMosaicMarquee
                ? WpfColor.FromArgb(36, 6, 182, 212)
                : WpfColor.FromArgb(32, 59, 130, 246));
            fill.Freeze();
            var penColor = IsMosaicMarquee
                ? WpfColor.FromRgb(34, 211, 238)
                : WpfColor.FromRgb(59, 130, 246);
            var stroke = CreateScaledPen(penColor, 1.4 / Zoom, DashStyles.Dash);
            dc.DrawRectangle(fill, stroke, mRect);
        }

        // Brush / Eraser cursor reticle (always razor-sharp & matched to exact cut radius!)
        if (CursorWorldPos is { } cPos)
        {
            if (ShowEraserReticle)
            {
                var ringColor = paper == WhiteboardPaperStyle.DarkCanvas ? Colors.White : WpfColor.FromRgb(30, 41, 59);
                var fill = new SolidColorBrush(WpfColor.FromArgb(24, 239, 68, 68));
                fill.Freeze();
                var pen = CreateScaledPen(ringColor, 1.4 / Zoom, null);
                dc.DrawEllipse(fill, pen, cPos, ReticleWorldRadius, ReticleWorldRadius);
            }
            else if (ShowBrushReticle)
            {
                var c = ParseColor(ReticleColorHex);
                var pen = CreateScaledPen(c, 1.2 / Zoom, null);
                dc.DrawEllipse(null, pen, cPos, ReticleWorldRadius, ReticleWorldRadius);
            }
        }

        // Live rotation degrees badge
        if (ShowRotationPill)
            DrawWorldBadge(dc, $"{Math.Round(RotationPillDegrees):0}°", RotationPillWorldPos, WpfColor.FromRgb(17, 24, 39), Colors.White, pixelsPerDip);

        // Remote peer live cursor + name pill
        if (RemoteCursorVisible)
            DrawRemoteCursor(dc, pixelsPerDip);

        dc.Pop(); // Scale
        dc.Pop(); // Translate
    }

    private static WpfColor GetPaperBackgroundColor(WhiteboardPaperStyle style) => style switch
    {
        WhiteboardPaperStyle.DarkCanvas => WpfColor.FromRgb(20, 24, 33),
        _ => WpfColor.FromRgb(250, 251, 253)
    };

    private void DrawPaperBackground(DrawingContext dc, WhiteboardPaperStyle paper, double viewW, double viewH)
    {
        var bg = new SolidColorBrush(GetPaperBackgroundColor(paper));
        bg.Freeze();
        dc.DrawRectangle(bg, null, new Rect(0, 0, viewW, viewH));

        if (paper is not (WhiteboardPaperStyle.GridPaper or WhiteboardPaperStyle.DotPaper))
            return;

        double step = 32.0 * Zoom;
        while (step < 14) step *= 2;
        while (step > 96) step *= 0.5;

        double startX = ((PanX % step) + step) % step;
        double startY = ((PanY % step) + step) % step;

        if (paper == WhiteboardPaperStyle.GridPaper)
        {
            var gridPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(26, 100, 116, 139)), 1.0);
            gridPen.Freeze();
            for (double x = startX; x < viewW; x += step)
                dc.DrawLine(gridPen, new WpfPoint(x, 0), new WpfPoint(x, viewH));
            for (double y = startY; y < viewH; y += step)
                dc.DrawLine(gridPen, new WpfPoint(0, y), new WpfPoint(viewW, y));
        }
        else
        {
            var dotBrush = new SolidColorBrush(WpfColor.FromArgb(88, 148, 163, 184));
            dotBrush.Freeze();
            for (double x = startX; x < viewW; x += step)
            {
                for (double y = startY; y < viewH; y += step)
                    dc.DrawEllipse(dotBrush, null, new WpfPoint(x, y), 1.35, 1.35);
            }
        }
    }

    private void DrawElement(DrawingContext dc, WhiteboardElement el, double pixelsPerDip)
    {
        double cx = el.X + el.Width * 0.5;
        double cy = el.Y + el.Height * 0.5;
        bool hasTransform = Math.Abs(el.RotationDeg) > 1e-4 || el.FlipX || el.FlipY;
        if (hasTransform)
        {
            var tg = new TransformGroup();
            if (el.FlipX || el.FlipY)
                tg.Children.Add(new ScaleTransform(el.FlipX ? -1 : 1, el.FlipY ? -1 : 1, cx, cy));
            if (Math.Abs(el.RotationDeg) > 1e-4)
                tg.Children.Add(new RotateTransform(el.RotationDeg, cx, cy));
            dc.PushTransform(tg);
        }

        switch (el.Kind)
        {
            case WhiteboardElementKind.Stroke:
                DrawStrokeElement(dc, el);
                break;
            case WhiteboardElementKind.Line:
            case WhiteboardElementKind.Arrow:
                DrawLineOrArrowElement(dc, el);
                break;
            case WhiteboardElementKind.Rect:
            case WhiteboardElementKind.Ellipse:
                DrawRectOrEllipseElement(dc, el);
                break;
            case WhiteboardElementKind.Callout:
                DrawCalloutElement(dc, el, pixelsPerDip);
                break;
            case WhiteboardElementKind.Text:
                DrawTextElement(dc, el, pixelsPerDip);
                break;
            case WhiteboardElementKind.Image:
                DrawImageElement(dc, el);
                break;
        }

        if (hasTransform)
            dc.Pop();
    }

    private static WpfPoint LocalNormalizedToCanvas(WhiteboardElement el, WhiteboardPoint pt) =>
        new(el.X + pt.X * Math.Max(2.0, el.Width), el.Y + pt.Y * Math.Max(2.0, el.Height));

    private void DrawStrokeElement(DrawingContext dc, WhiteboardElement el)
    {
        if (el.Points.Count == 0) return;

        var baseColor = ParseColor(el.StrokeColorHex);
        byte alpha = (byte)Math.Clamp((int)Math.Round(el.Opacity * 255), 10, 255);
        double sw = Math.Max(1.0, el.StrokeWidth);

        if (el.BrushStyle == WhiteboardBrushStyle.Highlighter)
        {
            alpha = (byte)Math.Clamp((int)Math.Round(Math.Min(el.Opacity, 0.42) * 255), 25, 130);
            sw *= 2.2;
        }

        var col = WpfColor.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);
        var pts = el.Points.Select(p => LocalNormalizedToCanvas(el, p)).ToList();

        if (pts.Count == 1)
        {
            var brush = new SolidColorBrush(col);
            brush.Freeze();
            dc.DrawEllipse(brush, null, pts[0], sw * 0.5, sw * 0.5);
            return;
        }

        if (el.BrushStyle == WhiteboardBrushStyle.Neon)
        {
            var outer = CreatePen(WpfColor.FromArgb((byte)(alpha * 0.25), baseColor.R, baseColor.G, baseColor.B), sw * 2.5, null);
            var mid = CreatePen(WpfColor.FromArgb((byte)(alpha * 0.55), baseColor.R, baseColor.G, baseColor.B), sw * 1.4, null);
            var core = CreatePen(WpfColor.FromArgb(alpha, (byte)Math.Min(255, baseColor.R + 120), (byte)Math.Min(255, baseColor.G + 120), (byte)Math.Min(255, baseColor.B + 120)), Math.Max(1.2, sw * 0.55), null);
            var geo = BuildSmoothGeometry(pts);
            dc.DrawGeometry(null, outer, geo);
            dc.DrawGeometry(null, mid, geo);
            dc.DrawGeometry(null, core, geo);
            return;
        }

        if (el.BrushStyle == WhiteboardBrushStyle.Calligraphy && pts.Count >= 2)
        {
            var brush = new SolidColorBrush(col);
            brush.Freeze();
            for (int i = 0; i < pts.Count - 1; i++)
            {
                double p0 = el.Points[i].P;
                double p1 = el.Points[i + 1].P;
                double segW = Math.Max(1.0, sw * ((p0 + p1) * 0.5));
                var pen = CreatePen(col, segW, null);
                dc.DrawLine(pen, pts[i], pts[i + 1]);
            }
            return;
        }

        if (el.BrushStyle == WhiteboardBrushStyle.Chalk)
        {
            var rng = new Random(el.Id.GetHashCode(StringComparison.Ordinal));
            var mainBrush = new SolidColorBrush(WpfColor.FromArgb((byte)(alpha * 0.65), baseColor.R, baseColor.G, baseColor.B));
            mainBrush.Freeze();
            for (int i = 0; i < pts.Count - 1; i++)
            {
                var a = pts[i];
                var b = pts[i + 1];
                double dist = (b - a).Length;
                int steps = Math.Max(1, (int)Math.Ceiling(dist / Math.Max(1.5, sw * 0.25)));
                for (int s = 0; s <= steps; s++)
                {
                    double t = (double)s / steps;
                    double mx = a.X + (b.X - a.X) * t;
                    double my = a.Y + (b.Y - a.Y) * t;
                    for (int g = 0; g < 3; g++)
                    {
                        double ox = (rng.NextDouble() - 0.5) * sw * 0.85;
                        double oy = (rng.NextDouble() - 0.5) * sw * 0.85;
                        double gr = Math.Max(0.8, sw * (0.22 + rng.NextDouble() * 0.26));
                        dc.DrawEllipse(mainBrush, null, new WpfPoint(mx + ox, my + oy), gr, gr);
                    }
                }
            }
            return;
        }

        DashStyle? dash = el.BrushStyle switch
        {
            WhiteboardBrushStyle.Dashed => new DashStyle([3.5, 2.2], 0),
            WhiteboardBrushStyle.Dotted => new DashStyle([0.05, 2.1], 0),
            WhiteboardBrushStyle.DashDot => new DashStyle([3.5, 2.0, 0.05, 2.0], 0),
            _ => null
        };

        var strokePen = CreatePen(col, sw, dash);
        dc.DrawGeometry(null, strokePen, BuildSmoothGeometry(pts));
    }

    private void DrawLineOrArrowElement(DrawingContext dc, WhiteboardElement el)
    {
        var p0 = el.Points.Count >= 2 ? LocalNormalizedToCanvas(el, el.Points[0]) : new WpfPoint(el.X, el.Y);
        var p1 = el.Points.Count >= 2 ? LocalNormalizedToCanvas(el, el.Points[^1]) : new WpfPoint(el.X + el.Width, el.Y + el.Height);

        var baseColor = ParseColor(el.StrokeColorHex);
        byte alpha = (byte)Math.Clamp((int)Math.Round(el.Opacity * 255), 10, 255);
        var col = WpfColor.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);
        var dash = GetDashStyleForBrush(el.BrushStyle);
        var pen = CreatePen(col, el.StrokeWidth, dash);
        dc.DrawLine(pen, p0, p1);

        if (el.Kind == WhiteboardElementKind.Arrow)
        {
            double angle = Math.Atan2(p1.Y - p0.Y, p1.X - p0.X);
            double headLen = Math.Clamp(el.StrokeWidth * 3.8 + 8, 12, 34);
            double spread = 0.45;
            var leftPt = new WpfPoint(p1.X - headLen * Math.Cos(angle - spread), p1.Y - headLen * Math.Sin(angle - spread));
            var rightPt = new WpfPoint(p1.X - headLen * Math.Cos(angle + spread), p1.Y - headLen * Math.Sin(angle + spread));

            var headGeo = new StreamGeometry();
            using (var ctx = headGeo.Open())
            {
                ctx.BeginFigure(p1, true, true);
                ctx.LineTo(leftPt, true, false);
                ctx.LineTo(rightPt, true, false);
            }
            headGeo.Freeze();
            var fillBrush = new SolidColorBrush(col);
            fillBrush.Freeze();
            dc.DrawGeometry(fillBrush, null, headGeo);
        }
    }

    private void DrawRectOrEllipseElement(DrawingContext dc, WhiteboardElement el)
    {
        var baseColor = ParseColor(el.StrokeColorHex);
        byte strokeAlpha = (byte)Math.Clamp((int)Math.Round(el.Opacity * 255), 10, 255);
        var strokeCol = WpfColor.FromArgb(strokeAlpha, baseColor.R, baseColor.G, baseColor.B);
        var pen = CreatePen(strokeCol, el.StrokeWidth, GetDashStyleForBrush(el.BrushStyle));

        SolidColorBrush? fillBrush = null;
        if (el.FillMode == WhiteboardShapeFill.Tinted)
        {
            var fc = ParseColor(el.FillColorHex);
            fillBrush = new SolidColorBrush(WpfColor.FromArgb((byte)Math.Min(75, (int)strokeAlpha), fc.R, fc.G, fc.B));
            fillBrush.Freeze();
        }
        else if (el.FillMode == WhiteboardShapeFill.Solid)
        {
            var fc = ParseColor(el.FillColorHex);
            fillBrush = new SolidColorBrush(WpfColor.FromArgb(strokeAlpha, fc.R, fc.G, fc.B));
            fillBrush.Freeze();
        }

        var rect = new Rect(el.X, el.Y, Math.Max(2, el.Width), Math.Max(2, el.Height));
        if (el.Kind == WhiteboardElementKind.Rect)
            dc.DrawRoundedRectangle(fillBrush, pen, rect, 4, 4);
        else
            dc.DrawEllipse(fillBrush, pen, new WpfPoint(rect.X + rect.Width * 0.5, rect.Y + rect.Height * 0.5), rect.Width * 0.5, rect.Height * 0.5);
    }

    private void DrawCalloutElement(DrawingContext dc, WhiteboardElement el, double pixelsPerDip)
    {
        var c = ParseColor(el.StrokeColorHex);
        byte alpha = (byte)Math.Clamp((int)Math.Round(el.Opacity * 255), 10, 255);
        var fill = new SolidColorBrush(WpfColor.FromArgb(alpha, c.R, c.G, c.B));
        fill.Freeze();
        var border = new WpfPen(WpfBrushes.White, 2.0);
        border.Freeze();

        double cx = el.X + el.Width * 0.5;
        double cy = el.Y + el.Height * 0.5;
        double rx = Math.Max(10, el.Width * 0.5);
        double ry = Math.Max(10, el.Height * 0.5);
        dc.DrawEllipse(fill, border, new WpfPoint(cx, cy), rx, ry);

        var ft = new FormattedText(
            el.CalloutNumber.ToString(CultureInfo.InvariantCulture),
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(new WpfFontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            Math.Clamp(Math.Min(el.Width, el.Height) * 0.54, 10, 72),
            WpfBrushes.White,
            pixelsPerDip);

        dc.DrawText(ft, new WpfPoint(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
    }

    private void DrawTextElement(DrawingContext dc, WhiteboardElement el, double pixelsPerDip)
    {
        double w = Math.Max(24, el.Width);
        double h = Math.Max(24, el.Height);

        if (el.HasTextBackground)
        {
            var bgCol = ParseColor(el.TextBackgroundHex);
            var bg = new SolidColorBrush(WpfColor.FromArgb((byte)Math.Clamp((int)(el.Opacity * 235), 20, 255), bgCol.R, bgCol.G, bgCol.B));
            bg.Freeze();
            var bd = CreatePen(WpfColor.FromArgb(60, 0, 0, 0), 1.0, null);
            dc.DrawRoundedRectangle(bg, bd, new Rect(el.X, el.Y, w, h), 8, 8);
        }

        var c = ParseColor(el.StrokeColorHex);
        var fgColor = WpfColor.FromArgb((byte)Math.Clamp((int)(el.Opacity * 255), 10, 255), c.R, c.G, c.B);
        string displayText = string.IsNullOrEmpty(el.Text) ? "雙擊編輯文字" : el.Text;
        string fam = string.IsNullOrWhiteSpace(el.FontFamily) ? "Microsoft JhengHei UI" : el.FontFamily;
        double fontSize = Math.Clamp(el.FontSize, 8, 120);
        double maxTextW = Math.Max(24, w - 12);

        if (ColorEmojiRenderer.ContainsEmoji(displayText))
        {
            double renderScale = Math.Clamp(Zoom * pixelsPerDip * 1.5, 2.0, 4.0);
            var rich = ColorEmojiRenderer.RenderTextBlockWithColorEmoji(
                displayText, fam, fontSize, el.FontBold, el.FontItalic, fgColor, maxTextW, renderScale);
            if (rich.HasValue)
            {
                dc.DrawImage(rich.Value.Bitmap, new Rect(el.X + 6, el.Y + 4, rich.Value.LogicalWidth, rich.Value.LogicalHeight));
                return;
            }
        }

        var fg = new SolidColorBrush(fgColor);
        fg.Freeze();

        var ft = new FormattedText(
            displayText,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(
                new WpfFontFamily(fam),
                el.FontItalic ? FontStyles.Italic : FontStyles.Normal,
                el.FontBold ? FontWeights.Bold : FontWeights.Normal,
                FontStretches.Normal),
            fontSize,
            fg,
            pixelsPerDip)
        {
            MaxTextWidth = maxTextW,
            Trimming = TextTrimming.None
        };

        dc.DrawText(ft, new WpfPoint(el.X + 6, el.Y + 4));
    }

    private void DrawImageElement(DrawingContext dc, WhiteboardElement el)
    {
        var rect = new Rect(el.X, el.Y, Math.Max(4, el.Width), Math.Max(4, el.Height));
        var bmp = ResolveImage(el.ImageAssetId);
        if (bmp is not null)
        {
            dc.DrawImage(bmp, rect);
        }
        else
        {
            var ph = new SolidColorBrush(WpfColor.FromArgb(40, 148, 163, 184));
            ph.Freeze();
            var bd = CreatePen(WpfColor.FromRgb(148, 163, 184), 1.5, DashStyles.Dash);
            dc.DrawRectangle(ph, bd, rect);
        }
    }

    private void DrawLaserTrails(DrawingContext dc)
    {
        var now = DateTime.UtcNow;
        foreach (var trail in LaserTrails)
        {
            if (trail.Points.Count < 2) continue;
            double ageSec = (now - trail.LastUpdatedUtc).TotalSeconds;
            double fade = Math.Clamp(1.0 - (ageSec / 1.8), 0.0, 1.0);
            if (fade <= 0.02) continue;

            var c = ParseColor(trail.ColorHex);
            var glowPen = CreatePen(WpfColor.FromArgb((byte)(fade * 95), c.R, c.G, c.B), 10.0 / Math.Sqrt(Zoom), null);
            var corePen = CreatePen(WpfColor.FromArgb((byte)(fade * 255), 255, 255, 255), 3.0 / Math.Sqrt(Zoom), null);
            var geo = BuildSmoothGeometry(trail.Points);
            dc.DrawGeometry(null, glowPen, geo);
            dc.DrawGeometry(null, corePen, geo);
        }
    }

    private void DrawHoverEraseOutline(DrawingContext dc, WhiteboardElement el)
    {
        var (x0, y0, x1, y1) = WhiteboardGeometry.GetWorldAabb(el);
        var pen = CreateScaledPen(WpfColor.FromRgb(239, 68, 68), 2.0 / Zoom, DashStyles.Dash);
        var fill = new SolidColorBrush(WpfColor.FromArgb(24, 239, 68, 68));
        fill.Freeze();
        dc.DrawRoundedRectangle(fill, pen, new Rect(x0 - 4 / Zoom, y0 - 4 / Zoom, (x1 - x0) + 8 / Zoom, (y1 - y0) + 8 / Zoom), 4 / Zoom, 4 / Zoom);
    }

    private void DrawSingleSelectionAdorner(DrawingContext dc, WhiteboardElement el, double pixelsPerDip)
    {
        double cx = el.X + el.Width * 0.5;
        double cy = el.Y + el.Height * 0.5;
        if (Math.Abs(el.RotationDeg) > 1e-4)
            dc.PushTransform(new RotateTransform(el.RotationDeg, cx, cy));

        var boxColor = el.IsLocked ? WpfColor.FromRgb(245, 158, 11) : WpfColor.FromRgb(59, 130, 246);
        var pen = CreateScaledPen(boxColor, 1.6 / Zoom, el.IsLocked ? DashStyles.Dot : null);
        var rect = new Rect(el.X, el.Y, Math.Max(2, el.Width), Math.Max(2, el.Height));
        dc.DrawRectangle(null, pen, rect);

        if (!el.IsLocked)
        {
            double handleHalf = 4.5 / Zoom;
            double rotStem = 22.0 / Zoom;
            double rotR = 5.5 / Zoom;

            // Stem & Top Rotate Handle
            var topMid = new WpfPoint(cx, rect.Top);
            var rotCenter = new WpfPoint(cx, rect.Top - rotStem);
            dc.DrawLine(pen, topMid, rotCenter);

            var handleFill = WpfBrushes.White;
            var handlePen = CreateScaledPen(boxColor, 1.5 / Zoom, null);
            dc.DrawEllipse(handleFill, handlePen, rotCenter, rotR, rotR);

            // Subtle 4-corner outer rotation affordance dots so users can rotate from any corner too
            DrawCornerRotationHints(dc, rect, boxColor);

            // 8 Resize Handles
            foreach (var (_, pt) in GetHandlePoints(rect))
            {
                dc.DrawRoundedRectangle(handleFill, handlePen,
                    new Rect(pt.X - handleHalf, pt.Y - handleHalf, handleHalf * 2, handleHalf * 2),
                    1.5 / Zoom, 1.5 / Zoom);
            }
        }
        else
        {
            DrawWorldBadge(dc, "🔒 已鎖定", new WpfPoint(rect.Left, rect.Top - 22 / Zoom),
                WpfColor.FromRgb(245, 158, 11), Colors.White, pixelsPerDip);
        }

        if (Math.Abs(el.RotationDeg) > 1e-4)
            dc.Pop();
    }

    private void DrawMultiSelectionAdorner(DrawingContext dc, List<WhiteboardElement> selected, double pixelsPerDip)
    {
        var unionRect = GetGroupWorldAabb(selected);
        var boxColor = WpfColor.FromRgb(99, 102, 241);
        var pen = CreateScaledPen(boxColor, 1.6 / Zoom, DashStyles.Dash);
        dc.DrawRectangle(null, pen, unionRect);

        double handleHalf = 4.5 / Zoom;
        double rotStem = 22.0 / Zoom;
        double rotR = 5.5 / Zoom;
        double cx = unionRect.X + unionRect.Width * 0.5;
        var topMid = new WpfPoint(cx, unionRect.Top);
        var rotCenter = new WpfPoint(cx, unionRect.Top - rotStem);
        dc.DrawLine(pen, topMid, rotCenter);

        var handlePen = CreateScaledPen(boxColor, 1.5 / Zoom, null);
        dc.DrawEllipse(WpfBrushes.White, handlePen, rotCenter, rotR, rotR);
        DrawCornerRotationHints(dc, unionRect, boxColor);
        foreach (var (_, pt) in GetHandlePoints(unionRect))
        {
            dc.DrawRoundedRectangle(WpfBrushes.White, handlePen,
                new Rect(pt.X - handleHalf, pt.Y - handleHalf, handleHalf * 2, handleHalf * 2),
                1.5 / Zoom, 1.5 / Zoom);
        }

        DrawWorldBadge(dc, $"已選 {selected.Count} 項", new WpfPoint(unionRect.Left, unionRect.Bottom + 6 / Zoom),
            boxColor, Colors.White, pixelsPerDip);
    }

    private void DrawRemoteCursor(DrawingContext dc, double pixelsPerDip)
    {
        var col = ParseColor(RemoteCursorColorHex);
        var fill = new SolidColorBrush(col);
        fill.Freeze();
        var stroke = CreateScaledPen(Colors.White, 1.5 / Zoom, null);

        double s = 14.0 / Zoom;
        var p = RemoteCursorWorldPos;
        var arrowGeo = new StreamGeometry();
        using (var ctx = arrowGeo.Open())
        {
            ctx.BeginFigure(p, true, true);
            ctx.LineTo(new WpfPoint(p.X + s * 0.85, p.Y + s * 0.55), true, false);
            ctx.LineTo(new WpfPoint(p.X + s * 0.42, p.Y + s * 0.62), true, false);
            ctx.LineTo(new WpfPoint(p.X + s * 0.28, p.Y + s * 1.05), true, false);
        }
        arrowGeo.Freeze();
        dc.DrawGeometry(fill, stroke, arrowGeo);

        string label = string.IsNullOrWhiteSpace(RemotePeerName) ? "對方" : RemotePeerName;
        DrawWorldBadge(dc, label, new WpfPoint(p.X + 14 / Zoom, p.Y + 14 / Zoom), col, Colors.White, pixelsPerDip);
    }

    private void DrawWorldBadge(DrawingContext dc, string text, WpfPoint worldPos, WpfColor bgCol, WpfColor fgCol, double pixelsPerDip)
    {
        var fg = new SolidColorBrush(fgCol);
        fg.Freeze();
        var bg = new SolidColorBrush(bgCol);
        bg.Freeze();
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface("Microsoft JhengHei UI"),
            11.0 / Zoom,
            fg,
            pixelsPerDip);

        double padX = 6 / Zoom;
        double padY = 2.5 / Zoom;
        dc.DrawRoundedRectangle(bg, null,
            new Rect(worldPos.X, worldPos.Y, ft.Width + padX * 2, ft.Height + padY * 2),
            4 / Zoom, 4 / Zoom);
        dc.DrawText(ft, new WpfPoint(worldPos.X + padX, worldPos.Y + padY));
    }

    public static Rect GetGroupWorldAabb(IReadOnlyList<WhiteboardElement> items)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var el in items)
        {
            var (x0, y0, x1, y1) = WhiteboardGeometry.GetWorldAabb(el);
            minX = Math.Min(minX, x0);
            minY = Math.Min(minY, y0);
            maxX = Math.Max(maxX, x1);
            maxY = Math.Max(maxY, y1);
        }
        return new Rect(minX, minY, Math.Max(2, maxX - minX), Math.Max(2, maxY - minY));
    }

    public static IEnumerable<(TransformHandleKind Kind, WpfPoint Pos)> GetHandlePoints(Rect r)
    {
        double mx = r.X + r.Width * 0.5;
        double my = r.Y + r.Height * 0.5;
        yield return (TransformHandleKind.TopLeft, r.TopLeft);
        yield return (TransformHandleKind.Top, new WpfPoint(mx, r.Top));
        yield return (TransformHandleKind.TopRight, r.TopRight);
        yield return (TransformHandleKind.Right, new WpfPoint(r.Right, my));
        yield return (TransformHandleKind.BottomRight, r.BottomRight);
        yield return (TransformHandleKind.Bottom, new WpfPoint(mx, r.Bottom));
        yield return (TransformHandleKind.BottomLeft, r.BottomLeft);
        yield return (TransformHandleKind.Left, new WpfPoint(r.Left, my));
    }

    private void DrawCornerRotationHints(DrawingContext dc, Rect r, WpfColor boxColor)
    {
        double off = 13.0 / Zoom;
        double dotR = 2.6 / Zoom;
        var hintFill = new SolidColorBrush(WpfColor.FromArgb(165, boxColor.R, boxColor.G, boxColor.B));
        hintFill.Freeze();
        var hintPen = CreateScaledPen(Colors.White, 0.9 / Zoom, null);

        dc.DrawEllipse(hintFill, hintPen, new WpfPoint(r.Left - off, r.Top - off), dotR, dotR);
        dc.DrawEllipse(hintFill, hintPen, new WpfPoint(r.Right + off, r.Top - off), dotR, dotR);
        dc.DrawEllipse(hintFill, hintPen, new WpfPoint(r.Left - off, r.Bottom + off), dotR, dotR);
        dc.DrawEllipse(hintFill, hintPen, new WpfPoint(r.Right + off, r.Bottom + off), dotR, dotR);
    }

    public TransformHandleKind HitTestSelectionHandles(IReadOnlyList<WhiteboardElement> selected, WpfPoint worldPt)
    {
        if (selected.Count == 0) return TransformHandleKind.None;

        if (selected.Count == 1)
        {
            var el = selected[0];
            if (el.IsLocked)
            {
                var (lx, ly) = WhiteboardGeometry.TransformWorldToBoxLocal(el, worldPt.X, worldPt.Y);
                return lx >= 0 && lx <= el.Width && ly >= 0 && ly <= el.Height
                    ? TransformHandleKind.Body
                    : TransformHandleKind.None;
            }

            var (localX, localY) = WhiteboardGeometry.TransformWorldToBoxLocal(el, worldPt.X, worldPt.Y);
            return HitTestBoxHandles(
                new Rect(0, 0, Math.Max(2, el.Width), Math.Max(2, el.Height)),
                new WpfPoint(localX, localY));
        }

        return HitTestBoxHandles(GetGroupWorldAabb(selected), worldPt);
    }

    private TransformHandleKind HitTestBoxHandles(Rect box, WpfPoint pt)
    {
        double hitR = 9.0 / Zoom;
        double rotStem = 22.0 / Zoom;

        var rotPos = new WpfPoint(box.X + box.Width * 0.5, box.Top - rotStem);
        if ((pt - rotPos).Length <= hitR + 3 / Zoom)
            return TransformHandleKind.Rotate;

        // 8 Resize handles first (exact square corners & edges)
        foreach (var (kind, hp) in GetHandlePoints(box))
        {
            if ((pt - hp).Length <= hitR)
                return kind;
        }

        // Figma-style 4-corner rotation zones just outside each corner (outer ring or corner rotation hint dot)
        if (!box.Contains(pt))
        {
            double cornerOuterR = 26.0 / Zoom;
            WpfPoint[] corners = [box.TopLeft, box.TopRight, box.BottomLeft, box.BottomRight];
            foreach (var c in corners)
            {
                double d = (pt - c).Length;
                if (d > hitR && d <= cornerOuterR)
                    return TransformHandleKind.Rotate;
            }
        }

        return box.Contains(pt) ? TransformHandleKind.Body : TransformHandleKind.None;
    }

    private static StreamGeometry BuildSmoothGeometry(IReadOnlyList<WpfPoint> pts)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        ctx.BeginFigure(pts[0], false, false);
        if (pts.Count == 2)
        {
            ctx.LineTo(pts[1], true, true);
        }
        else
        {
            for (int i = 1; i < pts.Count - 1; i++)
            {
                var mid = new WpfPoint((pts[i].X + pts[i + 1].X) * 0.5, (pts[i].Y + pts[i + 1].Y) * 0.5);
                ctx.QuadraticBezierTo(pts[i], mid, true, true);
            }
            ctx.LineTo(pts[^1], true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static DashStyle? GetDashStyleForBrush(WhiteboardBrushStyle style) => style switch
    {
        WhiteboardBrushStyle.Dashed => new DashStyle([3.5, 2.2], 0),
        WhiteboardBrushStyle.Dotted => new DashStyle([0.05, 2.1], 0),
        WhiteboardBrushStyle.DashDot => new DashStyle([3.5, 2.0, 0.05, 2.0], 0),
        _ => null
    };

    private static WpfPen CreatePen(WpfColor color, double thickness, DashStyle? dash)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new WpfPen(brush, Math.Max(0.8, thickness))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        if (dash is not null)
        {
            pen.DashStyle = dash;
            pen.DashCap = PenLineCap.Round;
        }
        pen.Freeze();
        return pen;
    }

    private static WpfPen CreateScaledPen(WpfColor color, double thickness, DashStyle? dash)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new WpfPen(brush, Math.Max(0.25, thickness)) { DashStyle = dash };
        pen.Freeze();
        return pen;
    }

    private static WpfColor ParseColor(string? hex)
    {
        try
        {
            return (WpfColor)WpfColorConverter.ConvertFromString(hex ?? "#EF4444");
        }
        catch
        {
            return Colors.Red;
        }
    }
}
