using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Media;
using AiLocalShare.App.Services;
using AiLocalShare.App.ViewModels;
using AiLocalShare.Core.Models;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AiLocalShare.App.Views;

public partial class VideoCallControl : System.Windows.Controls.UserControl
{
    private readonly DispatcherTimer _hudRefreshTimer;
    private bool _showHud = true;
    private bool _lastRemoteScreenSharing;
    private bool _isDraggingSelfView;
    private WpfPoint _dragStart;
    private double _dragOrigX;
    private double _dragOrigY;
    private long _lastMouseMoveTicks;

    private ChatRoomViewModel? Room => DataContext as ChatRoomViewModel;
    private CallManagerService? CallMgr => Room?.Host.CallManager;

    public VideoCallControl()
    {
        InitializeComponent();

        LiveTransportCombo.ItemsSource = Enum.GetValues<MediaTransportProtocol>();
        LiveVideoCodecCombo.ItemsSource = Enum.GetValues<VideoCodecType>();
        LiveAudioCodecCombo.ItemsSource = Enum.GetValues<AudioCodecType>();
        LiveResCombo.ItemsSource = new[]
        {
            VideoResolutionPreset.P480,
            VideoResolutionPreset.P720,
            VideoResolutionPreset.P1080
        };
        LiveFpsCombo.ItemsSource = new[] { 15, 24, 30, 60 };

        _hudRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _hudRefreshTimer.Tick += (_, _) => SyncVisualStates();
        Loaded += (_, _) => _hudRefreshTimer.Start();
        Unloaded += (_, _) => _hudRefreshTimer.Stop();
    }

