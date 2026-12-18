using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Forms;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AiLocalShare.App.Views;

public partial class RegionCaptureOverlayWindow : Window
{
    private readonly Bitmap _virtualDesktopBitmap;
    private readonly int _physLeft;
    private readonly int _physTop;
    private readonly int _physWidth;
    private readonly int _physHeight;

    private bool _isDragging;
    private System.Windows.Point _startDip;
    private Rect _selectionDip;

    public byte[]? CapturedPngBytes { get; private set; }
    public int CapturedPixelWidth { get; private set; }
    public int CapturedPixelHeight { get; private set; }

    public RegionCaptureOverlayWindow()
    {
        InitializeComponent();

        // Capture full virtual screen in true physical device pixels (DPI-accurate across mixed-DPI monitors!)
        var bounds = SystemInformation.VirtualScreen;
        _physLeft = bounds.Left;
        _physTop = bounds.Top;
        _physWidth = Math.Max(1, bounds.Width);
        _physHeight = Math.Max(1, bounds.Height);

        _virtualDesktopBitmap = new Bitmap(_physWidth, _physHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(_virtualDesktopBitmap))
        {
            g.CopyFromScreen(_physLeft, _physTop, 0, 0, new System.Drawing.Size(_physWidth, _physHeight), CopyPixelOperation.SourceCopy);
        }

        FrozenScreenImage.Source = BitmapToBitmapSource(_virtualDesktopBitmap);

        // Window spans exact virtual desktop in DIPs
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        FullBoundsGeometry.Rect = new Rect(0, 0, Width, Height);

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        MouseRightButtonDown += (_, _) => CancelCapture();
    }

    private void OnKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            CancelCapture();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _startDip = e.GetPosition(RootGrid);
        CaptureMouse();
        UpdateSelectionVisual(_startDip, _startDip);
    }

    private void OnMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDragging) return;
        UpdateSelectionVisual(_startDip, e.GetPosition(RootGrid));
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();

        UpdateSelectionVisual(_startDip, e.GetPosition(RootGrid));
        if (_selectionDip.Width < 4 || _selectionDip.Height < 4)
        {
            CancelCapture();
            return;
        }

        CropSelectionToPng(_selectionDip);
        DialogResult = true;
        Close();
    }

    private void UpdateSelectionVisual(System.Windows.Point a, System.Windows.Point b)
    {
        double x = Math.Max(0, Math.Min(a.X, b.X));
        double y = Math.Max(0, Math.Min(a.Y, b.Y));
        double w = Math.Min(Width - x, Math.Abs(b.X - a.X));
        double h = Math.Min(Height - y, Math.Abs(b.Y - a.Y));
        _selectionDip = new Rect(x, y, w, h);

        SelectionHoleGeometry.Rect = _selectionDip;
        SelectionBorder.Visibility = w > 1 && h > 1 ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(SelectionBorder, x);
        Canvas.SetTop(SelectionBorder, y);
        SelectionBorder.Width = Math.Max(0, w);
        SelectionBorder.Height = Math.Max(0, h);

        var (pxW, pxH) = DipSizeToPhysical(w, h);
        SizeBadge.Visibility = w > 4 && h > 4 ? Visibility.Visible : Visibility.Collapsed;
        SizeBadgeText.Text = $"{pxW} × {pxH} px";

        double badgeX = x;
        double badgeY = y >= 32 ? y - 30 : Math.Min(Height - 30, y + h + 6);
        Canvas.SetLeft(SizeBadge, badgeX);
        Canvas.SetTop(SizeBadge, badgeY);
    }

    private (int PxW, int PxH) DipSizeToPhysical(double dipW, double dipH)
    {
        double scaleX = Width > 0 ? _physWidth / Width : 1.0;
        double scaleY = Height > 0 ? _physHeight / Height : 1.0;
        return (Math.Max(1, (int)Math.Round(dipW * scaleX)), Math.Max(1, (int)Math.Round(dipH * scaleY)));
    }

    private void CropSelectionToPng(Rect dipRect)
    {
        double scaleX = Width > 0 ? _physWidth / Width : 1.0;
        double scaleY = Height > 0 ? _physHeight / Height : 1.0;

        var topLeftScreen = PointToScreen(new System.Windows.Point(dipRect.Left, dipRect.Top));
        var botRightScreen = PointToScreen(new System.Windows.Point(dipRect.Right, dipRect.Bottom));

        int cropX = Math.Clamp((int)Math.Round(topLeftScreen.X - _physLeft), 0, _physWidth - 1);
        int cropY = Math.Clamp((int)Math.Round(topLeftScreen.Y - _physTop), 0, _physHeight - 1);
        int cropW = Math.Clamp((int)Math.Round(botRightScreen.X - topLeftScreen.X), 1, _physWidth - cropX);
        int cropH = Math.Clamp((int)Math.Round(botRightScreen.Y - topLeftScreen.Y), 1, _physHeight - cropY);

        // Fallback if PointToScreen behaves differently on virtual screen
        if (cropW <= 1 || cropH <= 1)
        {
            cropX = Math.Clamp((int)Math.Round(dipRect.X * scaleX), 0, _physWidth - 1);
            cropY = Math.Clamp((int)Math.Round(dipRect.Y * scaleY), 0, _physHeight - 1);
            cropW = Math.Clamp((int)Math.Round(dipRect.Width * scaleX), 1, _physWidth - cropX);
            cropH = Math.Clamp((int)Math.Round(dipRect.Height * scaleY), 1, _physHeight - cropY);
        }

        using var cropped = _virtualDesktopBitmap.Clone(
            new System.Drawing.Rectangle(cropX, cropY, cropW, cropH),
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var ms = new MemoryStream();
        cropped.Save(ms, ImageFormat.Png);
        CapturedPngBytes = ms.ToArray();
        CapturedPixelWidth = cropW;
        CapturedPixelHeight = cropH;
    }

    private void CancelCapture()
    {
        CapturedPngBytes = null;
        DialogResult = false;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _virtualDesktopBitmap.Dispose();
        base.OnClosed(e);
    }

    private static BitmapSource BitmapToBitmapSource(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
