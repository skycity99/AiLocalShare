using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace AiLocalShare.App.Views;

/// <summary>
/// Full-virtual-screen Win32 GDI/User32 color eyedropper with a real-time 9x9 pixel magnifier loupe.
/// Can sample pixels from ANY visible window, desktop, or external application across all monitors.
/// Zero third-party dependencies.
/// </summary>
public sealed class ScreenColorPickerWindow
{
    private const int GridSize = 9; // 9x9 pixel neighborhood
    private const int CellPx = 14;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    private readonly Window _catcher;
    private readonly Window _loupe;
    private readonly WriteableBitmap _loupeBitmap;
    private readonly System.Windows.Controls.Image _loupeImage;
    private readonly Border _swatchBorder;
    private readonly TextBlock _hexLabel;
    private readonly TextBlock _rgbLabel;
    private readonly DispatcherTimer _timer;
    private readonly byte[] _sampleBuf = new byte[GridSize * GridSize * 4];
    private WpfColor? _pickedColor;
    private WpfColor _currentHoverColor = Colors.White;
    private bool _closed;

    private ScreenColorPickerWindow(Window? owner)
    {
        _loupeBitmap = new WriteableBitmap(GridSize, GridSize, 96, 96, PixelFormats.Bgra32, null);

        _catcher = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = new SolidColorBrush(WpfColor.FromArgb(1, 0, 0, 0)),
            ShowInTaskbar = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            Cursor = WpfCursors.Cross,
            Owner = owner is { IsVisible: true } ? owner : null,
            Left = SystemParameters.VirtualScreenLeft,
            Top = SystemParameters.VirtualScreenTop,
            Width = Math.Max(100, SystemParameters.VirtualScreenWidth),
            Height = Math.Max(100, SystemParameters.VirtualScreenHeight)
        };

