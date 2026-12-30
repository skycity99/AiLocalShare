using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AiLocalShare.App.Services;
using AiLocalShare.Core.Models;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfRectangle = System.Windows.Shapes.Rectangle;

namespace AiLocalShare.App.Views;

public enum CaptureEditorAction
{
    Cancel,
    SendToChat,
    PasteToWhiteboard,
    CopyToClipboard,
    SaveFile
}

public partial class CaptureQuickEditorWindow : Window
{
    private interface IEditorOp
    {
        void Undo(System.Windows.Controls.Canvas canvas);
        void Redo(System.Windows.Controls.Canvas canvas);
    }

    private sealed class AddElementOp(UIElement element) : IEditorOp
    {
        public void Undo(System.Windows.Controls.Canvas canvas) => canvas.Children.Remove(element);
        public void Redo(System.Windows.Controls.Canvas canvas)
        {
            if (!canvas.Children.Contains(element))
                canvas.Children.Add(element);
        }
    }

    private sealed class RemoveElementOp(UIElement element, int index) : IEditorOp
    {
        public void Undo(System.Windows.Controls.Canvas canvas)
        {
            if (!canvas.Children.Contains(element))
                canvas.Children.Insert(Math.Clamp(index, 0, canvas.Children.Count), element);
        }
        public void Redo(System.Windows.Controls.Canvas canvas) => canvas.Children.Remove(element);
    }

    private sealed class ClearAllOp(List<UIElement> snapshot) : IEditorOp
    {
        public void Undo(System.Windows.Controls.Canvas canvas)
        {
            foreach (var el in snapshot)
                if (!canvas.Children.Contains(el))
                    canvas.Children.Add(el);
        }
        public void Redo(System.Windows.Controls.Canvas canvas)
        {
            foreach (var el in snapshot)
                canvas.Children.Remove(el);
        }
    }

    private sealed class MoveElementOp(UIElement element, double dx, double dy) : IEditorOp
    {
        public void Undo(System.Windows.Controls.Canvas canvas) => ApplyTranslate(element, -dx, -dy);
        public void Redo(System.Windows.Controls.Canvas canvas) => ApplyTranslate(element, dx, dy);
    }

    private static readonly string[] CuratedColors =
    [
        "#111827", "#FFFFFF", "#6B7280", "#EF4444", "#F97316", "#F59E0B",
        "#EAB308", "#22C55E", "#10B981", "#06B6D4", "#0EA5E9", "#3B82F6",
        "#6366F1", "#8B5CF6", "#D946EF", "#EC4899", "#F43F5E", "#92400E"
    ];

    private readonly AppSettings? _settings;
    private readonly Action? _saveSettings;
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    private readonly byte[] _originalPng;
    private readonly Bitmap _sourceBitmap; // Decoded once for instant LockBits mosaic
    private readonly Stack<IEditorOp> _undoStack = new();
    private readonly Stack<IEditorOp> _redoStack = new();

    private string _activeTool = "Rect";
    private string _activeColorHex = "#EF4444";
    private WpfColor _activeColor = WpfColor.FromRgb(239, 68, 68);
    private double _strokeWidth = 4.0;
    private double _mosaicSize = 14.0;
    private double _fontSize = 20.0;
    private int _nextCalloutNumber = 1;
    private double _zoom = 1.0;

    private bool _syncingColorUi;
    private bool _syncingSliderUi;
    private bool _isDrawing;
    private bool _isDraggingSelection;
    private WpfPoint _startPt;
    private WpfPoint _dragTotalOffset;
    private WpfPoint _dragLastPt;
    private UIElement? _activeElement;
    private Polyline? _activePolyline;
    private WpfRectangle? _activeMosaicPreview;
    private UIElement? _selectedElement;
    private WpfRectangle? _selectionOutline;

    public CaptureEditorAction SelectedAction { get; private set; } = CaptureEditorAction.Cancel;
    public byte[] ResultPngBytes { get; private set; }
    public int ResultWidth => _pixelWidth;
    public int ResultHeight => _pixelHeight;

    public CaptureQuickEditorWindow(
        byte[] pngBytes,
        int pixelWidth,
        int pixelHeight,
        bool canSendToChat = true,
        bool canPasteWhiteboard = true,
        string defaultAction = "Ask",
        AppSettings? settings = null,
        Action? saveSettings = null)
    {
        InitializeComponent();
        _settings = settings;
        _saveSettings = saveSettings;
        _originalPng = pngBytes;
        ResultPngBytes = pngBytes;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;

        using (var ms = new MemoryStream(pngBytes))
        {
            _sourceBitmap = new Bitmap(ms);
        }

        using (var ms = new MemoryStream(pngBytes))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            PreviewImage.Source = bmp;
        }

        CanvasHost.Width = pixelWidth;
        CanvasHost.Height = pixelHeight;
        PreviewImage.Width = pixelWidth;
        PreviewImage.Height = pixelHeight;
        OverlayCanvas.Width = pixelWidth;
        OverlayCanvas.Height = pixelHeight;
        DimText.Text = $"{pixelWidth} × {pixelHeight} px";

