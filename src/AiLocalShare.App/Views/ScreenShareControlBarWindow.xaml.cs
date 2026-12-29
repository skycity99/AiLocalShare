using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Services;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;

namespace AiLocalShare.App.Views;

public partial class ScreenShareControlBarWindow : Window
{
    private readonly CallManagerService _callManager;

    public ScreenShareControlBarWindow(CallManagerService callManager)
    {
        InitializeComponent();
        _callManager = callManager;
        _callManager.PropertyChanged += OnCallManagerPropertyChanged;

        Loaded += (_, _) =>
        {
            PositionTopCenter();
            SyncState();
        };
        Closed += (_, _) =>
        {
            _callManager.PropertyChanged -= OnCallManagerPropertyChanged;
        };
    }

    private void PositionTopCenter()
    {
        var workArea = SystemParameters.WorkArea;
        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : 440;
        Left = workArea.Left + (workArea.Width - w) / 2.0;
        Top = workArea.Top + 6;
    }

    private void OnCallManagerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CallManagerService.ActiveShareDisplayName)
            or nameof(CallManagerService.IsSystemAudioEnabled)
            or nameof(CallManagerService.IsMicMuted))
        {
            Dispatcher.BeginInvoke(SyncState);
        }
    }

    private void SyncState()
    {
        ShareLabelText.Text = string.Format(
            LocalizationService.Instance["Call.SharingNowFormat"],
            _callManager.ActiveShareDisplayName);
        ShareLabelText.ToolTip = _callManager.ActiveShareDisplayName;

        SoundBtn.Background = new WpfBrush(_callManager.IsSystemAudioEnabled
            ? WpfColor.FromRgb(34, 197, 94)
            : WpfColor.FromArgb(40, 255, 255, 255));
        SoundBtn.Content = _callManager.IsSystemAudioEnabled ? "🎵" : "💻";

        MicBtn.Background = new WpfBrush(_callManager.IsMicMuted
            ? WpfColor.FromRgb(220, 38, 38)
            : WpfColor.FromArgb(40, 255, 255, 255));
        MicBtn.Content = _callManager.IsMicMuted ? "🔇" : "🎤";
    }

    private void OnBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnSwitchClicked(object sender, RoutedEventArgs e) => _callManager.OpenScreenSharePicker();
    private void OnSoundClicked(object sender, RoutedEventArgs e) => _callManager.ToggleSystemAudio();
    private void OnMicClicked(object sender, RoutedEventArgs e) => _callManager.ToggleMicMute();
    private void OnStopClicked(object sender, RoutedEventArgs e) => _callManager.StopScreenShare();
}
