using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AiLocalShare.Core;
using AiLocalShare.Core.Network;
using AiLocalShare.Core.Whiteboard;
using Microsoft.Win32;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App.ViewModels;

public sealed class WhiteboardViewModel : ObservableObject, IDisposable
{
    private readonly LanMessengerEngine _engine;
    private readonly Dispatcher _dispatcher;
    private bool _disposed;

    public string PeerDeviceId { get; }
    public string PeerDisplayName { get; }
    public string LocalDeviceId => _engine.Settings.DeviceId;
    public WhiteboardDocument Document { get; private set; }

    public IReadOnlyList<string> CuratedColors { get; } =
    [
        "#111827", "#FFFFFF", "#6B7280", "#EF4444", "#F97316", "#F59E0B",
        "#EAB308", "#22C55E", "#10B981", "#06B6D4", "#0EA5E9", "#3B82F6",
        "#6366F1", "#8B5CF6", "#D946EF", "#EC4899", "#F43F5E", "#92400E"
    ];

    public ObservableCollection<string> RecentColors { get; } = [];
    public IReadOnlyList<double> PresetSizes { get; } = [2, 4, 8, 14, 24, 40];
    public IReadOnlyList<double> MosaicPresetSizes { get; } = [6, 10, 16, 24, 36];
    public IReadOnlyList<string> FontFamilies { get; } = ["Microsoft JhengHei UI", "Segoe UI", "Consolas", "PMingLiU", "Arial"];
    public IReadOnlyList<double> FontSizes { get; } = [12, 14, 16, 18, 22, 28, 36, 48, 64];

    private WhiteboardTool _activeTool = WhiteboardTool.Pen;
    public WhiteboardTool ActiveTool
    {
        get => _activeTool;
        set
        {
            if (SetProperty(ref _activeTool, value))
            {
                NotifyToolStates();
                SyncBrushStyleFromTool();
            }
        }
    }

    private WhiteboardBrushStyle _brushStyle = WhiteboardBrushStyle.Solid;
    public WhiteboardBrushStyle BrushStyle
    {
        get => _brushStyle;
        set => SetProperty(ref _brushStyle, value);
    }

    private string _selectedColorHex = "#EF4444";
    public string SelectedColorHex
    {
        get => _selectedColorHex;
        set
        {
            if (SetProperty(ref _selectedColorHex, NormalizeHex(value)))
            {
                OnPropertyChanged(nameof(SelectedColorBrush));
                SyncRgbSlidersFromHex();
                AddRecentColor(_selectedColorHex);
                SelectedElementsRestyleRequested?.Invoke();
            }
        }
    }

    public SolidColorBrush SelectedColorBrush => BrushFromHex(_selectedColorHex);

    private byte _colorR = 239;
    public byte ColorR { get => _colorR; set { if (SetProperty(ref _colorR, value)) UpdateHexFromRgbSliders(); } }
    private byte _colorG = 68;
    public byte ColorG { get => _colorG; set { if (SetProperty(ref _colorG, value)) UpdateHexFromRgbSliders(); } }
    private byte _colorB = 68;
    public byte ColorB { get => _colorB; set { if (SetProperty(ref _colorB, value)) UpdateHexFromRgbSliders(); } }
    private bool _updatingRgb;

