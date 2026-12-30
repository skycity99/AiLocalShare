using System.IO;
using System.Media;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Media;
using AiLocalShare.App.ViewModels;
using AiLocalShare.App.Views;
using AiLocalShare.Core;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App.Services;

public sealed class CallManagerService : ObservableObject, IDisposable
{
    private readonly LanMessengerEngine _engine;
    private readonly Dispatcher _dispatcher;
    private readonly VideoCaptureSource _capture;
    private readonly VideoCaptureSource _pipCameraCapture;
    private RawVideoFrame? _latestPipCameraFrame;
    private readonly byte[]?[] _pipCompositeBuffers = new byte[2][];
    private int _pipBufIdx;
    private bool _loggedFirstPipFrame;
    private bool _loggedFirstPipComposite;
    private bool _wasSystemAudioEnabledBeforeShare;
    private Views.ScreenAnnotationOverlayWindow? _annotationOverlay;
    private readonly VideoEncoderSession _videoEncoder;
    private readonly VideoDecoderSession _videoDecoder;
    private readonly AudioEnginePipeline _audio;
    private readonly Mp4CallRecorder _recorder;
    private readonly DispatcherTimer _statsTimer;
    private readonly DispatcherTimer _ringTimer;
    private readonly object _encodeLock = new();
    private readonly object _decodeLock = new();
    private sealed record UiRenderFrame(int Width, int Height, byte[] Bgra);

    private sealed class UiRenderSlot
    {
        public UiRenderFrame? Pending;
        public int Scheduled;
    }

    private readonly UiRenderSlot _localUiSlot = new();
    private readonly UiRenderSlot _remoteUiSlot = new();
    private readonly UiRenderSlot _previewUiSlot = new();
    private bool _loggedFirstLocalFrame;
    private bool _loggedFirstEncodedVideo;
    private bool _loggedFirstRemoteFrame;
    private bool _hasSeenRemoteKeyframe;
    private int _consecutiveDecodeMisses;
    private long _lastKeyframeReqSentTicks;
    private long _lastStatLogTicks;
    private long _localCapturedCount;
    private long _localEncodedCount;
    private long _remoteDecodedFrameCount;
    private long _uiLocalRenderCount;
    private long _uiRemoteRenderCount;

    private string? _activeCallId;
    private string? _activePeerId;
    private CallInvitePayload? _pendingInvite;
    private bool _isInitiator;
    private int _currentBitrateKbps;
    private int _videoWidth = 1280;
    private int _videoHeight = 720;
    private int _videoFps = 30;
    private int _audioBitrateKbps = 64;
    private MediaTransportProtocol _activeTransport = MediaTransportProtocol.Udp;
    private VideoCodecType _activeVideoCodec = VideoCodecType.H264;
    private AudioCodecType _activeAudioCodec = AudioCodecType.Opus;
    private VideoCodecType _remoteVideoCodec = VideoCodecType.H264;
    private byte[]? _latestRemoteBgra;
    private int _latestRemoteW;
    private int _latestRemoteH;
    private bool _isPreviewingSettings;
    private bool _disposed;

    public CallState State { get; private set; } = CallState.Idle;
    public string? ActivePeerId => _activePeerId;
    public string? ActiveCallId => _activeCallId;
    public bool IsIncomingVideoCall => State == CallState.IncomingRinging && _pendingInvite?.VideoEnabled == true;

    private string _remoteDisplayName = string.Empty;
    public string RemoteDisplayName
    {
        get => _remoteDisplayName;
        private set => SetProperty(ref _remoteDisplayName, value);
    }

    private string _remoteInitials = "AL";
    public string RemoteInitials
    {
        get => _remoteInitials;
        private set => SetProperty(ref _remoteInitials, value);
    }

    private bool _isMicMuted;
    public bool IsMicMuted
    {
        get => _isMicMuted;
        private set { if (SetProperty(ref _isMicMuted, value)) _audio.MicMuted = value; }
    }

    private bool _isCameraEnabled = true;
    public bool IsCameraEnabled
    {
        get => _isCameraEnabled;
        private set => SetProperty(ref _isCameraEnabled, value);
    }

    private bool _isSpeakerMuted;
    public bool IsSpeakerMuted
    {
        get => _isSpeakerMuted;
        private set { if (SetProperty(ref _isSpeakerMuted, value)) _audio.SpeakerMuted = value; }
    }

    private bool _isScreenSharing;
    public bool IsScreenSharing
    {
        get => _isScreenSharing;
        private set => SetProperty(ref _isScreenSharing, value);
    }

    private bool _isScreenAnnotating;
    public bool IsScreenAnnotating
    {
        get => _isScreenAnnotating;
        private set => SetProperty(ref _isScreenAnnotating, value);
    }

    public bool IsScreenShareCameraPipEnabled => _engine.Settings.ScreenShareCameraPipEnabled;
    public string ScreenShareCameraPipCorner => _engine.Settings.ScreenShareCameraPipCorner;
    public string ScreenShareCameraPipSize => _engine.Settings.ScreenShareCameraPipSize;

    public event Action<CallAnnotateOpPayload>? RemoteAnnotateOpReceived;
    public event Action<CallAnnotateClearPayload>? RemoteAnnotateClearReceived;

    private ScreenShareTarget? _activeShareTarget;
    public ScreenShareTarget? ActiveShareTarget
    {
        get => _activeShareTarget;
        private set => SetProperty(ref _activeShareTarget, value);
    }

    private string _activeShareDisplayName = string.Empty;
    public string ActiveShareDisplayName
    {
        get => _activeShareDisplayName;
        private set => SetProperty(ref _activeShareDisplayName, value);
    }

    private bool _wasCameraEnabledBeforeShare;
    private long _captureSwitchVersion;
    private ScreenShareControlBarWindow? _shareControlBar;
    private ScreenSharePickerWindow? _sharePickerWindow;

    private bool _remoteCameraEnabled = true;
    public bool RemoteCameraEnabled
    {
        get => _remoteCameraEnabled;
        private set => SetProperty(ref _remoteCameraEnabled, value);
    }

    private bool _remoteMicMuted;
    public bool RemoteMicMuted
    {
        get => _remoteMicMuted;
        private set => SetProperty(ref _remoteMicMuted, value);
    }

    private bool _remoteScreenSharing;
    public bool RemoteScreenSharing
    {
        get => _remoteScreenSharing;
        private set => SetProperty(ref _remoteScreenSharing, value);
    }

    private bool _isSystemAudioEnabled;
    public bool IsSystemAudioEnabled
    {
        get => _isSystemAudioEnabled;
        private set => SetProperty(ref _isSystemAudioEnabled, value);
    }

    private bool _remoteSystemAudioEnabled;
    public bool RemoteSystemAudioEnabled
    {
        get => _remoteSystemAudioEnabled;
        private set => SetProperty(ref _remoteSystemAudioEnabled, value);
    }

    private bool _isRecording;
    public bool IsRecording
    {
        get => _isRecording;
        private set => SetProperty(ref _isRecording, value);
    }

    private double _localAudioLevel;
    public double LocalAudioLevel
    {
        get => _localAudioLevel;
        private set => SetProperty(ref _localAudioLevel, value);
    }

    private double _remoteAudioLevel;
    public double RemoteAudioLevel
    {
        get => _remoteAudioLevel;
        private set => SetProperty(ref _remoteAudioLevel, value);
    }

    private bool _speakingWhileMuted;
    public bool SpeakingWhileMuted
    {
        get => _speakingWhileMuted;
        private set => SetProperty(ref _speakingWhileMuted, value);
    }

