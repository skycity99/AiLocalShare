using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AiLocalShare.App.Localization;
using WpfApp = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AiLocalShare.App.Views;

public readonly record struct ConfirmDeleteResult(bool Confirmed, bool DeleteLocalFiles);

public static class ConfirmDeleteDialog
{
    public static ConfirmDeleteResult Show(
        Window? owner,
        string title,
        string message,
        string? confirmText = null,
        string? warningText = null,
        int deletableLocalFileCount = 0)
    {
        var loc = LocalizationService.Instance;
        owner ??= WpfApp.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                  ?? WpfApp.Current?.MainWindow;

        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            Background = TryBrush("BgSecondaryBrush", WpfColor.FromRgb(30, 32, 42)),
            Foreground = TryBrush("TextPrimaryBrush", WpfColor.FromRgb(255, 255, 255)),
            BorderBrush = TryBrush("BorderBrush", WpfColor.FromRgb(58, 62, 78)),
            BorderThickness = new Thickness(1),
            FontFamily = new WpfFontFamily("Segoe UI, Microsoft JhengHei UI, Segoe UI Emoji"),
            Owner = owner
        };

        var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };

        root.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = TryBrush("TextPrimaryBrush", WpfColor.FromRgb(255, 255, 255)),
            Margin = new Thickness(0, 0, 0, 8)
        });

        root.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = TryBrush("TextSecondaryBrush", WpfColor.FromRgb(200, 204, 218)),
            Margin = new Thickness(0, 0, 0, string.IsNullOrWhiteSpace(warningText) ? 12 : 8)
        });

        if (!string.IsNullOrWhiteSpace(warningText))
        {
            root.Children.Add(new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(40, 245, 158, 11)),
                BorderBrush = new SolidColorBrush(WpfColor.FromArgb(120, 245, 158, 11)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 12),
                Child = new TextBlock
                {
                    Text = warningText,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(253, 211, 120))
                }
            });
        }

        WpfCheckBox? deleteFilesCheck = null;
        if (deletableLocalFileCount > 0)
        {
            deleteFilesCheck = new WpfCheckBox
            {
                Content = loc.Format("ClearDialog.DeleteLocalFilesOption", deletableLocalFileCount),
                IsChecked = false,
                Foreground = TryBrush("TextPrimaryBrush", WpfColor.FromRgb(255, 255, 255)),
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 0, 14),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            root.Children.Add(deleteFilesCheck);
        }

        var btnRow = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            HorizontalAlignment = WpfHorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var cancelBtn = new WpfButton
        {
            Content = loc["ClearDialog.Cancel"],
            IsCancel = true,
            MinWidth = 78,
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0)
        };
        if (WpfApp.Current?.TryFindResource("SecondaryButtonStyle") is Style secStyle)
            cancelBtn.Style = secStyle;

        var confirmBtn = new WpfButton
        {
            Content = confirmText ?? loc["ClearDialog.Confirm"],
            MinWidth = 86,
            Padding = new Thickness(14, 7, 14, 7),
            Background = new SolidColorBrush(WpfColor.FromRgb(220, 68, 68)),
            Foreground = WpfBrushes.White,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        confirmBtn.Click += (_, _) =>
        {
            dialog.DialogResult = true;
            dialog.Close();
        };

        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(confirmBtn);
        root.Children.Add(btnRow);

        dialog.Content = root;
        dialog.Loaded += (_, _) => cancelBtn.Focus();

        bool ok = dialog.ShowDialog() == true;
        return new ConfirmDeleteResult(ok, ok && deleteFilesCheck?.IsChecked == true);
    }

    public static List<string> GetExistingFilePaths(IEnumerable<string?> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string? p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            try
            {
                if (File.Exists(p) && seen.Add(Path.GetFullPath(p)))
                    result.Add(p);
            }
            catch
            {
                // Ignore invalid paths
            }
        }
        return result;
    }

    public static (int Deleted, int Failed) TryDeleteFiles(IEnumerable<string> paths)
    {
        int deleted = 0;
        int failed = 0;
        foreach (string p in paths)
        {
            try
            {
                if (File.Exists(p))
                {
                    File.Delete(p);
                    deleted++;
                }
            }
            catch
            {
                failed++;
            }
        }
        return (deleted, failed);
    }

    private static WpfBrush TryBrush(string key, WpfColor fallback) =>
        WpfApp.Current?.TryFindResource(key) is WpfBrush b ? b : new SolidColorBrush(fallback);
}