    private double _brushSize = 4.0;
    public double BrushSize
    {
        get => _brushSize;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 1), 1.0, 64.0);
            if (SetProperty(ref _brushSize, clamped))
            {
                OnPropertyChanged(nameof(BrushSizeLabel));
                SelectedElementsRestyleRequested?.Invoke();
            }
        }
    }
    public string BrushSizeLabel => $"{BrushSize:0.#} px";

    private double _eraserSize = 22.0;
    public double EraserSize
    {
        get => _eraserSize;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 0), 6.0, 72.0);
            if (SetProperty(ref _eraserSize, clamped))
                OnPropertyChanged(nameof(EraserSizeLabel));
        }
    }
    public string EraserSizeLabel => $"{EraserSize:0} px";

    private double _mosaicBlockSize = 16.0;
    public double MosaicBlockSize
    {
        get => _mosaicBlockSize;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 0), 4.0, 48.0);
            if (SetProperty(ref _mosaicBlockSize, clamped))
            {
                OnPropertyChanged(nameof(MosaicBlockSizeLabel));
                OnPropertyChanged(nameof(BrushSummaryLabel));
            }
        }
    }
    public string MosaicBlockSizeLabel => $"{MosaicBlockSize:0} px";

    private bool _showMosaicSizePopup;
    public bool ShowMosaicSizePopup
    {
        get => _showMosaicSizePopup;
        set => SetProperty(ref _showMosaicSizePopup, value);
    }

    private double _opacity = 1.0;
    public double Opacity
    {
        get => _opacity;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 2), 0.15, 1.0);
            if (SetProperty(ref _opacity, clamped))
            {
                OnPropertyChanged(nameof(OpacityLabel));
                SelectedElementsRestyleRequested?.Invoke();
            }
        }
    }
    public string OpacityLabel => $"{(int)Math.Round(Opacity * 100)}%";

    private WhiteboardShapeFill _shapeFill = WhiteboardShapeFill.None;
    public WhiteboardShapeFill ShapeFill
    {
        get => _shapeFill;
        set
        {
            if (SetProperty(ref _shapeFill, value))
            {
                OnPropertyChanged(nameof(IsFillNone));
                OnPropertyChanged(nameof(IsFillTinted));
                OnPropertyChanged(nameof(IsFillSolid));
                SelectedElementsRestyleRequested?.Invoke();
            }
        }
    }
    public bool IsFillNone => ShapeFill == WhiteboardShapeFill.None;
    public bool IsFillTinted => ShapeFill == WhiteboardShapeFill.Tinted;
    public bool IsFillSolid => ShapeFill == WhiteboardShapeFill.Solid;

    // Text formatting properties
    private string _textFontFamily = "Microsoft JhengHei UI";
    public string TextFontFamily
    {
        get => _textFontFamily;
        set { if (SetProperty(ref _textFontFamily, value)) SelectedElementsRestyleRequested?.Invoke(); }
    }

    private double _textFontSize = 18;
    public double TextFontSize
    {
        get => _textFontSize;
        set { if (SetProperty(ref _textFontSize, value)) SelectedElementsRestyleRequested?.Invoke(); }
    }

    private bool _textBold;
    public bool TextBold
    {
        get => _textBold;
        set { if (SetProperty(ref _textBold, value)) SelectedElementsRestyleRequested?.Invoke(); }
    }

    private bool _textItalic;
    public bool TextItalic
    {
        get => _textItalic;
        set { if (SetProperty(ref _textItalic, value)) SelectedElementsRestyleRequested?.Invoke(); }
    }

    private bool _textHasBackground;
    public bool TextHasBackground
    {
        get => _textHasBackground;
        set { if (SetProperty(ref _textHasBackground, value)) SelectedElementsRestyleRequested?.Invoke(); }
    }

    private string _textBackgroundHex = "#FEF08A";
    public string TextBackgroundHex
    {
        get => _textBackgroundHex;
        set { if (SetProperty(ref _textBackgroundHex, NormalizeHex(value))) SelectedElementsRestyleRequested?.Invoke(); }
    }

    private WhiteboardPaperStyle _paperStyle = WhiteboardPaperStyle.LightPaper;
    public WhiteboardPaperStyle PaperStyle
    {
        get => _paperStyle;
        set
        {
            if (SetProperty(ref _paperStyle, value))
            {
                Document.PaperStyle = value;
                _engine.Settings.WhiteboardPaperStyle = value.ToString();
                _engine.SaveSettings();
                CanvasRefreshRequested?.Invoke();
            }
        }
    }

    private double _zoom = 1.0;
    public double Zoom
    {
        get => _zoom;
        set
        {
            double clamped = Math.Clamp(value, 0.25, 4.0);
            if (SetProperty(ref _zoom, clamped))
                OnPropertyChanged(nameof(ZoomPercentText));
        }
    }
    public string ZoomPercentText => $"{(int)Math.Round(Zoom * 100)}%";

    private bool _showToolbars = true;
    public bool ShowToolbars
    {
        get => _showToolbars;
        set => SetProperty(ref _showToolbars, value);
    }

    private bool _isToolbarVertical;
    public bool IsToolbarVertical
    {
        get => _isToolbarVertical;
        set
        {
            if (SetProperty(ref _isToolbarVertical, value))
            {
                _engine.Settings.WhiteboardToolBarVertical = value;
                _engine.SaveSettings();
                ToolbarLayoutChanged?.Invoke();
            }
        }
    }

    private bool _showColorPickerPopup;
    public bool ShowColorPickerPopup
    {
        get => _showColorPickerPopup;
        set => SetProperty(ref _showColorPickerPopup, value);
    }

    private bool _isInspectorExpanded;
    public bool IsInspectorExpanded
    {
        get => _isInspectorExpanded;
        set => SetProperty(ref _isInspectorExpanded, value);
    }

    private bool _isInspectorPinned;
    public bool IsInspectorPinned
    {
        get => _isInspectorPinned;
        set => SetProperty(ref _isInspectorPinned, value);
    }

    private bool _hasSelection;
    public bool HasSelection
    {
        get => _hasSelection;
        set
        {
            if (SetProperty(ref _hasSelection, value))
                OnPropertyChanged(nameof(ShowSelectionBar));
        }
    }

    private string _selectionStatusText = string.Empty;
    public string SelectionStatusText
    {
        get => _selectionStatusText;
        set => SetProperty(ref _selectionStatusText, value);
    }

    private string _statusMessage = "即時連線同步就緒";
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private int _nextCalloutNumber = 1;
    public int NextCalloutNumber
    {
        get => _nextCalloutNumber;
        set => SetProperty(ref _nextCalloutNumber, Math.Max(1, value));
    }

    public bool CanUndo => Document.CanUndo;
    public bool CanRedo => Document.CanRedo;

    // Convenience bool flags for XAML highlighting
    public bool IsSelectTool => ActiveTool == WhiteboardTool.Select;
    public bool IsPenTool => ActiveTool == WhiteboardTool.Pen;
    public bool IsCalligraphyTool => ActiveTool == WhiteboardTool.Calligraphy;
    public bool IsHighlighterTool => ActiveTool == WhiteboardTool.Highlighter;
    public bool IsDashedPenTool => ActiveTool == WhiteboardTool.DashedPen;
    public bool IsDottedPenTool => ActiveTool == WhiteboardTool.DottedPen;
    public bool IsDashDotPenTool => ActiveTool == WhiteboardTool.DashDotPen;
    public bool IsNeonPenTool => ActiveTool == WhiteboardTool.NeonPen;
    public bool IsChalkPenTool => ActiveTool == WhiteboardTool.ChalkPen;
    public bool IsAnyDrawBrush => ActiveTool is WhiteboardTool.Pen or WhiteboardTool.Calligraphy or WhiteboardTool.Highlighter
        or WhiteboardTool.DashedPen or WhiteboardTool.DottedPen or WhiteboardTool.DashDotPen
        or WhiteboardTool.NeonPen or WhiteboardTool.ChalkPen;
    public bool IsEraserCutTool => ActiveTool == WhiteboardTool.EraserCut;
    public bool IsEraserWholeTool => ActiveTool == WhiteboardTool.EraserWhole;
    public bool IsAnyEraserTool => ActiveTool is WhiteboardTool.EraserCut or WhiteboardTool.EraserWhole;
    public bool IsLaserTool => ActiveTool == WhiteboardTool.Laser;
    public bool IsLineTool => ActiveTool == WhiteboardTool.Line;
    public bool IsArrowTool => ActiveTool == WhiteboardTool.Arrow;
    public bool IsRectTool => ActiveTool == WhiteboardTool.Rect;
    public bool IsEllipseTool => ActiveTool == WhiteboardTool.Ellipse;
    public bool IsAnyShapeTool => ActiveTool is WhiteboardTool.Line or WhiteboardTool.Arrow or WhiteboardTool.Rect or WhiteboardTool.Ellipse;
    public bool IsCalloutTool => ActiveTool == WhiteboardTool.Callout;
    public bool IsTextTool => ActiveTool == WhiteboardTool.Text;
    public bool IsEyedropperTool => ActiveTool == WhiteboardTool.Eyedropper;
    public bool IsMosaicTool => ActiveTool == WhiteboardTool.Mosaic;
    public bool ShowInspector => ShowToolbars && IsInspectorExpanded;
    public bool ShowSelectionBar => ShowToolbars && HasSelection;

    public string BrushSummaryLabel => ActiveTool switch
    {
        WhiteboardTool.EraserCut => $"切割擦 {EraserSize:0}px",
        WhiteboardTool.EraserWhole => $"整筆擦 {EraserSize:0}px",
        WhiteboardTool.Mosaic => $"馬賽克 {MosaicBlockSize:0}px",
        WhiteboardTool.Text => $"文字 {TextFontSize:0}pt",
        _ => $"{BrushSize:0.#}px"
    };

    public ICommand SelectToolCommand { get; }
    public ICommand SelectColorCommand { get; }
    public ICommand SelectPresetSizeCommand { get; }
    public ICommand SetShapeFillCommand { get; }
    public ICommand CyclePaperStyleCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand ClearBoardCommand { get; }
    public ICommand ToggleToolbarsCommand { get; }
    public ICommand ToggleToolbarOrientationCommand { get; }
    public ICommand ToggleColorPickerCommand { get; }
    public ICommand ToggleInspectorCommand { get; }
    public ICommand TogglePinInspectorCommand { get; }

    public event Action? CanvasRefreshRequested;
    public event Action? SelectedElementsRestyleRequested;
    public event Action? ToolbarLayoutChanged;
    public event Action<WhiteboardCursorPayload>? RemoteCursorUpdated;
    public event Func<byte[], int, int, Task>? ScreenshotPasteRequested;

    public Task RequestScreenshotPasteAsync(byte[] pngBytes, int pxW, int pxH) =>
        ScreenshotPasteRequested is not null
            ? ScreenshotPasteRequested.Invoke(pngBytes, pxW, pxH)
            : Task.CompletedTask;

    public WhiteboardViewModel(string peerDeviceId, string peerDisplayName, LanMessengerEngine engine)
    {
        PeerDeviceId = peerDeviceId;
        PeerDisplayName = peerDisplayName;
        _engine = engine;
        _dispatcher = WpfApp.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        Document = _engine.GetWhiteboard(peerDeviceId);

        if (Enum.TryParse<WhiteboardPaperStyle>(_engine.Settings.WhiteboardPaperStyle, out var ps))
        {
            _paperStyle = ps;
            Document.PaperStyle = ps;
        }
        _isToolbarVertical = _engine.Settings.WhiteboardToolBarVertical;

        foreach (string c in _engine.Settings.RecentWhiteboardColors)
            RecentColors.Add(c);

        SelectToolCommand = new RelayCommand(p =>
        {
            if (p is WhiteboardTool tool) ActiveTool = tool;
            else if (p is string s && Enum.TryParse<WhiteboardTool>(s, out var parsed)) ActiveTool = parsed;
        });

        SelectColorCommand = new RelayCommand(p =>
        {
            if (p is string hex) SelectedColorHex = hex;
        });

        SelectPresetSizeCommand = new RelayCommand(p =>
        {
            if (p is double d) BrushSize = d;
            else if (p is string s && double.TryParse(s, out double dv)) BrushSize = dv;
        });

        SetShapeFillCommand = new RelayCommand(p =>
        {
            if (p is WhiteboardShapeFill f) ShapeFill = f;
            else if (p is string s && Enum.TryParse<WhiteboardShapeFill>(s, out var fp)) ShapeFill = fp;
        });

        CyclePaperStyleCommand = new RelayCommand(() =>
        {
            PaperStyle = PaperStyle switch
            {
                WhiteboardPaperStyle.LightPaper => WhiteboardPaperStyle.GridPaper,
                WhiteboardPaperStyle.GridPaper => WhiteboardPaperStyle.DotPaper,
                WhiteboardPaperStyle.DotPaper => WhiteboardPaperStyle.DarkCanvas,
                _ => WhiteboardPaperStyle.LightPaper
            };
        });

        UndoCommand = new RelayCommand(ExecuteUndo);
        RedoCommand = new RelayCommand(ExecuteRedo);
        ClearBoardCommand = new RelayCommand(ExecuteClearBoard);
        ToggleToolbarsCommand = new RelayCommand(() =>
        {
            ShowToolbars = !ShowToolbars;
            OnPropertyChanged(nameof(ShowInspector));
            OnPropertyChanged(nameof(ShowSelectionBar));
        });
        ToggleToolbarOrientationCommand = new RelayCommand(() => IsToolbarVertical = !IsToolbarVertical);
        ToggleColorPickerCommand = new RelayCommand(() => ShowColorPickerPopup = !ShowColorPickerPopup);
        ToggleInspectorCommand = new RelayCommand(() =>
        {
            IsInspectorExpanded = !IsInspectorExpanded;
            OnPropertyChanged(nameof(ShowInspector));
        });
        TogglePinInspectorCommand = new RelayCommand(() =>
        {
            IsInspectorPinned = !IsInspectorPinned;
            if (IsInspectorPinned && !IsInspectorExpanded)
            {
                IsInspectorExpanded = true;
                OnPropertyChanged(nameof(ShowInspector));
            }
        });

        _engine.WhiteboardOpReceived += OnRemoteOp;
        _engine.WhiteboardSnapshotReceived += OnRemoteSnapshot;
        _engine.WhiteboardAssetReceived += OnRemoteAsset;
        _engine.WhiteboardCursorReceived += OnRemoteCursor;

        // Ask peer for existing board state on open
        _ = _engine.RequestWhiteboardSyncAsync(PeerDeviceId);
    }

    private void SyncBrushStyleFromTool()
    {
        BrushStyle = ActiveTool switch
        {
            WhiteboardTool.Calligraphy => WhiteboardBrushStyle.Calligraphy,
            WhiteboardTool.Highlighter => WhiteboardBrushStyle.Highlighter,
            WhiteboardTool.DashedPen => WhiteboardBrushStyle.Dashed,
            WhiteboardTool.DottedPen => WhiteboardBrushStyle.Dotted,
            WhiteboardTool.DashDotPen => WhiteboardBrushStyle.DashDot,
            WhiteboardTool.NeonPen => WhiteboardBrushStyle.Neon,
            WhiteboardTool.ChalkPen => WhiteboardBrushStyle.Chalk,
            _ => WhiteboardBrushStyle.Solid
        };
    }

    private void NotifyToolStates()
    {
        OnPropertyChanged(nameof(IsSelectTool));
        OnPropertyChanged(nameof(IsPenTool));
        OnPropertyChanged(nameof(IsCalligraphyTool));
        OnPropertyChanged(nameof(IsHighlighterTool));
        OnPropertyChanged(nameof(IsDashedPenTool));
        OnPropertyChanged(nameof(IsDottedPenTool));
        OnPropertyChanged(nameof(IsDashDotPenTool));
        OnPropertyChanged(nameof(IsNeonPenTool));
        OnPropertyChanged(nameof(IsChalkPenTool));
        OnPropertyChanged(nameof(IsAnyDrawBrush));
        OnPropertyChanged(nameof(IsEraserCutTool));
        OnPropertyChanged(nameof(IsEraserWholeTool));
        OnPropertyChanged(nameof(IsAnyEraserTool));
        OnPropertyChanged(nameof(IsLaserTool));
        OnPropertyChanged(nameof(IsLineTool));
        OnPropertyChanged(nameof(IsArrowTool));
        OnPropertyChanged(nameof(IsRectTool));
        OnPropertyChanged(nameof(IsEllipseTool));
        OnPropertyChanged(nameof(IsAnyShapeTool));
        OnPropertyChanged(nameof(IsCalloutTool));
        OnPropertyChanged(nameof(IsTextTool));
        OnPropertyChanged(nameof(IsEyedropperTool));
        OnPropertyChanged(nameof(IsMosaicTool));
        OnPropertyChanged(nameof(ShowInspector));
        OnPropertyChanged(nameof(BrushSummaryLabel));
    }

    public void CollapseUnpinnedInspector()
    {
        if (!IsInspectorPinned && IsInspectorExpanded)
        {
            IsInspectorExpanded = false;
            ShowColorPickerPopup = false;
            OnPropertyChanged(nameof(ShowInspector));
        }
    }

    public void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void CommitAndBroadcast(IEnumerable<WhiteboardElement> afterStates, IEnumerable<WhiteboardElement>? beforeOverrides = null)
    {
        var op = Document.CommitLocalElements(LocalDeviceId, afterStates, beforeOverrides);
        NotifyHistoryChanged();
        CanvasRefreshRequested?.Invoke();
        _ = SendOpSafeAsync(op);
    }

    public void SendLivePreview(WhiteboardElement preview)
    {
        Document.ApplyLivePreview(preview);
        var op = new WhiteboardOpMessage
        {
            AuthorDeviceId = LocalDeviceId,
            OpType = WhiteboardOpType.StrokePreview,
            Elements = [preview.Clone()]
        };
        _engine.SendWhiteboardPreviewNonBlocking(PeerDeviceId, op);
    }

    public async Task TransmitImageAssetAsync(string assetId, byte[] pngBytes, int pxW, int pxH)
    {
        Document.StoreAsset(assetId, pngBytes);
        try
        {
            await _engine.SendWhiteboardAssetAsync(PeerDeviceId, new WhiteboardAssetPayload
            {
                AssetId = assetId,
                Base64Data = Convert.ToBase64String(pngBytes),
                Width = pxW,
                Height = pxH
            });
        }
        catch { }
    }

    public void InsertImageBytes(byte[] pngBytes, int pxW, int pxH)
    {
        if (pngBytes.Length == 0) return;
        string assetId = Guid.NewGuid().ToString("N");
        _ = TransmitImageAssetAsync(assetId, pngBytes, pxW, pxH);

        double maxW = 720;
        double maxH = 480;
        double scale = Math.Min(1.0, Math.Min(maxW / Math.Max(1, pxW), maxH / Math.Max(1, pxH)));
        double w = Math.Max(48, pxW * scale);
        double h = Math.Max(48, pxH * scale);

        var imgEl = new WhiteboardElement
        {
            AuthorDeviceId = LocalDeviceId,
            Kind = WhiteboardElementKind.Image,
            ZIndex = Document.AllocateNextZIndex(),
            X = 120,
            Y = 90,
            Width = w,
            Height = h,
            NaturalWidth = pxW,
            NaturalHeight = pxH,
            ImageAssetId = assetId,
            Opacity = 1.0
        };
        CommitAndBroadcast([imgEl]);
    }

    public void ExecuteUndo()
    {
        var op = Document.Undo(LocalDeviceId);
        if (op is null) return;
        NotifyHistoryChanged();
        CanvasRefreshRequested?.Invoke();
        _ = SendOpSafeAsync(op);
        StatusMessage = "已復原上一步 (Undo)";
    }

    public void ExecuteRedo()
    {
        var op = Document.Redo(LocalDeviceId);
        if (op is null) return;
        NotifyHistoryChanged();
        CanvasRefreshRequested?.Invoke();
        _ = SendOpSafeAsync(op);
        StatusMessage = "已重做下一步 (Redo)";
    }

    public void ExecuteClearBoard()
    {
        var op = Document.ClearAllLocal(LocalDeviceId);
        if (op is null) return;
        NotifyHistoryChanged();
        CanvasRefreshRequested?.Invoke();
        _ = SendOpSafeAsync(op);
        StatusMessage = "已清空畫布（可按 Ctrl+Z 復原）";
    }

    private async Task SendOpSafeAsync(WhiteboardOpMessage op)
    {
        try
        {
            await _engine.SendWhiteboardOpAsync(PeerDeviceId, op);
        }
        catch (Exception ex)
        {
            StatusMessage = $"離線暫存中 ({ex.Message})";
        }
    }

    private void OnRemoteOp(string peerId, WhiteboardOpMessage op)
    {
        if (!string.Equals(peerId, PeerDeviceId, StringComparison.OrdinalIgnoreCase)) return;
        _dispatcher.BeginInvoke(() =>
        {
            CanvasRefreshRequested?.Invoke();
            if (op.OpType != WhiteboardOpType.StrokePreview)
                StatusMessage = $"已同步 {PeerDisplayName} 的最新編輯";
        });
    }

    private void OnRemoteSnapshot(string peerId, WhiteboardSnapshotMessage snap)
    {
        if (!string.Equals(peerId, PeerDeviceId, StringComparison.OrdinalIgnoreCase)) return;
        _dispatcher.BeginInvoke(() =>
        {
            _paperStyle = snap.PaperStyle;
            OnPropertyChanged(nameof(PaperStyle));
            CanvasRefreshRequested?.Invoke();
            StatusMessage = $"已同步完整白板 ({snap.Elements.Count} 個物件)";
        });
    }

    private void OnRemoteAsset(string peerId, WhiteboardAssetPayload asset)
    {
        if (!string.Equals(peerId, PeerDeviceId, StringComparison.OrdinalIgnoreCase)) return;
        _dispatcher.BeginInvoke(() => CanvasRefreshRequested?.Invoke());
    }

    private void OnRemoteCursor(string peerId, WhiteboardCursorPayload cursor)
    {
        if (!string.Equals(peerId, PeerDeviceId, StringComparison.OrdinalIgnoreCase)) return;
        _dispatcher.BeginInvoke(() => RemoteCursorUpdated?.Invoke(cursor));
    }

    public void SendCursor(double x, double y, bool visible, bool isLaser, string? activeStrokeId = null)
    {
        _engine.SendWhiteboardCursor(PeerDeviceId, new WhiteboardCursorPayload
        {
            X = x,
            Y = y,
            IsVisible = visible,
            IsLaser = isLaser,
            ColorHex = SelectedColorHex,
            ActiveStrokeId = activeStrokeId
        });
    }

    public void SendBoardSnapshotToRemote()
    {
        _ = Task.Run(async () =>
        {
            try { await _engine.SendWhiteboardSnapshotAsync(PeerDeviceId); } catch { }
        });
    }

    public async Task SendPngToChatAsync(byte[] pngBytes)
    {
        string dir = Path.Combine(Path.GetTempPath(), "AiLocalShare_Snapshots");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"Whiteboard_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        await File.WriteAllBytesAsync(file, pngBytes);
        await _engine.SendFilesOrFoldersAsync(PeerDeviceId, [file]);
        StatusMessage = "已將白板定稿截圖送至聊天室";
    }

    private void AddRecentColor(string hex)
    {
        if (CuratedColors.Contains(hex, StringComparer.OrdinalIgnoreCase)) return;
        var existing = RecentColors.FirstOrDefault(c => c.Equals(hex, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) RecentColors.Remove(existing);
        RecentColors.Insert(0, hex);
        while (RecentColors.Count > 8) RecentColors.RemoveAt(RecentColors.Count - 1);
        _engine.Settings.RecentWhiteboardColors = RecentColors.ToList();
        _engine.SaveSettings();
    }

    private void SyncRgbSlidersFromHex()
    {
        try
        {
            _updatingRgb = true;
            var col = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_selectedColorHex);
            ColorR = col.R;
            ColorG = col.G;
            ColorB = col.B;
        }
        catch { }
        finally { _updatingRgb = false; }
    }

    private void UpdateHexFromRgbSliders()
    {
        if (_updatingRgb) return;
        SelectedColorHex = $"#{ColorR:X2}{ColorG:X2}{ColorB:X2}";
    }

    public static string NormalizeHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "#EF4444";
        string s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        try
        {
            _ = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(s);
            return s.ToUpperInvariant();
        }
        catch
        {
            return "#EF4444";
        }
    }

    public static SolidColorBrush BrushFromHex(string hex, byte? overrideAlpha = null)
    {
        try
        {
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            if (overrideAlpha.HasValue)
                c = System.Windows.Media.Color.FromArgb(overrideAlpha.Value, c.R, c.G, c.B);
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        catch
        {
            return System.Windows.Media.Brushes.Red;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.WhiteboardOpReceived -= OnRemoteOp;
        _engine.WhiteboardSnapshotReceived -= OnRemoteSnapshot;
        _engine.WhiteboardAssetReceived -= OnRemoteAsset;
        _engine.WhiteboardCursorReceived -= OnRemoteCursor;
    }
}