    private string _durationText = "00:00";
    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }

    private string _telemetryHudText = string.Empty;
    public string TelemetryHudText
    {
        get => _telemetryHudText;
        private set => SetProperty(ref _telemetryHudText, value);
    }

    private string _statusText = string.Empty;
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private WriteableBitmap? _localVideoBitmap;
    public WriteableBitmap? LocalVideoBitmap
    {
        get => _localVideoBitmap;
        private set => SetProperty(ref _localVideoBitmap, value);
    }

    private WriteableBitmap? _remoteVideoBitmap;
    public WriteableBitmap? RemoteVideoBitmap
    {
        get => _remoteVideoBitmap;
        private set => SetProperty(ref _remoteVideoBitmap, value);
    }

    private WriteableBitmap? _settingsPreviewBitmap;
    public WriteableBitmap? SettingsPreviewBitmap
    {
        get => _settingsPreviewBitmap;
        private set => SetProperty(ref _settingsPreviewBitmap, value);
    }

    private double _settingsMicLevel;
    public double SettingsMicLevel
    {
        get => _settingsMicLevel;
        private set => SetProperty(ref _settingsMicLevel, value);
    }

    public bool HasLiveCallWithPeer(string peerId) =>
        State is CallState.OutgoingRinging or CallState.IncomingRinging or CallState.Connecting or CallState.Active &&
        string.Equals(_activePeerId, peerId, StringComparison.OrdinalIgnoreCase);

    public bool IsCallActiveWithPeer(string peerId) =>
        State is CallState.Connecting or CallState.Active or CallState.OutgoingRinging &&
        string.Equals(_activePeerId, peerId, StringComparison.OrdinalIgnoreCase);

    public CallStatsSnapshot LatestStats { get; } = new();

    private long _callConnectedTicks;
    private long _lastLocalUiRenderTicks;
    private long _lastRemoteUiRenderTicks;

    public event Action<string, CallInvitePayload>? IncomingCallArrived;
    public event Action<string, CallState>? CallStateChanged;
    public event Action<string>? CallToastNotice;
    public event Action<string, string?>? CallFeedbackRaised;

    private void RaiseFeedback(string message, string? folderPath = null)
    {
        CallToastNotice?.Invoke(message);
        CallFeedbackRaised?.Invoke(message, folderPath);
    }

    public CallManagerService(LanMessengerEngine engine)
    {
        _engine = engine;
        _dispatcher = WpfApp.Current.Dispatcher;

        Action<string, string> log = _engine.LogMediaDiagnostic;
        _capture = new VideoCaptureSource(log);
        _pipCameraCapture = new VideoCaptureSource(log);
        _pipCameraCapture.FrameCaptured += f =>
        {
            if (!_loggedFirstPipFrame)
            {
                _loggedFirstPipFrame = true;
                _engine.LogMediaDiagnostic("PIP", $"First PiP camera frame received: {f.Width}x{f.Height}, bytes={f.BgraData.Length}");
            }
            Volatile.Write(ref _latestPipCameraFrame, f);
        };
        _pipCameraCapture.CaptureError += err => _engine.LogMediaDiagnostic("PIP", $"PiP camera error: {err}");
        _videoEncoder = new VideoEncoderSession(log);
        _videoDecoder = new VideoDecoderSession(log);
        _audio = new AudioEnginePipeline(log);
        _recorder = new Mp4CallRecorder(log);

        _capture.FrameCaptured += OnLocalFrameCaptured;
        _capture.CaptureError += err => _engine.LogMediaDiagnostic("CAM", err);
        _capture.ShareTargetClosed += OnShareTargetClosed;
        _audio.AudioPacketEncoded += OnLocalAudioEncoded;
        _audio.LocalPcmCaptured += pcm => { if (_recorder.IsRecording) _recorder.PushLocalAudioPcm(pcm); };
        _audio.RemotePcmPlayed += pcm => { if (_recorder.IsRecording) _recorder.PushRemoteAudioPcm(pcm); };

        _engine.MediaTransport.FrameReceived += OnMediaFrameReceived;
        _engine.MediaTransport.KeyframeRequested += OnTransportKeyframeRequested;
        _engine.CallInviteReceived += OnEngineCallInvite;
        _engine.CallAccepted += OnEngineCallAccepted;
        _engine.CallRejected += OnEngineCallRejected;
        _engine.CallEnded += OnEngineCallEnded;
        _engine.CallMediaStateReceived += OnEngineMediaState;
        _engine.CallConfigUpdated += OnEngineConfigUpdated;
        _engine.CallKeyframeRequested += OnEngineKeyframeReq;
        _engine.CallAnnotateOpReceived += OnEngineAnnotateOp;
        _engine.CallAnnotateClearReceived += OnEngineAnnotateClear;

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _statsTimer.Tick += OnStatsTick;

        _ringTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _ringTimer.Tick += (_, _) =>
        {
            if (State is CallState.IncomingRinging or CallState.OutgoingRinging)
            {
                try { SystemSounds.Asterisk.Play(); } catch { }
            }
        };
    }

    public async Task StartCallAsync(string peerId, string displayName, string initials, bool videoEnabled)
    {
        if (State != CallState.Idle)
        {
            if (string.Equals(_activePeerId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            await HangupAsync("Replaced by new call");
        }

        StopSettingsPreview();

        var s = _engine.Settings;
        var (w, h) = ResolveResolution(s.VideoResolution);
        _videoWidth = w;
        _videoHeight = h;
        _videoFps = Math.Clamp(s.VideoFps, 10, 60);
        _currentBitrateKbps = Math.Clamp(s.VideoBitrateKbps, 300, 15000);
        _audioBitrateKbps = Math.Clamp(s.AudioBitrateKbps, 16, 256);
        _activeTransport = s.MediaTransport;
        _activeVideoCodec = s.PreferredVideoCodec;
        _activeAudioCodec = s.PreferredAudioCodec;

        _activeCallId = Guid.NewGuid().ToString("N");
        _activePeerId = peerId;
        _isInitiator = true;
        RemoteDisplayName = displayName;
        RemoteInitials = initials;
        IsCameraEnabled = videoEnabled;
        IsMicMuted = false;
        IsSpeakerMuted = false;
        IsScreenSharing = false;
        ActiveShareTarget = null;
        ActiveShareDisplayName = string.Empty;
        _wasCameraEnabledBeforeShare = false;
        IsSystemAudioEnabled = s.ShareSystemAudioDefault;
        RemoteCameraEnabled = videoEnabled;
        RemoteMicMuted = false;
        RemoteScreenSharing = false;
        RemoteSystemAudioEnabled = false;

        if (!videoEnabled)
        {
            Volatile.Write(ref _localUiSlot.Pending, null);
            LocalVideoBitmap = null;
            _capture.Stop();
        }

        SetState(CallState.OutgoingRinging, "正在撥號中...");
        _ringTimer.Start();

        if (videoEnabled)
            StartLocalCapturePreviewOnly();

        try
        {
            var caps = WindowsMediaProbe.ProbeNativeCodecs();
            var invite = new CallInvitePayload
            {
                CallId = _activeCallId,
                VideoEnabled = videoEnabled,
                AudioEnabled = true,
                Transport = _activeTransport.ToString(),
                VideoCodec = _activeVideoCodec.ToString(),
                AudioCodec = _activeAudioCodec.ToString(),
                VideoBitrateKbps = _currentBitrateKbps,
                AudioBitrateKbps = _audioBitrateKbps,
                Width = _videoWidth,
                Height = _videoHeight,
                Fps = _videoFps,
                SupportedVideoCodecs = caps.Where(c => c.IsVideo && c.CanEncode).Select(c => c.CodecName).ToList(),
                SupportedAudioCodecs = caps.Where(c => !c.IsVideo && c.CanEncode).Select(c => c.CodecName).ToList()
            };

            await _engine.SendCallInviteAsync(peerId, invite);
        }
        catch (Exception ex)
        {
            _engine.LogMediaDiagnostic("CALL", $"Invite failed: {ex.Message}");
            await HangupAsync($"撥號失敗: {ex.Message}");
        }
    }

    public async Task AcceptIncomingCallAsync(bool withVideo)
    {
        if (State != CallState.IncomingRinging || _pendingInvite is null || _activePeerId is null)
            return;

        _ringTimer.Stop();
        StopSettingsPreview();

        var invite = _pendingInvite;
        _pendingInvite = null;
        _isInitiator = false;
        bool enableVideo = withVideo && invite.VideoEnabled;
        IsCameraEnabled = enableVideo;
        IsMicMuted = false;
        IsSpeakerMuted = false;
        IsScreenSharing = false;
        ActiveShareTarget = null;
        ActiveShareDisplayName = string.Empty;
        _wasCameraEnabledBeforeShare = false;
        IsSystemAudioEnabled = _engine.Settings.ShareSystemAudioDefault;
        RemoteCameraEnabled = invite.VideoEnabled;
        RemoteSystemAudioEnabled = false;

        if (!enableVideo)
        {
            Volatile.Write(ref _localUiSlot.Pending, null);
            LocalVideoBitmap = null;
            _capture.Stop();
        }

        Enum.TryParse<MediaTransportProtocol>(invite.Transport, true, out _activeTransport);
        Enum.TryParse<VideoCodecType>(invite.VideoCodec, true, out _activeVideoCodec);
        Enum.TryParse<AudioCodecType>(invite.AudioCodec, true, out _activeAudioCodec);
        _remoteVideoCodec = _activeVideoCodec;
        _videoWidth = invite.Width > 0 ? invite.Width : 1280;
        _videoHeight = invite.Height > 0 ? invite.Height : 720;
        _videoFps = invite.Fps > 0 ? invite.Fps : 30;
        _currentBitrateKbps = invite.VideoBitrateKbps > 0 ? invite.VideoBitrateKbps : _engine.Settings.VideoBitrateKbps;
        _audioBitrateKbps = invite.AudioBitrateKbps > 0 ? invite.AudioBitrateKbps : _engine.Settings.AudioBitrateKbps;

        SetState(CallState.Connecting, "正在建立加密影音通道...");

        try
        {
            _engine.LogMediaDiagnostic("CALL", $"Accepting call {invite.CallId} from {_activePeerId}: withVideo={enableVideo} (req={withVideo}, inviteVideo={invite.VideoEnabled}), transport={_activeTransport}, vCodec={_activeVideoCodec}, aCodec={_activeAudioCodec}, {_videoWidth}x{_videoHeight}@{_videoFps}, peerMediaUdp={invite.MediaUdpPort}, peerMediaTcp={invite.MediaTcpPort}");

            await Task.Run(() => StartMediaPipelines(_activePeerId, invite.CallId, invite.MediaUdpPort, invite.MediaTcpPort, connectTcpOutbound: false));

            var accept = new CallAcceptPayload
            {
                CallId = invite.CallId,
                VideoEnabled = enableVideo,
                AudioEnabled = true,
                Transport = _activeTransport.ToString(),
                VideoCodec = _activeVideoCodec.ToString(),
                AudioCodec = _activeAudioCodec.ToString(),
                VideoBitrateKbps = _currentBitrateKbps,
                AudioBitrateKbps = _audioBitrateKbps,
                Width = _videoWidth,
                Height = _videoHeight,
                Fps = _videoFps
            };
            await _engine.SendCallAcceptAsync(_activePeerId, accept);

            _callConnectedTicks = Environment.TickCount64;
            SetState(CallState.Active, "通話中");
            _engine.LogMediaDiagnostic("CALL", $"Call {invite.CallId} active (callee).");
        }
        catch (Exception ex)
        {
            _engine.FileLogger.WriteException("AcceptIncomingCallAsync", ex);
            _engine.LogMediaDiagnostic("CALL", $"Accept failed: {ex.Message}");
            await HangupAsync($"接聽失敗: {ex.Message}");
        }
    }

    public async Task RejectIncomingCallAsync()
    {
        if (State != CallState.IncomingRinging || _pendingInvite is null || _activePeerId is null)
            return;

        string peerId = _activePeerId;
        string callId = _pendingInvite.CallId;
        _pendingInvite = null;
        _ringTimer.Stop();
        ResetCallState("已拒接來電");
        await _engine.SendCallRejectAsync(peerId, new CallRejectPayload { CallId = callId, Reason = "Busy / Declined" });
    }

    public async Task HangupAsync(string reason = "已結束通話")
    {
        _ringTimer.Stop();
        string? peerId = _activePeerId;
        string? callId = _activeCallId;

        if (peerId is not null && callId is not null && State != CallState.Idle && State != CallState.Ended)
            _ = _engine.SendCallHangupAsync(peerId, new CallHangupPayload { CallId = callId, Reason = reason });

        _engine.LogMediaDiagnostic("CALL", $"Local hangup: callId={callId}, reason={reason}");
        StopActiveMediaPipelines();
        ResetCallState(reason);
        await Task.CompletedTask;
    }

    public void ToggleMicMute()
    {
        IsMicMuted = !IsMicMuted;
        BroadcastMediaState();
    }

    public void ToggleSystemAudio()
    {
        IsSystemAudioEnabled = !IsSystemAudioEnabled;
        _audio.SystemAudioVolume = (float)_engine.Settings.SystemAudioVolume;
        _audio.SetSystemAudioEnabled(IsSystemAudioEnabled);
        _engine.LogMediaDiagnostic("AUDIO", $"System Audio share toggled: {(IsSystemAudioEnabled ? "ON" : "OFF")}");
        BroadcastMediaState();
    }

    public void SetSystemAudioVolume(double volume)
    {
        double clamped = Math.Clamp(volume, 0.0, 2.0);
        _audio.SystemAudioVolume = (float)clamped;
        _engine.Settings.SystemAudioVolume = clamped;
        _engine.SaveSettings();
    }

    public void ToggleSpeakerMute()
    {
        IsSpeakerMuted = !IsSpeakerMuted;
    }

    public void SetSpeakerVolume(double volume)
    {
        double clamped = Math.Clamp(volume, 0.0, 2.0);
        _audio.SpeakerVolume = (float)clamped;
        _engine.Settings.SpeakerVolume = clamped;
        _engine.SaveSettings();
    }

    public void ToggleCamera()
    {
        if (State is not (CallState.Active or CallState.OutgoingRinging)) return;

        if (IsScreenSharing)
        {
            StopScreenShare(restoreCamera: false);
            return;
        }

        IsCameraEnabled = !IsCameraEnabled;
        if (IsCameraEnabled)
        {
            long ver = Interlocked.Increment(ref _captureSwitchVersion);
            string camId = _engine.Settings.PreferredCameraId;
            int w = _videoWidth, h = _videoHeight, fps = _videoFps;
            _capture.MirrorHorizontal = _engine.Settings.MirrorLocalPreview;
            _ = Task.Run(() =>
            {
                if (ver != Volatile.Read(ref _captureSwitchVersion) || State is not (CallState.Active or CallState.OutgoingRinging)) return;
                _capture.Start(VideoSourceMode.Camera, camId, w, h, fps);
                _videoEncoder.RequestKeyframe();
            });
        }
        else
        {
            Interlocked.Increment(ref _captureSwitchVersion);
            Volatile.Write(ref _localUiSlot.Pending, null);
            _ = Task.Run(() => _capture.Stop());
            LocalVideoBitmap = null;
        }
        BroadcastMediaState();
    }

    public void OpenScreenSharePicker(Window? owner = null)
    {
        if (State != CallState.Active) return;

        _dispatcher.BeginInvoke(() =>
        {
            if (State != CallState.Active) return;

            if (_sharePickerWindow is not null)
            {
                try
                {
                    if (_sharePickerWindow.WindowState == WindowState.Minimized)
                        _sharePickerWindow.WindowState = WindowState.Normal;
                    _sharePickerWindow.Activate();
                    _sharePickerWindow.RefreshSources();
                    return;
                }
                catch
                {
                    _sharePickerWindow = null;
                }
            }

            var excluded = new HashSet<nint>();
            if (_shareControlBar is not null)
            {
                var h = new System.Windows.Interop.WindowInteropHelper(_shareControlBar).Handle;
                if (h != 0) excluded.Add(h);
            }

            var picker = new ScreenSharePickerWindow(this, excluded);
            if (owner is not null && owner.IsVisible)
                picker.Owner = owner;
            picker.Closed += (_, _) => _sharePickerWindow = null;
            _sharePickerWindow = picker;
            picker.Show();
            picker.Activate();
        });
    }

    public void StartScreenShare(ScreenShareTarget target)
    {
        if (State != CallState.Active) return;

        if (!IsScreenSharing)
        {
            _wasCameraEnabledBeforeShare = IsCameraEnabled;
            _wasSystemAudioEnabledBeforeShare = IsSystemAudioEnabled;
            if (_engine.Settings.ScreenShareAutoSystemAudio && !IsSystemAudioEnabled)
            {
                IsSystemAudioEnabled = true;
                _audio.SystemAudioEnabled = true;
            }
        }

        ActiveShareTarget = target;
        ActiveShareDisplayName = target.DisplayName;
        IsScreenSharing = true;
        IsCameraEnabled = true;
        _capture.MirrorHorizontal = false;

        long ver = Interlocked.Increment(ref _captureSwitchVersion);
        int w = _videoWidth, h = _videoHeight, fps = _videoFps;
        string camId = _engine.Settings.PreferredCameraId;
        _engine.LogMediaDiagnostic("SCREEN", $"Switching share target: {target.Kind} '{target.DisplayName}' (handle=0x{target.Handle:X})");

        _ = Task.Run(() =>
        {
            if (ver != Volatile.Read(ref _captureSwitchVersion) || State != CallState.Active || !IsScreenSharing)
                return;
            _capture.Start(VideoSourceMode.Screen, camId, w, h, fps, target);
            SyncPipCameraCaptureState();
            _videoEncoder.RequestKeyframe();
        });

        BroadcastMediaState();
        EnsureShareControlBarVisible();
    }

    public void StopScreenShare(bool restoreCamera = true)
    {
        if (!IsScreenSharing && ActiveShareTarget is null) return;

        bool shouldResumeCamera = restoreCamera && _wasCameraEnabledBeforeShare;
        bool shouldRestoreSysAudio = _wasSystemAudioEnabledBeforeShare;
        _wasCameraEnabledBeforeShare = false;
        ActiveShareTarget = null;
        ActiveShareDisplayName = string.Empty;
        IsScreenSharing = false;
        IsCameraEnabled = shouldResumeCamera;

        if (IsSystemAudioEnabled != shouldRestoreSysAudio)
        {
            IsSystemAudioEnabled = shouldRestoreSysAudio;
            _audio.SystemAudioEnabled = shouldRestoreSysAudio;
        }

        CloseScreenAnnotationOverlay();
        CloseShareControlBar();
        _capture.HighFrequencyKeepalive = false;
        Volatile.Write(ref _latestPipCameraFrame, null);
        _loggedFirstPipFrame = false;
        _loggedFirstPipComposite = false;
        _ = Task.Run(() => _pipCameraCapture.Stop());
        _engine.LogMediaDiagnostic("SCREEN", $"Screen share stopped (resumeCamera={shouldResumeCamera}).");

        long ver = Interlocked.Increment(ref _captureSwitchVersion);
        int w = _videoWidth, h = _videoHeight, fps = _videoFps;
        string camId = _engine.Settings.PreferredCameraId;
        bool mirror = _engine.Settings.MirrorLocalPreview;

        if (shouldResumeCamera && State == CallState.Active)
        {
            _capture.MirrorHorizontal = mirror;
            _ = Task.Run(() =>
            {
                if (ver != Volatile.Read(ref _captureSwitchVersion) || State != CallState.Active || IsScreenSharing)
                    return;
                _capture.Start(VideoSourceMode.Camera, camId, w, h, fps);
                _videoEncoder.RequestKeyframe();
            });
        }
        else
        {
            _ = Task.Run(() => _capture.Stop());
            LocalVideoBitmap = null;
        }

        BroadcastMediaState();
    }

    public void SetScreenShareCameraPip(bool enabled)
    {
        _engine.Settings.ScreenShareCameraPipEnabled = enabled;
        _engine.SaveSettings();
        _engine.LogMediaDiagnostic("PIP", $"PiP toggled: enabled={enabled}, corner={_engine.Settings.ScreenShareCameraPipCorner}, size={_engine.Settings.ScreenShareCameraPipSize}, inShare={IsScreenSharing}");
        OnPropertyChanged(nameof(IsScreenShareCameraPipEnabled));
        SyncPipCameraCaptureState();
        if (State == CallState.Active && IsScreenSharing)
            _videoEncoder.RequestKeyframe();
        BroadcastMediaState();
    }

    public void ToggleScreenShareCameraPip() => SetScreenShareCameraPip(!IsScreenShareCameraPipEnabled);

    public void SetScreenSharePipCorner(string corner)
    {
        _engine.Settings.ScreenShareCameraPipCorner = corner;
        _engine.SaveSettings();
        _engine.LogMediaDiagnostic("PIP", $"PiP corner changed: {corner}");
        OnPropertyChanged(nameof(ScreenShareCameraPipCorner));
        if (State == CallState.Active && IsScreenSharing && _engine.Settings.ScreenShareCameraPipEnabled)
            _videoEncoder.RequestKeyframe();
    }

    public void CycleScreenSharePipCorner()
    {
        string next = _engine.Settings.ScreenShareCameraPipCorner switch
        {
            "BottomRight" => "BottomLeft",
            "BottomLeft" => "TopLeft",
            "TopLeft" => "TopRight",
            _ => "BottomRight"
        };
        SetScreenSharePipCorner(next);
    }

    public void SetScreenSharePipSize(string size)
    {
        _engine.Settings.ScreenShareCameraPipSize = size;
        _engine.SaveSettings();
        _engine.LogMediaDiagnostic("PIP", $"PiP size changed: {size}");
        OnPropertyChanged(nameof(ScreenShareCameraPipSize));
        if (State == CallState.Active && IsScreenSharing && _engine.Settings.ScreenShareCameraPipEnabled)
            _videoEncoder.RequestKeyframe();
    }

    public void NotifyPipConfigChanged()
    {
        OnPropertyChanged(nameof(IsScreenShareCameraPipEnabled));
        OnPropertyChanged(nameof(ScreenShareCameraPipCorner));
        OnPropertyChanged(nameof(ScreenShareCameraPipSize));
        SyncPipCameraCaptureState();
    }

    private void SyncPipCameraCaptureState()
    {
        bool active = State == CallState.Active && IsScreenSharing && _engine.Settings.ScreenShareCameraPipEnabled;
        _capture.HighFrequencyKeepalive = active;
        if (active)
        {
            _loggedFirstPipFrame = false;
            _loggedFirstPipComposite = false;
            _pipCameraCapture.MirrorHorizontal = _engine.Settings.MirrorLocalPreview;
            _pipCameraCapture.Start(VideoSourceMode.Camera, _engine.Settings.PreferredCameraId, 320, 180, 15);
        }
        else
        {
            Volatile.Write(ref _latestPipCameraFrame, null);
            _loggedFirstPipFrame = false;
            _loggedFirstPipComposite = false;
            _ = Task.Run(() => _pipCameraCapture.Stop());
        }
    }

    public void ToggleScreenAnnotate()
    {
        if (State != CallState.Active || !IsScreenSharing) return;
        if (IsScreenAnnotating)
            CloseScreenAnnotationOverlay();
        else
            OpenScreenAnnotationOverlay();
        BroadcastMediaState();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out NativeRect lpRect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    private DispatcherTimer? _annotateTrackTimer;

    private static Rect ConvertPhysicalPixelsToWpfDip(double left, double top, double width, double height)
    {
        var mainWin = WpfApp.Current?.MainWindow;
        var source = mainWin is not null ? PresentationSource.FromVisual(mainWin) : null;
        if (source?.CompositionTarget is { } ct)
        {
            var m = ct.TransformFromDevice;
            var p0 = m.Transform(new System.Windows.Point(left, top));
            var p1 = m.Transform(new System.Windows.Point(left + width, top + height));
            return new Rect(p0.X, p0.Y, Math.Max(100, p1.X - p0.X), Math.Max(100, p1.Y - p0.Y));
        }
        return new Rect(left, top, Math.Max(100, width), Math.Max(100, height));
    }

    private Rect ComputeShareTargetDipBounds(ScreenShareTarget? target)
    {
        if (target is { Kind: ScreenShareTargetKind.Monitor })
            return ConvertPhysicalPixelsToWpfDip(target.Left, target.Top, target.Width, target.Height);
        if (target is { Kind: ScreenShareTargetKind.Window } && target.Handle != 0 && GetWindowRect(target.Handle, out var r))
            return ConvertPhysicalPixelsToWpfDip(r.Left, r.Top, Math.Max(100, r.Right - r.Left), Math.Max(100, r.Bottom - r.Top));
        return SystemParameters.WorkArea;
    }

    private void OpenScreenAnnotationOverlay()
    {
        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_annotationOverlay is not null || _activeCallId is null) return;
            var bounds = ComputeShareTargetDipBounds(ActiveShareTarget);

            _annotationOverlay = new Views.ScreenAnnotationOverlayWindow(
                _activeCallId, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                EmitAnnotateOp,
                EmitAnnotateClear,
                () => CloseScreenAnnotationOverlay());
            _annotationOverlay.Show();
            IsScreenAnnotating = true;

            if (ActiveShareTarget is { Kind: ScreenShareTargetKind.Window })
            {
                _annotateTrackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _annotateTrackTimer.Tick += (_, _) =>
                {
                    if (_annotationOverlay is null || ActiveShareTarget is not { Kind: ScreenShareTargetKind.Window } wt) return;
                    var b = ComputeShareTargetDipBounds(wt);
                    _annotationOverlay.UpdateBounds(b.Left, b.Top, b.Width, b.Height);
                };
                _annotateTrackTimer.Start();
            }
        });
    }

    public void CloseScreenAnnotationOverlay()
    {
        IsScreenAnnotating = false;
        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
        {
            _annotateTrackTimer?.Stop();
            _annotateTrackTimer = null;
            try { _annotationOverlay?.Close(); } catch { }
            _annotationOverlay = null;
        });
    }

    public void EmitAnnotateOp(CallAnnotateOpPayload op)
    {
        if (_activePeerId is null || _activeCallId is null) return;
        op.CallId = _activeCallId;
        op.AuthorDeviceId = _engine.Settings.DeviceId;
        _engine.SendCallAnnotateOp(_activePeerId, op);
    }

    public void EmitAnnotateClear()
    {
        if (_activePeerId is null || _activeCallId is null) return;
        _annotationOverlay?.ClearAllLocal();
        _engine.SendCallAnnotateClear(_activePeerId, _activeCallId);
    }

    private void OnEngineAnnotateOp(string peerId, CallAnnotateOpPayload op)
    {
        if (!string.Equals(peerId, _activePeerId, StringComparison.OrdinalIgnoreCase)) return;
        if (!string.Equals(op.CallId, _activeCallId, StringComparison.Ordinal)) return;
        _annotationOverlay?.ApplyRemoteOp(op);
        RemoteAnnotateOpReceived?.Invoke(op);
    }

    private void OnEngineAnnotateClear(string peerId, CallAnnotateClearPayload clr)
    {
        if (!string.Equals(peerId, _activePeerId, StringComparison.OrdinalIgnoreCase)) return;
        if (!string.Equals(clr.CallId, _activeCallId, StringComparison.Ordinal)) return;
        _annotationOverlay?.ClearAllLocal();
        RemoteAnnotateClearReceived?.Invoke(clr);
    }

    public void ToggleScreenShare()
    {
        if (State != CallState.Active) return;
        if (IsScreenSharing)
        {
            StopScreenShare();
            return;
        }

        var primary = ScreenShareEnumerator.EnumerateMonitors().FirstOrDefault();
        if (primary is not null)
        {
            StartScreenShare(primary);
        }
        else
        {
            StartScreenShare(new ScreenShareTarget(
                ScreenShareTargetKind.Monitor, 0, "mon:primary", "主螢幕", string.Empty, 1920, 1080, IsPrimary: true));
        }
    }

    private void OnShareTargetClosed()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!IsScreenSharing) return;
            StopScreenShare();
            RaiseFeedback(LocalizationService.Instance["Call.ShareTargetClosedNotice"]);
        });
    }

    private void EnsureShareControlBarVisible()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!IsScreenSharing || State != CallState.Active)
            {
                CloseShareControlBar();
                return;
            }

            if (_shareControlBar is null)
            {
                _shareControlBar = new ScreenShareControlBarWindow(this);
                _shareControlBar.Closed += (_, _) => _shareControlBar = null;
                _shareControlBar.Show();
            }
            else if (!_shareControlBar.IsVisible)
            {
                _shareControlBar.Show();
            }
        });
    }

    public bool LastDisposeTimedOut { get; private set; }

    private void CloseShareControlBar()
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            return;

        void CloseNow()
        {
            try { _shareControlBar?.Close(); } catch { }
            _shareControlBar = null;
        }

        if (_dispatcher.CheckAccess()) CloseNow();
        else _dispatcher.BeginInvoke(CloseNow);
    }

    private void CloseSharePicker()
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            return;

        void CloseNow()
        {
            try { _sharePickerWindow?.Close(); } catch { }
            _sharePickerWindow = null;
        }

        if (_dispatcher.CheckAccess()) CloseNow();
        else _dispatcher.BeginInvoke(CloseNow);
    }

    public void ToggleLocalMirror()
    {
        _engine.Settings.MirrorLocalPreview = !_engine.Settings.MirrorLocalPreview;
        _engine.SaveSettings();
        if (!IsScreenSharing)
            _capture.MirrorHorizontal = _engine.Settings.MirrorLocalPreview;
    }

    public void CycleCameraRotation()
    {
        _capture.RotationDegrees = (_capture.RotationDegrees + 90) % 360;
    }

    public void ToggleLowLightBoost()
    {
        _capture.BrightnessBoost = _capture.BrightnessBoost > 0.05 ? 0.0 : 0.18;
    }

    public void SwitchCameraDevice(string cameraId)
    {
        _engine.Settings.PreferredCameraId = cameraId;
        _engine.SaveSettings();
        if (_capture.IsRunning && !IsScreenSharing)
        {
            _capture.Start(VideoSourceMode.Camera, cameraId, _videoWidth, _videoHeight, _videoFps);
            _videoEncoder.RequestKeyframe();
        }
    }

    public void SwitchAudioDevices(string micId, string speakerId)
    {
        _engine.Settings.PreferredMicId = micId;
        _engine.Settings.PreferredSpeakerId = speakerId;
        _engine.SaveSettings();
        if (State == CallState.Active)
        {
            _audio.Start(micId, speakerId, _activeAudioCodec, _audioBitrateKbps, _engine.Settings.EnableAudioAec, systemAudioEnabled: IsSystemAudioEnabled);
            _audio.MicMuted = IsMicMuted;
            _audio.SpeakerMuted = IsSpeakerMuted;
            _audio.SpeakerVolume = (float)_engine.Settings.SpeakerVolume;
            _audio.SystemAudioVolume = (float)_engine.Settings.SystemAudioVolume;
        }
    }

    public void SetPushToTalkHeld(bool held)
    {
        _audio.PushToTalkMode = _engine.Settings.PushToTalkEnabled;
        _audio.PushToTalkHeld = held;
    }

    public void ApplyLiveMediaConfig(
        MediaTransportProtocol transport,
        VideoCodecType videoCodec,
        AudioCodecType audioCodec,
        int bitrateKbps,
        VideoResolutionPreset res,
        int fps)
    {
        if (State != CallState.Active || _activeCallId is null || _activePeerId is null) return;

        var (w, h) = ResolveResolution(res);
        bool restartVideo = _videoWidth != w || _videoHeight != h || _videoFps != fps || _activeVideoCodec != videoCodec;
        bool restartAudio = _activeAudioCodec != audioCodec;

        _activeTransport = transport;
        _activeVideoCodec = videoCodec;
        _activeAudioCodec = audioCodec;
        _currentBitrateKbps = Math.Clamp(bitrateKbps, 300, 15000);
        _videoWidth = w;
        _videoHeight = h;
        _videoFps = Math.Clamp(fps, 10, 60);

        _engine.Settings.MediaTransport = transport;
        _engine.Settings.PreferredVideoCodec = videoCodec;
        _engine.Settings.PreferredAudioCodec = audioCodec;
        _engine.Settings.VideoBitrateKbps = _currentBitrateKbps;
        _engine.Settings.VideoResolution = res;
        _engine.Settings.VideoFps = _videoFps;
        _engine.SaveSettings();

        _engine.MediaTransport.UpdateCallProtocol(_activeCallId, transport, connectTcpOutbound: _isInitiator);

        if (restartVideo)
        {
            _ = Task.Run(() =>
            {
                lock (_encodeLock)
                {
                    _videoEncoder.Initialize(_activeVideoCodec, _videoWidth, _videoHeight, _videoFps, _currentBitrateKbps, _engine.Settings.EnableHardwareAccel);
                    _activeVideoCodec = _videoEncoder.ActualCodec;
                }
            });
            if (IsCameraEnabled)
                _capture.Start(
                    IsScreenSharing ? VideoSourceMode.Screen : VideoSourceMode.Camera,
                    _engine.Settings.PreferredCameraId,
                    _videoWidth,
                    _videoHeight,
                    _videoFps,
                    IsScreenSharing ? ActiveShareTarget : null);
        }
        else
        {
            _videoEncoder.UpdateBitrate(_currentBitrateKbps);
        }

        if (restartAudio)
        {
            _audio.Start(_engine.Settings.PreferredMicId, _engine.Settings.PreferredSpeakerId, _activeAudioCodec, _audioBitrateKbps, _engine.Settings.EnableAudioAec, systemAudioEnabled: IsSystemAudioEnabled);
            _audio.MicMuted = IsMicMuted;
            _audio.SpeakerMuted = IsSpeakerMuted;
            _audio.SpeakerVolume = (float)_engine.Settings.SpeakerVolume;
            _audio.SystemAudioVolume = (float)_engine.Settings.SystemAudioVolume;
            _activeAudioCodec = _audio.ActualCodec;
        }

        _engine.SendCallConfigUpdate(_activePeerId, new CallConfigUpdatePayload
        {
            CallId = _activeCallId,
            Transport = _activeTransport.ToString(),
            VideoCodec = _activeVideoCodec.ToString(),
            AudioCodec = _activeAudioCodec.ToString(),
            VideoBitrateKbps = _currentBitrateKbps,
            Width = _videoWidth,
            Height = _videoHeight,
            Fps = _videoFps
        });
    }

    public string? CaptureRemoteSnapshot()
    {
        if (_latestRemoteBgra is null || _latestRemoteW <= 0 || _latestRemoteH <= 0)
        {
            RaiseFeedback(LocalizationService.Instance["Call.SnapNoFrame"]);
            return null;
        }

        try
        {
            string dir = Path.Combine(_engine.Settings.DefaultSaveDirectory, "CallSnapshots");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"CallSnap_{DateTime.Now:yyyyMMdd_HHmmss}.png");

            var bmp = BitmapSource.Create(
                _latestRemoteW, _latestRemoteH, 96, 96,
                PixelFormats.Bgra32, null, _latestRemoteBgra, _latestRemoteW * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(file);
            encoder.Save(fs);
            RaiseFeedback(string.Format(LocalizationService.Instance["Call.SnapSavedFormat"], Path.GetFileName(file)), dir);
            return file;
        }
        catch (Exception ex)
        {
            RaiseFeedback(string.Format(LocalizationService.Instance["Call.SnapFailedFormat"], ex.Message));
            return null;
        }
    }

    public void ToggleRecording()
    {
        if (State != CallState.Active) return;
        if (IsRecording)
        {
            string? path = _recorder.Stop();
            IsRecording = false;
            if (!string.IsNullOrWhiteSpace(path))
                RaiseFeedback(string.Format(LocalizationService.Instance["Call.RecSavedFormat"], Path.GetFileName(path)), Path.GetDirectoryName(path));
        }
        else
        {
            string dir = Path.Combine(_engine.Settings.DefaultSaveDirectory, "CallRecordings");
            string file = Path.Combine(dir, $"Call_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
            int w = _latestRemoteW > 0 ? _latestRemoteW : _videoWidth;
            int h = _latestRemoteH > 0 ? _latestRemoteH : _videoHeight;
            if (_recorder.Start(file, w, h, _videoFps, _engine.Settings.EnableHardwareAccel))
            {
                IsRecording = true;
                RaiseFeedback(LocalizationService.Instance["Call.RecStarted"], dir);
            }
            else
            {
                RaiseFeedback(LocalizationService.Instance["Call.RecFailed"]);
            }
        }
    }

    // Settings Preview Test Methods
    public void StartSettingsPreview(string cameraId, string micId)
    {
        if (State != CallState.Idle) return;
        _isPreviewingSettings = true;
        _capture.MirrorHorizontal = _engine.Settings.MirrorLocalPreview;
        _capture.Start(VideoSourceMode.Camera, cameraId, 640, 360, 24);
        _audio.StartMicTestOnly(micId);
        _statsTimer.Start();
    }

    public void StopSettingsPreview()
    {
        if (!_isPreviewingSettings) return;
        _isPreviewingSettings = false;
        if (State is CallState.Idle or CallState.IncomingRinging)
        {
            _capture.Stop();
            _audio.Stop();
            _statsTimer.Stop();
            SettingsPreviewBitmap = null;
            SettingsMicLevel = 0;
        }
    }

    private void StartLocalCapturePreviewOnly()
    {
        _capture.MirrorHorizontal = _engine.Settings.MirrorLocalPreview;
        _capture.Start(VideoSourceMode.Camera, _engine.Settings.PreferredCameraId, _videoWidth, _videoHeight, _videoFps);
        _statsTimer.Start();
    }

    private void StartMediaPipelines(string peerId, string callId, int remoteMediaUdpPort, int remoteMediaTcpPort, bool connectTcpOutbound)
    {
        _loggedFirstLocalFrame = false;
        _loggedFirstEncodedVideo = false;
        _loggedFirstRemoteFrame = false;
        _hasSeenRemoteKeyframe = false;
        _consecutiveDecodeMisses = 0;
        _lastKeyframeReqSentTicks = 0;
        _lastStatLogTicks = 0;
        Interlocked.Exchange(ref _localCapturedCount, 0);
        Interlocked.Exchange(ref _localEncodedCount, 0);
        Interlocked.Exchange(ref _remoteDecodedFrameCount, 0);
        Interlocked.Exchange(ref _uiLocalRenderCount, 0);
        Interlocked.Exchange(ref _uiRemoteRenderCount, 0);

        var session = _engine.GetActivePeerSession(peerId);
        var peer = _engine.GetPeers().FirstOrDefault(p => string.Equals(p.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
        IPAddress remoteIp = IPAddress.TryParse(session?.RemoteIpAddress ?? peer?.IpAddress, out var parsed)
            ? parsed
            : IPAddress.Loopback;

        int udpPort = remoteMediaUdpPort > 0 ? remoteMediaUdpPort : (session?.RemoteMediaUdpPort ?? 45681);
        int tcpPort = remoteMediaTcpPort > 0 ? remoteMediaTcpPort : (session?.RemoteMediaTcpPort ?? 45682);

        // Initialize encoder & decoder BEFORE RegisterCall so incoming frames arriving during Connecting never hit an uninitialized decoder
        lock (_encodeLock)
        {
            _videoEncoder.Initialize(_activeVideoCodec, _videoWidth, _videoHeight, _videoFps, _currentBitrateKbps, _engine.Settings.EnableHardwareAccel);
            _activeVideoCodec = _videoEncoder.ActualCodec;
        }

        lock (_decodeLock)
        {
            _videoDecoder.Initialize(_remoteVideoCodec, _videoWidth, _videoHeight, _engine.Settings.EnableHardwareAccel);
        }

        _engine.LogMediaDiagnostic("MEDIA", $"RegisterCall id={callId}, remote={remoteIp}, udp={udpPort}, tcp={tcpPort}, proto={_activeTransport}, encrypted={session?.IsEncrypted ?? false}");

        _engine.MediaTransport.RegisterCall(
            callId,
            remoteIp,
            udpPort,
            tcpPort,
            _activeTransport,
            session?.CreateMediaCrypto(),
            connectTcpOutbound);

        _audio.PushToTalkMode = _engine.Settings.PushToTalkEnabled;
        _audio.SpeakerVolume = (float)_engine.Settings.SpeakerVolume;
        _audio.SystemAudioVolume = (float)_engine.Settings.SystemAudioVolume;
        _audio.Start(_engine.Settings.PreferredMicId, _engine.Settings.PreferredSpeakerId, _activeAudioCodec, _audioBitrateKbps, _engine.Settings.EnableAudioAec, systemAudioEnabled: IsSystemAudioEnabled);
        _audio.MicMuted = IsMicMuted;
        _audio.SpeakerMuted = IsSpeakerMuted;
        _activeAudioCodec = _audio.ActualCodec;

        if (IsCameraEnabled)
        {
            _capture.MirrorHorizontal = !IsScreenSharing && _engine.Settings.MirrorLocalPreview;
            bool alreadyStreamingSameCam = _capture.IsRunning &&
                                           !_isPreviewingSettings &&
                                           !IsScreenSharing &&
                                           _capture.SourceMode == VideoSourceMode.Camera &&
                                           string.Equals(_capture.CameraId, _engine.Settings.PreferredCameraId, StringComparison.Ordinal) &&
                                           _capture.TargetWidth == _videoWidth &&
                                           _capture.TargetHeight == _videoHeight &&
                                           _capture.TargetFps == _videoFps;
            if (!alreadyStreamingSameCam)
                _capture.Start(
                    IsScreenSharing ? VideoSourceMode.Screen : VideoSourceMode.Camera,
                    _engine.Settings.PreferredCameraId,
                    _videoWidth,
                    _videoHeight,
                    _videoFps,
                    IsScreenSharing ? ActiveShareTarget : null);
            else
                _videoEncoder.RequestKeyframe();
        }
        else if (_capture.IsRunning)
        {
            _capture.Stop();
            Volatile.Write(ref _localUiSlot.Pending, null);
            LocalVideoBitmap = null;
        }

        _dispatcher.BeginInvoke(() => _statsTimer.Start());

        // Schedule safety IDR keyframes (both local force & remote request if no keyframe received yet)
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150).ConfigureAwait(false);
                if (State is CallState.Active or CallState.Connecting) _videoEncoder.RequestKeyframe();
                await Task.Delay(350).ConfigureAwait(false);
                if (State == CallState.Active)
                {
                    _videoEncoder.RequestKeyframe();
                    if (!_hasSeenRemoteKeyframe) _engine.SendCallKeyframeReq(peerId, callId);
                }
                await Task.Delay(700).ConfigureAwait(false);
                if (State == CallState.Active)
                {
                    _videoEncoder.RequestKeyframe();
                    if (!_hasSeenRemoteKeyframe) _engine.SendCallKeyframeReq(peerId, callId);
                }
            }
            catch { }
        });
    }

    private void StopActiveMediaPipelines()
    {
        _statsTimer.Stop();
        // Unregister media transport FIRST so incoming RX frames stop hitting _decodeLock during teardown
        string? callId = _activeCallId;
        if (callId is not null)
            _engine.MediaTransport.UnregisterCall(callId);

        if (_recorder.IsRecording)
        {
            _recorder.Stop();
            IsRecording = false;
        }
        _capture.Stop();
        _audio.Stop();
        if (Monitor.TryEnter(_encodeLock, 400))
        {
            try { _videoEncoder.Dispose(); }
            finally { Monitor.Exit(_encodeLock); }
        }
        if (Monitor.TryEnter(_decodeLock, 400))
        {
            try { _videoDecoder.Dispose(); }
            finally { Monitor.Exit(_decodeLock); }
        }
    }

    private void ResetCallState(string statusText)
    {
        Interlocked.Increment(ref _captureSwitchVersion);
        _activeCallId = null;
        _pendingInvite = null;
        _latestRemoteBgra = null;
        IsScreenSharing = false;
        ActiveShareTarget = null;
        ActiveShareDisplayName = string.Empty;
        _wasCameraEnabledBeforeShare = false;
        CloseShareControlBar();
        CloseSharePicker();
        Volatile.Write(ref _localUiSlot.Pending, null);
        Volatile.Write(ref _remoteUiSlot.Pending, null);
        LocalVideoBitmap = null;
        RemoteVideoBitmap = null;
        DurationText = "00:00";
        TelemetryHudText = string.Empty;
        SetState(CallState.Ended, statusText);
        SetState(CallState.Idle, statusText);
        _activePeerId = null;
    }

    private void SetState(CallState newState, string status)
    {
        State = newState;
        StatusText = status;
        OnPropertyChanged(nameof(State));
        string peer = _activePeerId ?? string.Empty;
        _dispatcher.BeginInvoke(() => CallStateChanged?.Invoke(peer, newState));
    }

    private void BroadcastMediaState()
    {
        if (_activePeerId is null || _activeCallId is null) return;
        _engine.SendCallMediaState(_activePeerId, new CallMediaStatePayload
        {
            CallId = _activeCallId,
            MicMuted = IsMicMuted,
            CameraEnabled = IsCameraEnabled,
            ScreenSharing = IsScreenSharing,
            SystemAudioEnabled = IsSystemAudioEnabled,
            CameraPipOverlayEnabled = IsScreenSharing && _engine.Settings.ScreenShareCameraPipEnabled,
            ScreenAnnotateEnabled = IsScreenAnnotating
        });
    }

    private void OnLocalFrameCaptured(RawVideoFrame frame)
    {
        try
        {
            if (!_loggedFirstLocalFrame && !_isPreviewingSettings)
            {
                _loggedFirstLocalFrame = true;
                _engine.LogMediaDiagnostic("CAM", $"First local frame captured during call: {frame.Width}x{frame.Height}, bytes={frame.BgraData.Length}");
            }

            if (_isPreviewingSettings)
            {
                long nowP = Environment.TickCount64;
                if (nowP - _lastLocalUiRenderTicks >= 33)
                {
                    _lastLocalUiRenderTicks = nowP;
                    UpdateBitmapOnUi(_previewUiSlot, frame.Width, frame.Height, frame.BgraData, () => SettingsPreviewBitmap, b => SettingsPreviewBitmap = b, null);
                }
                return;
            }

            if (!IsCameraEnabled && !IsScreenSharing)
                return;

            // Composite sender-side camera PiP bubble onto a COPY so we never mutate WGC/GDI cached buffers!
            if (IsScreenSharing && _engine.Settings.ScreenShareCameraPipEnabled)
            {
                var pip = Volatile.Read(ref _latestPipCameraFrame);
                if (pip is not null)
                {
                    int slot = _pipBufIdx & 1;
                    _pipBufIdx++;
                    var buf = _pipCompositeBuffers[slot];
                    if (buf is null || buf.Length != frame.BgraData.Length)
                    {
                        buf = new byte[frame.BgraData.Length];
                        _pipCompositeBuffers[slot] = buf;
                    }
                    Buffer.BlockCopy(frame.BgraData, 0, buf, 0, frame.BgraData.Length);

                    var composited = new RawVideoFrame
                    {
                        Width = frame.Width,
                        Height = frame.Height,
                        BgraData = buf,
                        TimestampMs = frame.TimestampMs
                    };

                    // Mirror already applied by _pipCameraCapture.MirrorHorizontal -> pass false to avoid double-mirror!
                    CameraPipCompositor.Composite(
                        composited,
                        pip,
                        _engine.Settings.ScreenShareCameraPipCorner,
                        _engine.Settings.ScreenShareCameraPipSize,
                        mirrorCamera: false);

                    frame = composited;
                    if (!_loggedFirstPipComposite)
                    {
                        _loggedFirstPipComposite = true;
                        _engine.LogMediaDiagnostic("PIP", $"Composited PiP bubble ({pip.Width}x{pip.Height}) onto {frame.Width}x{frame.Height} at {_engine.Settings.ScreenShareCameraPipCorner}/{_engine.Settings.ScreenShareCameraPipSize}");
                    }
                }
            }

            long capNum = Interlocked.Increment(ref _localCapturedCount);
            if (capNum <= 3 || capNum % 30 == 0)
                _engine.LogMediaDiagnostic("CAM", $"Captured frame #{capNum}: {frame.Width}x{frame.Height}, bytes={frame.BgraData.Length}");

            // Coalesced UI preview (~25 fps)
            long now = Environment.TickCount64;
            if (now - _lastLocalUiRenderTicks >= 38)
            {
                _lastLocalUiRenderTicks = now;
                UpdateBitmapOnUi(_localUiSlot, frame.Width, frame.Height, frame.BgraData, () => LocalVideoBitmap, b => LocalVideoBitmap = b, () =>
                {
                    long uiNum = Interlocked.Increment(ref _uiLocalRenderCount);
                    if (uiNum <= 3 || uiNum % 30 == 0)
                        _engine.LogMediaDiagnostic("UI", $"Rendered LOCAL frame #{uiNum}: {frame.Width}x{frame.Height}");
                });
            }

            if (State != CallState.Active || _activeCallId is null)
                return;

            List<EncodedVideoPacket> packets;
            long encStart = Environment.TickCount64;
            lock (_encodeLock)
            {
                packets = _videoEncoder.EncodeFrame(frame.BgraData);
            }
            long encMs = Environment.TickCount64 - encStart;

            if (packets.Count == 0 && (capNum <= 6 || capNum % 30 == 0))
                _engine.LogMediaDiagnostic("VENC", $"Encode frame #{capNum} produced 0 pkts (warmup/backpressure, dt={encMs}ms)");

            foreach (var pkt in packets)
            {
                long encNum = Interlocked.Increment(ref _localEncodedCount);
                if (!_loggedFirstEncodedVideo)
                {
                    _loggedFirstEncodedVideo = true;
                    _engine.LogMediaDiagnostic("VENC", $"First encoded packet emitted: codec={pkt.Codec}, key={pkt.IsKeyframe}, len={pkt.Data.Length}, dt={encMs}ms");
                }
                else if (encNum <= 5 || pkt.IsKeyframe || encNum % 30 == 0)
                {
                    _engine.LogMediaDiagnostic("VENC", $"Encoded VIDEO #{encNum}: codec={pkt.Codec}, key={pkt.IsKeyframe}, len={pkt.Data.Length}, dt={encMs}ms");
                }
                _ = _engine.MediaTransport.SendMediaFrameAsync(
                    _activeCallId,
                    MediaStreamKind.Video,
                    (byte)pkt.Codec,
                    pkt.IsKeyframe,
                    (uint)(frame.TimestampMs & 0xFFFFFFFF),
                    pkt.Data);
            }
        }
        catch (Exception ex)
        {
            _engine.FileLogger.WriteException("OnLocalFrameCaptured", ex);
        }
    }

    private void OnLocalAudioEncoded(EncodedAudioPacket pkt)
    {
        if (State != CallState.Active || _activeCallId is null) return;
        _ = _engine.MediaTransport.SendMediaFrameAsync(
            _activeCallId,
            MediaStreamKind.Audio,
            (byte)pkt.Codec,
            isKeyframe: true,
            (uint)(Environment.TickCount64 & 0xFFFFFFFF),
            pkt.Data);
    }

    private void OnMediaFrameReceived(ReceivedMediaFrame frame)
    {
        try
        {
            if (State is not (CallState.Connecting or CallState.Active) || !string.Equals(frame.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase))
                return;

            if (frame.StreamKind == MediaStreamKind.Audio)
            {
                var codec = (AudioCodecType)frame.CodecByte;
                _audio.PushRemoteAudioPacket(codec, frame.Payload);
                return;
            }

            if (!_hasSeenRemoteKeyframe)
            {
                if (!frame.IsKeyframe)
                {
                    long nowTicks = Environment.TickCount64;
                    if (nowTicks - _lastKeyframeReqSentTicks >= 900 && _activePeerId is not null && _activeCallId is not null)
                    {
                        _lastKeyframeReqSentTicks = nowTicks;
                        _engine.LogMediaDiagnostic("VDEC", $"Waiting for remote keyframe (got P-frame seq={frame.Sequence}, len={frame.Payload.Length}); requesting IDR.");
                        _engine.SendCallKeyframeReq(_activePeerId, _activeCallId);
                    }
                    return;
                }
                _hasSeenRemoteKeyframe = true;
                _engine.LogMediaDiagnostic("VDEC", $"Accepted initial remote keyframe seq={frame.Sequence}, len={frame.Payload.Length}");
            }

            List<DecodedVideoFrame> decodedFrames;
            long decStart = Environment.TickCount64;
            lock (_decodeLock)
            {
                var vCodec = (VideoCodecType)frame.CodecByte;
                if (vCodec != _remoteVideoCodec)
                {
                    _remoteVideoCodec = vCodec;
                    _videoDecoder.Initialize(vCodec, _videoWidth, _videoHeight, _engine.Settings.EnableHardwareAccel);
                }
                decodedFrames = _videoDecoder.DecodeFrame(frame.Payload);
            }
            long decMs = Environment.TickCount64 - decStart;

            if (decodedFrames.Count == 0)
            {
                int missCount = ++_consecutiveDecodeMisses;
                if (missCount <= 5 || missCount % 15 == 0)
                    _engine.LogMediaDiagnostic("VDEC", $"Decode seq={frame.Sequence} (key={frame.IsKeyframe}, inLen={frame.Payload.Length}, dt={decMs}ms) -> 0 frames (miss#{missCount})");
                if (missCount >= 15)
                {
                    _consecutiveDecodeMisses = 0;
                    long nowTicks = Environment.TickCount64;
                    if (nowTicks - _lastKeyframeReqSentTicks >= 1200 && _activePeerId is not null && _activeCallId is not null)
                    {
                        _lastKeyframeReqSentTicks = nowTicks;
                        _engine.LogMediaDiagnostic("VDEC", "Decoder stalled on consecutive frames; requesting IDR keyframe.");
                        _engine.SendCallKeyframeReq(_activePeerId, _activeCallId);
                    }
                }
            }
            else
            {
                _consecutiveDecodeMisses = 0;
            }

            foreach (var df in decodedFrames)
            {
                long decNum = Interlocked.Increment(ref _remoteDecodedFrameCount);
                if (!_loggedFirstRemoteFrame)
                {
                    _loggedFirstRemoteFrame = true;
                    _engine.LogMediaDiagnostic("VDEC", $"First remote video frame decoded: {df.Width}x{df.Height}, seq={frame.Sequence}, inLen={frame.Payload.Length}, dt={decMs}ms");
                }
                else if (decNum <= 5 || frame.IsKeyframe || decNum % 30 == 0)
                {
                    _engine.LogMediaDiagnostic("VDEC", $"Decoded VIDEO #{decNum}: seq={frame.Sequence}, key={frame.IsKeyframe}, {df.Width}x{df.Height}, inLen={frame.Payload.Length}, dt={decMs}ms");
                }

                _latestRemoteBgra = df.BgraData;
                _latestRemoteW = df.Width;
                _latestRemoteH = df.Height;

                if (_recorder.IsRecording)
                    _recorder.WriteVideoFrame(df.BgraData, df.Width, df.Height);

                long now = Environment.TickCount64;
                if (now - _lastRemoteUiRenderTicks >= 16)
                {
                    _lastRemoteUiRenderTicks = now;
                    UpdateBitmapOnUi(_remoteUiSlot, df.Width, df.Height, df.BgraData, () => RemoteVideoBitmap, b => RemoteVideoBitmap = b, () =>
                    {
                        long uiNum = Interlocked.Increment(ref _uiRemoteRenderCount);
                        if (uiNum <= 3 || uiNum % 30 == 0)
                            _engine.LogMediaDiagnostic("UI", $"Rendered REMOTE frame #{uiNum}: {df.Width}x{df.Height}");
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _engine.FileLogger.WriteException("OnMediaFrameReceived", ex);
        }
    }

    private void UpdateBitmapOnUi(
        UiRenderSlot slot,
        int width,
        int height,
        byte[] bgra,
        Func<WriteableBitmap?> getter,
        Action<WriteableBitmap> setter,
        Action? onRendered)
    {
        if (width <= 0 || height <= 0 || bgra.Length == 0) return;
        Volatile.Write(ref slot.Pending, new UiRenderFrame(width, height, bgra));
        if (Interlocked.CompareExchange(ref slot.Scheduled, 1, 0) != 0)
            return;

        ScheduleSlotRender(slot, getter, setter, onRendered);
    }

    private void ScheduleSlotRender(
        UiRenderSlot slot,
        Func<WriteableBitmap?> getter,
        Action<WriteableBitmap> setter,
        Action? onRendered)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            try
            {
                while (true)
                {
                    var item = Interlocked.Exchange(ref slot.Pending, null);
                    if (item is null) break;
                    int w = item.Width;
                    int h = item.Height;
                    byte[] pixels = item.Bgra;

                    var bmp = getter();
                    if (bmp is null || bmp.PixelWidth != w || bmp.PixelHeight != h)
                    {
                        bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                        setter(bmp);
                    }

                    bmp.Lock();
                    try
                    {
                        int copyLen = Math.Min(pixels.Length, bmp.BackBufferStride * h);
                        Marshal.Copy(pixels, 0, bmp.BackBuffer, copyLen);
                        bmp.AddDirtyRect(new Int32Rect(0, 0, w, h));
                    }
                    finally
                    {
                        bmp.Unlock();
                    }
                    onRendered?.Invoke();
                }
            }
            catch (Exception ex)
            {
                _engine.FileLogger.WriteException("UpdateBitmapOnUi", ex);
            }
            finally
            {
                Volatile.Write(ref slot.Scheduled, 0);
                if (Volatile.Read(ref slot.Pending) is not null &&
                    Interlocked.CompareExchange(ref slot.Scheduled, 1, 0) == 0)
                {
                    ScheduleSlotRender(slot, getter, setter, onRendered);
                }
            }
        });
    }

    private void OnTransportKeyframeRequested(string callId)
    {
        if (State == CallState.Active && string.Equals(callId, _activeCallId, StringComparison.OrdinalIgnoreCase) && _activePeerId is not null)
            _engine.SendCallKeyframeReq(_activePeerId, callId);
    }

    private void OnEngineCallInvite(string peerId, CallInvitePayload invite)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (State != CallState.Idle)
            {
                _ = _engine.SendCallRejectAsync(peerId, new CallRejectPayload { CallId = invite.CallId, Reason = "In another call" });
                return;
            }

            var peer = _engine.GetPeers().FirstOrDefault(p => string.Equals(p.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
            string name = peer?.EffectiveName ?? peerId;
            string initials = name.Length >= 2 ? name[..2].ToUpperInvariant() : name.ToUpperInvariant();

            _activePeerId = peerId;
            _activeCallId = invite.CallId;
            _pendingInvite = invite;
            RemoteDisplayName = name;
            RemoteInitials = initials;
            RemoteCameraEnabled = invite.VideoEnabled;
            SetState(CallState.IncomingRinging, $"{name} 來電...");
            _ringTimer.Start();
            try { SystemSounds.Asterisk.Play(); } catch { }

            IncomingCallArrived?.Invoke(peerId, invite);
        });
    }

    private void OnEngineCallAccepted(string peerId, CallAcceptPayload accept)
    {
        _dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (State != CallState.OutgoingRinging || !string.Equals(accept.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase))
                    return;

                _ringTimer.Stop();
                Enum.TryParse<MediaTransportProtocol>(accept.Transport, true, out _activeTransport);
                Enum.TryParse<VideoCodecType>(accept.VideoCodec, true, out _activeVideoCodec);
                Enum.TryParse<AudioCodecType>(accept.AudioCodec, true, out _activeAudioCodec);
                _remoteVideoCodec = _activeVideoCodec;
                RemoteCameraEnabled = accept.VideoEnabled;

                _engine.LogMediaDiagnostic("CALL", $"Call accepted by {peerId}: transport={_activeTransport}, vCodec={_activeVideoCodec}, aCodec={_activeAudioCodec}, udp={accept.MediaUdpPort}, tcp={accept.MediaTcpPort}");

                SetState(CallState.Connecting, "對方已接聽，建立影音連線...");
                await Task.Run(() => StartMediaPipelines(peerId, accept.CallId, accept.MediaUdpPort, accept.MediaTcpPort, connectTcpOutbound: true));
                _callConnectedTicks = Environment.TickCount64;
                SetState(CallState.Active, "通話中");
                _engine.LogMediaDiagnostic("CALL", $"Call {accept.CallId} active (caller).");
            }
            catch (Exception ex)
            {
                _engine.FileLogger.WriteException("OnEngineCallAccepted", ex);
                await HangupAsync($"連線建立失敗: {ex.Message}");
            }
        });
    }

    private void OnEngineCallRejected(string peerId, CallRejectPayload reject)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!string.Equals(reject.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase)) return;
            _ringTimer.Stop();
            StopActiveMediaPipelines();
            ResetCallState("對方已拒接來電");
            CallToastNotice?.Invoke("對方已拒接通話");
        });
    }

    private void OnEngineCallEnded(string peerId, CallHangupPayload hangup)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!string.Equals(hangup.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase)) return;
            _engine.LogMediaDiagnostic("CALL", $"Remote hangup received from {peerId}: callId={hangup.CallId}, reason={hangup.Reason}");
            _ringTimer.Stop();
            StopActiveMediaPipelines();
            ResetCallState("通話已結束");
        });
    }

    private void OnEngineMediaState(string peerId, CallMediaStatePayload state)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!string.Equals(state.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase)) return;
            RemoteMicMuted = state.MicMuted;
            RemoteCameraEnabled = state.CameraEnabled;
            RemoteScreenSharing = state.ScreenSharing;
            RemoteSystemAudioEnabled = state.SystemAudioEnabled;
            if (!state.CameraEnabled)
                RemoteVideoBitmap = null;
        });
    }

    private void OnEngineConfigUpdated(string peerId, CallConfigUpdatePayload cfg)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!string.Equals(cfg.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase) || _activeCallId is null) return;
            if (Enum.TryParse<MediaTransportProtocol>(cfg.Transport, true, out var tp))
            {
                _activeTransport = tp;
                _engine.MediaTransport.UpdateCallProtocol(_activeCallId, tp, connectTcpOutbound: _isInitiator);
            }
            if (Enum.TryParse<VideoCodecType>(cfg.VideoCodec, true, out var vc))
            {
                _ = Task.Run(() =>
                {
                    lock (_decodeLock)
                    {
                        _remoteVideoCodec = vc;
                        _videoDecoder.Initialize(vc, cfg.Width > 0 ? cfg.Width : 1280, cfg.Height > 0 ? cfg.Height : 720, _engine.Settings.EnableHardwareAccel);
                    }
                });
            }
        });
    }

    private void OnEngineKeyframeReq(string peerId, CallKeyframeReqPayload req)
    {
        if (State == CallState.Active && string.Equals(req.CallId, _activeCallId, StringComparison.OrdinalIgnoreCase))
            _videoEncoder.RequestKeyframe();
    }

    private void OnStatsTick(object? sender, EventArgs e)
    {
        if (_isPreviewingSettings)
        {
            SettingsMicLevel = _audio.LocalInputLevel;
            return;
        }

        LocalAudioLevel = _audio.LocalInputLevel;
        RemoteAudioLevel = _audio.RemoteOutputLevel;
        SpeakingWhileMuted = _audio.IsSpeakingWhileMuted;

        if (State == CallState.Active && _activeCallId is not null)
        {
            var elapsed = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - _callConnectedTicks));
            DurationText = elapsed.TotalHours >= 1
                ? elapsed.ToString(@"hh\:mm\:ss")
                : elapsed.ToString(@"mm\:ss");

            var stats = _engine.MediaTransport.GetStats(_activeCallId);
            var peer = _activePeerId is not null
                ? _engine.GetPeers().FirstOrDefault(p => string.Equals(p.DeviceId, _activePeerId, StringComparison.OrdinalIgnoreCase))
                : null;

            LatestStats.Transport = _activeTransport;
            LatestStats.VideoCodec = _activeVideoCodec;
            LatestStats.AudioCodec = _activeAudioCodec;
            LatestStats.EncoderBackend = _videoEncoder.BackendName;
            LatestStats.DecoderBackend = _videoDecoder.BackendName;
            LatestStats.IsHardwareEncode = _videoEncoder.IsHardware;
            LatestStats.IsHardwareDecode = _videoDecoder.IsHardware;
            LatestStats.Width = _videoWidth;
            LatestStats.Height = _videoHeight;
            LatestStats.Fps = _videoFps;
            LatestStats.VideoBitrateKbps = _currentBitrateKbps;
            LatestStats.AudioBitrateKbps = _audioBitrateKbps;
            LatestStats.RttMs = peer?.RttMs ?? -1;
            LatestStats.JitterMs = stats.JitterMs;
            LatestStats.PacketLossPercent = stats.PacketLossPercent;
            LatestStats.TotalSentBytes = stats.BytesSent;
            LatestStats.TotalReceivedBytes = stats.BytesReceived;

            // Adaptive Bitrate (ABR)
            if (_engine.Settings.EnableAdaptiveBitrate && _activeTransport == MediaTransportProtocol.Udp)
            {
                if (stats.PacketLossPercent > 4.0 && _currentBitrateKbps > 500)
                {
                    _currentBitrateKbps = Math.Max(400, (int)(_currentBitrateKbps * 0.8));
                    _videoEncoder.UpdateBitrate(_currentBitrateKbps);
                }
                else if (stats.PacketLossPercent < 0.5 && _currentBitrateKbps < _engine.Settings.VideoBitrateKbps)
                {
                    _currentBitrateKbps = Math.Min(_engine.Settings.VideoBitrateKbps, _currentBitrateKbps + 150);
                    _videoEncoder.UpdateBitrate(_currentBitrateKbps);
                }
            }

            string hwTag = _videoEncoder.IsHardware ? "HW" : "SW";
            string audioSrcTag = (IsMicMuted, IsSystemAudioEnabled) switch
            {
                (false, true) => "🎤+💻",
                (true, true) => "💻",
                (false, false) => "🎤",
                (true, false) => "🔇"
            };
            string rttStr = LatestStats.RttMs >= 0 ? $"{LatestStats.RttMs}ms" : "--";
            TelemetryHudText = $"{_activeTransport.ToString().ToUpperInvariant()} · {_videoEncoder.ActualCodec} ({hwTag}) + {_activeAudioCodec} {audioSrcTag} · {_videoHeight}p{_videoFps} · {_currentBitrateKbps / 1000.0:F1} Mbps · RTT {rttStr} · Loss {stats.PacketLossPercent:F1}%";

            long nowTicks = Environment.TickCount64;
            if (nowTicks - _lastStatLogTicks >= 5000)
            {
                _lastStatLogTicks = nowTicks;
                _engine.LogMediaDiagnostic("MEDIA-STAT",
                    $"proto={_activeTransport}, vEnc={_activeVideoCodec}({_videoEncoder.BackendName}), aEnc={_activeAudioCodec}, cap={Interlocked.Read(ref _localCapturedCount)}, enc={Interlocked.Read(ref _localEncodedCount)}, vTx={stats.VideoFramesSent}, vRx={stats.VideoFramesReceived}, vLost={stats.VideoFramesLost}, aTx={stats.AudioFramesSent}, aRx={stats.AudioFramesReceived}, dec={Interlocked.Read(ref _remoteDecodedFrameCount)}, uiLoc={Interlocked.Read(ref _uiLocalRenderCount)}, uiRem={Interlocked.Read(ref _uiRemoteRenderCount)}");
            }
        }
    }

    public static (int Width, int Height) ResolveResolution(VideoResolutionPreset preset) => preset switch
    {
        VideoResolutionPreset.P480 => (854, 480),
        VideoResolutionPreset.P1080 => (1920, 1080),
        _ => (1280, 720)
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _captureSwitchVersion);

        string? peerId = _activePeerId;
        string? callId = _activeCallId;
        bool wasInCall = State is CallState.OutgoingRinging or CallState.IncomingRinging or CallState.Connecting or CallState.Active;
        State = CallState.Ended;

        _statsTimer.Stop();
        _ringTimer.Stop();

        // Unsubscribe immediately so no background threads keep dispatching into UI or codecs
        _capture.FrameCaptured -= OnLocalFrameCaptured;
        _capture.ShareTargetClosed -= OnShareTargetClosed;
        _audio.AudioPacketEncoded -= OnLocalAudioEncoded;
        _engine.MediaTransport.FrameReceived -= OnMediaFrameReceived;
        _engine.MediaTransport.KeyframeRequested -= OnTransportKeyframeRequested;
        _engine.CallInviteReceived -= OnEngineCallInvite;
        _engine.CallAccepted -= OnEngineCallAccepted;
        _engine.CallRejected -= OnEngineCallRejected;
        _engine.CallEnded -= OnEngineCallEnded;
        _engine.CallMediaStateReceived -= OnEngineMediaState;
        _engine.CallConfigUpdated -= OnEngineConfigUpdated;
        _engine.CallKeyframeRequested -= OnEngineKeyframeReq;
        _engine.CallAnnotateOpReceived -= OnEngineAnnotateOp;
        _engine.CallAnnotateClearReceived -= OnEngineAnnotateClear;
        CloseScreenAnnotationOverlay();
        try { _pipCameraCapture.Dispose(); } catch { }

        // Notify peer best-effort and stop RX traffic immediately before tearing down native media pipelines
        if (wasInCall && peerId is not null && callId is not null)
            _ = _engine.SendCallHangupAsync(peerId, new CallHangupPayload { CallId = callId, Reason = "App closed" });
        if (callId is not null)
            _engine.MediaTransport.UnregisterCall(callId);

        CloseShareControlBar();
        CloseSharePicker();

        // Run potentially blocking native driver/MFT teardown on a background thread with a strict timeout
        // so exiting during an active call can never freeze the UI thread.
        var teardown = Task.Run(() =>
        {
            try { _capture.Dispose(); } catch { }
            try { _audio.Dispose(); } catch { }
            try { _recorder.Dispose(); } catch { }
            if (Monitor.TryEnter(_encodeLock, 300))
            {
                try { _videoEncoder.Dispose(); }
                catch { }
                finally { Monitor.Exit(_encodeLock); }
            }
            if (Monitor.TryEnter(_decodeLock, 300))
            {
                try { _videoDecoder.Dispose(); }
                catch { }
                finally { Monitor.Exit(_decodeLock); }
            }
        });

        try
        {
            LastDisposeTimedOut = !teardown.Wait(1400);
        }
        catch
        {
            LastDisposeTimedOut = true;
        }
    }
}
