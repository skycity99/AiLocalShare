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
    private static readonly Geometry MicOnGeo = Geometry.Parse("M12,14 A3,3 0 0,0 15,11 V5 A3,3 0 0,0 9,5 V11 A3,3 0 0,0 12,14 Z M17,11 C17,13.76 14.76,16 12,16 C9.24,16 7,13.76 7,11 H5 C5,14.53 7.61,17.43 11,17.92 V21 H13 V17.92 C16.39,17.43 19,14.53 19,11 H17 Z");
    private static readonly Geometry MicOffGeo = Geometry.Parse("M19,11 H17.3 C17.3,11.74 17.14,12.43 16.87,13.05 L18.1,14.28 C18.66,13.3 19,12.19 19,11 Z M14.98,11.17 C14.98,11.11 15,11.06 15,11 V5 C15,3.34 13.66,2 12,2 C10.34,2 9,3.34 9,5 V5.18 L14.98,11.17 Z M4.27,3 L3,4.27 L9.01,10.28 V11 C9.01,12.66 10.34,14 12,14 C12.22,14 12.44,13.97 12.65,13.92 L14.31,15.58 C13.6,15.91 12.81,16.1 12,16.1 C9.24,16.1 6.7,14 6.7,11 H5 C5,14.41 7.72,17.23 11,17.72 V21 H13 V17.72 C13.91,17.59 14.77,17.27 15.54,16.82 L19.73,21 L21,19.73 L4.27,3 Z");
    private static readonly Geometry CamOnGeo = Geometry.Parse("M17,10.5 V7 A2,2 0 0,0 15,5 H4 A2,2 0 0,0 2,7 V17 A2,2 0 0,0 4,19 H15 A2,2 0 0,0 17,17 V13.5 L22,17 V7 L17,10.5 Z");
    private static readonly Geometry CamOffGeo = Geometry.Parse("M21,6.5 L17,10.5 V7 C17,6.45 16.55,6 16,6 H9.82 L21,17.18 V6.5 Z M3.27,2 L2,3.27 L4.73,6 H4 C3.45,6 3,6.45 3,7 V17 C3,17.55 3.45,18 4,18 H16 C16.21,18 16.39,17.92 16.54,17.82 L19.73,21 L21,19.73 L3.27,2 Z");
    private static readonly Geometry SpeakerOnGeo = Geometry.Parse("M3,9 V15 H7 L12,20 V4 L7,9 H3 Z M16.5,12 C16.5,10.23 15.48,8.71 14,7.97 V16.02 C15.48,15.29 16.5,13.77 16.5,12 Z M14,3.23 V5.29 C16.89,6.15 19,8.83 19,12 C19,15.17 16.89,17.85 14,18.71 V20.77 C18.01,19.86 21,16.28 21,12 C21,7.72 18.01,4.14 14,3.23 Z");
    private static readonly Geometry SpeakerOffGeo = Geometry.Parse("M16.5,12 C16.5,10.23 15.48,8.71 14,7.97 V10.18 L16.45,12.63 C16.48,12.43 16.5,12.22 16.5,12 Z M19,12 C19,12.94 18.8,13.82 18.46,14.64 L19.97,16.15 C20.63,14.91 21,13.5 21,12 C21,7.72 18.01,4.14 14,3.23 V5.29 C16.89,6.15 19,8.83 19,12 Z M4.27,3 L3,4.27 L7.73,9 H3 V15 H7 L12,20 V13.27 L16.25,17.52 C15.58,18.04 14.83,18.45 14,18.7 V20.76 C15.38,20.45 16.63,19.81 17.69,18.95 L19.73,21 L21,19.73 L12,10.73 L4.27,3 Z M12,4 L9.91,6.09 L12,8.18 V4 Z");

    private static readonly WpfBrush NeutralTileBg = new(WpfColor.FromArgb(30, 255, 255, 255));
    private static readonly WpfBrush DangerTileBg = new(WpfColor.FromRgb(220, 38, 38));
    private static readonly WpfBrush ActiveGreenBg = new(WpfColor.FromRgb(22, 163, 74));

    private readonly DispatcherTimer _hudRefreshTimer;
    private readonly DispatcherTimer _toastHideTimer;
    private CallManagerService? _subscribedCallMgr;
    private string? _lastToastFolder;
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
        _toastHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.0) };
        _toastHideTimer.Tick += (_, _) =>
        {
            _toastHideTimer.Stop();
            StageToastBanner.Visibility = Visibility.Collapsed;
        };

        DataContextChanged += (_, _) => RebindCallFeedback();
        Loaded += (_, _) =>
        {
            RebindCallFeedback();
            _hudRefreshTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            _hudRefreshTimer.Stop();
            _toastHideTimer.Stop();
            UnsubscribeCallFeedback();
        };
    }

    private void RebindCallFeedback()
    {
        var mgr = CallMgr;
        if (ReferenceEquals(_subscribedCallMgr, mgr)) return;
        UnsubscribeCallFeedback();
        _subscribedCallMgr = mgr;
        if (_subscribedCallMgr is not null)
        {
            _subscribedCallMgr.CallFeedbackRaised += OnCallFeedbackRaised;
            _subscribedCallMgr.RemoteAnnotateOpReceived += OnRemoteAnnotateOp;
            _subscribedCallMgr.RemoteAnnotateClearReceived += OnRemoteAnnotateClear;
        }
    }

    private void UnsubscribeCallFeedback()
    {
        if (_subscribedCallMgr is not null)
        {
            _subscribedCallMgr.CallFeedbackRaised -= OnCallFeedbackRaised;
            _subscribedCallMgr.RemoteAnnotateOpReceived -= OnRemoteAnnotateOp;
            _subscribedCallMgr.RemoteAnnotateClearReceived -= OnRemoteAnnotateClear;
            _subscribedCallMgr = null;
        }
    }

    private System.Windows.Shapes.Ellipse? _remoteAnnotateLaser;

    private Rect GetRemoteVideoContentRect()
    {
        double cw = RemoteAnnotationCanvas.ActualWidth;
        double ch = RemoteAnnotationCanvas.ActualHeight;
        if (cw <= 1 || ch <= 1) return Rect.Empty;
        if (RemoteVideoImage.Stretch == Stretch.UniformToFill ||
            CallMgr?.RemoteVideoBitmap is not { PixelWidth: > 0, PixelHeight: > 0 } bmp)
            return new Rect(0, 0, cw, ch);

        double srcAspect = (double)bmp.PixelWidth / bmp.PixelHeight;
        double dstAspect = cw / ch;
        double rw = srcAspect > dstAspect ? cw : ch * srcAspect;
        double rh = srcAspect > dstAspect ? cw / srcAspect : ch;
        return new Rect((cw - rw) * 0.5, (ch - rh) * 0.5, rw, rh);
    }

    private void OnRemoteAnnotateOp(AiLocalShare.Core.Network.CallAnnotateOpPayload op)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var rect = GetRemoteVideoContentRect();
            if (rect.Width <= 1 || rect.Height <= 1) return;

            if (op.OpType == "Cursor")
            {
                if (_remoteAnnotateLaser is null || !RemoteAnnotationCanvas.Children.Contains(_remoteAnnotateLaser))
                {
                    _remoteAnnotateLaser = new System.Windows.Shapes.Ellipse
                    {
                        Width = 14, Height = 14,
                        Fill = new WpfBrush(WpfColor.FromArgb(220, 239, 68, 68)),
                        Stroke = System.Windows.Media.Brushes.White,
                        StrokeThickness = 2,
                        IsHitTestVisible = false
                    };
                    RemoteAnnotationCanvas.Children.Add(_remoteAnnotateLaser);
                }
                _remoteAnnotateLaser.Visibility = op.CursorVisible ? Visibility.Visible : Visibility.Collapsed;
                Canvas.SetLeft(_remoteAnnotateLaser, rect.X + op.CursorX * rect.Width - 7);
                Canvas.SetTop(_remoteAnnotateLaser, rect.Y + op.CursorY * rect.Height - 7);
                return;
            }

            var el = ScreenAnnotationRenderer.CreateElement(op, rect.Width, rect.Height);
            if (el is not null)
            {
                if (Math.Abs(rect.X) > 0.5 || Math.Abs(rect.Y) > 0.5)
                    el.RenderTransform = new TranslateTransform(rect.X, rect.Y);
                RemoteAnnotationCanvas.Children.Add(el);
                while (RemoteAnnotationCanvas.Children.Count > 200)
                {
                    var oldest = RemoteAnnotationCanvas.Children[0];
                    if (ReferenceEquals(oldest, _remoteAnnotateLaser) && RemoteAnnotationCanvas.Children.Count > 1)
                        RemoteAnnotationCanvas.Children.RemoveAt(1);
                    else
                        RemoteAnnotationCanvas.Children.RemoveAt(0);
                }
            }
        });
    }

    private void OnRemoteAnnotateClear(AiLocalShare.Core.Network.CallAnnotateClearPayload clr)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RemoteAnnotationCanvas.Children.Clear();
            _remoteAnnotateLaser = null;
        });
    }

    private void OnCallFeedbackRaised(string message, string? folderPath)
    {
        Dispatcher.BeginInvoke(() =>
        {
            StageToastText.Text = message;
            _lastToastFolder = folderPath;
            StageToastOpenBtn.Visibility = !string.IsNullOrWhiteSpace(folderPath)
                ? Visibility.Visible
                : Visibility.Collapsed;
            StageToastBanner.Visibility = Visibility.Visible;
            _toastHideTimer.Stop();
            _toastHideTimer.Start();
        });
    }

    private void OnOpenToastFolderClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastToastFolder)) return;
        try
        {
            System.IO.Directory.CreateDirectory(_lastToastFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_lastToastFolder}\"",
                UseShellExecute = true
            });
        }
        catch { }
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
        {
            bool videoInvite = mgr.IsIncomingVideoCall;
            IncomingAcceptVideoBtn.Visibility = videoInvite ? Visibility.Visible : Visibility.Collapsed;
            IncomingAcceptAudioBtn.Style = (Style)FindResource(videoInvite ? "SecondaryButtonStyle" : "PrimaryButtonStyle");
            if (videoInvite)
                IncomingAcceptAudioBtn.ClearValue(BackgroundProperty);
            else
                IncomingAcceptAudioBtn.Background = ActiveGreenBg;
        }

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

        // Button state colors, crisp vector icons, and concise labels
        var loc = LocalizationService.Instance;
        MicCapsule.Background = mgr.IsMicMuted ? DangerTileBg : NeutralTileBg;
        MicIconPath.Data = mgr.IsMicMuted ? MicOffGeo : MicOnGeo;
        MicLabelText.Text = mgr.IsMicMuted ? loc["Call.DockMuted"] : loc["Call.DockMic"];

        CamCapsule.Background = !mgr.IsCameraEnabled ? DangerTileBg : NeutralTileBg;
        CamIconPath.Data = mgr.IsCameraEnabled ? CamOnGeo : CamOffGeo;
        CamLabelText.Text = mgr.IsCameraEnabled ? loc["Call.DockCam"] : loc["Call.DockCamOff"];

        ScreenShareCapsule.Background = mgr.IsScreenSharing ? ActiveGreenBg : NeutralTileBg;
        ShareLabelText.Text = mgr.IsScreenSharing ? loc["Call.DockSharing"] : loc["Call.DockShare"];

        SystemAudioBtn.Background = mgr.IsSystemAudioEnabled ? ActiveGreenBg : NeutralTileBg;

        SpeakerBtn.Background = mgr.IsSpeakerMuted ? DangerTileBg : System.Windows.Media.Brushes.Transparent;
        SpeakerIconPath.Data = mgr.IsSpeakerMuted ? SpeakerOffGeo : SpeakerOnGeo;
        SpeakerLabelText.Text = mgr.IsSpeakerMuted ? loc["Call.DockMuted"] : loc["Call.DockSpeaker"];

        RecordBtn.Background = mgr.IsRecording ? DangerTileBg : NeutralTileBg;
        RecordDotPath.Fill = mgr.IsRecording ? System.Windows.Media.Brushes.White : new WpfBrush(WpfColor.FromRgb(239, 68, 68));
        RecordLabelText.Text = mgr.IsRecording ? loc["Call.DockRecActive"] : loc["Call.DockRec"];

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

        bool narrowDock = w < 780;
        DockSecondaryControls.Visibility = narrowDock ? Visibility.Collapsed : Visibility.Visible;
        DockMoreBtn.Visibility = narrowDock ? Visibility.Visible : Visibility.Collapsed;

        bool veryNarrowDock = w < 460;
        ScreenShareCapsule.Visibility = veryNarrowDock ? Visibility.Collapsed : Visibility.Visible;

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
