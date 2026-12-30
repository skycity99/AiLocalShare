using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Media;
using AiLocalShare.App.Media.Native;
using AiLocalShare.App.Services;
using AiLocalShare.Core.Models;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;
using WpfButton = System.Windows.Controls.Button;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AiLocalShare.App.Views;

public partial class ScreenSharePickerWindow : Window
{
    private readonly CallManagerService _callManager;
    private readonly HashSet<nint> _extraExcludedHwnds;
    private readonly Dictionary<string, (WpfImage ThumbImg, FrameworkElement Placeholder, WpfImage? IconImg)> _cardVisuals = new(StringComparer.Ordinal);
    private CancellationTokenSource? _loadCts;

    public ScreenSharePickerWindow(CallManagerService callManager, IReadOnlySet<nint>? extraExcludedHwnds = null)
    {
        InitializeComponent();
        _callManager = callManager;
        _extraExcludedHwnds = extraExcludedHwnds is not null
            ? new HashSet<nint>(extraExcludedHwnds)
            : new HashSet<nint>();

        WindowPlacementHelper.ClampAndCenterInWorkArea(this, 900, 600);
        EngineBadgeText.Text = WgcCaptureSession.IsSupported()
            ? "Windows Graphics Capture"
            : "GDI / PrintWindow Fallback";

        _callManager.PropertyChanged += OnCallManagerPropertyChanged;
        Loaded += (_, _) =>
        {
            SyncHeaderState();
            RefreshSources();
        };
        Closed += (_, _) =>
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
            _callManager.PropertyChanged -= OnCallManagerPropertyChanged;
        };
    }

    private void OnCallManagerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CallManagerService.IsScreenSharing)
            or nameof(CallManagerService.ActiveShareDisplayName)
            or nameof(CallManagerService.IsSystemAudioEnabled)
            or nameof(CallManagerService.ActiveShareTarget)
            or nameof(CallManagerService.IsScreenShareCameraPipEnabled)
            or nameof(CallManagerService.ScreenShareCameraPipCorner)
            or nameof(CallManagerService.ScreenShareCameraPipSize))
        {
            Dispatcher.BeginInvoke(SyncHeaderState);
        }
    }

    private bool _syncingPipUi;

    private void SyncHeaderState()
    {
        SystemAudioToggle.IsChecked = _callManager.IsSystemAudioEnabled;
        _syncingPipUi = true;
        try
        {
            CameraPipToggle.IsChecked = _callManager.IsScreenShareCameraPipEnabled;
            PipOptionsPanel.Visibility = _callManager.IsScreenShareCameraPipEnabled ? Visibility.Visible : Visibility.Collapsed;
            foreach (ComboBoxItem item in PipCornerCombo.Items)
            {
                if (string.Equals(item.Tag as string, _callManager.ScreenShareCameraPipCorner, StringComparison.Ordinal))
                {
                    PipCornerCombo.SelectedItem = item;
                    break;
                }
            }
            foreach (ComboBoxItem item in PipSizeCombo.Items)
            {
                if (string.Equals(item.Tag as string, _callManager.ScreenShareCameraPipSize, StringComparison.Ordinal))
                {
                    PipSizeCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally { _syncingPipUi = false; }

        if (_callManager.IsScreenSharing)
        {
            ActiveShareStrip.Visibility = Visibility.Visible;
            ActiveShareNameText.Text = string.Format(
                LocalizationService.Instance["Call.SharingNowFormat"],
                _callManager.ActiveShareDisplayName);
        }
        else
        {
            ActiveShareStrip.Visibility = Visibility.Collapsed;
        }
    }

    public void RefreshSources()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        var excluded = new HashSet<nint>(_extraExcludedHwnds);
        nint selfHwnd = new WindowInteropHelper(this).Handle;
        if (selfHwnd != 0) excluded.Add(selfHwnd);

        var monitors = ScreenShareEnumerator.EnumerateMonitors();
        var windows = ScreenShareEnumerator.EnumerateWindows(excluded);

        MonitorsPanel.Children.Clear();
        WindowsPanel.Children.Clear();
        _cardVisuals.Clear();

        ScreensCountText.Text = $"({monitors.Count})";
        WindowsCountText.Text = $"({windows.Count})";
        EmptyWindowsHint.Visibility = windows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string? activeId = _callManager.ActiveShareTarget?.Id;

        foreach (var mon in monitors)
        {
            var card = BuildTargetCard(mon, isActive: string.Equals(activeId, mon.Id, StringComparison.Ordinal));
            MonitorsPanel.Children.Add(card);
        }

        foreach (var win in windows)
        {
            var card = BuildTargetCard(win, isActive: string.Equals(activeId, win.Id, StringComparison.Ordinal));
            WindowsPanel.Children.Add(card);
        }

        var allTargets = monitors.Concat(windows).ToList();
        _ = Task.Run(() => LoadThumbnailsAsync(allTargets, ct), ct);
    }

    private WpfButton BuildTargetCard(ScreenShareTarget target, bool isActive)
    {
        var btn = new WpfButton
        {
            Style = (Style)FindResource("ShareCardButtonStyle"),
            Tag = target
        };

        if (isActive)
        {
            btn.BorderBrush = new WpfBrush(WpfColor.FromRgb(34, 197, 94));
            btn.BorderThickness = new Thickness(2);
        }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(122) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Thumbnail frame
        var thumbBorder = new Border
        {
            Background = new WpfBrush(WpfColor.FromRgb(16, 18, 24)),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true
        };
        var thumbGrid = new Grid();

        var placeholder = new StackPanel
        {
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var placeholderIcon = new TextBlock
        {
            Text = target.Kind == ScreenShareTargetKind.Monitor ? "🖥" : (target.IsMinimized ? "🗖" : "🪟"),
            FontSize = 28,
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            Opacity = 0.65
        };
        placeholder.Children.Add(placeholderIcon);
        if (target.IsMinimized)
        {
            placeholder.Children.Add(new TextBlock
            {
                Text = LocalizationService.Instance["Call.ShareMinimizedBadge"],
                FontSize = 10.5,
                Foreground = new WpfBrush(WpfColor.FromRgb(156, 163, 175)),
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        var thumbImg = new WpfImage
        {
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(thumbImg, BitmapScalingMode.HighQuality);

        thumbGrid.Children.Add(placeholder);
        thumbGrid.Children.Add(thumbImg);

        // Corner badges
        if (isActive)
        {
            thumbGrid.Children.Add(BuildBadge(
                LocalizationService.Instance["Call.ShareActiveBadge"],
                WpfColor.FromArgb(230, 22, 163, 74),
                WpfHorizontalAlignment.Left,
                VerticalAlignment.Top));
        }
        else if (target.IsPrimary)
        {
            thumbGrid.Children.Add(BuildBadge(
                LocalizationService.Instance["Call.SharePrimaryBadge"],
                WpfColor.FromArgb(200, 59, 130, 246),
                WpfHorizontalAlignment.Left,
                VerticalAlignment.Top));
        }
        else if (target.IsCurrentApp)
        {
            thumbGrid.Children.Add(BuildBadge(
                LocalizationService.Instance["Call.ShareCurrentAppBadge"],
                WpfColor.FromArgb(215, 217, 119, 6),
                WpfHorizontalAlignment.Left,
                VerticalAlignment.Top));
        }

        thumbBorder.Child = thumbGrid;
        Grid.SetRow(thumbBorder, 0);
        root.Children.Add(thumbBorder);

        // Caption row (icon + title + subtitle)
        var infoRow = new Grid { Margin = new Thickness(2, 8, 2, 0) };
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        WpfImage? appIconImg = null;
        if (target.Kind == ScreenShareTargetKind.Window)
        {
            appIconImg = new WpfImage
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 1, 7, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed
            };
            RenderOptions.SetBitmapScalingMode(appIconImg, BitmapScalingMode.HighQuality);
            Grid.SetColumn(appIconImg, 0);
            infoRow.Children.Add(appIconImg);
        }

        var textStack = new StackPanel();
        var titleBlock = new TextBlock
        {
            Text = target.DisplayName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = target.DisplayName
        };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var subBlock = new TextBlock
        {
            Text = target.SubLabel,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0)
        };
        subBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        textStack.Children.Add(titleBlock);
        textStack.Children.Add(subBlock);
        Grid.SetColumn(textStack, 1);
        infoRow.Children.Add(textStack);

        Grid.SetRow(infoRow, 1);
        root.Children.Add(infoRow);

        btn.Content = root;
        btn.Click += OnTargetCardClicked;
        _cardVisuals[target.Id] = (thumbImg, placeholder, appIconImg);
        return btn;
    }

    private static Border BuildBadge(string text, WpfColor bg, WpfHorizontalAlignment hAlign, VerticalAlignment vAlign)
    {
        return new Border
        {
            Background = new WpfBrush(bg),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(6),
            HorizontalAlignment = hAlign,
            VerticalAlignment = vAlign,
            Child = new TextBlock
            {
                Text = text,
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 10,
                FontWeight = FontWeights.Bold
            }
        };
    }

    private async Task LoadThumbnailsAsync(List<ScreenShareTarget> targets, CancellationToken ct)
    {
        var tasks = targets.Select(target => Task.Run(() =>
        {
            if (ct.IsCancellationRequested) return;
            var icon = target.Kind == ScreenShareTargetKind.Window
                ? ScreenShareEnumerator.TryGetWindowIcon(target.Handle)
                : null;
            var thumb = ScreenShareEnumerator.CaptureThumbnail(target, 320, 180);
            if (ct.IsCancellationRequested) return;

            Dispatcher.BeginInvoke(() =>
            {
                if (ct.IsCancellationRequested || !_cardVisuals.TryGetValue(target.Id, out var vis))
                    return;

                if (icon is not null && vis.IconImg is not null)
                {
                    vis.IconImg.Source = icon;
                    vis.IconImg.Visibility = Visibility.Visible;
                }

                if (thumb is not null)
                {
                    vis.ThumbImg.Source = thumb;
                    vis.ThumbImg.Visibility = Visibility.Visible;
                    vis.Placeholder.Visibility = Visibility.Collapsed;
                }
            });
        }, ct));

        try { await Task.WhenAll(tasks); } catch { }
    }

    private void OnTargetCardClicked(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { Tag: ScreenShareTarget target })
        {
            _callManager.StartScreenShare(target);
            Close();
        }
    }

    private void OnCameraPipToggleClicked(object sender, RoutedEventArgs e)
    {
        if (_syncingPipUi) return;
        _callManager.SetScreenShareCameraPip(CameraPipToggle.IsChecked == true);
        PipOptionsPanel.Visibility = CameraPipToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPipCornerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPipUi) return;
        if (PipCornerCombo.SelectedItem is ComboBoxItem item && item.Tag is string corner)
            _callManager.SetScreenSharePipCorner(corner);
    }

    private void OnPipSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPipUi) return;
        if (PipSizeCombo.SelectedItem is ComboBoxItem item && item.Tag is string size)
            _callManager.SetScreenSharePipSize(size);
    }

    private void OnSystemAudioToggleClicked(object sender, RoutedEventArgs e)
    {
        bool desired = SystemAudioToggle.IsChecked == true;
        if (_callManager.IsSystemAudioEnabled != desired)
            _callManager.ToggleSystemAudio();
    }

    private void OnStopShareClicked(object sender, RoutedEventArgs e)
    {
        _callManager.StopScreenShare();
        Close();
    }

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => RefreshSources();
    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            RefreshSources();
            e.Handled = true;
        }
    }
}
