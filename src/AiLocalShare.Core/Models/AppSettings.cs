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
    TcpOnly
}

public enum TransportMode
{
    Disconnected,
    Connecting,
    TcpOutbound,
    TcpInbound,
    UdpReliable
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

    // Behavior & Notifications
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowDesktopNotifications { get; set; } = true;
    public bool PlayNotificationSound { get; set; } = true;
    public bool SaveChatHistory { get; set; } = true;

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
}