        SendChatBtn.Visibility = canSendToChat ? Visibility.Visible : Visibility.Collapsed;
        PasteWhiteboardBtn.Visibility = canPasteWhiteboard ? Visibility.Visible : Visibility.Collapsed;

        // Restore persisted preferences (E)
        if (_settings is not null)
        {
            _activeTool = string.IsNullOrWhiteSpace(_settings.CaptureEditorLastTool) ? "Rect" : _settings.CaptureEditorLastTool;
            _activeColorHex = string.IsNullOrWhiteSpace(_settings.CaptureEditorLastColorHex) ? "#EF4444" : _settings.CaptureEditorLastColorHex;
            _strokeWidth = Math.Clamp(_settings.CaptureEditorStrokeWidth, 2, 20);
            _mosaicSize = Math.Clamp(_settings.CaptureEditorMosaicSize, 4, 48);
            _fontSize = Math.Clamp(_settings.CaptureEditorFontSize, 12, 64);
        }

        ApplyColorHex(_activeColorHex, saveRecent: false, persistNow: false, rebuildSwatches: false);
        BuildCuratedSwatches();
        RebuildRecentSwatches();
        ColorPickerPopup.Closed += (_, _) =>
        {
            BuildCuratedSwatches();
            if (_settings is not null) _saveSettings?.Invoke();
        };
        HighlightActiveToolButton();
        SyncContextSlider();
        UpdateUndoRedoButtons();

        double targetW = Math.Clamp(Math.Max(1080, pixelWidth + 140), 1080, 1280);
        double targetH = Math.Clamp(Math.Max(600, pixelHeight + 190), 600, 840);
        WindowPlacementHelper.ClampAndCenterInWorkArea(this, targetW, targetH);

