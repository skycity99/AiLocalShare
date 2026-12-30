using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using AiLocalShare.Core.Network;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfRectangle = System.Windows.Shapes.Rectangle;

namespace AiLocalShare.App.Views;

/// <summary>
/// Shared normalized [0..1] renderer for live screen-share annotations (Pen, Highlighter, Arrow, Rect, Laser).
/// </summary>
public static class ScreenAnnotationRenderer
{
    public static UIElement? CreateElement(CallAnnotateOpPayload op, double canvasW, double canvasH)
    {
        if (op.PointsXy is null || op.PointsXy.Count < 4) return null;
        if (canvasW <= 1 || canvasH <= 1) return null;

        WpfColor color;
        try { color = (WpfColor)WpfColorConverter.ConvertFromString(op.ColorHex); }
        catch { color = WpfColor.FromRgb(239, 68, 68); }

        if (op.Kind == "Highlighter")
            color.A = 110;
        else
            color.A = (byte)Math.Clamp((int)(op.Opacity * 255), 30, 255);

        var brush = new WpfBrush(color);
        double sw = Math.Max(1.5, op.StrokeWidth * Math.Max(0.75, canvasW / 1280.0));

        if (op.Kind is "Pen" or "Highlighter")
        {
            var pl = new Polyline
            {
                Stroke = brush,
                StrokeThickness = op.Kind == "Highlighter" ? sw * 3.5 : sw,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            for (int i = 0; i + 1 < op.PointsXy.Count; i += 2)
                pl.Points.Add(new WpfPoint(op.PointsXy[i] * canvasW, op.PointsXy[i + 1] * canvasH));
            return pl;
        }

        double x1 = op.PointsXy[0] * canvasW;
        double y1 = op.PointsXy[1] * canvasH;
        double x2 = op.PointsXy[^2] * canvasW;
        double y2 = op.PointsXy[^1] * canvasH;

        if (op.Kind == "Rect")
        {
            var r = new WpfRectangle
            {
                Stroke = brush,
                StrokeThickness = sw,
                Width = Math.Abs(x2 - x1),
                Height = Math.Abs(y2 - y1),
                RadiusX = 3,
                RadiusY = 3,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(r, Math.Min(x1, x2));
            Canvas.SetTop(r, Math.Min(y1, y2));
            return r;
        }

        if (op.Kind == "Arrow")
        {
            var group = new Canvas { IsHitTestVisible = false };
            var line = new System.Windows.Shapes.Line
            {
                X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = brush, StrokeThickness = sw,
                StrokeStartLineCap = PenLineCap.Round
            };
            double angle = Math.Atan2(y2 - y1, x2 - x1);
            double headLen = Math.Max(12, sw * 3.6);
            var p1 = new WpfPoint(x2 - headLen * Math.Cos(angle - Math.PI / 6), y2 - headLen * Math.Sin(angle - Math.PI / 6));
            var p2 = new WpfPoint(x2 - headLen * Math.Cos(angle + Math.PI / 6), y2 - headLen * Math.Sin(angle + Math.PI / 6));
            var head = new Polygon { Fill = brush, Points = [new WpfPoint(x2, y2), p1, p2] };
            group.Children.Add(line);
            group.Children.Add(head);
            return group;
        }

        return null;
    }
}

public partial class ScreenAnnotationOverlayWindow : Window
{
    private const int MaxAnnotationElements = 200;
    private const uint WdaExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);

    private readonly string _callId;
    private readonly Action<CallAnnotateOpPayload> _emitOp;
    private readonly Action _emitClear;
    private readonly Action _onCloseRequested;

    private string _tool = "Pen"; // PassThrough | Pen | Highlighter | Arrow | Rect | Laser
    private string _colorHex = "#EF4444";
    private bool _isDrawing;
    private bool _draggingToolbar;
    private WpfPoint _toolbarDragStart;
    private readonly TranslateTransform _toolbarTransform = new();
    private readonly List<double> _currentPointsXy = [];
    private UIElement? _activePreview;
    private Ellipse? _localLaser;
    private Ellipse? _remoteLaser;
    private long _lastLaserSentTick;

    public ScreenAnnotationOverlayWindow(
        string callId,
        double left, double top, double width, double height,
        Action<CallAnnotateOpPayload> emitOp,
        Action emitClear,
        Action onCloseRequested)
    {
        InitializeComponent();
        _callId = callId;
        _emitOp = emitOp;
        _emitClear = emitClear;
        _onCloseRequested = onCloseRequested;

        Left = left;
        Top = top;
        Width = Math.Max(100, width);
        Height = Math.Max(100, height);

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                try { SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture); } catch { }
            }
            AnnotateToolbar.RenderTransform = _toolbarTransform;
            AnnotateToolbar.MouseMove += OnToolbarMouseMove;
            AnnotateToolbar.MouseLeftButtonUp += OnToolbarMouseUp;
            UpdateClickThrough();
        };
    }

    public void UpdateBounds(double left, double top, double width, double height)
    {
        Left = left;
        Top = top;
        Width = Math.Max(100, width);
        Height = Math.Max(100, height);
    }

    public void ApplyRemoteOp(CallAnnotateOpPayload op)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (op.OpType == "Cursor")
            {
                EnsureRemoteLaser();
                if (_remoteLaser is not null)
                {
                    _remoteLaser.Visibility = op.CursorVisible ? Visibility.Visible : Visibility.Collapsed;
                    Canvas.SetLeft(_remoteLaser, op.CursorX * ActualWidth - 8);
                    Canvas.SetTop(_remoteLaser, op.CursorY * ActualHeight - 8);
                }
                return;
            }

            var el = ScreenAnnotationRenderer.CreateElement(op, ActualWidth, ActualHeight);
            if (el is not null)
                AddAnnotationElementCapped(el);
        });
    }

    private void AddAnnotationElementCapped(UIElement el)
    {
        AnnotationCanvas.Children.Add(el);
        while (AnnotationCanvas.Children.Count > MaxAnnotationElements)
        {
            var oldest = AnnotationCanvas.Children[0];
            if (ReferenceEquals(oldest, _remoteLaser) || ReferenceEquals(oldest, _localLaser))
            {
                if (AnnotationCanvas.Children.Count <= 1) break;
                AnnotationCanvas.Children.RemoveAt(1);
            }
            else
            {
                AnnotationCanvas.Children.RemoveAt(0);
            }
        }
    }

    public void ClearAllLocal()
    {
        Dispatcher.BeginInvoke(() =>
        {
            AnnotationCanvas.Children.Clear();
            _remoteLaser = null;
            _localLaser = null;
        });
    }

    private void UpdateClickThrough()
    {
        // In WPF with AllowsTransparency="True", pixels with alpha=0 (null/Transparent background)
        // natively pass clicks through to underlying apps while keeping AnnotateToolbar 100% clickable!
        // Never set WS_EX_TRANSPARENT on the whole HWND, otherwise the toolbar itself becomes unclickable.
        bool passThrough = _tool == "PassThrough";
        Cursor = passThrough ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Cross;
        AnnotationCanvas.Background = passThrough
            ? null
            : new WpfBrush(WpfColor.FromArgb(1, 0, 0, 0));
    }

    private void EnsureRemoteLaser()
    {
        if (_remoteLaser is not null && AnnotationCanvas.Children.Contains(_remoteLaser)) return;
        _remoteLaser = new Ellipse
        {
            Width = 16, Height = 16,
            Fill = new WpfBrush(WpfColor.FromArgb(220, 239, 68, 68)),
            Stroke = System.Windows.Media.Brushes.White,
            StrokeThickness = 2,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        AnnotationCanvas.Children.Add(_remoteLaser);
    }

    private void OnToolClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tool)
        {
            _tool = tool;
            foreach (var (b, name) in new[]
            {
                (ModePassThroughBtn, "PassThrough"),
                (ModePenBtn, "Pen"),
                (ModeHighlighterBtn, "Highlighter"),
                (ModeArrowBtn, "Arrow"),
                (ModeRectBtn, "Rect"),
                (ModeLaserBtn, "Laser")
            })
            {
                b.Background = new WpfBrush(name == _tool
                    ? WpfColor.FromRgb(239, 68, 68)
                    : WpfColor.FromArgb(40, 255, 255, 255));
            }
            UpdateClickThrough();
        }
    }

    private void OnColorClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string hex)
        {
            _colorHex = hex;
            if (btn.Parent is System.Windows.Controls.Panel panel)
            {
                foreach (var child in panel.Children.OfType<System.Windows.Controls.Button>())
                    child.BorderBrush = child == btn ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Transparent;
            }
        }
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_tool == "PassThrough") return;
        var pt = e.GetPosition(AnnotationCanvas);
        double w = Math.Max(1, ActualWidth);
        double h = Math.Max(1, ActualHeight);

        if (_tool == "Laser")
        {
            _isDrawing = true;
            EmitLaser(pt.X / w, pt.Y / h, true);
            AnnotationCanvas.CaptureMouse();
            return;
        }

        _isDrawing = true;
        _currentPointsXy.Clear();
        _currentPointsXy.Add(pt.X / w);
        _currentPointsXy.Add(pt.Y / h);
        AnnotationCanvas.CaptureMouse();
    }

    private void OnCanvasMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDrawing) return;
        var pt = e.GetPosition(AnnotationCanvas);
        double w = Math.Max(1, ActualWidth);
        double h = Math.Max(1, ActualHeight);

        if (_tool == "Laser")
        {
            if (_localLaser is null || !AnnotationCanvas.Children.Contains(_localLaser))
            {
                _localLaser = new Ellipse
                {
                    Width = 14, Height = 14,
                    Fill = new WpfBrush(WpfColor.FromArgb(230, 239, 68, 68)),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 2,
                    IsHitTestVisible = false
                };
                AnnotationCanvas.Children.Add(_localLaser);
            }
            Canvas.SetLeft(_localLaser, pt.X - 7);
            Canvas.SetTop(_localLaser, pt.Y - 7);
            _localLaser.Visibility = Visibility.Visible;

            long now = Environment.TickCount64;
            if (now - _lastLaserSentTick >= 35)
            {
                _lastLaserSentTick = now;
                EmitLaser(pt.X / w, pt.Y / h, true);
            }
            return;
        }

        if (_tool is "Pen" or "Highlighter")
        {
            _currentPointsXy.Add(pt.X / w);
            _currentPointsXy.Add(pt.Y / h);
        }
        else if (_currentPointsXy.Count >= 2)
        {
            if (_currentPointsXy.Count == 2)
            {
                _currentPointsXy.Add(pt.X / w);
                _currentPointsXy.Add(pt.Y / h);
            }
            else
            {
                _currentPointsXy[2] = pt.X / w;
                _currentPointsXy[3] = pt.Y / h;
            }
        }

        if (_activePreview is not null)
            AnnotationCanvas.Children.Remove(_activePreview);

        var tempOp = new CallAnnotateOpPayload
        {
            CallId = _callId,
            OpType = "Stroke",
            Kind = _tool,
            ColorHex = _colorHex,
            StrokeWidth = 4.0,
            Opacity = 1.0,
            PointsXy = new List<double>(_currentPointsXy)
        };
        _activePreview = ScreenAnnotationRenderer.CreateElement(tempOp, w, h);
        if (_activePreview is not null)
            AddAnnotationElementCapped(_activePreview);
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawing) return;
        _isDrawing = false;
        AnnotationCanvas.ReleaseMouseCapture();

        if (_tool == "Laser")
        {
            if (_localLaser is not null) _localLaser.Visibility = Visibility.Collapsed;
            EmitLaser(0, 0, false);
            return;
        }

        _activePreview = null;
        if (_currentPointsXy.Count >= 4)
        {
            _emitOp(new CallAnnotateOpPayload
            {
                CallId = _callId,
                OpType = "Stroke",
                ElementId = Guid.NewGuid().ToString("N"),
                Kind = _tool,
                ColorHex = _colorHex,
                StrokeWidth = 4.0,
                Opacity = 1.0,
                PointsXy = new List<double>(_currentPointsXy),
                TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        }
        _currentPointsXy.Clear();
    }

    private void EmitLaser(double nx, double ny, bool visible)
    {
        _emitOp(new CallAnnotateOpPayload
        {
            CallId = _callId,
            OpType = "Cursor",
            CursorX = Math.Clamp(nx, 0, 1),
            CursorY = Math.Clamp(ny, 0, 1),
            CursorVisible = visible,
            TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }

    private void OnClearClicked(object sender, RoutedEventArgs e)
    {
        ClearAllLocal();
        _emitClear();
    }

    private void OnCloseToolbarClicked(object sender, RoutedEventArgs e) => _onCloseRequested();

    private void OnToolbarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Button) return;
        _draggingToolbar = true;
        _toolbarDragStart = e.GetPosition(this);
        AnnotateToolbar.CaptureMouse();
    }

    private void OnToolbarMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_draggingToolbar) return;
        var cur = e.GetPosition(this);
        _toolbarTransform.X += cur.X - _toolbarDragStart.X;
        _toolbarTransform.Y += cur.Y - _toolbarDragStart.Y;
        _toolbarDragStart = cur;
    }

    private void OnToolbarMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingToolbar) return;
        _draggingToolbar = false;
        AnnotateToolbar.ReleaseMouseCapture();
    }
}
