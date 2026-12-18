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
        RestoreWindowPlacement();
        UpdateMaximizeChrome();

        _captureService.GlobalRegionCaptureTriggered += () => _ = _vm.TriggerGlobalScreenshotToWhiteboardAsync(regionMode: true);
        _captureService.GlobalFullCaptureTriggered += () => _ = _vm.TriggerGlobalScreenshotToWhiteboardAsync(regionMode: false);
        _vm.GlobalCaptureHotkeyChanged += () => _captureService.AttachGlobalHotkeys(this, _settings.EnableGlobalCaptureHotkey);
        SourceInitialized += (_, _) => _captureService.AttachGlobalHotkeys(this, _settings.EnableGlobalCaptureHotkey);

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

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMaximizeChrome();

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
