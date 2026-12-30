using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AiLocalShare.App.Services;
using AiLocalShare.App.ViewModels;
using AiLocalShare.Core;
using AiLocalShare.Core.Network;
using AiLocalShare.Core.Whiteboard;
using Microsoft.Win32;
using WpfClipboard = System.Windows.Clipboard;
using WpfCursors = System.Windows.Input.Cursors;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfPoint = System.Windows.Point;
using WpfSaveFileDialog = Microsoft.Win32.SaveFileDialog;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AiLocalShare.App.Views;

public partial class WhiteboardControl : WpfUserControl
{
    private LanMessengerEngine? _hostEngine;
    private WhiteboardViewModel? _vm;
    private bool _isPickingEmoji;
    private readonly DispatcherTimer _laserTimer;
    private readonly Dictionary<string, LaserStrokeTrail> _remoteLaserByPeer = new();

    // Active interaction state
    private enum InteractionMode
    {
        None,
        Pan,
        DrawStroke,
        DrawShape,
        Laser,
        EraseCut,
        EraseWhole,
        Marquee,
        MosaicRegion,
        TransformMove,
        TransformResize,
        TransformRotate
    }

    private InteractionMode _mode = InteractionMode.None;
    private bool _spaceHeld;
    private WpfPoint _lastScreenPt;
    private WpfPoint _dragStartWorld;

    // Live freehand drawing state
    private WhiteboardElement? _activeDrawTemplate;
    private readonly List<WhiteboardPoint> _activeDrawWorldPoints = [];
    private DateTime _lastDrawSampleUtc;
    private DateTime _lastPreviewEmitUtc;
    private DateTime _lastCursorEmitUtc;

    // Live eraser cut batch state (for single-step Undo!)
    private readonly List<(double X, double Y)> _eraserSamples = [];
    private readonly Dictionary<string, WhiteboardElement> _cutBeforeSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cutCreatedFragmentIds = new(StringComparer.OrdinalIgnoreCase);

    // Laser trail state
    private LaserStrokeTrail? _activeLocalLaser;

    // Transform state (single or group)
    private TransformHandleKind _activeHandle = TransformHandleKind.None;
    private List<WhiteboardElement> _transformStartSnapshots = [];
    private Rect _transformStartGroupRect;
    private double _rotateStartAngleDeg;

    // Inline text editing state
    private WhiteboardElement? _editingTextModel;
    private bool _editingTextIsNew;

    // Internal object clipboard
    private List<WhiteboardElement> _elementClipboard = [];

    // Draggable Floating Docks state
    private FrameworkElement? _draggingDock;
    private WpfPoint _dockDragStartScreen;
    private double _dockStartLeft;
    private double _dockStartTop;

    public WhiteboardControl()
    {
        InitializeComponent();
        _laserTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _laserTimer.Tick += OnLaserTimerTick;
    }

    public void Bind(WhiteboardViewModel vm, LanMessengerEngine engine)
    {
        if (_vm is not null)
        {
            _vm.CanvasRefreshRequested -= OnVmCanvasRefresh;
            _vm.SelectedElementsRestyleRequested -= OnVmSelectedRestyle;
            _vm.ToolbarLayoutChanged -= ClampAllDocksIntoBounds;
            _vm.RemoteCursorUpdated -= OnRemoteCursorUpdated;
            _vm.ScreenshotPasteRequested -= PasteCapturedScreenshotAsync;
        }

        _vm = vm;
        DataContext = vm;
        Surface.Document = vm.Document;
        Surface.RemotePeerName = vm.PeerDisplayName;

        _vm.CanvasRefreshRequested += OnVmCanvasRefresh;
        _vm.SelectedElementsRestyleRequested += OnVmSelectedRestyle;
        _vm.ToolbarLayoutChanged += ClampAllDocksIntoBounds;
        _vm.RemoteCursorUpdated += OnRemoteCursorUpdated;
        _vm.ScreenshotPasteRequested += PasteCapturedScreenshotAsync;

        // Restore saved draggable toolbar positions (or defaults)
        Dispatcher.BeginInvoke(() =>
        {
            RestoreDockPositions(engine);
            ClampAllDocksIntoBounds();
            Surface.Redraw();
        });
    }

    public void BindWithEngine(WhiteboardViewModel vm, LanMessengerEngine engine)
    {
        _hostEngine = engine;
        Bind(vm, engine);
    }

    private void OnControlLoaded(object sender, RoutedEventArgs e)
    {
        _laserTimer.Start();
        ClampAllDocksIntoBounds();
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => ClampAllDocksIntoBounds();

    private (double DefX, double DefY) GetDefaultToolDockPos()
    {
        double hostW = Math.Max(400, HostRoot.ActualWidth);
        double hostH = Math.Max(300, HostRoot.ActualHeight);
        ToolDock.UpdateLayout();
        double w = ToolDock.ActualWidth > 0 ? ToolDock.ActualWidth : 400;
        double h = ToolDock.ActualHeight > 0 ? ToolDock.ActualHeight : 44;
        return (Math.Max(12, (hostW - w) * 0.5), Math.Max(60, hostH - h - 14));
    }

    private (double DefX, double DefY) GetDefaultInspectorDockPos()
    {
        double hostW = Math.Max(400, HostRoot.ActualWidth);
        double hostH = Math.Max(300, HostRoot.ActualHeight);
        InspectorDock.UpdateLayout();
        double w = InspectorDock.ActualWidth > 0 ? InspectorDock.ActualWidth : 274;
        double h = InspectorDock.ActualHeight > 0 ? InspectorDock.ActualHeight : 250;
        double toolLeft = Canvas.GetLeft(ToolDock);
        double toolTop = Canvas.GetTop(ToolDock);
        if (double.IsNaN(toolLeft) || double.IsNaN(toolTop))
            (toolLeft, toolTop) = GetDefaultToolDockPos();

        double x = Math.Clamp(toolLeft + 40, 12, Math.Max(12, hostW - w - 12));
        double y = Math.Clamp(toolTop - h - 10, 56, Math.Max(56, hostH - h - 68));
        return (x, y);
    }

    private void RestoreDockPositions(LanMessengerEngine engine)
    {
        if (engine.Settings.WhiteboardToolBarX is double tx && engine.Settings.WhiteboardToolBarY is double ty)
        {
            Canvas.SetLeft(ToolDock, tx);
            Canvas.SetTop(ToolDock, ty);
        }
        else
        {
            var (dx, dy) = GetDefaultToolDockPos();
            Canvas.SetLeft(ToolDock, dx);
            Canvas.SetTop(ToolDock, dy);
        }

        if (engine.Settings.WhiteboardInspectorX is double ix && engine.Settings.WhiteboardInspectorY is double iy)
        {
            Canvas.SetLeft(InspectorDock, ix);
            Canvas.SetTop(InspectorDock, iy);
        }
        else
        {
            var (dx, dy) = GetDefaultInspectorDockPos();
            Canvas.SetLeft(InspectorDock, dx);
            Canvas.SetTop(InspectorDock, dy);
        }
    }

    private void ClampAllDocksIntoBounds()
    {
        double hostW = HostRoot.ActualWidth;
        if (hostW > 20)
        {
            TopLeftCapsule.MaxWidth = Math.Max(140, hostW - 220);
        }

        var (tx, ty) = GetDefaultToolDockPos();
        if (_hostEngine?.Settings.WhiteboardToolBarX is null)
        {
            Canvas.SetLeft(ToolDock, tx);
            Canvas.SetTop(ToolDock, ty);
        }
        ClampDock(ToolDock, defaultLeft: tx, defaultTop: ty);

        var (ix, iy) = GetDefaultInspectorDockPos();
        if (_hostEngine?.Settings.WhiteboardInspectorX is null)
        {
            Canvas.SetLeft(InspectorDock, ix);
            Canvas.SetTop(InspectorDock, iy);
        }
        ClampDock(InspectorDock, defaultLeft: ix, defaultTop: iy);
    }

    private void ClampDock(FrameworkElement dock, double defaultLeft, double defaultTop)
    {
        double hostW = HostRoot.ActualWidth;
        double hostH = HostRoot.ActualHeight;
        if (hostW <= 20 || hostH <= 20) return;

        dock.UpdateLayout();
        double w = dock.ActualWidth > 0 ? dock.ActualWidth : 260;
        double h = dock.ActualHeight > 0 ? dock.ActualHeight : 48;

        double left = Canvas.GetLeft(dock);
        double top = Canvas.GetTop(dock);
        if (double.IsNaN(left)) left = defaultLeft;
        if (double.IsNaN(top)) top = defaultTop;

        left = Math.Clamp(left, 8, Math.Max(8, hostW - w - 8));
        top = Math.Clamp(top, 8, Math.Max(8, hostH - h - 8));

        Canvas.SetLeft(dock, left);
        Canvas.SetTop(dock, top);
    }

    #region Draggable Floating Toolbars
    private void OnDockGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        var dock = ReferenceEquals(sender, ToolDockGrip) ? (FrameworkElement)ToolDock : InspectorDock;
        if (e.ClickCount == 2)
        {
            // Double-click grip resets dock neatly to recommended default position
            if (ReferenceEquals(dock, ToolDock))
            {
                if (_hostEngine is not null)
                {
                    _hostEngine.Settings.WhiteboardToolBarX = null;
                    _hostEngine.Settings.WhiteboardToolBarY = null;
                    _hostEngine.SaveSettings();
                }
                var (dx, dy) = GetDefaultToolDockPos();
                Canvas.SetLeft(ToolDock, dx);
                Canvas.SetTop(ToolDock, dy);
            }
            else
            {
                if (_hostEngine is not null)
                {
                    _hostEngine.Settings.WhiteboardInspectorX = null;
                    _hostEngine.Settings.WhiteboardInspectorY = null;
                    _hostEngine.SaveSettings();
                }
                var (dx, dy) = GetDefaultInspectorDockPos();
                Canvas.SetLeft(InspectorDock, dx);
                Canvas.SetTop(InspectorDock, dy);
            }
            ClampAllDocksIntoBounds();
            e.Handled = true;
            return;
        }

        if (ReferenceEquals(dock, InspectorDock) && _vm is not null)
            _vm.IsInspectorPinned = true;

        _draggingDock = dock;
        _dockDragStartScreen = e.GetPosition(OverlayCanvas);
        _dockStartLeft = double.IsNaN(Canvas.GetLeft(dock)) ? 18 : Canvas.GetLeft(dock);
        _dockStartTop = double.IsNaN(Canvas.GetTop(dock)) ? 68 : Canvas.GetTop(dock);
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnDockGripMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_draggingDock is null) return;
        var cur = e.GetPosition(OverlayCanvas);
        double dx = cur.X - _dockDragStartScreen.X;
        double dy = cur.Y - _dockDragStartScreen.Y;

