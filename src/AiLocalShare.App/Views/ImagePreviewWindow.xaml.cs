using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Services;
using WpfClipboard = System.Windows.Clipboard;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AiLocalShare.App.Views;

public partial class ImagePreviewWindow : Window
{
    private readonly string _imagePath;
    private double _zoom = 1.0;

    public ImagePreviewWindow(string imagePath)
    {
        InitializeComponent();
        _imagePath = imagePath;
        Title = LocalizationService.Instance.Format("ImagePreview.TitleFormat", Path.GetFileName(imagePath));
        FileNameText.Text = Path.GetFileName(imagePath);
        WindowPlacementHelper.ClampAndCenterInWorkArea(this, 900, 640);

        if (File.Exists(imagePath))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(imagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            PreviewImg.Source = bmp;
        }
    }

    private void OnImageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 || true)
        {
            e.Handled = true;
            _zoom = Math.Clamp(_zoom + (e.Delta > 0 ? 0.15 : -0.15), 0.2, 5.0);
            ApplyZoom();
        }
    }

    private void ApplyZoom()
    {
        ImgScale.ScaleX = _zoom;
        ImgScale.ScaleY = _zoom;
        ZoomText.Text = $"{_zoom * 100:F0}%";
    }

    private void OnResetZoomClicked(object sender, RoutedEventArgs e)
    {
        _zoom = 1.0;
        ApplyZoom();
    }

    private void OnCopyImageClicked(object sender, RoutedEventArgs e)
    {
        if (PreviewImg.Source is BitmapSource bmp)
            WpfClipboard.SetImage(bmp);
    }

    private void OnOpenFolderClicked(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_imagePath))
            Process.Start("explorer.exe", $"/select,\"{_imagePath}\"");
    }

    private void OnOpenExternalClicked(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_imagePath))
            Process.Start(new ProcessStartInfo(_imagePath) { UseShellExecute = true });
    }

    private void OnWindowKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close();
    }
}
