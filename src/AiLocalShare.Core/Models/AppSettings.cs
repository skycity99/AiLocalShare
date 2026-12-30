namespace AiLocalShare.Core.Models;

public enum DuplicateFilePolicy
{
    AutoRename,
    Overwrite,
    Ask
}

public enum TransportPreference
{
    Auto,
    ForceUdp,
    TcpOnly,
    BroadcastUdp
}

public enum TransportMode
{
    Disconnected,
    Connecting,
    TcpOutbound,
    TcpInbound,
    UdpReliable,
    UdpBroadcast
}

public sealed class AppSettings
{
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = Environment.MachineName;

    public string DefaultSaveDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "AiLocalShare");

    public bool CreateSenderSubfolder { get; set; } = true;
    public bool AutoAcceptFiles { get; set; } = true;
    public int AutoAcceptMaxSizeMb { get; set; } = 0; // 0 = unlimited
    public DuplicateFilePolicy DuplicateFilePolicy { get; set; } = DuplicateFilePolicy.AutoRename;

    // Security & Encryption (default ON per requirement)
    public bool EnableEncryption { get; set; } = true;
    public bool RequireFirstTimeTrust { get; set; } = false;
    public HashSet<string> TrustedDeviceIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Peers & Customization
    public HashSet<string> PinnedDeviceIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> DeviceAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ManualPeers { get; set; } = new();

    // Appearance
    public string Language { get; set; } = "auto";
    public string ThemeName { get; set; } = "TeamsDark";
    public string AccentColor { get; set; } = "#5B5FC7";
    public double ChatFontSize { get; set; } = 13.5;

    // Networking Ports & Transport Mode
    public int DiscoveryPort { get; set; } = 45678;
    public int TcpListenPort { get; set; } = 45679;
    public int UdpTransportPort { get; set; } = 45680;
    public TransportPreference TransportPreference { get; set; } = TransportPreference.Auto;
    public int BroadcastRateLimitKBps { get; set; } = 96;
    public int BroadcastMinCwnd { get; set; } = 4;
    public int BroadcastInitialCwnd { get; set; } = 8;
    public int BroadcastMaxCwnd { get; set; } = 24;
    public int BroadcastMinRtoMs { get; set; } = 450;
    public int BroadcastMaxRtoMs { get; set; } = 3000;
    public int BroadcastRtoMarginMs { get; set; } = 150;

    // Behavior & Notifications
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowDesktopNotifications { get; set; } = true;
    public bool PlayNotificationSound { get; set; } = true;
    public bool SaveChatHistory { get; set; } = true;
    public bool KeepRecalledFilesOnDisk { get; set; } = false;
    public bool ConfirmBeforeRecallOrDelete { get; set; } = false;
    public bool EnableDebugLog { get; set; } = true;

    // Window Placement
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 760;
    public bool WindowMaximized { get; set; } = false;

    // Whiteboard & Capture Preferences
    public string WhiteboardPaperStyle { get; set; } = "LightPaper";
    public double? WhiteboardToolBarX { get; set; }
    public double? WhiteboardToolBarY { get; set; }
    public bool WhiteboardToolBarVertical { get; set; } = false;
    public double? WhiteboardInspectorX { get; set; }
    public double? WhiteboardInspectorY { get; set; }
    public bool EnableGlobalCaptureHotkey { get; set; } = true;
    public bool CaptureHideWindow { get; set; } = true;
    public int CaptureCountdownSeconds { get; set; } = 3;
    public List<string> RecentWhiteboardColors { get; set; } =
    [
        "#EF4444", "#F97316", "#FACC15", "#22C55E",
        "#06B6D4", "#3B82F6", "#8B5CF6", "#EC4899"
    ];

    // Real-time Video & Voice Call Preferences
    public int MediaUdpPort { get; set; } = 45681;
    public int MediaTcpPort { get; set; } = 45682;
    public MediaTransportProtocol MediaTransport { get; set; } = MediaTransportProtocol.Udp;
    public string PreferredCameraId { get; set; } = string.Empty;
    public string PreferredMicId { get; set; } = string.Empty;
    public string PreferredSpeakerId { get; set; } = string.Empty;
    public VideoCodecType PreferredVideoCodec { get; set; } = VideoCodecType.H264;
    public AudioCodecType PreferredAudioCodec { get; set; } = AudioCodecType.Opus;
    public int VideoBitrateKbps { get; set; } = 2500;
    public int AudioBitrateKbps { get; set; } = 96;
    public VideoResolutionPreset VideoResolution { get; set; } = VideoResolutionPreset.P720;
    public int VideoFps { get; set; } = 30;
    public bool EnableHardwareAccel { get; set; } = true;
    public bool EnableAudioAec { get; set; } = true;
    public bool EnableAdaptiveBitrate { get; set; } = true;
    public bool MirrorLocalPreview { get; set; } = true;
    public bool PushToTalkEnabled { get; set; } = false;
    public bool ShareSystemAudioDefault { get; set; } = false;
    public bool ScreenShareAutoSystemAudio { get; set; } = true;
    public bool ScreenShareCameraPipEnabled { get; set; } = false;
    public string ScreenShareCameraPipCorner { get; set; } = "BottomRight"; // BottomRight | BottomLeft | TopRight | TopLeft
    public string ScreenShareCameraPipSize { get; set; } = "Medium"; // Small | Medium | Large
    public double SystemAudioVolume { get; set; } = 1.0;
    public double SpeakerVolume { get; set; } = 1.0;

    // Screenshot Quick Editor
    public string ScreenshotDefaultAction { get; set; } = "Ask"; // Ask | SendToChat | PasteToWhiteboard | Copy
    public string CaptureEditorLastTool { get; set; } = "Rect";
    public string CaptureEditorLastColorHex { get; set; } = "#EF4444";
    public double CaptureEditorStrokeWidth { get; set; } = 4.0;
    public double CaptureEditorMosaicSize { get; set; } = 14.0;
    public double CaptureEditorFontSize { get; set; } = 20.0;

    // Emoji Picker Preferences
    public bool EmojiStayOpen { get; set; } = false;
    public string DefaultEmojiSkinTone { get; set; } = string.Empty; // "" or U+1F3FB..U+1F3FF
    public List<string> RecentEmojis { get; set; } =
    [
        "👍", "❤️", "😂", "🎉", "👌", "🙏", "🔥", "👀",
        "😊", "🤝", "✅", "💡"
    ];
}