        double maxX = Math.Max(8, HostRoot.ActualWidth - _draggingDock.ActualWidth - 8);
        double maxY = Math.Max(8, HostRoot.ActualHeight - _draggingDock.ActualHeight - 8);

        Canvas.SetLeft(_draggingDock, Math.Clamp(_dockStartLeft + dx, 8, maxX));
        Canvas.SetTop(_draggingDock, Math.Clamp(_dockStartTop + dy, 8, maxY));
        e.Handled = true;
    }

    private void OnDockGripMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingDock is null) return;
        ((UIElement)sender).ReleaseMouseCapture();

        if (_hostEngine is not null)
        {
            if (ReferenceEquals(_draggingDock, ToolDock))
            {
                _hostEngine.Settings.WhiteboardToolBarX = Canvas.GetLeft(ToolDock);
                _hostEngine.Settings.WhiteboardToolBarY = Canvas.GetTop(ToolDock);
            }
            else if (ReferenceEquals(_draggingDock, InspectorDock))
            {
                _hostEngine.Settings.WhiteboardInspectorX = Canvas.GetLeft(InspectorDock);
                _hostEngine.Settings.WhiteboardInspectorY = Canvas.GetTop(InspectorDock);
            }
            _hostEngine.SaveSettings();
        }
        _draggingDock = null;
        e.Handled = true;
    }
    #endregion

    private void OnVmCanvasRefresh()
    {
        SyncSurfaceZoomPan();
        Surface.Redraw();
        UpdateSelectionUi();
    }

    private void OnVmSelectedRestyle()
    {
        if (_vm is null || Surface.SelectedIds.Count == 0) return;

        var live = _vm.Document.GetLiveElements();
        var targets = live.Where(e => Surface.SelectedIds.Contains(e.Id) && !e.IsLocked).ToList();
        if (targets.Count == 0) return;

        var befores = targets.Select(t => t.Clone()).ToList();
        foreach (var el in targets)
        {
            el.StrokeColorHex = _vm.SelectedColorHex;
            el.FillColorHex = _vm.SelectedColorHex;
            el.StrokeWidth = _vm.BrushSize;
            el.Opacity = _vm.Opacity;
            el.FillMode = _vm.ShapeFill;
            if (el.Kind == WhiteboardElementKind.Text)
            {
                el.FontFamily = _vm.TextFontFamily;
                el.FontSize = _vm.TextFontSize;
                el.FontBold = _vm.TextBold;
                el.FontItalic = _vm.TextItalic;
                el.HasTextBackground = _vm.TextHasBackground;
                el.TextBackgroundHex = _vm.TextBackgroundHex;
            }
        }

        _vm.CommitAndBroadcast(targets, befores);
    }

    private void SyncSurfaceZoomPan()
    {
        if (_vm is null) return;
        Surface.Zoom = _vm.Zoom;
    }

    private void UpdateSelectionUi()
    {
        if (_vm is null) return;
        var selected = _vm.Document.GetLiveElements().Where(e => Surface.SelectedIds.Contains(e.Id)).ToList();
        Surface.SelectedIds.Clear();
        foreach (var s in selected) Surface.SelectedIds.Add(s.Id);

        _vm.HasSelection = selected.Count > 0;
        _vm.SelectionStatusText = selected.Count switch
        {
            0 => string.Empty,
            1 => $"已選 1 項 · {(int)Math.Round(selected[0].Width)}×{(int)Math.Round(selected[0].Height)} · {Math.Round(selected[0].RotationDeg)}°",
            _ => $"已複選 {selected.Count} 項物件"
        };
    }

    private void OnRemoteCursorUpdated(WhiteboardCursorPayload c)
    {
        Surface.RemoteCursorVisible = c.IsVisible;
        Surface.RemoteCursorWorldPos = new WpfPoint(c.X, c.Y);
        Surface.RemoteCursorColorHex = c.ColorHex;

        if (c.IsLaser)
        {
            if (!_remoteLaserByPeer.TryGetValue(_vm!.PeerDeviceId, out var trail) ||
                (DateTime.UtcNow - trail.LastUpdatedUtc).TotalMilliseconds > 350)
            {
                trail = new LaserStrokeTrail { ColorHex = c.ColorHex };
                _remoteLaserByPeer[_vm.PeerDeviceId] = trail;
                Surface.LaserTrails.Add(trail);
            }
            trail.Points.Add(new WpfPoint(c.X, c.Y));
            trail.LastUpdatedUtc = DateTime.UtcNow;
        }
        Surface.Redraw();
    }

    private void OnLaserTimerTick(object? sender, EventArgs e)
    {
        if (Surface.LaserTrails.Count == 0) return;
        var now = DateTime.UtcNow;
        Surface.LaserTrails.RemoveAll(t => (now - t.LastUpdatedUtc).TotalSeconds > 1.85);
        Surface.Redraw();
    }

    #region Mouse & Canvas Interactions (Draw / Real Geometric Cut / Select-Move-Resize-Rotate)
    private void OnSurfaceAnyMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            _mode = InteractionMode.Pan;
            _lastScreenPt = e.GetPosition(Surface);
            Surface.CaptureMouse();
            Cursor = WpfCursors.Hand;
            e.Handled = true;
        }
    }

    private void OnSurfaceAnyMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && _mode == InteractionMode.Pan)
        {
            _mode = InteractionMode.None;
            Surface.ReleaseMouseCapture();
            Cursor = WpfCursors.Arrow;
            e.Handled = true;
        }
    }

    private void OnSurfaceRightDown(object sender, MouseButtonEventArgs e)
    {
        _mode = InteractionMode.Pan;
        _lastScreenPt = e.GetPosition(Surface);
        Surface.CaptureMouse();
        Cursor = WpfCursors.Hand;
    }

    private void OnSurfaceRightUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == InteractionMode.Pan)
        {
            _mode = InteractionMode.None;
            Surface.ReleaseMouseCapture();
            Cursor = WpfCursors.Arrow;
        }
    }

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null) return;
        Focus();
        CommitInlineTextIfOpen();
        _vm.CollapseUnpinnedInspector();

        var screenPt = e.GetPosition(Surface);
        var worldPt = Surface.ScreenToWorld(screenPt);
        _lastScreenPt = screenPt;
        _dragStartWorld = worldPt;

        if (_spaceHeld)
        {
            _mode = InteractionMode.Pan;
            Surface.CaptureMouse();
            Cursor = WpfCursors.Hand;
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.Eyedropper)
        {
            var sampled = Surface.SamplePixelColor(screenPt);
            if (sampled is { } c)
            {
                _vm.SelectedColorHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                _vm.StatusMessage = $"已吸取顏色 {_vm.SelectedColorHex}";
                _vm.ActiveTool = WhiteboardTool.Pen;
            }
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.Select)
        {
            HandleSelectMouseDown(worldPt, e.ClickCount);
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.Text)
        {
            StartNewTextElement(worldPt);
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.Callout)
        {
            PlaceCalloutBadge(worldPt);
            return;
        }

        Surface.CaptureMouse();

        if (_vm.ActiveTool == WhiteboardTool.EraserCut)
        {
            _mode = InteractionMode.EraseCut;
            _eraserSamples.Clear();
            _cutBeforeSnapshots.Clear();
            _cutCreatedFragmentIds.Clear();
            _eraserSamples.Add((worldPt.X, worldPt.Y));
            ApplyRealGeometricCutStep();
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.EraserWhole)
        {
            _mode = InteractionMode.EraseWhole;
            EraseWholeAt(worldPt);
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.Laser)
        {
            _mode = InteractionMode.Laser;
            _activeLocalLaser = new LaserStrokeTrail { ColorHex = "#EF4444" };
            _activeLocalLaser.Points.Add(worldPt);
            Surface.LaserTrails.Add(_activeLocalLaser);
            _vm.SendCursor(worldPt.X, worldPt.Y, true, isLaser: true);
            Surface.Redraw();
            return;
        }

        if (_vm.ActiveTool == WhiteboardTool.Mosaic)
        {
            _mode = InteractionMode.MosaicRegion;
            Surface.IsMosaicMarquee = true;
            Surface.MarqueeWorldRect = new Rect(worldPt, worldPt);
            Surface.CaptureMouse();
            Surface.Redraw();
            return;
        }

        if (_vm.IsAnyShapeTool)
        {
            _mode = InteractionMode.DrawShape;
            _activeDrawTemplate = new WhiteboardElement
            {
                AuthorDeviceId = _vm.LocalDeviceId,
                Kind = _vm.ActiveTool switch
                {
                    WhiteboardTool.Line => WhiteboardElementKind.Line,
                    WhiteboardTool.Arrow => WhiteboardElementKind.Arrow,
                    WhiteboardTool.Rect => WhiteboardElementKind.Rect,
                    _ => WhiteboardElementKind.Ellipse
                },
                ZIndex = _vm.Document.AllocateNextZIndex(),
                X = worldPt.X,
                Y = worldPt.Y,
                Width = 2,
                Height = 2,
                StrokeColorHex = _vm.SelectedColorHex,
                FillColorHex = _vm.SelectedColorHex,
                StrokeWidth = _vm.BrushSize,
                Opacity = _vm.Opacity,
                BrushStyle = _vm.BrushStyle,
                FillMode = _vm.ShapeFill,
                Points = [new(0, 0), new(1, 1)]
            };
            Surface.LivePreviewElements.Clear();
            Surface.LivePreviewElements.Add(_activeDrawTemplate);
            Surface.Redraw();
            return;
        }

        // Freehand Draw Brush (Pen / Calligraphy / Highlighter / Dashed / Dotted / Neon / Chalk)
        _mode = InteractionMode.DrawStroke;
        _activeDrawWorldPoints.Clear();
        _activeDrawWorldPoints.Add(new WhiteboardPoint(worldPt.X, worldPt.Y, 1.0));
        _lastDrawSampleUtc = DateTime.UtcNow;
        _activeDrawTemplate = new WhiteboardElement
        {
            AuthorDeviceId = _vm.LocalDeviceId,
            Kind = WhiteboardElementKind.Stroke,
            ZIndex = _vm.Document.AllocateNextZIndex(),
            StrokeColorHex = _vm.SelectedColorHex,
            StrokeWidth = _vm.BrushSize,
            Opacity = _vm.Opacity,
            BrushStyle = _vm.BrushStyle
        };
        UpdateFreehandLivePreview();
    }

    private void HandleSelectMouseDown(WpfPoint worldPt, int clickCount)
    {
        var live = _vm!.Document.GetLiveElements();
        var currentlySelected = live.Where(el => Surface.SelectedIds.Contains(el.Id)).ToList();

        // Check Transform Handles on existing selection first (Move Body / 8-Resize / Rotate)
        var handle = Surface.HitTestSelectionHandles(currentlySelected, worldPt);
        if (handle != TransformHandleKind.None)
        {
            if (clickCount == 2 && currentlySelected.Count == 1 && currentlySelected[0].Kind == WhiteboardElementKind.Text)
            {
                OpenInlineTextEditor(currentlySelected[0], isNew: false);
                return;
            }

            if (currentlySelected.All(e => e.IsLocked))
            {
                _vm.StatusMessage = "此物件已鎖定，請先於右側面板點擊「鎖定」解鎖";
                return;
            }

            _transformStartSnapshots = currentlySelected.Where(e => !e.IsLocked).Select(e => e.Clone()).ToList();
            _transformStartGroupRect = _transformStartSnapshots.Count == 1
                ? new Rect(_transformStartSnapshots[0].X, _transformStartSnapshots[0].Y,
                    _transformStartSnapshots[0].Width, _transformStartSnapshots[0].Height)
                : WhiteboardSurface.GetGroupWorldAabb(_transformStartSnapshots);

            _activeHandle = handle;
            _mode = handle switch
            {
                TransformHandleKind.Body => InteractionMode.TransformMove,
                TransformHandleKind.Rotate => InteractionMode.TransformRotate,
                _ => InteractionMode.TransformResize
            };

            if (_mode == InteractionMode.TransformRotate)
            {
                double cx = _transformStartGroupRect.X + _transformStartGroupRect.Width * 0.5;
                double cy = _transformStartGroupRect.Y + _transformStartGroupRect.Height * 0.5;
                _rotateStartAngleDeg = Math.Atan2(worldPt.Y - cy, worldPt.X - cx) * 180.0 / Math.PI;
            }

            Surface.CaptureMouse();
            return;
        }

        // Hit-test topmost object (including cut stroke fragments!)
        WhiteboardElement? hit = null;
        for (int i = live.Count - 1; i >= 0; i--)
        {
            if (WhiteboardGeometry.HitTestElement(live[i], worldPt.X, worldPt.Y, 9.0 / _vm.Zoom))
            {
                hit = live[i];
                break;
            }
        }

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (hit is not null)
        {
            if (!shift)
            {
                Surface.SelectedIds.Clear();
                Surface.SelectedIds.Add(hit.Id);
            }
            else
            {
                if (!Surface.SelectedIds.Add(hit.Id))
                    Surface.SelectedIds.Remove(hit.Id);
            }

            UpdateSelectionUi();
            Surface.Redraw();

            if (clickCount == 2 && hit.Kind == WhiteboardElementKind.Text)
            {
                OpenInlineTextEditor(hit, isNew: false);
                return;
            }

            if (!hit.IsLocked && Surface.SelectedIds.Contains(hit.Id))
            {
                var updatedSel = live.Where(e => Surface.SelectedIds.Contains(e.Id) && !e.IsLocked).ToList();
                _transformStartSnapshots = updatedSel.Select(e => e.Clone()).ToList();
                _transformStartGroupRect = WhiteboardSurface.GetGroupWorldAabb(_transformStartSnapshots);
                _activeHandle = TransformHandleKind.Body;
                _mode = InteractionMode.TransformMove;
                Surface.CaptureMouse();
            }
            return;
        }

        // Clicked empty background -> start Marquee multi-selection box!
        if (!shift)
            Surface.SelectedIds.Clear();
        UpdateSelectionUi();
        _mode = InteractionMode.Marquee;
        Surface.MarqueeWorldRect = new Rect(worldPt, worldPt);
        Surface.CaptureMouse();
        Surface.Redraw();
    }

    private void OnSurfaceMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_vm is null) return;
        var screenPt = e.GetPosition(Surface);
        var worldPt = Surface.ScreenToWorld(screenPt);

        Surface.CursorWorldPos = worldPt;
        Surface.ShowEraserReticle = _vm.IsAnyEraserTool;
        Surface.ShowBrushReticle = _vm.IsAnyDrawBrush;
        Surface.ReticleWorldRadius = _vm.IsAnyEraserTool ? _vm.EraserSize : Math.Max(1.5, _vm.BrushSize * 0.5);
        Surface.ReticleColorHex = _vm.SelectedColorHex;

        // Broadcast remote live cursor at 35Hz when moved
        var now = DateTime.UtcNow;
        if ((now - _lastCursorEmitUtc).TotalMilliseconds >= 28)
        {
            _lastCursorEmitUtc = now;
            _vm.SendCursor(worldPt.X, worldPt.Y, true, _mode == InteractionMode.Laser);
        }

        if (_mode == InteractionMode.Pan)
        {
            Surface.PanX += screenPt.X - _lastScreenPt.X;
            Surface.PanY += screenPt.Y - _lastScreenPt.Y;
            _lastScreenPt = screenPt;
            Surface.Redraw();
            return;
        }

        if (_mode == InteractionMode.DrawStroke)
        {
            var last = _activeDrawWorldPoints[^1];
            double dist = double.Hypot(worldPt.X - last.X, worldPt.Y - last.Y);
            if (dist >= 1.5 / _vm.Zoom)
            {
                double elapsedMs = Math.Max(4.0, (now - _lastDrawSampleUtc).TotalMilliseconds);
                double speed = dist / elapsedMs; // px/ms
                // Slower movement = wider calligraphy, fast stroke = crisp thinner line
                double pressure = Math.Clamp(1.35 - speed * 0.45, 0.45, 1.35);
                _lastDrawSampleUtc = now;
                _activeDrawWorldPoints.Add(new WhiteboardPoint(worldPt.X, worldPt.Y, pressure));
                UpdateFreehandLivePreview();
            }
            return;
        }

        if (_mode == InteractionMode.DrawShape && _activeDrawTemplate is not null)
        {
            UpdateShapePreview(worldPt);
            return;
        }

        if (_mode == InteractionMode.Laser && _activeLocalLaser is not null)
        {
            _activeLocalLaser.Points.Add(worldPt);
            _activeLocalLaser.LastUpdatedUtc = DateTime.UtcNow;
            Surface.Redraw();
            return;
        }

        if (_mode == InteractionMode.EraseCut)
        {
            _eraserSamples.Add((worldPt.X, worldPt.Y));
            ApplyRealGeometricCutStep();
            return;
        }

        if (_mode == InteractionMode.EraseWhole)
        {
            EraseWholeAt(worldPt);
            return;
        }

        if (_mode is InteractionMode.Marquee or InteractionMode.MosaicRegion)
        {
            double x = Math.Min(_dragStartWorld.X, worldPt.X);
            double y = Math.Min(_dragStartWorld.Y, worldPt.Y);
            double w = Math.Abs(worldPt.X - _dragStartWorld.X);
            double h = Math.Abs(worldPt.Y - _dragStartWorld.Y);
            Surface.MarqueeWorldRect = new Rect(x, y, w, h);
            Surface.Redraw();
            return;
        }

        if (_mode is InteractionMode.TransformMove or InteractionMode.TransformResize or InteractionMode.TransformRotate)
        {
            ApplyInteractiveTransform(worldPt);
            return;
        }

        // Idle hover feedback
        UpdateIdleCursor(worldPt);
        Surface.Redraw();
    }

    private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || _mode == InteractionMode.None) return;
        var mode = _mode;
        _mode = InteractionMode.None;
        Surface.ReleaseMouseCapture();
        Surface.ShowRotationPill = false;

        if (mode == InteractionMode.Pan)
        {
            Cursor = WpfCursors.Arrow;
            return;
        }

        if (mode == InteractionMode.DrawStroke && _activeDrawTemplate is not null)
        {
            if (_activeDrawWorldPoints.Count == 1)
                _activeDrawWorldPoints.Add(new WhiteboardPoint(_activeDrawWorldPoints[0].X + 0.5, _activeDrawWorldPoints[0].Y + 0.5, 1.0));

            var committed = WhiteboardGeometry.CreateStrokeFromWorldPoints(
                _activeDrawTemplate,
                _activeDrawWorldPoints,
                explicitId: _activeDrawTemplate.Id,
                explicitZIndex: _activeDrawTemplate.ZIndex);

            Surface.LivePreviewElements.Clear();
            _vm.CommitAndBroadcast([committed]);
            _activeDrawTemplate = null;
            _activeDrawWorldPoints.Clear();
            return;
        }

        if (mode == InteractionMode.DrawShape && _activeDrawTemplate is not null)
        {
            Surface.LivePreviewElements.Clear();
            if (_activeDrawTemplate.Width > 3 || _activeDrawTemplate.Height > 3)
            {
                _vm.CommitAndBroadcast([_activeDrawTemplate]);
                Surface.SelectedIds.Clear();
                Surface.SelectedIds.Add(_activeDrawTemplate.Id);
                UpdateSelectionUi();
            }
            _activeDrawTemplate = null;
            Surface.Redraw();
            return;
        }

        if (mode == InteractionMode.EraseCut)
        {
            CommitRealGeometricCutBatch();
            return;
        }

        if (mode == InteractionMode.MosaicRegion && Surface.MarqueeWorldRect is { } mosaicRect)
        {
            Surface.MarqueeWorldRect = null;
            Surface.IsMosaicMarquee = false;
            Surface.Redraw();

            if (mosaicRect.Width >= 8 && mosaicRect.Height >= 8)
            {
                int blockSize = (int)Math.Round(_vm.MosaicBlockSize);
                var result = Surface.CaptureMosaicRegionPng(mosaicRect, blockSize);
                if (result is { } res)
                {
                    var vm = _vm;
                    string assetId = Guid.NewGuid().ToString("N");
                    _ = Task.Run(async () =>
                    {
                        await vm.TransmitImageAssetAsync(assetId, res.PngBytes, res.PixelWidth, res.PixelHeight);
                        await Dispatcher.InvokeAsync(() =>
                        {
                            var imgEl = new WhiteboardElement
                            {
                                AuthorDeviceId = vm.LocalDeviceId,
                                Kind = WhiteboardElementKind.Image,
                                ZIndex = vm.Document.AllocateNextZIndex(),
                                X = mosaicRect.X,
                                Y = mosaicRect.Y,
                                Width = mosaicRect.Width,
                                Height = mosaicRect.Height,
                                NaturalWidth = res.PixelWidth,
                                NaturalHeight = res.PixelHeight,
                                ImageAssetId = assetId,
                                Opacity = 1.0
                            };
                            vm.CommitAndBroadcast([imgEl]);
                            vm.StatusMessage = $"已套用區域馬賽克 ({blockSize}px)";
                        });
                    });
                }
            }
            return;
        }

        if (mode == InteractionMode.Marquee && Surface.MarqueeWorldRect is { } mRect)
        {
            Surface.MarqueeWorldRect = null;
            foreach (var el in _vm.Document.GetLiveElements())
            {
                var (x0, y0, x1, y1) = WhiteboardGeometry.GetWorldAabb(el);
                var elRect = new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
                if (mRect.IntersectsWith(elRect))
                    Surface.SelectedIds.Add(el.Id);
            }
            UpdateSelectionUi();
            Surface.Redraw();
            return;
        }

        if (mode is InteractionMode.TransformMove or InteractionMode.TransformResize or InteractionMode.TransformRotate)
        {
            var currentLive = _vm.Document.GetLiveElements()
                .Where(el => _transformStartSnapshots.Any(s => s.Id == el.Id))
                .ToList();
            if (currentLive.Count > 0)
                _vm.CommitAndBroadcast(currentLive, _transformStartSnapshots);

            _transformStartSnapshots.Clear();
            UpdateSelectionUi();
            Surface.Redraw();
        }
    }

    private void OnSurfaceMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_vm is null) return;
        var screenPt = e.GetPosition(Surface);
        var worldBefore = Surface.ScreenToWorld(screenPt);

        double factor = e.Delta > 0 ? 1.12 : 1.0 / 1.12;
        _vm.Zoom = Math.Clamp(_vm.Zoom * factor, 0.25, 4.0);
        Surface.Zoom = _vm.Zoom;

        // Zoom cleanly anchored to cursor world position
        Surface.PanX = screenPt.X - worldBefore.X * _vm.Zoom;
        Surface.PanY = screenPt.Y - worldBefore.Y * _vm.Zoom;
        Surface.Redraw();
    }

    private void OnSurfaceMouseLeave(object sender, WpfMouseEventArgs e)
    {
        Surface.CursorWorldPos = null;
        Surface.HoveredEraseId = null;
        _vm?.SendCursor(0, 0, false, false);
        Surface.Redraw();
    }

    private void UpdateFreehandLivePreview()
    {
        if (_vm is null || _activeDrawTemplate is null || _activeDrawWorldPoints.Count == 0) return;

        var preview = WhiteboardGeometry.CreateStrokeFromWorldPoints(
            _activeDrawTemplate,
            _activeDrawWorldPoints,
            explicitId: _activeDrawTemplate.Id,
            explicitZIndex: _activeDrawTemplate.ZIndex);

        Surface.LivePreviewElements.Clear();
        Surface.LivePreviewElements.Add(preview);
        Surface.Redraw();

        var now = DateTime.UtcNow;
        if ((now - _lastPreviewEmitUtc).TotalMilliseconds >= 30)
        {
            _lastPreviewEmitUtc = now;
            _vm.SendLivePreview(preview);
        }
    }

    private void UpdateShapePreview(WpfPoint worldPt)
    {
        if (_activeDrawTemplate is null) return;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        double ax = _dragStartWorld.X, ay = _dragStartWorld.Y;
        double bx = worldPt.X, by = worldPt.Y;

        if (shift)
        {
            double dx = bx - ax, dy = by - ay;
            if (_activeDrawTemplate.Kind is WhiteboardElementKind.Rect or WhiteboardElementKind.Ellipse)
            {
                double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                bx = ax + (dx >= 0 ? side : -side);
                by = ay + (dy >= 0 ? side : -side);
            }
            else if (_activeDrawTemplate.Kind is WhiteboardElementKind.Line or WhiteboardElementKind.Arrow)
            {
                double ang = Math.Atan2(dy, dx);
                double snapped = Math.Round(ang / (Math.PI / 4)) * (Math.PI / 4);
                double len = double.Hypot(dx, dy);
                bx = ax + len * Math.Cos(snapped);
                by = ay + len * Math.Sin(snapped);
            }
        }

        double minX = Math.Min(ax, bx), minY = Math.Min(ay, by);
        double w = Math.Max(2.0, Math.Abs(bx - ax));
        double h = Math.Max(2.0, Math.Abs(by - ay));

        _activeDrawTemplate.X = minX;
        _activeDrawTemplate.Y = minY;
        _activeDrawTemplate.Width = w;
        _activeDrawTemplate.Height = h;

        if (_activeDrawTemplate.Kind is WhiteboardElementKind.Line or WhiteboardElementKind.Arrow)
        {
            double n0x = (ax - minX) / w, n0y = (ay - minY) / h;
            double n1x = (bx - minX) / w, n1y = (by - minY) / h;
            _activeDrawTemplate.Points = [new(n0x, n0y), new(n1x, n1y)];
        }

        Surface.LivePreviewElements.Clear();
        Surface.LivePreviewElements.Add(_activeDrawTemplate);
        Surface.Redraw();
    }
    #endregion

    #region Real Geometric Eraser Cut & Whole Erase
    private void ApplyRealGeometricCutStep()
    {
        if (_vm is null || _eraserSamples.Count == 0) return;

        // Only evaluate last 2 samples as live swept segment for ultra-fast interactive cutting
        var seg = _eraserSamples.Count >= 2
            ? [_eraserSamples[^2], _eraserSamples[^1]]
            : new List<(double X, double Y)> { _eraserSamples[0] };

        var live = _vm.Document.GetLiveElements();
        bool anyChange = false;
        var updatedLiveBatch = new List<WhiteboardElement>();

        foreach (var el in live)
        {
            var (modified, fragments) = WhiteboardGeometry.CutElementByEraserPath(
                el, seg, _vm.EraserSize, _vm.LocalDeviceId);

            if (!modified) continue;
            anyChange = true;

            if (!_cutCreatedFragmentIds.Remove(el.Id))
                _cutBeforeSnapshots.TryAdd(el.Id, el.Clone());

            var tombstone = el.Clone();
            tombstone.IsDeleted = true;
            updatedLiveBatch.Add(tombstone);
            foreach (var frag in fragments)
            {
                _cutCreatedFragmentIds.Add(frag.Id);
                updatedLiveBatch.Add(frag);
            }
        }

        if (anyChange)
        {
            foreach (var item in updatedLiveBatch)
                _vm.Document.ApplyLivePreview(item);

            var previewOp = new WhiteboardOpMessage
            {
                AuthorDeviceId = _vm.LocalDeviceId,
                OpType = WhiteboardOpType.StrokePreview,
                Elements = updatedLiveBatch
            };
            _hostEngine?.SendWhiteboardPreviewNonBlocking(_vm.PeerDeviceId, previewOp);
            Surface.Redraw();
        }
        else
        {
            Surface.Redraw();
        }
    }

    private void CommitRealGeometricCutBatch()
    {
        if (_vm is null || _cutBeforeSnapshots.Count == 0) return;

        var afters = new List<WhiteboardElement>();
        foreach (var orig in _cutBeforeSnapshots.Values)
        {
            var del = orig.Clone();
            del.IsDeleted = true;
            afters.Add(del);
        }

        var liveFragments = _vm.Document.GetLiveElements()
            .Where(e => _cutCreatedFragmentIds.Contains(e.Id))
            .ToList();

        var befores = _cutBeforeSnapshots.Values.ToList();
        var cleanAllAfter = afters.Concat(liveFragments).ToList();

        _vm.CommitAndBroadcast(cleanAllAfter, befores);
        _cutBeforeSnapshots.Clear();
        _cutCreatedFragmentIds.Clear();
        _eraserSamples.Clear();
        _vm.StatusMessage = "已進行幾何切割擦除（每段保留獨立移動／縮放／旋轉）";
    }

    private void EraseWholeAt(WpfPoint worldPt)
    {
        if (_vm is null) return;
        var live = _vm.Document.GetLiveElements();
        for (int i = live.Count - 1; i >= 0; i--)
        {
            var el = live[i];
            if (el.IsLocked) continue;
            if (WhiteboardGeometry.HitTestElement(el, worldPt.X, worldPt.Y, _vm.EraserSize / _vm.Zoom))
            {
                var before = el.Clone();
                var deleted = el.Clone();
                deleted.IsDeleted = true;
                Surface.SelectedIds.Remove(el.Id);
                _vm.CommitAndBroadcast([deleted], [before]);
                UpdateSelectionUi();
                return;
            }
        }
    }

    private void UpdateIdleCursor(WpfPoint worldPt)
    {
        if (_vm is null) return;
        if (_vm.ActiveTool == WhiteboardTool.EraserWhole)
        {
            var live = _vm.Document.GetLiveElements();
            Surface.HoveredEraseId = null;
            for (int i = live.Count - 1; i >= 0; i--)
            {
                if (!live[i].IsLocked && WhiteboardGeometry.HitTestElement(live[i], worldPt.X, worldPt.Y, _vm.EraserSize))
                {
                    Surface.HoveredEraseId = live[i].Id;
                    break;
                }
            }
            Cursor = WpfCursors.Cross;
            return;
        }
        Surface.HoveredEraseId = null;

        if (_vm.ActiveTool == WhiteboardTool.Select)
        {
            var selected = _vm.Document.GetLiveElements().Where(e => Surface.SelectedIds.Contains(e.Id)).ToList();
            var h = Surface.HitTestSelectionHandles(selected, worldPt);
            Cursor = h switch
            {
                TransformHandleKind.Rotate => WpfCursors.Hand,
                TransformHandleKind.TopLeft or TransformHandleKind.BottomRight => WpfCursors.SizeNWSE,
                TransformHandleKind.TopRight or TransformHandleKind.BottomLeft => WpfCursors.SizeNESW,
                TransformHandleKind.Left or TransformHandleKind.Right => WpfCursors.SizeWE,
                TransformHandleKind.Top or TransformHandleKind.Bottom => WpfCursors.SizeNS,
                TransformHandleKind.Body => WpfCursors.SizeAll,
                _ => WpfCursors.Arrow
            };
        }
        else if (_vm.ActiveTool == WhiteboardTool.Text)
        {
            Cursor = WpfCursors.IBeam;
        }
        else
        {
            Cursor = WpfCursors.Cross;
        }
    }
    #endregion

    #region Unified Move / 8-Handle Resize / 360° Rotate
    private void ApplyInteractiveTransform(WpfPoint worldPt)
    {
        if (_vm is null || _transformStartSnapshots.Count == 0) return;

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        if (_mode == InteractionMode.TransformMove)
        {
            double dx = worldPt.X - _dragStartWorld.X;
            double dy = worldPt.Y - _dragStartWorld.Y;
            foreach (var snap in _transformStartSnapshots)
            {
                var live = _vm.Document.GetElement(snap.Id);
                if (live is null) continue;
                live.X = snap.X + dx;
                live.Y = snap.Y + dy;
                _vm.Document.ApplyLivePreview(live);
            }
            Surface.Redraw();
            return;
        }

        if (_mode == InteractionMode.TransformRotate)
        {
            double cx = _transformStartGroupRect.X + _transformStartGroupRect.Width * 0.5;
            double cy = _transformStartGroupRect.Y + _transformStartGroupRect.Height * 0.5;
            double curAng = Math.Atan2(worldPt.Y - cy, worldPt.X - cx) * 180.0 / Math.PI;
            double deltaDeg = curAng - _rotateStartAngleDeg;

            if (_transformStartSnapshots.Count == 1)
            {
                var snap = _transformStartSnapshots[0];
                double nextAngle = (snap.RotationDeg + deltaDeg) % 360.0;
                if (nextAngle < 0) nextAngle += 360.0;
                if (shift) nextAngle = Math.Round(nextAngle / 15.0) * 15.0;

                var live = _vm.Document.GetElement(snap.Id);
                if (live is not null)
                {
                    live.RotationDeg = nextAngle;
                    _vm.Document.ApplyLivePreview(live);
                }
                Surface.ShowRotationPill = true;
                Surface.RotationPillDegrees = nextAngle;
                Surface.RotationPillWorldPos = new WpfPoint(worldPt.X + 14 / _vm.Zoom, worldPt.Y - 10 / _vm.Zoom);
            }
            else
            {
                if (shift) deltaDeg = Math.Round(deltaDeg / 15.0) * 15.0;
                double rad = deltaDeg * Math.PI / 180.0;
                double cos = Math.Cos(rad), sin = Math.Sin(rad);
                foreach (var snap in _transformStartSnapshots)
                {
                    var live = _vm.Document.GetElement(snap.Id);
                    if (live is null) continue;
                    var (scx, scy) = WhiteboardGeometry.GetCenter(snap);
                    double rx = scx - cx, ry = scy - cy;
                    double ncx = cx + rx * cos - ry * sin;
                    double ncy = cy + rx * sin + ry * cos;
                    live.X = ncx - snap.Width * 0.5;
                    live.Y = ncy - snap.Height * 0.5;
                    live.RotationDeg = (snap.RotationDeg + deltaDeg + 360.0) % 360.0;
                    _vm.Document.ApplyLivePreview(live);
                }
                Surface.ShowRotationPill = true;
                Surface.RotationPillDegrees = ((deltaDeg % 360) + 360) % 360;
                Surface.RotationPillWorldPos = new WpfPoint(worldPt.X + 14 / _vm.Zoom, worldPt.Y - 10 / _vm.Zoom);
            }
            Surface.Redraw();
            return;
        }

        if (_mode == InteractionMode.TransformResize)
        {
            if (_transformStartSnapshots.Count == 1)
                ResizeSingleElement(_transformStartSnapshots[0], worldPt, shift, alt);
            else
                ResizeGroupElements(worldPt, shift, alt);
            Surface.Redraw();
        }
    }

    private void ResizeSingleElement(WhiteboardElement snap, WpfPoint worldPt, bool preserveAspect, bool symmetric)
    {
        if (_vm is null) return;
        var (lx, ly) = WhiteboardGeometry.TransformWorldToBoxLocal(snap, worldPt.X, worldPt.Y);

        double left = 0, top = 0, right = snap.Width, bottom = snap.Height;
        switch (_activeHandle)
        {
            case TransformHandleKind.TopLeft: left = lx; top = ly; break;
            case TransformHandleKind.Top: top = ly; break;
            case TransformHandleKind.TopRight: right = lx; top = ly; break;
            case TransformHandleKind.Right: right = lx; break;
            case TransformHandleKind.BottomRight: right = lx; bottom = ly; break;
            case TransformHandleKind.Bottom: bottom = ly; break;
            case TransformHandleKind.BottomLeft: left = lx; bottom = ly; break;
            case TransformHandleKind.Left: left = lx; break;
        }

        if (symmetric)
        {
            double cx0 = snap.Width * 0.5, cy0 = snap.Height * 0.5;
            if (_activeHandle is TransformHandleKind.Left or TransformHandleKind.TopLeft or TransformHandleKind.BottomLeft)
                right = 2 * cx0 - left;
            else if (_activeHandle is TransformHandleKind.Right or TransformHandleKind.TopRight or TransformHandleKind.BottomRight)
                left = 2 * cx0 - right;
            if (_activeHandle is TransformHandleKind.Top or TransformHandleKind.TopLeft or TransformHandleKind.TopRight)
                bottom = 2 * cy0 - top;
            else if (_activeHandle is TransformHandleKind.Bottom or TransformHandleKind.BottomLeft or TransformHandleKind.BottomRight)
                top = 2 * cy0 - bottom;
        }

        double newW = Math.Max(8.0, right - left);
        double newH = Math.Max(8.0, bottom - top);

        if (preserveAspect && snap.Height > 1 &&
            _activeHandle is TransformHandleKind.TopLeft or TransformHandleKind.TopRight or TransformHandleKind.BottomLeft or TransformHandleKind.BottomRight)
        {
            double aspect = snap.Width / snap.Height;
            if (newW / newH > aspect) newW = newH * aspect;
            else newH = newW / aspect;

            if (_activeHandle is TransformHandleKind.TopLeft or TransformHandleKind.BottomLeft)
                left = right - newW;
            if (_activeHandle is TransformHandleKind.TopLeft or TransformHandleKind.TopRight)
                top = bottom - newH;
        }

        // Convert box center offset back through RotationDeg so opposite anchor stays pinned in world space!
        double localCenterOffsetX = (left + newW * 0.5) - snap.Width * 0.5;
        double localCenterOffsetY = (top + newH * 0.5) - snap.Height * 0.5;
        double rad = snap.RotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double worldOffsetX = localCenterOffsetX * cos - localCenterOffsetY * sin;
        double worldOffsetY = localCenterOffsetX * sin + localCenterOffsetY * cos;

        double oldCx = snap.X + snap.Width * 0.5;
        double oldCy = snap.Y + snap.Height * 0.5;
        double newCx = oldCx + worldOffsetX;
        double newCy = oldCy + worldOffsetY;

        var live = _vm.Document.GetElement(snap.Id);
        if (live is null) return;
        live.X = newCx - newW * 0.5;
        live.Y = newCy - newH * 0.5;
        live.Width = newW;
        live.Height = newH;
        _vm.Document.ApplyLivePreview(live);
    }

    private void ResizeGroupElements(WpfPoint worldPt, bool preserveAspect, bool symmetric)
    {
        if (_vm is null) return;
        var r = _transformStartGroupRect;
        double left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;

        switch (_activeHandle)
        {
            case TransformHandleKind.TopLeft: left = worldPt.X; top = worldPt.Y; break;
            case TransformHandleKind.Top: top = worldPt.Y; break;
            case TransformHandleKind.TopRight: right = worldPt.X; top = worldPt.Y; break;
            case TransformHandleKind.Right: right = worldPt.X; break;
            case TransformHandleKind.BottomRight: right = worldPt.X; bottom = worldPt.Y; break;
            case TransformHandleKind.Bottom: bottom = worldPt.Y; break;
            case TransformHandleKind.BottomLeft: left = worldPt.X; bottom = worldPt.Y; break;
            case TransformHandleKind.Left: left = worldPt.X; break;
        }

        double newW = Math.Max(12.0, right - left);
        double newH = Math.Max(12.0, bottom - top);
        if (preserveAspect && r.Height > 1)
        {
            double aspect = r.Width / r.Height;
            if (newW / newH > aspect) newW = newH * aspect;
            else newH = newW / aspect;
        }

        double sx = newW / Math.Max(2.0, r.Width);
        double sy = newH / Math.Max(2.0, r.Height);

        foreach (var snap in _transformStartSnapshots)
        {
            var live = _vm.Document.GetElement(snap.Id);
            if (live is null) continue;
            live.X = left + (snap.X - r.Left) * sx;
            live.Y = top + (snap.Y - r.Top) * sy;
            live.Width = Math.Max(4.0, snap.Width * sx);
            live.Height = Math.Max(4.0, snap.Height * sy);
            _vm.Document.ApplyLivePreview(live);
        }
    }
    #endregion

    #region Text Box Editing & Callout
    private void StartNewTextElement(WpfPoint worldPt)
    {
        if (_vm is null) return;
        var el = new WhiteboardElement
        {
            AuthorDeviceId = _vm.LocalDeviceId,
            Kind = WhiteboardElementKind.Text,
            ZIndex = _vm.Document.AllocateNextZIndex(),
            X = worldPt.X,
            Y = worldPt.Y,
            Width = 220,
            Height = 46,
            StrokeColorHex = _vm.SelectedColorHex,
            Opacity = _vm.Opacity,
            Text = string.Empty,
            FontFamily = _vm.TextFontFamily,
            FontSize = _vm.TextFontSize,
            FontBold = _vm.TextBold,
            FontItalic = _vm.TextItalic,
            HasTextBackground = _vm.TextHasBackground,
            TextBackgroundHex = _vm.TextBackgroundHex
        };
        OpenInlineTextEditor(el, isNew: true);
    }

    private void OpenInlineTextEditor(WhiteboardElement el, bool isNew)
    {
        _editingTextModel = el.Clone();
        _editingTextIsNew = isNew;
        Surface.EditingTextElementId = el.Id;
        Surface.Redraw();

        var screenPos = Surface.WorldToScreen(new WpfPoint(el.X, el.Y));
        TextEditOverlay.Margin = new Thickness(
            Math.Clamp(screenPos.X, 12, Math.Max(12, HostRoot.ActualWidth - 220)),
            Math.Clamp(screenPos.Y, 12, Math.Max(12, HostRoot.ActualHeight - 100)),
            0, 0);

        InlineTextBox.Text = el.Text;
        InlineTextBox.FontFamily = new System.Windows.Media.FontFamily(el.FontFamily);
        InlineTextBox.FontSize = Math.Clamp(el.FontSize * (_vm?.Zoom ?? 1.0), 12, 42);
        InlineTextBox.FontWeight = el.FontBold ? FontWeights.Bold : FontWeights.Normal;
        InlineTextBox.FontStyle = el.FontItalic ? FontStyles.Italic : FontStyles.Normal;
        InlineTextBox.Width = Math.Max(180, el.Width * (_vm?.Zoom ?? 1.0));

        TextEditOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            InlineTextBox.Focus();
            InlineTextBox.SelectAll();
        });
    }

    private void CommitInlineTextIfOpen()
    {
        if (TextEditOverlay.Visibility != Visibility.Visible || _editingTextModel is null || _vm is null)
            return;

        string txt = InlineTextBox.Text;
        TextEditOverlay.Visibility = Visibility.Collapsed;
        Surface.EditingTextElementId = null;

        if (string.IsNullOrWhiteSpace(txt))
        {
            if (!_editingTextIsNew)
            {
                var before = _editingTextModel.Clone();
                var del = _editingTextModel.Clone();
                del.IsDeleted = true;
                _vm.CommitAndBroadcast([del], [before]);
            }
            _editingTextModel = null;
            Surface.Redraw();
            return;
        }

        var beforeState = _editingTextIsNew ? null : _editingTextModel.Clone();
        _editingTextModel.Text = txt;
        _editingTextModel.FontFamily = _vm.TextFontFamily;
        _editingTextModel.FontSize = _vm.TextFontSize;
        _editingTextModel.FontBold = _vm.TextBold;
        _editingTextModel.FontItalic = _vm.TextItalic;
        _editingTextModel.HasTextBackground = _vm.TextHasBackground;
        _editingTextModel.TextBackgroundHex = _vm.TextBackgroundHex;
        _editingTextModel.StrokeColorHex = _vm.SelectedColorHex;

        // Auto-measure height cleanly for multiline wrapping (including color emojis)
        int lines = Math.Max(1, txt.Split('\n').Length);
        _editingTextModel.Width = Math.Max(_editingTextModel.Width, 160);
        double minH = lines * (_editingTextModel.FontSize * 1.45) + 14;
        if (ColorEmojiRenderer.ContainsEmoji(txt))
        {
            var measured = ColorEmojiRenderer.RenderTextBlockWithColorEmoji(
                txt,
                _editingTextModel.FontFamily,
                _editingTextModel.FontSize,
                _editingTextModel.FontBold,
                _editingTextModel.FontItalic,
                System.Windows.Media.Colors.White,
                Math.Max(24, _editingTextModel.Width - 12));
            if (measured.HasValue)
                minH = Math.Max(minH, measured.Value.LogicalHeight + 10);
        }
        _editingTextModel.Height = Math.Max(_editingTextModel.Height, minH);

        _vm.CommitAndBroadcast([_editingTextModel], beforeState is not null ? [beforeState] : null);
        Surface.SelectedIds.Clear();
        Surface.SelectedIds.Add(_editingTextModel.Id);
        _editingTextModel = null;
        UpdateSelectionUi();
        Surface.Redraw();
    }

    private void OnInlineTextKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            TextEditOverlay.Visibility = Visibility.Collapsed;
            Surface.EditingTextElementId = null;
            _editingTextModel = null;
            Surface.Redraw();
            e.Handled = true;
        }
        else if (e.Key == Key.E && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            OnWbEmojiClicked(sender, e);
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            CommitInlineTextIfOpen();
            e.Handled = true;
        }
    }

    private void OnMosaicToolClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.IsMosaicTool)
        {
            _vm.ShowMosaicSizePopup = !_vm.ShowMosaicSizePopup;
        }
        else
        {
            _vm.ActiveTool = WhiteboardTool.Mosaic;
            _vm.ShowMosaicSizePopup = true;
        }
    }

    private void OnMosaicPresetSizeClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement fe || fe.Tag is not string raw) return;
        if (double.TryParse(raw, out double size))
        {
            _vm.MosaicBlockSize = size;
            _vm.ActiveTool = WhiteboardTool.Mosaic;
        }
    }

    private void OnEyedropperClicked(object sender, RoutedEventArgs e) => LaunchGlobalEyedropper();

    private void LaunchGlobalEyedropper()
    {
        if (_vm is null) return;

        var preTool = (_vm.IsAnyDrawBrush || _vm.IsAnyShapeTool || _vm.IsTextTool || _vm.IsCalloutTool)
            ? _vm.ActiveTool
            : WhiteboardTool.Pen;

        _vm.ActiveTool = WhiteboardTool.Eyedropper;
        var picked = ScreenColorPickerWindow.PickColor(Window.GetWindow(this));
        if (picked is { } c)
        {
            _vm.SelectedColorHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            _vm.StatusMessage = $"已吸取全域螢幕顏色 {_vm.SelectedColorHex}";
        }
        else
        {
            _vm.StatusMessage = "已取消吸管取色";
        }

        _vm.ActiveTool = preTool;
    }

    private void OnInlineTextLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_isPickingEmoji || WbEmojiPopup.IsOpen || WbEmojiBtn.IsKeyboardFocusWithin || WbEmojiBtn.IsMouseOver)
            return;
        CommitInlineTextIfOpen();
    }

    private void OnCommitInlineTextClicked(object sender, RoutedEventArgs e) => CommitInlineTextIfOpen();

    private void OnWbEmojiClicked(object sender, RoutedEventArgs e)
    {
        _isPickingEmoji = true;
        if (WbEmojiPicker.Tag is null)
        {
            WbEmojiPicker.Tag = true;
            WbEmojiPicker.BindEngine(_hostEngine, allowQuickSend: true);
            WbEmojiPicker.EmojiPicked += args =>
            {
                EmojiPickerControl.InsertInto(InlineTextBox, args.Emoji);
                if (args.SubmitImmediately)
                {
                    _isPickingEmoji = false;
                    WbEmojiPopup.IsOpen = false;
                    CommitInlineTextIfOpen();
                    return;
                }
                if (!args.StayOpen)
                {
                    _isPickingEmoji = false;
                    WbEmojiPopup.IsOpen = false;
                    Dispatcher.BeginInvoke(() => InlineTextBox.Focus());
                }
            };
        }
        WbEmojiPopup.IsOpen = !WbEmojiPopup.IsOpen;
        if (WbEmojiPopup.IsOpen)
            WbEmojiPicker.RefreshView();
        else
            _isPickingEmoji = false;
    }

    private void OnWbEmojiPopupClosed(object? sender, EventArgs e)
    {
        _isPickingEmoji = false;
        if (TextEditOverlay.Visibility == Visibility.Visible)
            Dispatcher.BeginInvoke(() => InlineTextBox.Focus());
    }

    private void PlaceCalloutBadge(WpfPoint worldPt)
    {
        if (_vm is null) return;
        double sz = Math.Clamp(_vm.BrushSize * 2.2 + 22, 26, 56);
        var el = new WhiteboardElement
        {
            AuthorDeviceId = _vm.LocalDeviceId,
            Kind = WhiteboardElementKind.Callout,
            ZIndex = _vm.Document.AllocateNextZIndex(),
            X = worldPt.X - sz * 0.5,
            Y = worldPt.Y - sz * 0.5,
            Width = sz,
            Height = sz,
            StrokeColorHex = _vm.SelectedColorHex,
            Opacity = _vm.Opacity,
            CalloutNumber = _vm.NextCalloutNumber++
        };
        _vm.CommitAndBroadcast([el]);
        Surface.SelectedIds.Clear();
        Surface.SelectedIds.Add(el.Id);
        UpdateSelectionUi();
    }
    #endregion

    #region Images, Screenshots, Clipboard & Package File I/O
    public async Task PasteCapturedScreenshotAsync(byte[] pngBytes, int pxW, int pxH)
    {
        await InsertImageBytesCenteredAsync(pngBytes, pxW, pxH);
        if (_vm is not null)
        {
            _vm.ActiveTool = WhiteboardTool.Select;
            _vm.StatusMessage = $"已貼入螢幕截圖 ({pxW}×{pxH})，可拖曳調整大小、位置與旋轉";
        }
    }

    private async Task InsertImageBytesCenteredAsync(byte[] pngBytes, int pxW, int pxH)
    {
        if (_vm is null || pngBytes.Length == 0) return;

        string assetId = Guid.NewGuid().ToString("N");
        await _vm.TransmitImageAssetAsync(assetId, pngBytes, pxW, pxH);

        double viewW = Math.Max(400, Surface.ActualWidth);
        double viewH = Math.Max(300, Surface.ActualHeight);
        var centerWorld = Surface.ScreenToWorld(new WpfPoint(viewW * 0.5, viewH * 0.5));

        double maxTargetW = (viewW / _vm.Zoom) * 0.72;
        double maxTargetH = (viewH / _vm.Zoom) * 0.72;
        double scale = Math.Min(1.0, Math.Min(maxTargetW / Math.Max(1, pxW), maxTargetH / Math.Max(1, pxH)));
        double w = Math.Max(48, pxW * scale);
        double h = Math.Max(48, pxH * scale);

        var imgEl = new WhiteboardElement
        {
            AuthorDeviceId = _vm.LocalDeviceId,
            Kind = WhiteboardElementKind.Image,
            ZIndex = _vm.Document.AllocateNextZIndex(),
            X = centerWorld.X - w * 0.5,
            Y = centerWorld.Y - h * 0.5,
            Width = w,
            Height = h,
            NaturalWidth = pxW,
            NaturalHeight = pxH,
            ImageAssetId = assetId,
            Opacity = 1.0
        };

        _vm.CommitAndBroadcast([imgEl]);
        Surface.SelectedIds.Clear();
        Surface.SelectedIds.Add(imgEl.Id);
        UpdateSelectionUi();
        Surface.Redraw();
    }

    private async Task PasteFromClipboardAsync()
    {
        if (_vm is null) return;

        var clipImg = ClipboardImageHelper.TryExtractClipboardImagePng();
        if (clipImg is { } extracted)
        {
            await InsertImageBytesCenteredAsync(extracted.PngBytes, extracted.Width, extracted.Height);
            _vm.ActiveTool = WhiteboardTool.Select;
            _vm.StatusMessage = $"已從剪貼簿貼入圖片 ({extracted.Width}×{extracted.Height})";
            return;
        }

        if (WpfClipboard.ContainsFileDropList())
        {
            var files = WpfClipboard.GetFileDropList();
            foreach (string? f in files)
            {
                if (!string.IsNullOrWhiteSpace(f) && IsImageFile(f))
                    await InsertImageFileAsync(f);
            }
            return;
        }

        if (_elementClipboard.Count > 0)
        {
            DuplicateElements(_elementClipboard);
            return;
        }

        if (WpfClipboard.ContainsText())
        {
            string txt = WpfClipboard.GetText();
            if (!string.IsNullOrWhiteSpace(txt))
            {
                var centerWorld = Surface.ScreenToWorld(new WpfPoint(Surface.ActualWidth * 0.5, Surface.ActualHeight * 0.5));
                var el = new WhiteboardElement
                {
                    AuthorDeviceId = _vm.LocalDeviceId,
                    Kind = WhiteboardElementKind.Text,
                    ZIndex = _vm.Document.AllocateNextZIndex(),
                    X = centerWorld.X - 100,
                    Y = centerWorld.Y - 24,
                    Width = 260,
                    Height = 48,
                    StrokeColorHex = _vm.SelectedColorHex,
                    Text = txt,
                    FontFamily = _vm.TextFontFamily,
                    FontSize = _vm.TextFontSize
                };
                _vm.CommitAndBroadcast([el]);
                Surface.SelectedIds.Clear();
                Surface.SelectedIds.Add(el.Id);
                UpdateSelectionUi();
            }
        }
    }

    private async Task InsertImageFileAsync(string path)
    {
        try
        {
            byte[] raw = await File.ReadAllBytesAsync(path);
            using var ms = new MemoryStream(raw);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = dec.Frames[0];
            using var outMs = new MemoryStream();
            var png = new PngBitmapEncoder();
            png.Frames.Add(frame);
            png.Save(outMs);
            await InsertImageBytesCenteredAsync(outMs.ToArray(), frame.PixelWidth, frame.PixelHeight);
            if (_vm is not null) _vm.ActiveTool = WhiteboardTool.Select;
        }
        catch { }
    }

    private static bool IsImageFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";
    }

    private void OnDragOver(object sender, WpfDragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(WpfDataFormats.FileDrop) ? WpfDragDropEffects.Copy : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDropFiles(object sender, WpfDragEventArgs e)
    {
        if (e.Data.GetDataPresent(WpfDataFormats.FileDrop) && e.Data.GetData(WpfDataFormats.FileDrop) is string[] files)
        {
            foreach (string f in files)
                if (IsImageFile(f)) await InsertImageFileAsync(f);
        }
    }

    private async void OnCaptureRegionNowClicked(object sender, RoutedEventArgs e) => await TriggerCaptureAsync(true, 0);
    private async void OnCaptureRegionDelayClicked(object sender, RoutedEventArgs e) => await TriggerCaptureAsync(true, 3);
    private async void OnCaptureFullNowClicked(object sender, RoutedEventArgs e) => await TriggerCaptureAsync(false, 0);
    private async void OnCaptureFullDelayClicked(object sender, RoutedEventArgs e) => await TriggerCaptureAsync(false, 3);
    private async void OnPasteClipboardClicked(object sender, RoutedEventArgs e) => await PasteFromClipboardAsync();

    public async Task TriggerCaptureAsync(bool regionMode, int countdownSec)
    {
        bool hide = _hostEngine?.Settings.CaptureHideWindow ?? true;
        var res = await ScreenCaptureService.CaptureAsync(regionMode, countdownSec, hide);
        if (res is not null)
            await PasteCapturedScreenshotAsync(res.PngBytes, res.PixelWidth, res.PixelHeight);
    }

    private void OnSavePackageClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var dlg = new WpfSaveFileDialog
        {
            Title = "儲存可編輯白板專案",
            Filter = "AiLocalShare 白板檔 (*.ailswb)|*.ailswb",
            FileName = $"Whiteboard_{_vm.PeerDisplayName}_{DateTime.Now:yyyyMMdd_HHmm}.ailswb"
        };
        if (dlg.ShowDialog() == true)
        {
            WhiteboardPackageStorage.SavePackage(dlg.FileName, _vm.Document.CreateSnapshot(), _vm.Document.SnapshotAssets());
            _vm.StatusMessage = $"已存檔至 {Path.GetFileName(dlg.FileName)}";
        }
    }

    private void OnOpenPackageClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var dlg = new WpfOpenFileDialog
        {
            Title = "開啟白板專案 (.ailswb)",
            Filter = "AiLocalShare 白板檔 (*.ailswb)|*.ailswb"
        };
        if (dlg.ShowDialog() == true)
        {
            var (snap, assets) = WhiteboardPackageStorage.LoadPackage(dlg.FileName);
            foreach (var (id, bytes) in assets)
                _vm.Document.StoreAsset(id, bytes);
            _vm.Document.ApplyRemoteOrSnapshot(snap, replaceExisting: true);
            Surface.ClearImageCache();
            Surface.SelectedIds.Clear();
            _vm.PaperStyle = snap.PaperStyle;
            _vm.NotifyHistoryChanged();
            UpdateSelectionUi();
            Surface.Redraw();
            _vm.SendBoardSnapshotToRemote();
            _vm.StatusMessage = $"已載入 {Path.GetFileName(dlg.FileName)}（共 {snap.Elements.Count} 項可編輯物件）";
        }
    }

    private void OnExportPngClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var dlg = new WpfSaveFileDialog
        {
            Title = "匯出白板 PNG 圖片",
            Filter = "PNG 圖片 (*.png)|*.png",
            FileName = $"Whiteboard_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };
        if (dlg.ShowDialog() == true)
        {
            byte[] png = Surface.RenderExportPng();
            File.WriteAllBytes(dlg.FileName, png);
            _vm.StatusMessage = $"已匯出圖片 {Path.GetFileName(dlg.FileName)}";
        }
    }

    private async void OnSendToChatClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        byte[] png = Surface.RenderExportPng();
        await _vm.SendPngToChatAsync(png);
    }
    #endregion

    #region Toolbar Actions, Selection Ops, Zoom & Keyboard Shortcuts
    private void OnOpenCaptureMenuClicked(object sender, RoutedEventArgs e)
    {
        CaptureMenu.PlacementTarget = CaptureMenuBtn;
        CaptureMenu.IsOpen = true;
    }

    private void OnOpenBrushStyleMenuClicked(object sender, RoutedEventArgs e)
    {
        BrushStyleMenu.PlacementTarget = BrushStyleMenuBtn;
        BrushStyleMenu.IsOpen = true;
    }

    private void OnOpenShapeMenuClicked(object sender, RoutedEventArgs e)
    {
        ShapeMenu.PlacementTarget = ShapeMenuBtn;
        ShapeMenu.IsOpen = true;
    }

    private void OnZoomInClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _vm.Zoom = Math.Clamp(_vm.Zoom * 1.2, 0.25, 4.0);
        Surface.Zoom = _vm.Zoom;
        Surface.Redraw();
    }

    private void OnZoomOutClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _vm.Zoom = Math.Clamp(_vm.Zoom / 1.2, 0.25, 4.0);
        Surface.Zoom = _vm.Zoom;
        Surface.Redraw();
    }

    private void OnResetViewClicked(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _vm.Zoom = 1.0;
        Surface.Zoom = 1.0;
        Surface.PanX = 0;
        Surface.PanY = 0;
        Surface.Redraw();
    }

    private void OnBringFrontClicked(object sender, RoutedEventArgs e) => ShiftSelectionZOrder(toFront: true);
    private void OnSendBackClicked(object sender, RoutedEventArgs e) => ShiftSelectionZOrder(toFront: false);
    private void OnFlipXClicked(object sender, RoutedEventArgs e) => FlipSelection(horizontal: true);
    private void OnFlipYClicked(object sender, RoutedEventArgs e) => FlipSelection(horizontal: false);
    private void OnDuplicateClicked(object sender, RoutedEventArgs e) => DuplicateSelected();
    private void OnToggleLockClicked(object sender, RoutedEventArgs e) => ToggleSelectionLock();
    private void OnDeleteSelectionClicked(object sender, RoutedEventArgs e) => DeleteSelected();

    private void ShiftSelectionZOrder(bool toFront)
    {
        if (_vm is null || Surface.SelectedIds.Count == 0) return;
        var live = _vm.Document.GetLiveElements();
        var targets = live.Where(e => Surface.SelectedIds.Contains(e.Id)).ToList();
        if (targets.Count == 0) return;

        var befores = targets.Select(t => t.Clone()).ToList();
        int targetZ = toFront ? (live.Max(e => e.ZIndex) + 1) : (live.Min(e => e.ZIndex) - 1);
        foreach (var t in targets)
            t.ZIndex = toFront ? targetZ++ : targetZ--;
        _vm.CommitAndBroadcast(targets, befores);
    }

    private void FlipSelection(bool horizontal)
    {
        if (_vm is null || Surface.SelectedIds.Count == 0) return;
        var targets = _vm.Document.GetLiveElements().Where(e => Surface.SelectedIds.Contains(e.Id) && !e.IsLocked).ToList();
        if (targets.Count == 0) return;

        var befores = targets.Select(t => t.Clone()).ToList();
        foreach (var t in targets)
        {
            if (horizontal) t.FlipX = !t.FlipX;
            else t.FlipY = !t.FlipY;
        }
        _vm.CommitAndBroadcast(targets, befores);
    }

    private void ToggleSelectionLock()
    {
        if (_vm is null || Surface.SelectedIds.Count == 0) return;
        var targets = _vm.Document.GetLiveElements().Where(e => Surface.SelectedIds.Contains(e.Id)).ToList();
        if (targets.Count == 0) return;

        var befores = targets.Select(t => t.Clone()).ToList();
        bool nextLock = !targets.All(t => t.IsLocked);
        foreach (var t in targets) t.IsLocked = nextLock;
        _vm.CommitAndBroadcast(targets, befores);
        UpdateSelectionUi();
    }

    private void DuplicateSelected()
    {
        if (_vm is null || Surface.SelectedIds.Count == 0) return;
        var targets = _vm.Document.GetLiveElements().Where(e => Surface.SelectedIds.Contains(e.Id)).ToList();
        DuplicateElements(targets);
    }

    private void DuplicateElements(List<WhiteboardElement> source)
    {
        if (_vm is null || source.Count == 0) return;
        var clones = new List<WhiteboardElement>(source.Count);
        Surface.SelectedIds.Clear();
        foreach (var s in source)
        {
            var c = s.Clone(preserveId: false);
            c.AuthorDeviceId = _vm.LocalDeviceId;
            c.ZIndex = _vm.Document.AllocateNextZIndex();
            c.X += 22;
            c.Y += 22;
            c.IsLocked = false;
            clones.Add(c);
            Surface.SelectedIds.Add(c.Id);
        }
        _vm.CommitAndBroadcast(clones);
        UpdateSelectionUi();
    }

    private void DeleteSelected()
    {
        if (_vm is null || Surface.SelectedIds.Count == 0) return;
        var targets = _vm.Document.GetLiveElements().Where(e => Surface.SelectedIds.Contains(e.Id) && !e.IsLocked).ToList();
        if (targets.Count == 0) return;

        var befores = targets.Select(t => t.Clone()).ToList();
        foreach (var t in targets) t.IsDeleted = true;
        Surface.SelectedIds.Clear();
        _vm.CommitAndBroadcast(targets, befores);
        UpdateSelectionUi();
    }

    private async void OnControlPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_vm is null) return;
        if (TextEditOverlay.Visibility == Visibility.Visible) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (e.Key == Key.Space)
        {
            _spaceHeld = true;
            return;
        }

        if (ctrl && e.Key == Key.Z) { _vm.ExecuteUndo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { _vm.ExecuteRedo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.D) { DuplicateSelected(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.C)
        {
            _elementClipboard = _vm.Document.GetLiveElements().Where(el => Surface.SelectedIds.Contains(el.Id)).Select(el => el.Clone()).ToList();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.V)
        {
            await PasteFromClipboardAsync();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Delete or Key.Back)
        {
            DeleteSelected();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab)
        {
            _vm.ToggleToolbarsCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Arrow key pixel nudging on selected objects/fragments
        if (Surface.SelectedIds.Count > 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            double step = shift ? 10.0 : 1.0;
            double dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
            double dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
            var targets = _vm.Document.GetLiveElements().Where(el => Surface.SelectedIds.Contains(el.Id) && !el.IsLocked).ToList();
            if (targets.Count > 0)
            {
                var befores = targets.Select(t => t.Clone()).ToList();
                foreach (var t in targets) { t.X += dx; t.Y += dy; }
                _vm.CommitAndBroadcast(targets, befores);
                UpdateSelectionUi();
            }
            e.Handled = true;
            return;
        }

        // Quick tool hotkeys
        if (!ctrl)
        {
            switch (e.Key)
            {
                case Key.V: _vm.ActiveTool = WhiteboardTool.Select; e.Handled = true; break;
                case Key.P: _vm.ActiveTool = WhiteboardTool.Pen; e.Handled = true; break;
                case Key.H: _vm.ActiveTool = WhiteboardTool.Highlighter; e.Handled = true; break;
                case Key.E: _vm.ActiveTool = WhiteboardTool.EraserCut; e.Handled = true; break;
                case Key.L: _vm.ActiveTool = WhiteboardTool.Laser; e.Handled = true; break;
                case Key.R: _vm.ActiveTool = WhiteboardTool.Rect; e.Handled = true; break;
                case Key.O: _vm.ActiveTool = WhiteboardTool.Ellipse; e.Handled = true; break;
                case Key.T: _vm.ActiveTool = WhiteboardTool.Text; e.Handled = true; break;
                case Key.I: LaunchGlobalEyedropper(); e.Handled = true; break;
                case Key.M: _vm.ActiveTool = WhiteboardTool.Mosaic; e.Handled = true; break;
                case Key.OemOpenBrackets:
                    if (_vm.IsMosaicTool) _vm.MosaicBlockSize -= 2;
                    else if (_vm.IsAnyEraserTool) _vm.EraserSize -= 4;
                    else _vm.BrushSize -= 2;
                    e.Handled = true;
                    break;
                case Key.OemCloseBrackets:
                    if (_vm.IsMosaicTool) _vm.MosaicBlockSize += 2;
                    else if (_vm.IsAnyEraserTool) _vm.EraserSize += 4;
                    else _vm.BrushSize += 2;
                    e.Handled = true;
                    break;
            }
        }
    }

    protected override void OnPreviewKeyUp(WpfKeyEventArgs e)
    {
        if (e.Key == Key.Space)
            _spaceHeld = false;
        base.OnPreviewKeyUp(e);
    }
    #endregion
}