        _catcher.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(_catcher).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
                int vx = GetSystemMetrics(76);  // SM_XVIRTUALSCREEN
                int vy = GetSystemMetrics(77);  // SM_YVIRTUALSCREEN
                int vw = Math.Max(100, GetSystemMetrics(78)); // SM_CXVIRTUALSCREEN
                int vh = Math.Max(100, GetSystemMetrics(79)); // SM_CYVIRTUALSCREEN
                SetWindowPos(hwnd, HWND_TOPMOST, vx, vy, vw, vh, 0x0040 /* SWP_SHOWWINDOW */);
            }
        };

        _catcher.Loaded += (_, _) =>
        {
            _catcher.Activate();
            _catcher.Focus();
            if (_loupe is not null)
            {
                if (_loupe.Owner is null && _catcher.IsVisible)
                    _loupe.Owner = _catcher;
                _loupe.Show();
            }
            UpdateSampleAtCursor();
        };

        _catcher.MouseMove += (_, _) => UpdateSampleAtCursor();
        _catcher.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            UpdateSampleAtCursor();
            _pickedColor = _currentHoverColor;
            CloseBoth();
        };
        _catcher.MouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            _pickedColor = null;
            CloseBoth();
        };
        _catcher.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                _pickedColor = null;
                CloseBoth();
            }
        };
        _catcher.Closed += (_, _) => CloseBoth();

        // Build sleek Magnifier Loupe HUD window
        _loupeImage = new System.Windows.Controls.Image
        {
            Source = _loupeBitmap,
            Width = GridSize * CellPx,
            Height = GridSize * CellPx,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(_loupeImage, BitmapScalingMode.NearestNeighbor);

        var gridCanvas = new Grid
        {
            Width = GridSize * CellPx,
            Height = GridSize * CellPx,
            ClipToBounds = true
        };
        gridCanvas.Children.Add(_loupeImage);
        AddPixelGridLines(gridCanvas);

        var loupeFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(WpfColor.FromRgb(100, 116, 139)),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = gridCanvas
        };

        _swatchBorder = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            BorderBrush = WpfBrushes.White,
            BorderThickness = new Thickness(1.5),
            Background = WpfBrushes.Red,
            Margin = new Thickness(0, 0, 8, 0)
        };

        _hexLabel = new TextBlock
        {
            Text = "#FFFFFF",
            Foreground = WpfBrushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = 12.5,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI")
        };

        _rgbLabel = new TextBlock
        {
            Text = "RGB(255, 255, 255)",
            Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
            FontSize = 10,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI")
        };

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(_hexLabel);
        infoStack.Children.Add(_rgbLabel);

        var infoRow = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            Margin = new Thickness(0, 7, 0, 2)
        };
        infoRow.Children.Add(_swatchBorder);
        infoRow.Children.Add(infoStack);

        var hintLabel = new TextBlock
        {
            Text = "左鍵取色 · 右鍵 / Esc 取消",
            Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
            FontSize = 9.5,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };

        var loupeStack = new StackPanel();
        loupeStack.Children.Add(loupeFrame);
        loupeStack.Children.Add(infoRow);
        loupeStack.Children.Add(hintLabel);

        var loupeCard = new Border
        {
            Background = new SolidColorBrush(WpfColor.FromArgb(240, 20, 24, 36)),
            BorderBrush = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(9),
            Effect = new DropShadowEffect
            {
                BlurRadius = 16,
                ShadowDepth = 4,
                Opacity = 0.45,
                Color = Colors.Black
            },
            Child = loupeStack
        };

        _loupe = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = WpfBrushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            IsHitTestVisible = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = loupeCard
        };

        _loupe.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(_loupe).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
                if (IntPtr.Size == 8)
                {
                    long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
                    ex |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                    SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(ex));
                }
            }
        };

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(20)
        };
        _timer.Tick += (_, _) =>
        {
            if ((GetAsyncKeyState(0x1B /* VK_ESCAPE */) & 0x8000) != 0)
            {
                _pickedColor = null;
                CloseBoth();
                return;
            }
            UpdateSampleAtCursor();
        };
        _timer.Start();
    }

    public static WpfColor? PickColor(Window? owner)
    {
        var picker = new ScreenColorPickerWindow(owner);
        picker._catcher.ShowDialog();
        return picker._pickedColor;
    }

    /// <summary>
    /// Verifies full modal lifecycle (catcher Show -> Loaded -> Loupe Owner + Show -> Sample -> Close) for self-test.
    /// </summary>
    public static bool VerifyLifecycle()
    {
        var picker = new ScreenColorPickerWindow(null);
        bool loadedRan = false;
        picker._catcher.Loaded += (_, _) =>
        {
            loadedRan = true;
            picker._catcher.Dispatcher.BeginInvoke(() => picker.CloseBoth());
        };
        picker._catcher.ShowDialog();
        return loadedRan && picker._closed;
    }

    /// <summary>
    /// Samples a GridSize x GridSize region centered at physical screen coordinates (cx, cy).
    /// Returns false if Win32 screen DC acquisition failed.
    /// </summary>
    public static bool SampleScreenRegion(int centerX, int centerY, byte[] bgraDest, out WpfColor centerColor)
    {
        centerColor = Colors.Black;
        if (bgraDest.Length < GridSize * GridSize * 4)
            return false;

        int half = GridSize / 2;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return false;

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return false;

            hBmp = CreateCompatibleBitmap(screenDc, GridSize, GridSize);
            if (hBmp == IntPtr.Zero) return false;

            oldObj = SelectObject(memDc, hBmp);
            if (!BitBlt(memDc, 0, 0, GridSize, GridSize, screenDc, centerX - half, centerY - half, 0x00CC0020 /* SRCCOPY */))
                return false;

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = GridSize,
                biHeight = -GridSize, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };

            if (GetDIBits(memDc, hBmp, 0, GridSize, bgraDest, ref bmi, 0) == 0)
                return false;

            // Ensure opaque alpha for WPF PBGRA/BGRA preview
            for (int i = 3; i < GridSize * GridSize * 4; i += 4)
                bgraDest[i] = 255;

            int centerIdx = (half * GridSize + half) * 4;
            centerColor = WpfColor.FromRgb(bgraDest[centerIdx + 2], bgraDest[centerIdx + 1], bgraDest[centerIdx]);
            return true;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void UpdateSampleAtCursor()
    {
        if (_closed || !GetCursorPos(out var pt))
            return;

        if (SampleScreenRegion(pt.X, pt.Y, _sampleBuf, out var c))
        {
            _currentHoverColor = c;
            _loupeBitmap.WritePixels(new Int32Rect(0, 0, GridSize, GridSize), _sampleBuf, GridSize * 4, 0);
            _swatchBorder.Background = new SolidColorBrush(c);
            _hexLabel.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            _rgbLabel.Text = $"RGB({c.R}, {c.G}, {c.B})";
        }

        PositionLoupeNearCursor(pt);
    }

    private void PositionLoupeNearCursor(POINT pt)
    {
        var source = PresentationSource.FromVisual(_loupe);
        var dipPt = source?.CompositionTarget is { } ct
            ? ct.TransformFromDevice.Transform(new System.Windows.Point(pt.X, pt.Y))
            : new System.Windows.Point(pt.X, pt.Y);

        double lw = _loupe.ActualWidth > 10 ? _loupe.ActualWidth : 154;
        double lh = _loupe.ActualHeight > 10 ? _loupe.ActualHeight : 196;

        double rightBound = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
        double bottomBound = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;

        double targetX = dipPt.X + 20;
        double targetY = dipPt.Y + 20;
        if (targetX + lw > rightBound - 6)
            targetX = dipPt.X - lw - 18;
        if (targetY + lh > bottomBound - 6)
            targetY = dipPt.Y - lh - 18;

        _loupe.Left = targetX;
        _loupe.Top = targetY;
    }

    private static void AddPixelGridLines(Grid container)
    {
        var subtleGridBrush = new SolidColorBrush(WpfColor.FromArgb(42, 255, 255, 255));
        for (int i = 1; i < GridSize; i++)
        {
            double pos = i * CellPx;
            container.Children.Add(new Line
            {
                X1 = pos, Y1 = 0, X2 = pos, Y2 = GridSize * CellPx,
                Stroke = subtleGridBrush, StrokeThickness = 0.6, IsHitTestVisible = false
            });
            container.Children.Add(new Line
            {
                X1 = 0, Y1 = pos, X2 = GridSize * CellPx, Y2 = pos,
                Stroke = subtleGridBrush, StrokeThickness = 0.6, IsHitTestVisible = false
            });
        }

        int half = GridSize / 2;
        var centerOuter = new Border
        {
            Width = CellPx + 2,
            Height = CellPx + 2,
            Margin = new Thickness(half * CellPx - 1, half * CellPx - 1, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BorderBrush = WpfBrushes.White,
            BorderThickness = new Thickness(1.5),
            IsHitTestVisible = false
        };
        var centerInner = new Border
        {
            BorderBrush = WpfBrushes.Black,
            BorderThickness = new Thickness(0.8)
        };
        centerOuter.Child = centerInner;
        container.Children.Add(centerOuter);
    }

    private void CloseBoth()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        try { _loupe.Close(); } catch { }
        try { _catcher.Close(); } catch { }
    }
}