        Closed += (_, _) => _sourceBitmap.Dispose();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ApplyZoomFit();
    }

    // ==================== ZOOM CONTROLS (B) ====================

    private void ApplyZoomFit()
    {
        double availW = Math.Max(200, EditorScrollViewer.ActualWidth - 48);
        double availH = Math.Max(150, EditorScrollViewer.ActualHeight - 48);
        double fit = Math.Min(1.0, Math.Min(availW / Math.Max(1, _pixelWidth), availH / Math.Max(1, _pixelHeight)));
        SetZoom(fit);
    }

    private void SetZoom(double scale)
    {
        _zoom = Math.Clamp(scale, 0.15, 4.0);
        CanvasZoomTransform.ScaleX = _zoom;
        CanvasZoomTransform.ScaleY = _zoom;
        ZoomPctBtn.Content = $"{(int)Math.Round(_zoom * 100)}%";
    }

    private void OnZoomInClicked(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.2);
    private void OnZoomOutClicked(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.2);
    private void OnZoomFitClicked(object sender, RoutedEventArgs e) => ApplyZoomFit();
    private void OnZoomActualClicked(object sender, RoutedEventArgs e) => SetZoom(1.0);

    private void OnViewportPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            SetZoom(e.Delta > 0 ? _zoom * 1.12 : _zoom / 1.12);
        }
    }

    // ==================== COLOR PICKER POPUP ====================

    private void OnColorPickerToggleClicked(object sender, RoutedEventArgs e)
    {
        ColorPickerPopup.IsOpen = !ColorPickerPopup.IsOpen;
    }

    private void BuildCuratedSwatches()
    {
        CuratedColorsGrid.Children.Clear();
        foreach (string hex in CuratedColors)
            CuratedColorsGrid.Children.Add(CreateSwatchButton(hex, 24));
    }

    private void RebuildRecentSwatches()
    {
        RecentColorsGrid.Children.Clear();
        var list = _settings?.RecentWhiteboardColors ?? ["#EF4444", "#F97316", "#FACC15", "#22C55E", "#06B6D4", "#3B82F6", "#8B5CF6", "#EC4899"];
        foreach (string hex in list.Take(8))
            RecentColorsGrid.Children.Add(CreateSwatchButton(hex, 20));
    }

    private System.Windows.Controls.Button CreateSwatchButton(string hex, double size)
    {
        WpfColor c;
        try { c = (WpfColor)WpfColorConverter.ConvertFromString(hex); }
        catch { c = WpfColor.FromRgb(239, 68, 68); }

        var btn = new System.Windows.Controls.Button
        {
            Width = size,
            Height = size,
            Margin = new Thickness(2),
            Cursor = System.Windows.Input.Cursors.Hand,
            FocusVisualStyle = null,
            ToolTip = hex,
            Tag = hex
        };

        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(size / 2));
        bd.SetValue(Border.BackgroundProperty, new WpfBrush(c));
        bd.SetValue(Border.BorderBrushProperty, new WpfBrush(WpfColor.FromArgb(140, 255, 255, 255)));
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(string.Equals(hex, _activeColorHex, StringComparison.OrdinalIgnoreCase) ? 2 : 0.8));
        btn.Template = new ControlTemplate(typeof(System.Windows.Controls.Button)) { VisualTree = bd };

        btn.Click += (_, _) =>
        {
            ApplyColorHex(hex, saveRecent: true);
            ColorPickerPopup.IsOpen = false;
        };
        return btn;
    }

    private void ApplyColorHex(string rawHex, bool saveRecent, bool persistNow = true, bool rebuildSwatches = true)
    {
        WpfColor color;
        try { color = (WpfColor)WpfColorConverter.ConvertFromString(rawHex.Trim()); }
        catch { return; }

        _activeColor = color;
        _activeColorHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var brush = new WpfBrush(color);
        ActiveColorSwatch.Fill = brush;
        HexPreviewBox.Background = brush;

        _syncingColorUi = true;
        try
        {
            ColorRSlider.Value = color.R;
            ColorGSlider.Value = color.G;
            ColorBSlider.Value = color.B;
            ColorRText.Text = color.R.ToString();
            ColorGText.Text = color.G.ToString();
            ColorBText.Text = color.B.ToString();
            HexInputBox.Text = _activeColorHex;
        }
        finally { _syncingColorUi = false; }

        if (_settings is not null)
        {
            _settings.CaptureEditorLastColorHex = _activeColorHex;
            if (saveRecent)
            {
                _settings.RecentWhiteboardColors.RemoveAll(h => string.Equals(h, _activeColorHex, StringComparison.OrdinalIgnoreCase));
                _settings.RecentWhiteboardColors.Insert(0, _activeColorHex);
                while (_settings.RecentWhiteboardColors.Count > 8)
                    _settings.RecentWhiteboardColors.RemoveAt(_settings.RecentWhiteboardColors.Count - 1);
                RebuildRecentSwatches();
            }
            if (persistNow)
                _saveSettings?.Invoke();
        }
        if (rebuildSwatches)
            BuildCuratedSwatches();
    }

    private void OnRgbSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingColorUi || !IsLoaded) return;
        byte r = (byte)Math.Round(ColorRSlider.Value);
        byte g = (byte)Math.Round(ColorGSlider.Value);
        byte b = (byte)Math.Round(ColorBSlider.Value);
        // Never hit disk or rebuild 18 Button trees on every slider tick (persisted on Popup.Closed)!
        ApplyColorHex($"#{r:X2}{g:X2}{b:X2}", saveRecent: false, persistNow: false, rebuildSwatches: false);
    }

    private void OnHexInputCommit(object sender, RoutedEventArgs e)
    {
        if (_syncingColorUi) return;
        string txt = HexInputBox.Text.Trim();
        if (!txt.StartsWith('#')) txt = "#" + txt;
        ApplyColorHex(txt, saveRecent: true);
    }

    private void OnHexInputKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnHexInputCommit(sender, e);
            e.Handled = true;
        }
    }

    private void OnEyedropperClicked(object sender, RoutedEventArgs e)
    {
        ColorPickerPopup.IsOpen = false;
        var picked = ScreenColorPickerWindow.PickColor(this);
        if (picked is { } c)
            ApplyColorHex($"#{c.R:X2}{c.G:X2}{c.B:X2}", saveRecent: true);
    }

    // ==================== TOOL & CONTEXTUAL SLIDER ====================

    private void OnToolSelected(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tool)
            SelectTool(tool);
    }

    private void SelectTool(string tool)
    {
        if (_activeTool == tool) return;
        _activeTool = tool;
        if (tool != "Select") ClearSelection();

        if (_settings is not null)
        {
            _settings.CaptureEditorLastTool = tool;
            _saveSettings?.Invoke();
        }

        HighlightActiveToolButton();
        SyncContextSlider();
        CanvasHost.Cursor = tool == "Select"
            ? System.Windows.Input.Cursors.Arrow
            : (tool == "Text" ? System.Windows.Input.Cursors.IBeam : System.Windows.Input.Cursors.Cross);
    }

    private void HighlightActiveToolButton()
    {
        var accentBg = new WpfBrush(WpfColor.FromArgb(62, 91, 95, 199));
        var accentBorder = new WpfBrush(WpfColor.FromRgb(124, 130, 240));
        var idleBg = new WpfBrush(WpfColor.FromRgb(30, 36, 46));

        foreach (var (btn, name) in new[]
        {
            (ToolSelectBtn, "Select"),
            (ToolRectBtn, "Rect"),
            (ToolEllipseBtn, "Ellipse"),
            (ToolArrowBtn, "Arrow"),
            (ToolPenBtn, "Pen"),
            (ToolHighlighterBtn, "Highlighter"),
            (ToolMosaicBtn, "Mosaic"),
            (ToolCalloutBtn, "Callout"),
            (ToolTextBtn, "Text")
        })
        {
            bool active = _activeTool == name;
            btn.Background = active ? accentBg : idleBg;
            btn.BorderBrush = active ? accentBorder : System.Windows.Media.Brushes.Transparent;
        }
    }

    private void SyncContextSlider()
    {
        _syncingSliderUi = true;
        try
        {
            MosaicPresetChips.Visibility = _activeTool == "Mosaic" ? Visibility.Visible : Visibility.Collapsed;
            if (_activeTool == "Mosaic")
            {
                SizeLabelText.Text = "顆粒";
                ContextSizeSlider.Minimum = 4;
                ContextSizeSlider.Maximum = 48;
                ContextSizeSlider.Value = _mosaicSize;
                SizeValueText.Text = $"{_mosaicSize:0} px";
            }
            else if (_activeTool == "Text")
            {
                SizeLabelText.Text = "字級";
                ContextSizeSlider.Minimum = 12;
                ContextSizeSlider.Maximum = 64;
                ContextSizeSlider.Value = _fontSize;
                SizeValueText.Text = $"{_fontSize:0} pt";
            }
            else if (_activeTool == "Highlighter")
            {
                SizeLabelText.Text = "粗細";
                ContextSizeSlider.Minimum = 8;
                ContextSizeSlider.Maximum = 48;
                ContextSizeSlider.Value = Math.Max(14, _strokeWidth * 3);
                SizeValueText.Text = $"{ContextSizeSlider.Value:0} px";
            }
            else
            {
                SizeLabelText.Text = "粗細";
                ContextSizeSlider.Minimum = 2;
                ContextSizeSlider.Maximum = 20;
                ContextSizeSlider.Value = _strokeWidth;
                SizeValueText.Text = $"{_strokeWidth:0} px";
            }
        }
        finally { _syncingSliderUi = false; }
    }

    private void OnContextSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliderUi || !IsLoaded) return;
        double val = Math.Round(ContextSizeSlider.Value);
        if (_activeTool == "Mosaic")
        {
            _mosaicSize = val;
            SizeValueText.Text = $"{val:0} px";
            if (_settings is not null) { _settings.CaptureEditorMosaicSize = val; _saveSettings?.Invoke(); }
        }
        else if (_activeTool == "Text")
        {
            _fontSize = val;
            SizeValueText.Text = $"{val:0} pt";
            if (_settings is not null) { _settings.CaptureEditorFontSize = val; _saveSettings?.Invoke(); }
        }
        else if (_activeTool == "Highlighter")
        {
            SizeValueText.Text = $"{val:0} px";
        }
        else
        {
            _strokeWidth = val;
            SizeValueText.Text = $"{val:0} px";
            if (_settings is not null) { _settings.CaptureEditorStrokeWidth = val; _saveSettings?.Invoke(); }
        }
    }

    private void OnMosaicPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string raw && double.TryParse(raw, out double sz))
        {
            _mosaicSize = sz;
            SyncContextSlider();
            if (_settings is not null) { _settings.CaptureEditorMosaicSize = sz; _saveSettings?.Invoke(); }
        }
    }

    // ==================== CANVAS INTERACTION (A + F) ====================

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        var pt = e.GetPosition(OverlayCanvas);

        if (_activeTool == "Select")
        {
            var hit = HitTestAnnotation(pt);
            SelectElement(hit);
            if (hit is not null)
            {
                _isDraggingSelection = true;
                _dragLastPt = pt;
                _dragTotalOffset = new WpfPoint(0, 0);
                CanvasHost.CaptureMouse();
            }
            return;
        }

        if (_activeTool == "Callout")
        {
            PlaceCalloutBadge(pt);
            return;
        }

        if (_activeTool == "Text")
        {
            CreateTextBox(pt);
            return;
        }

        _isDrawing = true;
        _startPt = pt;
        double sw = _activeTool == "Highlighter" ? ContextSizeSlider.Value : _strokeWidth;
        var brush = new WpfBrush(_activeColor);

        if (_activeTool == "Pen")
        {
            _activePolyline = new Polyline
            {
                Stroke = brush,
                StrokeThickness = sw,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            _activePolyline.Points.Add(pt);
            OverlayCanvas.Children.Add(_activePolyline);
            _activeElement = _activePolyline;
        }
        else if (_activeTool == "Highlighter")
        {
            var hiColor = WpfColor.FromArgb(105, _activeColor.R, _activeColor.G, _activeColor.B);
            _activePolyline = new Polyline
            {
                Stroke = new WpfBrush(hiColor),
                StrokeThickness = sw,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            _activePolyline.Points.Add(pt);
            OverlayCanvas.Children.Add(_activePolyline);
            _activeElement = _activePolyline;
        }
        else if (_activeTool == "Rect")
        {
            var rect = new WpfRectangle { Stroke = brush, StrokeThickness = sw, RadiusX = 3, RadiusY = 3 };
            Canvas.SetLeft(rect, pt.X);
            Canvas.SetTop(rect, pt.Y);
            OverlayCanvas.Children.Add(rect);
            _activeElement = rect;
        }
        else if (_activeTool == "Ellipse")
        {
            var el = new Ellipse { Stroke = brush, StrokeThickness = sw };
            Canvas.SetLeft(el, pt.X);
            Canvas.SetTop(el, pt.Y);
            OverlayCanvas.Children.Add(el);
            _activeElement = el;
        }
        else if (_activeTool == "Arrow")
        {
            var line = new System.Windows.Shapes.Line
            {
                X1 = pt.X, Y1 = pt.Y, X2 = pt.X, Y2 = pt.Y,
                Stroke = brush, StrokeThickness = sw,
                StrokeStartLineCap = PenLineCap.Round
            };
            OverlayCanvas.Children.Add(line);
            _activeElement = line;
        }
        else if (_activeTool == "Mosaic")
        {
            _activeMosaicPreview = new WpfRectangle
            {
                Stroke = new WpfBrush(WpfColor.FromRgb(34, 211, 238)),
                StrokeThickness = 1.6,
                StrokeDashArray = [4, 3],
                Fill = new WpfBrush(WpfColor.FromArgb(46, 6, 182, 212))
            };
            Canvas.SetLeft(_activeMosaicPreview, pt.X);
            Canvas.SetTop(_activeMosaicPreview, pt.Y);
            OverlayCanvas.Children.Add(_activeMosaicPreview);
        }

        CanvasHost.CaptureMouse();
    }

    private void OnCanvasMouseMove(object sender, WpfMouseEventArgs e)
    {
        var pt = e.GetPosition(OverlayCanvas);

        if (_isDraggingSelection && _selectedElement is not null)
        {
            double dx = pt.X - _dragLastPt.X;
            double dy = pt.Y - _dragLastPt.Y;
            _dragLastPt = pt;
            _dragTotalOffset = new WpfPoint(_dragTotalOffset.X + dx, _dragTotalOffset.Y + dy);
            ApplyTranslate(_selectedElement, dx, dy);
            UpdateSelectionOutline();
            return;
        }

        if (!_isDrawing) return;

        if (_activeTool is "Pen" or "Highlighter" && _activePolyline is not null)
        {
            _activePolyline.Points.Add(pt);
        }
        else if (_activeTool is "Rect" or "Ellipse" && _activeElement is Shape shape)
        {
            Canvas.SetLeft(shape, Math.Min(_startPt.X, pt.X));
            Canvas.SetTop(shape, Math.Min(_startPt.Y, pt.Y));
            shape.Width = Math.Abs(pt.X - _startPt.X);
            shape.Height = Math.Abs(pt.Y - _startPt.Y);
        }
        else if (_activeTool == "Arrow" && _activeElement is System.Windows.Shapes.Line line)
        {
            line.X2 = pt.X;
            line.Y2 = pt.Y;
        }
        else if (_activeTool == "Mosaic" && _activeMosaicPreview is not null)
        {
            Canvas.SetLeft(_activeMosaicPreview, Math.Min(_startPt.X, pt.X));
            Canvas.SetTop(_activeMosaicPreview, Math.Min(_startPt.Y, pt.Y));
            _activeMosaicPreview.Width = Math.Abs(pt.X - _startPt.X);
            _activeMosaicPreview.Height = Math.Abs(pt.Y - _startPt.Y);
        }
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingSelection)
        {
            _isDraggingSelection = false;
            CanvasHost.ReleaseMouseCapture();
            if (_selectedElement is not null && (Math.Abs(_dragTotalOffset.X) > 0.5 || Math.Abs(_dragTotalOffset.Y) > 0.5))
                PushOp(new MoveElementOp(_selectedElement, _dragTotalOffset.X, _dragTotalOffset.Y));
            return;
        }

        if (!_isDrawing) return;
        _isDrawing = false;
        CanvasHost.ReleaseMouseCapture();

        var pt = e.GetPosition(OverlayCanvas);

        if (_activeTool == "Arrow" && _activeElement is System.Windows.Shapes.Line line)
        {
            OverlayCanvas.Children.Remove(line);
            double dx = pt.X - _startPt.X;
            double dy = pt.Y - _startPt.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len >= 6)
            {
                double angle = Math.Atan2(pt.Y - _startPt.Y, pt.X - _startPt.X);
                double headLen = Math.Max(12, _strokeWidth * 3.4);
                var p1 = new WpfPoint(pt.X - headLen * Math.Cos(angle - Math.PI / 6), pt.Y - headLen * Math.Sin(angle - Math.PI / 6));
                var p2 = new WpfPoint(pt.X - headLen * Math.Cos(angle + Math.PI / 6), pt.Y - headLen * Math.Sin(angle + Math.PI / 6));

                // Use tight bounding box around the arrow so Select outline hugs the arrow (not the entire screenshot!)
                double minX = Math.Min(Math.Min(_startPt.X, pt.X), Math.Min(p1.X, p2.X)) - _strokeWidth;
                double minY = Math.Min(Math.Min(_startPt.Y, pt.Y), Math.Min(p1.Y, p2.Y)) - _strokeWidth;
                double maxX = Math.Max(Math.Max(_startPt.X, pt.X), Math.Max(p1.X, p2.X)) + _strokeWidth;
                double maxY = Math.Max(Math.Max(_startPt.Y, pt.Y), Math.Max(p1.Y, p2.Y)) + _strokeWidth;

                var group = new System.Windows.Controls.Canvas
                {
                    Width = Math.Max(12, maxX - minX),
                    Height = Math.Max(12, maxY - minY),
                    IsHitTestVisible = true
                };
                line.X1 -= minX; line.Y1 -= minY;
                line.X2 -= minX; line.Y2 -= minY;
                var head = new Polygon
                {
                    Fill = new WpfBrush(_activeColor),
                    Points =
                    [
                        new WpfPoint(pt.X - minX, pt.Y - minY),
                        new WpfPoint(p1.X - minX, p1.Y - minY),
                        new WpfPoint(p2.X - minX, p2.Y - minY)
                    ]
                };
                group.Children.Add(line);
                group.Children.Add(head);
                Canvas.SetLeft(group, minX);
                Canvas.SetTop(group, minY);
                OverlayCanvas.Children.Add(group);
                PushOp(new AddElementOp(group));
            }
        }
        else if (_activeTool == "Mosaic" && _activeMosaicPreview is not null)
        {
            double x = Canvas.GetLeft(_activeMosaicPreview);
            double y = Canvas.GetTop(_activeMosaicPreview);
            double w = _activeMosaicPreview.Width;
            double h = _activeMosaicPreview.Height;
            OverlayCanvas.Children.Remove(_activeMosaicPreview);
            _activeMosaicPreview = null;

            if (w >= 6 && h >= 6)
            {
                var mosaicImg = BuildMosaicElementLockBits((int)x, (int)y, (int)w, (int)h, (int)Math.Round(_mosaicSize));
                if (mosaicImg is not null)
                {
                    Canvas.SetLeft(mosaicImg, x);
                    Canvas.SetTop(mosaicImg, y);
                    OverlayCanvas.Children.Add(mosaicImg);
                    PushOp(new AddElementOp(mosaicImg));
                }
            }
        }
        else if (_activeElement is not null)
        {
            PushOp(new AddElementOp(_activeElement));
        }

        _activeElement = null;
        _activePolyline = null;
    }

    private void PlaceCalloutBadge(WpfPoint pt)
    {
        double size = Math.Max(26, _strokeWidth * 5.2);
        var badge = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = new WpfBrush(_activeColor),
            BorderBrush = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(2),
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black },
            Child = new TextBlock
            {
                Text = _nextCalloutNumber.ToString(),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = size * 0.52,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            }
        };
        badge.Tag = "CalloutBadge";
        Canvas.SetLeft(badge, pt.X - size / 2);
        Canvas.SetTop(badge, pt.Y - size / 2);
        OverlayCanvas.Children.Add(badge);
        PushOp(new AddElementOp(badge));
        SyncCalloutPreviewNumber();
    }

    private void SyncCalloutPreviewNumber()
    {
        int count = OverlayCanvas.Children.OfType<Border>().Count(b => Equals(b.Tag, "CalloutBadge"));
        _nextCalloutNumber = count + 1;
        CalloutPreviewNum.Text = _nextCalloutNumber.ToString();
    }

    private void CreateTextBox(WpfPoint pt)
    {
        var tb = new System.Windows.Controls.TextBox
        {
            MinWidth = 100,
            AcceptsReturn = true,
            FontSize = _fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = new WpfBrush(_activeColor),
            Background = new WpfBrush(WpfColor.FromArgb(165, 13, 17, 23)),
            BorderBrush = new WpfBrush(_activeColor),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 3, 6, 3)
        };
        Canvas.SetLeft(tb, pt.X);
        Canvas.SetTop(tb, pt.Y);
        bool textCommitted = false;
        tb.LostFocus += (_, _) =>
        {
            if (textCommitted) return;
            textCommitted = true;
            if (string.IsNullOrWhiteSpace(tb.Text))
            {
                OverlayCanvas.Children.Remove(tb);
            }
            else
            {
                tb.Background = System.Windows.Media.Brushes.Transparent;
                tb.BorderThickness = new Thickness(0);
                tb.IsReadOnly = true;
                PushOp(new AddElementOp(tb));
            }
        };
        OverlayCanvas.Children.Add(tb);
        tb.Focus();
    }

    // ==================== SELECT / MOVE / DELETE (F) ====================

    private UIElement? HitTestAnnotation(WpfPoint pt)
    {
        var hit = VisualTreeHelper.HitTest(OverlayCanvas, pt)?.VisualHit;
        while (hit is not null && !ReferenceEquals(hit, OverlayCanvas))
        {
            if (hit is UIElement ue && OverlayCanvas.Children.Contains(ue) && !ReferenceEquals(ue, _selectionOutline))
                return ue;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private void SelectElement(UIElement? el)
    {
        _selectedElement = el;
        UpdateSelectionOutline();
    }

    private void ClearSelection()
    {
        _selectedElement = null;
        if (_selectionOutline is not null)
        {
            OverlayCanvas.Children.Remove(_selectionOutline);
            _selectionOutline = null;
        }
    }

    private void UpdateSelectionOutline()
    {
        if (_selectionOutline is not null)
        {
            OverlayCanvas.Children.Remove(_selectionOutline);
            _selectionOutline = null;
        }
        if (_selectedElement is null || !OverlayCanvas.Children.Contains(_selectedElement))
            return;

        OverlayCanvas.UpdateLayout();
        var bounds = _selectedElement.TransformToAncestor(OverlayCanvas).TransformBounds(new Rect(0, 0, Math.Max(12, (_selectedElement as FrameworkElement)?.ActualWidth ?? 12), Math.Max(12, (_selectedElement as FrameworkElement)?.ActualHeight ?? 12)));
        if (bounds.Width <= 1 || bounds.Height <= 1) return;

        _selectionOutline = new WpfRectangle
        {
            Width = bounds.Width + 10,
            Height = bounds.Height + 10,
            Stroke = new WpfBrush(WpfColor.FromRgb(96, 165, 250)),
            StrokeThickness = 1.5,
            StrokeDashArray = [4, 3],
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_selectionOutline, bounds.X - 5);
        Canvas.SetTop(_selectionOutline, bounds.Y - 5);
        OverlayCanvas.Children.Add(_selectionOutline);
    }

    private static void ApplyTranslate(UIElement el, double dx, double dy)
    {
        if (el.RenderTransform is TranslateTransform tt)
        {
            tt.X += dx;
            tt.Y += dy;
        }
        else
        {
            el.RenderTransform = new TranslateTransform(dx, dy);
        }
    }

    // ==================== FAST LOCKBITS MOSAIC (C) ====================

    private System.Windows.Controls.Image? BuildMosaicElementLockBits(int x, int y, int w, int h, int blockSize)
    {
        try
        {
            int rx = Math.Clamp(x, 0, _sourceBitmap.Width - 1);
            int ry = Math.Clamp(y, 0, _sourceBitmap.Height - 1);
            int rw = Math.Clamp(w, 1, _sourceBitmap.Width - rx);
            int rh = Math.Clamp(h, 1, _sourceBitmap.Height - ry);
            var rect = new System.Drawing.Rectangle(rx, ry, rw, rh);

            var data = _sourceBitmap.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            byte[] pixels = new byte[rw * rh * 4];
            try
            {
                for (int row = 0; row < rh; row++)
                    Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * rw * 4, rw * 4);
            }
            finally
            {
                _sourceBitmap.UnlockBits(data);
            }

            int step = Math.Clamp(blockSize, 4, 64);
            int stride = rw * 4;
            for (int by = 0; by < rh; by += step)
            {
                int bh = Math.Min(step, rh - by);
                for (int bx = 0; bx < rw; bx += step)
                {
                    int bw = Math.Min(step, rw - bx);
                    long sumB = 0, sumG = 0, sumR = 0, count = 0;
                    for (int py = by; py < by + bh; py++)
                    {
                        int rowOff = py * stride;
                        for (int px = bx; px < bx + bw; px++)
                        {
                            int idx = rowOff + px * 4;
                            sumB += pixels[idx];
                            sumG += pixels[idx + 1];
                            sumR += pixels[idx + 2];
                            count++;
                        }
                    }
                    byte avgB = (byte)(sumB / Math.Max(1, count));
                    byte avgG = (byte)(sumG / Math.Max(1, count));
                    byte avgR = (byte)(sumR / Math.Max(1, count));
                    for (int py = by; py < by + bh; py++)
                    {
                        int rowOff = py * stride;
                        for (int px = bx; px < bx + bw; px++)
                        {
                            int idx = rowOff + px * 4;
                            pixels[idx] = avgB;
                            pixels[idx + 1] = avgG;
                            pixels[idx + 2] = avgR;
                            pixels[idx + 3] = 255;
                        }
                    }
                }
            }

            var bmp = BitmapSource.Create(rw, rh, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bmp.Freeze();
            return new System.Windows.Controls.Image { Source = bmp, Width = rw, Height = rh, Stretch = Stretch.Fill };
        }
        catch
        {
            return null;
        }
    }

    // ==================== UNDO / REDO / CLEAR ====================

    private void PushOp(IEditorOp op)
    {
        _undoStack.Push(op);
        _redoStack.Clear();
        UpdateUndoRedoButtons();
    }

    private void UpdateUndoRedoButtons()
    {
        UndoBtn.IsEnabled = _undoStack.Count > 0;
        RedoBtn.IsEnabled = _redoStack.Count > 0;
    }

    private void OnUndoClicked(object sender, RoutedEventArgs e)
    {
        if (_undoStack.Count == 0) return;
        ClearSelection();
        var op = _undoStack.Pop();
        op.Undo(OverlayCanvas);
        _redoStack.Push(op);
        SyncCalloutPreviewNumber();
        UpdateUndoRedoButtons();
    }

    private void OnRedoClicked(object sender, RoutedEventArgs e)
    {
        if (_redoStack.Count == 0) return;
        ClearSelection();
        var op = _redoStack.Pop();
        op.Redo(OverlayCanvas);
        _undoStack.Push(op);
        SyncCalloutPreviewNumber();
        UpdateUndoRedoButtons();
    }

    private void OnClearClicked(object sender, RoutedEventArgs e)
    {
        ClearSelection();
        var items = OverlayCanvas.Children.Cast<UIElement>().ToList();
        if (items.Count == 0) return;
        OverlayCanvas.Children.Clear();
        PushOp(new ClearAllOp(items));
        SyncCalloutPreviewNumber();
    }

    private void DeleteSelectedElement()
    {
        if (_selectedElement is null) return;
        var el = _selectedElement;
        int idx = OverlayCanvas.Children.IndexOf(el);
        ClearSelection();
        if (idx >= 0)
        {
            OverlayCanvas.Children.Remove(el);
            PushOp(new RemoveElementOp(el, idx));
        }
    }

    // ==================== EXPORT / ACTIONS (D) ====================

    private void RenderFlattenedPng()
    {
        ClearSelection();
        Keyboard.ClearFocus();

        if (OverlayCanvas.Children.Count == 0)
        {
            ResultPngBytes = _originalPng;
            return;
        }

        // Render directly in native pixel coordinates via DrawingVisual so output ALWAYS matches
        // the exact cropped screenshot dimensions (_pixelWidth x _pixelHeight) with ZERO black border
        // at ANY monitor DPI (100% / 125% / 150% / 200%) or zoom level!
        OverlayCanvas.Measure(new System.Windows.Size(_pixelWidth, _pixelHeight));
        OverlayCanvas.Arrange(new Rect(0, 0, _pixelWidth, _pixelHeight));
        OverlayCanvas.UpdateLayout();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(PreviewImage.Source, new Rect(0, 0, _pixelWidth, _pixelHeight));
            var overlayBrush = new VisualBrush(OverlayCanvas)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, _pixelWidth, _pixelHeight)
            };
            dc.DrawRectangle(overlayBrush, null, new Rect(0, 0, _pixelWidth, _pixelHeight));
        }

        var rtb = new RenderTargetBitmap(_pixelWidth, _pixelHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        ResultPngBytes = ms.ToArray();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        SelectedAction = CaptureEditorAction.Cancel;
        DialogResult = false;
        Close();
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        RenderFlattenedPng();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG Image|*.png",
            FileName = $"Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };
        if (dlg.ShowDialog(this) == true)
        {
            File.WriteAllBytes(dlg.FileName, ResultPngBytes);
            SelectedAction = CaptureEditorAction.SaveFile;
            DialogResult = true;
            Close();
        }
    }

    private void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        RenderFlattenedPng();
        using var ms = new MemoryStream(ResultPngBytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        System.Windows.Clipboard.SetImage(bmp);
        SelectedAction = CaptureEditorAction.CopyToClipboard;
        DialogResult = true;
        Close();
    }

    private void OnWhiteboardClicked(object sender, RoutedEventArgs e)
    {
        RenderFlattenedPng();
        SelectedAction = CaptureEditorAction.PasteToWhiteboard;
        DialogResult = true;
        Close();
    }

    private void OnSendChatClicked(object sender, RoutedEventArgs e)
    {
        RenderFlattenedPng();
        SelectedAction = CaptureEditorAction.SendToChat;
        DialogResult = true;
        Close();
    }

    private void OnWindowKeyDown(object sender, WpfKeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        bool typingInBox = Keyboard.FocusedElement is System.Windows.Controls.TextBox;

        if (e.Key == Key.Escape)
        {
            if (ColorPickerPopup.IsOpen) { ColorPickerPopup.IsOpen = false; e.Handled = true; return; }
            OnCancelClicked(sender, e);
            return;
        }

        if (ctrl && e.Key == Key.Z)
        {
            if (shift) OnRedoClicked(sender, e);
            else OnUndoClicked(sender, e);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.Y)
        {
            OnRedoClicked(sender, e);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.S)
        {
            OnSaveClicked(sender, e);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.C && !typingInBox)
        {
            OnCopyClicked(sender, e);
            e.Handled = true;
            return;
        }

        if (typingInBox) return;

        if (e.Key == Key.Enter && SendChatBtn.Visibility == Visibility.Visible)
        {
            OnSendChatClicked(sender, e);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Delete or Key.Back && _selectedElement is not null)
        {
            DeleteSelectedElement();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.V: SelectTool("Select"); e.Handled = true; break;
            case Key.R: SelectTool("Rect"); e.Handled = true; break;
            case Key.O: SelectTool("Ellipse"); e.Handled = true; break;
            case Key.A: SelectTool("Arrow"); e.Handled = true; break;
            case Key.P: SelectTool("Pen"); e.Handled = true; break;
            case Key.H: SelectTool("Highlighter"); e.Handled = true; break;
            case Key.M: SelectTool("Mosaic"); e.Handled = true; break;
            case Key.N: SelectTool("Callout"); e.Handled = true; break;
            case Key.T: SelectTool("Text"); e.Handled = true; break;
        }
    }
}
