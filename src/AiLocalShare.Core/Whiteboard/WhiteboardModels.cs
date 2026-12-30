namespace AiLocalShare.Core.Whiteboard;

public enum WhiteboardTool
{
    Select,
    Pen,
    Calligraphy,
    Highlighter,
    DashedPen,
    DottedPen,
    DashDotPen,
    NeonPen,
    ChalkPen,
    EraserCut,
    EraserWhole,
    Laser,
    Line,
    Arrow,
    Rect,
    Ellipse,
    Callout,
    Text,
    Eyedropper,
    Mosaic
}

public enum WhiteboardBrushStyle
{
    Solid,
    Calligraphy,
    Highlighter,
    Dashed,
    Dotted,
    DashDot,
    Neon,
    Chalk
}

public enum WhiteboardShapeFill
{
    None,
    Tinted,
    Solid
}

public enum WhiteboardElementKind
{
    Stroke,
    Line,
    Arrow,
    Rect,
    Ellipse,
    Callout,
    Text,
    Image
}

public enum WhiteboardPaperStyle
{
    LightPaper,
    DarkCanvas,
    GridPaper,
    DotPaper
}

public sealed class WhiteboardPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public double P { get; set; } = 1.0; // Normalized pressure/velocity factor (0.35 .. 1.45)

    public WhiteboardPoint() { }
    public WhiteboardPoint(double x, double y, double p = 1.0)
    {
        X = x;
        Y = y;
        P = p;
    }

    public WhiteboardPoint Clone() => new(X, Y, P);
}

public sealed class WhiteboardElement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string AuthorDeviceId { get; set; } = string.Empty;
    public WhiteboardElementKind Kind { get; set; }
    public int ZIndex { get; set; }
    public long UpdatedUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public bool IsDeleted { get; set; }
    public bool IsLocked { get; set; }

    // Unified world-space transformable bounding box (applies to every object & split stroke fragment!)
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 1;
    public double Height { get; set; } = 1;
    public double RotationDeg { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }

    // Stroke & Shape Styling
    public string StrokeColorHex { get; set; } = "#EF4444";
    public double StrokeWidth { get; set; } = 4.0;
    public double Opacity { get; set; } = 1.0;
    public WhiteboardBrushStyle BrushStyle { get; set; } = WhiteboardBrushStyle.Solid;
    public WhiteboardShapeFill FillMode { get; set; } = WhiteboardShapeFill.None;
    public string FillColorHex { get; set; } = "#EF4444";

    // Normalized [0..1] geometry points relative to (X, Y, Width, Height)
    public List<WhiteboardPoint> Points { get; set; } = [];

    // Text Box fields
    public string Text { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Microsoft JhengHei UI";
    public double FontSize { get; set; } = 18;
    public bool FontBold { get; set; }
    public bool FontItalic { get; set; }
    public bool HasTextBackground { get; set; }
    public string TextBackgroundHex { get; set; } = "#FEF08A";

    // Callout badge number (1, 2, 3...)
    public int CalloutNumber { get; set; } = 1;

    // Image / Screenshot Asset reference
    public string? ImageAssetId { get; set; }
    public int NaturalWidth { get; set; }
    public int NaturalHeight { get; set; }

    public WhiteboardElement Clone(bool preserveId = true)
    {
        return new WhiteboardElement
        {
            Id = preserveId ? Id : Guid.NewGuid().ToString("N"),
            AuthorDeviceId = AuthorDeviceId,
            Kind = Kind,
            ZIndex = ZIndex,
            UpdatedUnixMs = UpdatedUnixMs,
            IsDeleted = IsDeleted,
            IsLocked = IsLocked,
            X = X,
            Y = Y,
            Width = Width,
            Height = Height,
            RotationDeg = RotationDeg,
            FlipX = FlipX,
            FlipY = FlipY,
            StrokeColorHex = StrokeColorHex,
            StrokeWidth = StrokeWidth,
            Opacity = Opacity,
            BrushStyle = BrushStyle,
            FillMode = FillMode,
            FillColorHex = FillColorHex,
            Points = Points.Select(p => p.Clone()).ToList(),
            Text = Text,
            FontFamily = FontFamily,
            FontSize = FontSize,
            FontBold = FontBold,
            FontItalic = FontItalic,
            HasTextBackground = HasTextBackground,
            TextBackgroundHex = TextBackgroundHex,
            CalloutNumber = CalloutNumber,
            ImageAssetId = ImageAssetId,
            NaturalWidth = NaturalWidth,
            NaturalHeight = NaturalHeight
        };
    }
}

public enum WhiteboardOpType
{
    StrokePreview,     // Streaming live stroke points while mouse is down (no undo entry until Commit)
    UpsertElement,     // Commit/Add/Transform/Edit element (with optional BeforeState for Undo)
    BatchUpsert,       // Multi-select move/resize/rotate/duplicate/cut (eraser split!)
    ClearCanvas
}

public sealed class WhiteboardOpMessage
{
    public string OpId { get; set; } = Guid.NewGuid().ToString("N");
    public string AuthorDeviceId { get; set; } = string.Empty;
    public WhiteboardOpType OpType { get; set; }
    public List<WhiteboardElement> Elements { get; set; } = [];
    public List<WhiteboardElement> BeforeStates { get; set; } = [];
    public bool IsUndoOrRedoReplay { get; set; }
}

public sealed class WhiteboardSnapshotMessage
{
    public List<WhiteboardElement> Elements { get; set; } = [];
    public WhiteboardPaperStyle PaperStyle { get; set; } = WhiteboardPaperStyle.LightPaper;
}
