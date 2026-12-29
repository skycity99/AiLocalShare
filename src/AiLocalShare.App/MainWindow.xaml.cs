using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using AiLocalShare.App.Services;
using AiLocalShare.App.ViewModels;
using AiLocalShare.Core.Models;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly ScreenCaptureService _captureService = new();
    private bool _forceClosing;

    public MainWindow(MainViewModel vm, AppSettings settings)
    {
        InitializeComponent();
        _vm = vm;
        _settings = settings;
        DataContext = vm;

        WindowPlacementHelper.AttachTaskbarSafeMaximize(this);
        UpdateDynamicMinWidth();
        RestoreWindowPlacement();
        UpdateMaximizeChrome();

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _captureService.GlobalRegionCaptureTriggered += () => _ = _vm.TriggerGlobalScreenshotToWhiteboardAsync(regionMode: true);
        _captureService.GlobalFullCaptureTriggered += () => _ = _vm.TriggerGlobalScreenshotToWhiteboardAsync(regionMode: false);
        _vm.GlobalCaptureHotkeyChanged += () => _captureService.AttachGlobalHotkeys(this, _settings.EnableGlobalCaptureHotkey);
        SourceInitialized += (_, _) =>
        {
            _captureService.AttachGlobalHotkeys(this, _settings.EnableGlobalCaptureHotkey);
            UpdateDynamicMinWidth();
            double initW = ActualWidth > 0 ? ActualWidth : Width;
            _vm.UpdateResponsiveLayout(initW);
            ApplyChatColumnLayout();
            ApplyGlobalResponsiveLayout(initW);
        };

        BroadcastEmojiPicker.BindEngine(_vm.Engine, allowQuickSend: true);
        BroadcastEmojiPicker.EmojiPicked += args =>
        {
            Views.EmojiPickerControl.InsertInto(BroadcastTextBox, args.Emoji);
            _vm.BroadcastText = BroadcastTextBox.Text;
            if (!args.StayOpen)
                BroadcastEmojiPopup.IsOpen = false;
            if (args.SubmitImmediately && _vm.SendBroadcastCommand.CanExecute(null))
                _vm.SendBroadcastCommand.Execute(null);
        };
    }

    private void OnBroadcastEmojiClicked(object sender, RoutedEventArgs e)
    {
        BroadcastEmojiPopup.IsOpen = !BroadcastEmojiPopup.IsOpen;
        if (BroadcastEmojiPopup.IsOpen)
            BroadcastEmojiPicker.RefreshView();
    }

    private void OnBroadcastTextPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.E && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            OnBroadcastEmojiClicked(sender, e);
        }
    }

    public void ForceClose()
    {
        _forceClosing = true;
        SaveWindowPlacement();
        Close();
    }

    private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaxRestoreClicked(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizeChrome();
        UpdateDynamicMinWidth();
        if (WindowState != WindowState.Minimized)
        {
            double curW = ActualWidth > 0 ? ActualWidth : Width;
            _vm.UpdateResponsiveLayout(curW);
            ApplyChatColumnLayout();
            ApplyGlobalResponsiveLayout(curW);
        }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (WindowState == WindowState.Minimized || e.NewSize.Width < 200)
            return;
        _vm.UpdateResponsiveLayout(e.NewSize.Width);
        ApplyChatColumnLayout();
        ApplyGlobalResponsiveLayout(e.NewSize.Width);
    }

    private void ApplyGlobalResponsiveLayout(double width)
    {
        // TitleBar chrome auto-collapse
        TitleSubtitle.Visibility = width < 700 ? Visibility.Collapsed : Visibility.Visible;
        TitleIdentityPill.Visibility = width < 560 ? Visibility.Collapsed : Visibility.Visible;

        // Left navigation rail: compact 52px icon-only rail in narrow mode
        bool narrowRail = width < 680;
        LeftRailCol.Width = new GridLength(narrowRail ? 52 : 78);
        var labelVis = narrowRail ? Visibility.Collapsed : Visibility.Visible;
        NavChatLabel.Visibility = labelVis;
        NavTransfersLabel.Visibility = labelVis;
        NavBroadcastLabel.Visibility = labelVis;
        NavGamesLabel.Visibility = labelVis;
        NavDiagnosticsLabel.Visibility = labelVis;
        NavSettingsLabel.Visibility = labelVis;

        // Broadcast tab: stack target list above compose card when < 780px
        bool stackBroadcast = width < 780;
        if (stackBroadcast)
        {
            BroadcastTargetsCol.Width = new GridLength(1, GridUnitType.Star);
            BroadcastMsgCol.Width = new GridLength(0);
            BroadcastTopRow.Height = GridLength.Auto;
            BroadcastBottomRow.Height = new GridLength(1, GridUnitType.Star);
            System.Windows.Controls.Grid.SetRow(BroadcastTargetsCard, 0);
            System.Windows.Controls.Grid.SetColumn(BroadcastTargetsCard, 0);
            BroadcastTargetsCard.Margin = new Thickness(0, 0, 0, 12);
            BroadcastTargetsCard.MaxHeight = 180;
            System.Windows.Controls.Grid.SetRow(BroadcastMsgCard, 1);
            System.Windows.Controls.Grid.SetColumn(BroadcastMsgCard, 0);
        }
        else
        {
            BroadcastTargetsCol.Width = new GridLength(280);
            BroadcastMsgCol.Width = new GridLength(1, GridUnitType.Star);
            BroadcastTopRow.Height = new GridLength(1, GridUnitType.Star);
            BroadcastBottomRow.Height = GridLength.Auto;
            System.Windows.Controls.Grid.SetRow(BroadcastTargetsCard, 0);
            System.Windows.Controls.Grid.SetColumn(BroadcastTargetsCard, 0);
            BroadcastTargetsCard.Margin = new Thickness(0, 0, 16, 0);
            BroadcastTargetsCard.MaxHeight = double.PositiveInfinity;
            System.Windows.Controls.Grid.SetRow(BroadcastMsgCard, 0);
            System.Windows.Controls.Grid.SetColumn(BroadcastMsgCard, 1);
        }

        // Diagnostics status cards: 1 column when very narrow, 3 columns otherwise
        DiagStatsGrid.Columns = width < 640 ? 1 : 3;

        // Settings tab: single column when < 900px, 2 columns when >= 900px
        bool singleSettings = width < 900;
        if (singleSettings)
        {
            SettingsColLeft.Width = new GridLength(1, GridUnitType.Star);
            SettingsColGap.Width = new GridLength(0);
            SettingsColRight.Width = new GridLength(0);
            System.Windows.Controls.Grid.SetRow(SettingsCardIdentity, 0); System.Windows.Controls.Grid.SetColumn(SettingsCardIdentity, 0);
            System.Windows.Controls.Grid.SetRow(SettingsCardSecurity, 1); System.Windows.Controls.Grid.SetColumn(SettingsCardSecurity, 0);
            System.Windows.Controls.Grid.SetRow(SettingsCardAppearance, 2); System.Windows.Controls.Grid.SetColumn(SettingsCardAppearance, 0);
            System.Windows.Controls.Grid.SetRow(SettingsCardBehavior, 3); System.Windows.Controls.Grid.SetColumn(SettingsCardBehavior, 0);

            SettingsMediaLeftCol.Width = new GridLength(1, GridUnitType.Star);
            SettingsMediaGapCol.Width = new GridLength(0);
            SettingsMediaRightCol.Width = new GridLength(0);
            System.Windows.Controls.Grid.SetRow(SettingsMediaLeftPanel, 0); System.Windows.Controls.Grid.SetColumn(SettingsMediaLeftPanel, 0);
            System.Windows.Controls.Grid.SetRow(SettingsMediaRightPanel, 1); System.Windows.Controls.Grid.SetColumn(SettingsMediaRightPanel, 0);
            SettingsMediaRightPanel.Margin = new Thickness(0, 14, 0, 0);
        }
        else
        {
            SettingsColLeft.Width = new GridLength(1, GridUnitType.Star);
            SettingsColGap.Width = new GridLength(16);
            SettingsColRight.Width = new GridLength(1, GridUnitType.Star);
            System.Windows.Controls.Grid.SetRow(SettingsCardIdentity, 0); System.Windows.Controls.Grid.SetColumn(SettingsCardIdentity, 0);
            System.Windows.Controls.Grid.SetRow(SettingsCardSecurity, 0); System.Windows.Controls.Grid.SetColumn(SettingsCardSecurity, 2);
            System.Windows.Controls.Grid.SetRow(SettingsCardAppearance, 1); System.Windows.Controls.Grid.SetColumn(SettingsCardAppearance, 0);
            System.Windows.Controls.Grid.SetRow(SettingsCardBehavior, 1); System.Windows.Controls.Grid.SetColumn(SettingsCardBehavior, 2);

            SettingsMediaLeftCol.Width = new GridLength(1.15, GridUnitType.Star);
            SettingsMediaGapCol.Width = new GridLength(18);
            SettingsMediaRightCol.Width = new GridLength(1, GridUnitType.Star);
            System.Windows.Controls.Grid.SetRow(SettingsMediaLeftPanel, 0); System.Windows.Controls.Grid.SetColumn(SettingsMediaLeftPanel, 0);
            System.Windows.Controls.Grid.SetRow(SettingsMediaRightPanel, 0); System.Windows.Controls.Grid.SetColumn(SettingsMediaRightPanel, 2);
            SettingsMediaRightPanel.Margin = new Thickness(0);
        }
    }

    private void OnWindowLocationChanged(object? sender, EventArgs e) => UpdateDynamicMinWidth();

    private void UpdateDynamicMinWidth()
    {
        double minW = WindowPlacementHelper.GetCurrentMonitorMinWidth(this, ratio: 0.23, floorDip: 340.0);
        if (Math.Abs(MinWidth - minW) >= 1.0)
            MinWidth = minW;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ShowPeerListPane) or nameof(MainViewModel.ShowConversationPane))
            ApplyChatColumnLayout();
    }

    private void ApplyChatColumnLayout()
    {
        bool showList = _vm.ShowPeerListPane;
        bool showChat = _vm.ShowConversationPane;

        if (showList && showChat)
        {
            double curW = ActualWidth > 0 ? ActualWidth : Width;
            PeerListCol.MinWidth = 220;
            PeerListCol.MaxWidth = 380;
            PeerListCol.Width = new GridLength(curW < 880 ? 250 : 295);
            ChatPaneCol.Width = new GridLength(1, GridUnitType.Star);
        }
        else if (showList)
        {
            PeerListCol.MinWidth = 0;
            PeerListCol.MaxWidth = double.PositiveInfinity;
            PeerListCol.Width = new GridLength(1, GridUnitType.Star);
            ChatPaneCol.Width = new GridLength(0);
        }
        else
        {
            PeerListCol.MinWidth = 0;
            PeerListCol.MaxWidth = double.PositiveInfinity;
            PeerListCol.Width = new GridLength(0);
            ChatPaneCol.Width = new GridLength(1, GridUnitType.Star);
        }
    }

    private void OnChatBackRequested(object? sender, EventArgs e)
    {
        _vm.BackToPeersCommand.Execute(null);
    }

    private void OnPeerListItemClicked(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.IsCompactLayout || !_vm.HasActiveRoom) return;
        // Ignore clicks on Connect/Disconnect buttons inside the peer card
        DependencyObject? cur = e.OriginalSource as DependencyObject;
        while (cur is not null && cur is not System.Windows.Controls.ListBoxItem)
        {
            if (cur is System.Windows.Controls.Button)
                return;
            cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
        }
        if (cur is System.Windows.Controls.ListBoxItem item && item.DataContext is PeerViewModel peer)
        {
            if (_vm.SelectedPeer?.DeviceId == peer.DeviceId)
                _vm.ShowConversationFromPeerList();
        }
    }

    private void UpdateMaximizeChrome()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootWindowBorder.Margin = new Thickness(0);
            MaxRestoreBtn.Content = "❐";
        }
        else
        {
            RootWindowBorder.Margin = new Thickness(0);
            MaxRestoreBtn.Content = "☐";
        }
    }

    private void OnPeerListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedPeer is not null)
            _vm.PopOutPeerCommand.Execute(_vm.SelectedPeer);
    }

    private void RestoreWindowPlacement()
    {
        double desiredW = !double.IsNaN(_settings.WindowWidth) && _settings.WindowWidth > 0 ? _settings.WindowWidth : 1180;
        double desiredH = !double.IsNaN(_settings.WindowHeight) && _settings.WindowHeight > 0 ? _settings.WindowHeight : 740;

        // Always center inside the usable WorkArea so bottom is never covered by the Windows Taskbar
        WindowPlacementHelper.ClampAndCenterInWorkArea(this, desiredW, desiredH);

        if (_settings.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    private void SaveWindowPlacement()
    {
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        else
        {
            _settings.WindowLeft = RestoreBounds.Left;
            _settings.WindowTop = RestoreBounds.Top;
            _settings.WindowWidth = RestoreBounds.Width;
            _settings.WindowHeight = RestoreBounds.Height;
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        SaveWindowPlacement();
        if (!_forceClosing && _vm.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
        else if (!_forceClosing)
        {
            _captureService.Dispose();
            (WpfApp.Current as App)?.ExitApplication();
        }
        else
        {
            _captureService.Dispose();
        }
    }
}
