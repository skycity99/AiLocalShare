using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Services;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;

namespace AiLocalShare.App.Views;

public partial class ScreenShareControlBarWindow : Window
{
    private static readonly Geometry MicOnGeo = Geometry.Parse("M12,14 A3,3 0 0,0 15,11 V5 A3,3 0 0,0 9,5 V11 A3,3 0 0,0 12,14 Z M17,11 C17,13.76 14.76,16 12,16 C9.24,16 7,13.76 7,11 H5 C5,14.53 7.61,17.43 11,17.92 V21 H13 V17.92 C16.39,17.43 19,14.53 19,11 H17 Z");
    private static readonly Geometry MicOffGeo = Geometry.Parse("M19,11 H17.3 C17.3,11.74 17.14,12.43 16.87,13.05 L18.1,14.28 C18.66,13.3 19,12.19 19,11 Z M14.98,11.17 C14.98,11.11 15,11.06 15,11 V5 C15,3.34 13.66,2 12,2 C10.34,2 9,3.34 9,5 V5.18 L14.98,11.17 Z M4.27,3 L3,4.27 L9.01,10.28 V11 C9.01,12.66 10.34,14 12,14 C12.22,14 12.44,13.97 12.65,13.92 L14.31,15.58 C13.6,15.91 12.81,16.1 12,16.1 C9.24,16.1 6.7,14 6.7,11 H5 C5,14.41 7.72,17.23 11,17.72 V21 H13 V17.72 C13.91,17.59 14.77,17.27 15.54,16.82 L19.73,21 L21,19.73 L4.27,3 Z");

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
            or nameof(CallManagerService.IsMicMuted)
            or nameof(CallManagerService.IsScreenShareCameraPipEnabled)
            or nameof(CallManagerService.IsScreenAnnotating))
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
            ? WpfColor.FromRgb(22, 163, 74)
            : WpfColor.FromArgb(40, 255, 255, 255));

        MicBtn.Background = new WpfBrush(_callManager.IsMicMuted
            ? WpfColor.FromRgb(220, 38, 38)
            : WpfColor.FromArgb(40, 255, 255, 255));
        BarMicIconPath.Data = _callManager.IsMicMuted ? MicOffGeo : MicOnGeo;

        PipBtn.Background = new WpfBrush(_callManager.IsScreenShareCameraPipEnabled
            ? WpfColor.FromRgb(37, 99, 235)
            : WpfColor.FromArgb(40, 255, 255, 255));

        AnnotateBtn.Background = new WpfBrush(_callManager.IsScreenAnnotating
            ? WpfColor.FromRgb(234, 88, 12)
            : WpfColor.FromArgb(40, 255, 255, 255));
    }

    private void OnBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnSwitchClicked(object sender, RoutedEventArgs e) => _callManager.OpenScreenSharePicker();
    private void OnSoundClicked(object sender, RoutedEventArgs e) => _callManager.ToggleSystemAudio();
    private void OnPipClicked(object sender, RoutedEventArgs e) => _callManager.ToggleScreenShareCameraPip();
    private void OnPipRightClicked(object sender, MouseButtonEventArgs e)
    {
        _callManager.CycleScreenSharePipCorner();
        e.Handled = true;
    }
    private void OnAnnotateClicked(object sender, RoutedEventArgs e) => _callManager.ToggleScreenAnnotate();
    private void OnMicClicked(object sender, RoutedEventArgs e) => _callManager.ToggleMicMute();
    private void OnStopClicked(object sender, RoutedEventArgs e) => _callManager.StopScreenShare();
}