    private void SyncVisualStates()
    {
        var room = Room;
        var mgr = CallMgr;
        if (room is null || mgr is null) return;

        bool isThisPeer = string.Equals(mgr.ActivePeerId, room.PeerDeviceId, StringComparison.OrdinalIgnoreCase);
        bool inCall = isThisPeer && mgr.State is CallState.OutgoingRinging or CallState.Connecting or CallState.Active;
        bool incoming = isThisPeer && mgr.State == CallState.IncomingRinging;

        FloatingControlDock.Visibility = inCall ? Visibility.Visible : Visibility.Collapsed;
        DurationPill.Visibility = (isThisPeer && mgr.State == CallState.Active) ? Visibility.Visible : Visibility.Collapsed;
        HudPill.Visibility = (_showHud && isThisPeer && mgr.State == CallState.Active && !string.IsNullOrEmpty(mgr.TelemetryHudText))
            ? Visibility.Visible : Visibility.Collapsed;

        SelfViewContainer.Visibility = (inCall && mgr.IsCameraEnabled && mgr.LocalVideoBitmap is not null)
            ? Visibility.Visible : Visibility.Collapsed;

        bool showRemoteVideo = isThisPeer && mgr.State == CallState.Active && mgr.RemoteCameraEnabled && mgr.RemoteVideoBitmap is not null;
        RemotePlaceholderOverlay.Visibility = showRemoteVideo ? Visibility.Collapsed : Visibility.Visible;

        IdleLaunchPanel.Visibility = (!inCall && !incoming) ? Visibility.Visible : Visibility.Collapsed;
        IncomingInRoomPanel.Visibility = incoming ? Visibility.Visible : Visibility.Collapsed;

        if (incoming)
            CenterStatusText.Text = $"{room.Peer.EffectiveName} 邀請您進行通話...";
        else if (inCall)
            CenterStatusText.Text = mgr.State == CallState.Active && !mgr.RemoteCameraEnabled
                ? LocalizationService.Instance["Call.RemoteCamOff"]
                : mgr.StatusText;
        else
            CenterStatusText.Text = LocalizationService.Instance["Call.ReadyHint"];

        // Speaking glow ring
        double level = isThisPeer ? mgr.RemoteAudioLevel : 0;
        SpeakingRing.Opacity = 0.15 + Math.Min(0.85, level * 1.4);

        // Button state colors
        MicBtn.Background = new WpfBrush(mgr.IsMicMuted ? WpfColor.FromRgb(220, 38, 38) : WpfColor.FromArgb(40, 255, 255, 255));
        MicBtn.Content = mgr.IsMicMuted ? "🔇" : "🎤";

        SystemAudioBtn.Background = new WpfBrush(mgr.IsSystemAudioEnabled ? WpfColor.FromRgb(34, 197, 94) : WpfColor.FromArgb(40, 255, 255, 255));
        SystemAudioBtn.Content = mgr.IsSystemAudioEnabled ? "🎵" : "💻";

        CamBtn.Background = new WpfBrush(!mgr.IsCameraEnabled ? WpfColor.FromRgb(220, 38, 38) : WpfColor.FromArgb(40, 255, 255, 255));
        CamBtn.Content = mgr.IsCameraEnabled ? "📷" : "🚫";

        SpeakerBtn.Background = new WpfBrush(mgr.IsSpeakerMuted ? WpfColor.FromRgb(220, 38, 38) : WpfColor.FromArgb(40, 255, 255, 255));
        SpeakerBtn.Content = mgr.IsSpeakerMuted ? "🔇" : "🔊";

        ScreenShareBtn.Background = new WpfBrush(mgr.IsScreenSharing ? WpfColor.FromRgb(34, 197, 94) : WpfColor.FromArgb(40, 255, 255, 255));
        RecordBtn.Background = new WpfBrush(mgr.IsRecording ? WpfColor.FromRgb(220, 38, 38) : WpfColor.FromArgb(40, 255, 255, 255));

        // Remote screen share indicator & auto-fit so shared text is never cropped
        bool remoteSharing = isThisPeer && mgr.State == CallState.Active && mgr.RemoteScreenSharing;
        RemoteSharePill.Visibility = remoteSharing ? Visibility.Visible : Visibility.Collapsed;
        if (remoteSharing && !_lastRemoteScreenSharing)
        {
            RemoteVideoImage.Stretch = Stretch.Uniform;
            StretchToggleBtn.Content = "⤢ Fill";
        }
        _lastRemoteScreenSharing = remoteSharing;

        // Local self-view adapts cleanly between camera & shared screen/window
        if (mgr.IsScreenSharing)
        {
            SelfViewImage.Stretch = Stretch.Uniform;
            SelfViewContainer.BorderBrush = new WpfBrush(WpfColor.FromRgb(34, 197, 94));
            SelfViewLabelText.Text = string.Format(
                LocalizationService.Instance["Call.SharingNowFormat"],
                mgr.ActiveShareDisplayName);
        }
        else
        {
            SelfViewImage.Stretch = Stretch.UniformToFill;
            SelfViewContainer.BorderBrush = new WpfBrush(WpfColor.FromArgb(77, 255, 255, 255));
            SelfViewLabelText.Text = LocalizationService.Instance["Call.SelfViewLabel"];
        }

        // Gentle auto-dim dock after 4s idle during active call
        if (inCall && mgr.State == CallState.Active && LiveConfigPopover.Visibility != Visibility.Visible)
        {
            long idleMs = Environment.TickCount64 - _lastMouseMoveTicks;
            FloatingControlDock.Opacity = idleMs > 4000 ? 0.55 : 1.0;
        }
        else
        {
            FloatingControlDock.Opacity = 1.0;
        }
    }

    private void OnStageMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _lastMouseMoveTicks = Environment.TickCount64;
        FloatingControlDock.Opacity = 1.0;
    }

    private async void OnStartVideoCallClicked(object sender, RoutedEventArgs e)
    {
        if (Room is not null)
            await Room.StartCallAsync(videoEnabled: true);
    }

    private async void OnStartAudioCallClicked(object sender, RoutedEventArgs e)
    {
        if (Room is not null)
            await Room.StartCallAsync(videoEnabled: false);
    }

    private async void OnAcceptVideoClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is not null)
            await CallMgr.AcceptIncomingCallAsync(true);
    }

    private async void OnAcceptAudioClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is not null)
            await CallMgr.AcceptIncomingCallAsync(false);
    }

    private async void OnDeclineClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is not null)
            await CallMgr.RejectIncomingCallAsync();
    }

    private void OnToggleMicClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleMicMute();
    private void OnToggleSystemAudioClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleSystemAudio();
    private void OnToggleCamClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleCamera();
    private void OnToggleSpeakerClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleSpeakerMute();
    private void OnOpenScreenSharePickerClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is null) return;
        CallMgr.OpenScreenSharePicker(Window.GetWindow(this));
    }

    private void OnScreenShareMenuClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is null) return;
        var menu = new ContextMenu { PlacementTarget = sender as UIElement };

        var pickItem = new MenuItem
        {
            Header = "🖥 " + LocalizationService.Instance["Call.SharePickerTitle"] + "..."
        };
        pickItem.Click += (_, _) => CallMgr.OpenScreenSharePicker(Window.GetWindow(this));
        menu.Items.Add(pickItem);

        var sysItem = new MenuItem
        {
            Header = "🎵 " + LocalizationService.Instance["Call.ShareIncludeSound"],
            IsCheckable = true,
            IsChecked = CallMgr.IsSystemAudioEnabled
        };
        sysItem.Click += (_, _) => CallMgr.ToggleSystemAudio();
        menu.Items.Add(sysItem);

        if (CallMgr.IsScreenSharing)
        {
            menu.Items.Add(new Separator());
            var stopItem = new MenuItem
            {
                Header = "⏹ " + LocalizationService.Instance["Call.StopShare"]
            };
            stopItem.Click += (_, _) => CallMgr.StopScreenShare();
            menu.Items.Add(stopItem);
        }

        menu.IsOpen = true;
    }
    private void OnSnapshotClicked(object sender, RoutedEventArgs e) => CallMgr?.CaptureRemoteSnapshot();
    private void OnToggleRecordClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleRecording();
    private async void OnHangupClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is not null)
            await CallMgr.HangupAsync();
    }

    private void OnVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        CallMgr?.SetSpeakerVolume(e.NewValue);
    }

    private void OnToggleStretchClicked(object sender, RoutedEventArgs e)
    {
        if (RemoteVideoImage.Stretch == Stretch.Uniform)
        {
            RemoteVideoImage.Stretch = Stretch.UniformToFill;
            StretchToggleBtn.Content = "⊡ Fit";
        }
        else
        {
            RemoteVideoImage.Stretch = Stretch.Uniform;
            StretchToggleBtn.Content = "⤢ Fill";
        }
    }

    private void OnRotateCameraClicked(object sender, RoutedEventArgs e) => CallMgr?.CycleCameraRotation();
    private void OnToggleLowLightClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleLowLightBoost();
    private void OnToggleMirrorClicked(object sender, RoutedEventArgs e) => CallMgr?.ToggleLocalMirror();
    private void OnToggleHudClicked(object sender, RoutedEventArgs e) => _showHud = !_showHud;

    private void OnSelectCameraMenuClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is null || Room is null) return;
        var cams = WindowsMediaProbe.EnumerateCameras();
        var menu = new ContextMenu();
        string cur = Room.Host.Engine.Settings.PreferredCameraId;
        foreach (var c in cams)
        {
            var tag = c.IsBuiltIn ? " [內建]" : " [外接/虛擬]";
            var item = new MenuItem
            {
                Header = c.Name + tag,
                IsCheckable = true,
                IsChecked = string.Equals(cur, c.Id, StringComparison.OrdinalIgnoreCase) || (string.IsNullOrEmpty(cur) && c.IsDefault)
            };
            string camId = c.Id;
            item.Click += (_, _) => CallMgr.SwitchCameraDevice(camId);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "找不到攝影機", IsEnabled = false });
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private void OnSelectMicMenuClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is null || Room is null) return;
        var mics = WindowsMediaProbe.EnumerateAudioDevices(MediaDeviceKind.Microphone);
        var menu = new ContextMenu();
        string curMic = Room.Host.Engine.Settings.PreferredMicId;
        string curSpk = Room.Host.Engine.Settings.PreferredSpeakerId;

        foreach (var m in mics)
        {
            var item = new MenuItem
            {
                Header = "🎤 " + m.Name,
                IsCheckable = true,
                IsChecked = string.Equals(curMic, m.Id, StringComparison.OrdinalIgnoreCase) || (string.IsNullOrEmpty(curMic) && m.IsDefault)
            };
            string micId = m.Id;
            item.Click += (_, _) => CallMgr.SwitchAudioDevices(micId, curSpk);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var pttItem = new MenuItem
        {
            Header = "按住空白鍵說話 (Push-to-Talk)",
            IsCheckable = true,
            IsChecked = Room.Host.Engine.Settings.PushToTalkEnabled
        };
        pttItem.Click += (_, _) =>
        {
            Room.Host.Engine.Settings.PushToTalkEnabled = !Room.Host.Engine.Settings.PushToTalkEnabled;
            Room.Host.Engine.SaveSettings();
            CallMgr.SetPushToTalkHeld(false);
        };
        menu.Items.Add(pttItem);

        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private void OnOpenLiveConfigClicked(object sender, RoutedEventArgs e)
    {
        if (Room is null) return;
        var s = Room.Host.Engine.Settings;
        LiveTransportCombo.SelectedItem = s.MediaTransport;
        LiveVideoCodecCombo.SelectedItem = s.PreferredVideoCodec;
        LiveAudioCodecCombo.SelectedItem = s.PreferredAudioCodec;
        LiveResCombo.SelectedItem = s.VideoResolution;
        LiveFpsCombo.SelectedItem = s.VideoFps;
        LiveBitrateSlider.Value = s.VideoBitrateKbps;
        LiveBitrateLabel.Text = $"{s.VideoBitrateKbps} kbps";
        LiveConfigPopover.Visibility = LiveConfigPopover.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnCloseLiveConfigClicked(object sender, RoutedEventArgs e)
    {
        LiveConfigPopover.Visibility = Visibility.Collapsed;
    }

    private void OnLiveBitrateSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LiveBitrateLabel is not null)
            LiveBitrateLabel.Text = $"{(int)e.NewValue} kbps";
    }

    private void OnApplyLiveConfigClicked(object sender, RoutedEventArgs e)
    {
        if (CallMgr is null) return;
        var tp = LiveTransportCombo.SelectedItem is MediaTransportProtocol p ? p : MediaTransportProtocol.Udp;
        var vc = LiveVideoCodecCombo.SelectedItem is VideoCodecType v ? v : VideoCodecType.H264;
        var ac = LiveAudioCodecCombo.SelectedItem is AudioCodecType a ? a : AudioCodecType.Opus;
        var res = LiveResCombo.SelectedItem is VideoResolutionPreset r ? r : VideoResolutionPreset.P720;
        int fps = LiveFpsCombo.SelectedItem is int f ? f : 30;
        int br = (int)LiveBitrateSlider.Value;

        CallMgr.ApplyLiveMediaConfig(tp, vc, ac, br, res, fps);
        LiveConfigPopover.Visibility = Visibility.Collapsed;
    }

    private void OnSelfViewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSelfView = true;
        _dragStart = e.GetPosition(StageRoot);
        _dragOrigX = SelfViewTransform.X;
        _dragOrigY = SelfViewTransform.Y;
        SelfViewContainer.CaptureMouse();
    }

    private void OnSelfViewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingSelfView) return;
        var pos = e.GetPosition(StageRoot);
        double dx = pos.X - _dragStart.X;
        double dy = pos.Y - _dragStart.Y;
        SelfViewTransform.X = Math.Clamp(_dragOrigX + dx, Math.Min(0, -(StageRoot.ActualWidth - SelfViewContainer.ActualWidth - 28)), 10);
        SelfViewTransform.Y = Math.Clamp(_dragOrigY + dy, Math.Min(0, -(StageRoot.ActualHeight - SelfViewContainer.ActualHeight - 100)), 60);
    }

    private void OnSelfViewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSelfView) return;
        _isDraggingSelfView = false;
        SelfViewContainer.ReleaseMouseCapture();
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        double h = e.NewSize.Height;
        if (w <= 0 || h <= 0) return;

        bool narrowDock = w < 640;
        DockSecondaryControls.Visibility = narrowDock ? Visibility.Collapsed : Visibility.Visible;
        DockMoreBtn.Visibility = narrowDock ? Visibility.Visible : Visibility.Collapsed;

        bool narrowTools = w < 560;
        TopStageToolsInline.Visibility = narrowTools ? Visibility.Collapsed : Visibility.Visible;
        TopStageToolsMoreBtn.Visibility = narrowTools ? Visibility.Visible : Visibility.Collapsed;

        double pipW = Math.Clamp(Math.Round(w * 0.25), 110, 220);
        double pipH = Math.Round(pipW * 9.0 / 16.0);
        SelfViewContainer.Width = pipW;
        SelfViewContainer.Height = pipH;
        SelfViewTransform.X = Math.Clamp(SelfViewTransform.X, Math.Min(0, -(w - pipW - 28)), 10);
        SelfViewTransform.Y = Math.Clamp(SelfViewTransform.Y, Math.Min(0, -(h - pipH - 100)), 60);
    }

    private void OnTopStageToolsMoreClicked(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = sender as UIElement };
        var m1 = new MenuItem { Header = "⤢ 切換填滿 / 完整顯示" }; m1.Click += OnToggleStretchClicked; menu.Items.Add(m1);
        var m2 = new MenuItem { Header = "🔄 旋轉鏡頭 90°" }; m2.Click += OnRotateCameraClicked; menu.Items.Add(m2);
        var m3 = new MenuItem { Header = "☀ 低光源補光" }; m3.Click += OnToggleLowLightClicked; menu.Items.Add(m3);
        var m4 = new MenuItem { Header = "⇄ 本地鏡像" }; m4.Click += OnToggleMirrorClicked; menu.Items.Add(m4);
        var m5 = new MenuItem { Header = "📊 顯示 / 隱藏 HUD" }; m5.Click += OnToggleHudClicked; menu.Items.Add(m5);
        menu.IsOpen = true;
    }

    private void OnDockMoreClicked(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = sender as UIElement };
        var sys = new MenuItem { Header = "🎵 傳送本機電腦聲音", IsCheckable = true, IsChecked = CallMgr?.IsSystemAudioEnabled == true };
        sys.Click += OnToggleSystemAudioClicked; menu.Items.Add(sys);
        var spk = new MenuItem { Header = "🔊 靜音 / 開啟喇叭", IsCheckable = true, IsChecked = CallMgr?.IsSpeakerMuted == true };
        spk.Click += OnToggleSpeakerClicked; menu.Items.Add(spk);
        var share = new MenuItem { Header = "🖥 " + LocalizationService.Instance["Call.SharePickerTitle"] + "..." };
        share.Click += OnOpenScreenSharePickerClicked; menu.Items.Add(share);
        if (CallMgr?.IsScreenSharing == true)
        {
            var stopShare = new MenuItem { Header = "⏹ " + LocalizationService.Instance["Call.StopShare"] };
            stopShare.Click += (_, _) => CallMgr?.StopScreenShare();
            menu.Items.Add(stopShare);
        }
        menu.Items.Add(new Separator());
        var snap = new MenuItem { Header = "📸 擷取畫面截圖" }; snap.Click += OnSnapshotClicked; menu.Items.Add(snap);
        var rec = new MenuItem { Header = CallMgr?.IsRecording == true ? "⏹ 停止錄製 MP4" : "⏺ 開始錄製 MP4" };
        rec.Click += OnToggleRecordClicked; menu.Items.Add(rec);
        var cfg = new MenuItem { Header = "⚙ 串流參數設定..." }; cfg.Click += OnOpenLiveConfigClicked; menu.Items.Add(cfg);
        menu.IsOpen = true;
    }
}
