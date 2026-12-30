using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Media;
using AiLocalShare.App.Services;
using AiLocalShare.App.Themes;
using AiLocalShare.App.Views;
using AiLocalShare.Core;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;
using WpfApp = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace AiLocalShare.App.ViewModels;

public enum NavTab
{
    Chat,
    Transfers,
    Broadcast,
    Games,
    Diagnostics,
    Settings
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly LanMessengerEngine _engine;
    private readonly TrayAndToastService _tray;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, ChatRoomViewModel> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChatRoomWindow> _poppedWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WhiteboardWindow> _whiteboardWindows = new(StringComparer.OrdinalIgnoreCase);
    private IncomingCallToastWindow? _incomingCallToast;
    private bool _disposed;

    public LanMessengerEngine Engine => _engine;
    public CallManagerService CallManager { get; }
    public GamesViewModel Games { get; }
    public event Action? GlobalCaptureHotkeyChanged;

    public ObservableCollection<PeerViewModel> Peers { get; } = [];
    public ObservableCollection<PeerViewModel> FilteredPeers { get; } = [];
    public ObservableCollection<ChatRoomViewModel> OpenRooms { get; } = [];
    public ObservableCollection<TransferViewModel> Transfers { get; } = [];
    public ObservableCollection<LocalNetworkEndpoint> LocalInterfaces { get; } = [];
    private readonly object _diagLock = new();
    private readonly LinkedList<DiagnosticEvent> _diagBuffer = new();
    private volatile bool _diagDirty;
    private System.Windows.Threading.DispatcherTimer? _diagFlushTimer;
    private string _diagnosticLogsText = string.Empty;
    public string DiagnosticLogsText
    {
        get => _diagnosticLogsText;
        private set => SetProperty(ref _diagnosticLogsText, value);
    }
    public ObservableCollection<MediaDeviceInfo> AvailableCameras { get; } = [];
    public ObservableCollection<MediaDeviceInfo> AvailableMicrophones { get; } = [];
    public ObservableCollection<MediaDeviceInfo> AvailableSpeakers { get; } = [];
    public ObservableCollection<CodecCapabilityInfo> NativeCodecCapabilities { get; } = [];

    public MediaTransportProtocol[] MediaTransportOptions { get; } = Enum.GetValues<MediaTransportProtocol>();
    public VideoCodecType[] VideoCodecOptions { get; } = Enum.GetValues<VideoCodecType>();
    public AudioCodecType[] AudioCodecOptions { get; } = Enum.GetValues<AudioCodecType>();
    public VideoResolutionPreset[] VideoResolutionOptions { get; } = [VideoResolutionPreset.P480, VideoResolutionPreset.P720, VideoResolutionPreset.P1080];
    public int[] VideoFpsOptions { get; } = [15, 24, 30, 60];

    public string[] AvailableThemes => ThemeManager.AvailableThemes;
    public AccentPreset[] AccentPresets => ThemeManager.AccentPresets;

    public sealed record LanguageOption(string Code, string Label);
    public sealed record ThemeOption(string Value, string Label);
    public sealed record DuplicatePolicyOption(DuplicateFilePolicy Value, string Label);
    public sealed record TransportOption(TransportPreference Value, string Label);

    public LanguageOption[] LanguageOptions
    {
        get
        {
            var loc = LocalizationService.Instance;
            string sysLang = LocalizationService.ResolveEffectiveLanguage(LocalizationService.AutoLanguageCode);
            string sysLangName = sysLang switch
            {
                "zh-TW" => loc["Settings.LanguageZhTw"],
                "zh-CN" => loc["Settings.LanguageZhCn"],
                "ja-JP" => loc["Settings.LanguageJaJp"],
                _ => loc["Settings.LanguageEnUs"]
            };
            return
            [
                new(LocalizationService.AutoLanguageCode, loc.Format("Settings.LanguageAuto", sysLangName)),
                new("zh-TW", loc["Settings.LanguageZhTw"]),
                new("zh-CN", loc["Settings.LanguageZhCn"]),
                new("en-US", loc["Settings.LanguageEnUs"]),
                new("ja-JP", loc["Settings.LanguageJaJp"])
            ];
        }
    }

    public ThemeOption[] ThemeOptions
    {
        get
        {
            var loc = LocalizationService.Instance;
            return
            [
                new("TeamsDark", loc["Settings.ThemeTeamsDark"]),
                new("ModernLight", loc["Settings.ThemeModernLight"]),
                new("MidnightBlue", loc["Settings.ThemeMidnightBlue"]),
                new("WarmSlate", loc["Settings.ThemeWarmSlate"])
            ];
        }
    }

    public DuplicatePolicyOption[] DuplicatePolicyOptions
    {
        get
        {
            var loc = LocalizationService.Instance;
            return
            [
                new(DuplicateFilePolicy.AutoRename, loc["Settings.DuplicateAutoRename"]),
                new(DuplicateFilePolicy.Overwrite, loc["Settings.DuplicateOverwrite"])
            ];
        }
    }

    public TransportOption[] TransportOptions
    {
        get
        {
            var loc = LocalizationService.Instance;
            return
            [
                new(TransportPreference.Auto, loc["Settings.TransportAuto"]),
                new(TransportPreference.ForceUdp, loc["Settings.TransportForceUdp"]),
                new(TransportPreference.BroadcastUdp, loc["Settings.TransportBroadcastUdp"]),
                new(TransportPreference.TcpOnly, loc["Settings.TransportTcpOnly"])
            ];
        }
    }

    private NavTab _currentTab = NavTab.Chat;
    public NavTab CurrentTab
    {
        get => _currentTab;
        set
        {
            if (SetProperty(ref _currentTab, value))
            {
                OnPropertyChanged(nameof(IsChatTab));
                OnPropertyChanged(nameof(IsTransfersTab));
                OnPropertyChanged(nameof(IsBroadcastTab));
                OnPropertyChanged(nameof(IsGamesTab));
                OnPropertyChanged(nameof(IsDiagnosticsTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                if (value == NavTab.Games)
                    Games?.RefreshStats();
                if (value == NavTab.Diagnostics)
                {
                    RefreshDiagnostics();
                    RefreshDiagnosticLogsText();
                    _diagFlushTimer?.Start();
                }
                else
                {
                    _diagFlushTimer?.Stop();
                }
                if (value != NavTab.Settings && IsTestingMediaDevices)
                {
                    CallManager.StopSettingsPreview();
                    IsTestingMediaDevices = false;
                }
                if (value == NavTab.Settings && AvailableCameras.Count == 0 && NativeCodecCapabilities.Count == 0)
                    RefreshMediaDevicesAndCapabilities();
            }
        }
    }

    public bool IsChatTab => CurrentTab == NavTab.Chat;
    public bool IsTransfersTab => CurrentTab == NavTab.Transfers;
    public bool IsBroadcastTab => CurrentTab == NavTab.Broadcast;
    public bool IsGamesTab => CurrentTab == NavTab.Games;
    public bool IsDiagnosticsTab => CurrentTab == NavTab.Diagnostics;
    public bool IsSettingsTab => CurrentTab == NavTab.Settings;

    private PeerViewModel? _selectedPeer;
    public PeerViewModel? SelectedPeer
    {
        get => _selectedPeer;
        set
        {
            if (SetProperty(ref _selectedPeer, value) && value is not null)
                ActivateRoomForPeer(value);
        }
    }

    private ChatRoomViewModel? _activeRoom;
    public ChatRoomViewModel? ActiveRoom
    {
        get => _activeRoom;
        set
        {
            var prev = _activeRoom;
            if (SetProperty(ref _activeRoom, value))
            {
                if (prev is not null) prev.IsActiveInMain = false;
                if (value is not null) value.IsActiveInMain = true;
                OnPropertyChanged(nameof(HasActiveRoom));
                if (value is not null)
                {
                    _engine.MarkPeerRead(value.PeerDeviceId);
                    if (_selectedPeer?.DeviceId != value.PeerDeviceId)
                    {
                        _selectedPeer = value.Peer;
                        OnPropertyChanged(nameof(SelectedPeer));
                    }
                }
                NotifyResponsivePaneState();
            }
        }
    }

    public bool HasActiveRoom => ActiveRoom is not null;

    private bool _isCompactLayout;
    public bool IsCompactLayout
    {
        get => _isCompactLayout;
        private set
        {
            if (SetProperty(ref _isCompactLayout, value))
            {
                if (!value)
                    _isCompactShowingPeerList = false;
                NotifyResponsivePaneState();
            }
        }
    }

    private bool _isCompactShowingPeerList;
    public bool IsCompactShowingPeerList
    {
        get => _isCompactShowingPeerList;
        private set
        {
            if (SetProperty(ref _isCompactShowingPeerList, value))
                NotifyResponsivePaneState();
        }
    }

    public bool ShowPeerListPane => !IsCompactLayout || IsCompactShowingPeerList || !HasActiveRoom;
    public bool ShowConversationPane => !IsCompactLayout || (!IsCompactShowingPeerList && HasActiveRoom);
    public bool ShowBackToPeersButton => IsCompactLayout && !IsCompactShowingPeerList && HasActiveRoom;
    public int OtherUnreadCount => Peers
        .Where(p => !string.Equals(p.DeviceId, ActiveRoom?.PeerDeviceId, StringComparison.OrdinalIgnoreCase))
        .Sum(p => p.UnreadCount);

    public void UpdateResponsiveLayout(double windowWidth)
    {
        if (windowWidth < 200 || double.IsNaN(windowWidth)) return;
        // 20px hysteresis prevents layout flickering right at the breakpoint.
        // Side-by-side split works comfortably down to ~680px (70 rail + 240 list + 370 chat).
        if (!IsCompactLayout && windowWidth < 680)
            IsCompactLayout = true;
        else if (IsCompactLayout && windowWidth >= 700)
            IsCompactLayout = false;
    }

    public void ShowConversationFromPeerList()
    {
        if (IsCompactLayout && HasActiveRoom)
            IsCompactShowingPeerList = false;
    }

    private void NotifyResponsivePaneState()
    {
        OnPropertyChanged(nameof(IsCompactShowingPeerList));
        OnPropertyChanged(nameof(ShowPeerListPane));
        OnPropertyChanged(nameof(ShowConversationPane));
        OnPropertyChanged(nameof(ShowBackToPeersButton));
        OnPropertyChanged(nameof(OtherUnreadCount));
    }

    private string _peerFilterText = string.Empty;
    public string PeerFilterText
    {
        get => _peerFilterText;
        set { if (SetProperty(ref _peerFilterText, value)) RefreshFilteredPeers(); }
    }

    private string _manualIpInput = string.Empty;
    public string ManualIpInput
    {
        get => _manualIpInput;
        set => SetProperty(ref _manualIpInput, value);
    }

    private bool _showManualAddBox;
    public bool ShowManualAddBox
    {
        get => _showManualAddBox;
        set => SetProperty(ref _showManualAddBox, value);
    }

    public double ChatFontSize
    {
        get => Math.Clamp(_engine.Settings.ChatFontSize, 10.0, 28.0);
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 1), 10.0, 28.0);
            if (Math.Abs(_engine.Settings.ChatFontSize - clamped) < 0.05) return;
            _engine.Settings.ChatFontSize = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChatZoomPercentText));
            OnPropertyChanged(nameof(ChatZoomButtonText));
            OnPropertyChanged(nameof(IsCustomZoom));
            _engine.SaveSettings();
        }
    }

    public string ChatZoomPercentText => $"{Math.Round(ChatFontSize / 13.5 * 100)}%";
    public string ChatZoomButtonText => LocalizationService.Instance.Format("Chat.ZoomFormat", ChatZoomPercentText);
    public bool IsCustomZoom => Math.Abs(ChatFontSize - 13.5) >= 0.2;

    private string _statusBanner = string.Empty;
    public string StatusBanner
    {
        get => _statusBanner;
        set => SetProperty(ref _statusBanner, value);
    }

    // Broadcast tab state
    private string _broadcastText = string.Empty;
    public string BroadcastText
    {
        get => _broadcastText;
        set => SetProperty(ref _broadcastText, value);
    }

    public ObservableCollection<string> BroadcastQueuedPaths { get; } = [];

    // Settings properties
    public string SelfDisplayName
    {
        get => _engine.Settings.DisplayName;
        set { _engine.Settings.DisplayName = value; OnPropertyChanged(); SaveAndBroadcast(); }
    }

    public string SelfPrimaryIp => NetworkInterfacesHelper.GetActiveIPv4Endpoints().FirstOrDefault()?.Address.ToString() ?? "127.0.0.1";

    public string DefaultSaveDirectory
    {
        get => _engine.Settings.DefaultSaveDirectory;
        set { _engine.Settings.DefaultSaveDirectory = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool CreateSenderSubfolder
    {
        get => _engine.Settings.CreateSenderSubfolder;
        set { _engine.Settings.CreateSenderSubfolder = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool AutoAcceptFiles
    {
        get => _engine.Settings.AutoAcceptFiles;
        set { _engine.Settings.AutoAcceptFiles = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public DuplicateFilePolicy DuplicatePolicy
    {
        get => _engine.Settings.DuplicateFilePolicy;
        set { _engine.Settings.DuplicateFilePolicy = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool EnableEncryption
    {
        get => _engine.Settings.EnableEncryption;
        set { _engine.Settings.EnableEncryption = value; OnPropertyChanged(); SaveAndBroadcast(); }
    }

    public bool RequireFirstTimeTrust
    {
        get => _engine.Settings.RequireFirstTimeTrust;
        set { _engine.Settings.RequireFirstTimeTrust = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public string LocalIdentityFingerprint => _engine.LocalIdentityFingerprint;

    public string SelectedLanguage
    {
        get => _engine.Settings.Language;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? LocalizationService.AutoLanguageCode : value;
            if (string.Equals(_engine.Settings.Language, normalized, StringComparison.OrdinalIgnoreCase))
                return;
            _engine.Settings.Language = normalized;
            _engine.SaveSettings();
            LocalizationService.Instance.SetLanguage(normalized);
            OnPropertyChanged();
            var activeOpt = LanguageOptions.FirstOrDefault(o => o.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            StatusBanner = LocalizationService.Instance.Format("Status.LanguageSwitched", activeOpt?.Label ?? normalized);
        }
    }

    public string SelectedTheme
    {
        get => _engine.Settings.ThemeName;
        set
        {
            _engine.Settings.ThemeName = value;
            OnPropertyChanged();
            ThemeManager.ApplyTheme(value, _engine.Settings.AccentColor);
            _engine.SaveSettings();
        }
    }

    public string SelectedAccent
    {
        get => _engine.Settings.AccentColor;
        set
        {
            _engine.Settings.AccentColor = value;
            OnPropertyChanged();
            ThemeManager.ApplyAccent(value);
            _engine.SaveSettings();
        }
    }

    public int DiscoveryPort
    {
        get => _engine.Settings.DiscoveryPort;
        set { _engine.Settings.DiscoveryPort = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public int TcpListenPort
    {
        get => _engine.Settings.TcpListenPort;
        set { _engine.Settings.TcpListenPort = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public int UdpTransportPort
    {
        get => _engine.Settings.UdpTransportPort;
        set { _engine.Settings.UdpTransportPort = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public TransportPreference SelectedTransportPreference
    {
        get => _engine.Settings.TransportPreference;
        set
        {
            if (_engine.Settings.TransportPreference == value) return;
            _engine.Settings.TransportPreference = value;
            OnPropertyChanged();
            _ = _engine.ApplyTransportPreferenceChangeAsync();
            StatusBanner = value switch
            {
                TransportPreference.ForceUdp => LocalizationService.Instance["Status.TransportSwitchedForceUdp"],
                TransportPreference.BroadcastUdp => LocalizationService.Instance["Status.TransportSwitchedBroadcastUdp"],
                TransportPreference.TcpOnly => LocalizationService.Instance["Status.TransportSwitchedTcpOnly"],
                _ => LocalizationService.Instance["Status.TransportSwitchedAuto"]
            };
        }
    }

    public int BroadcastRateLimitKBps
    {
        get => _engine.Settings.BroadcastRateLimitKBps;
        set
        {
            int clamped = Math.Clamp(value, 16, 512);
            if (_engine.Settings.BroadcastRateLimitKBps == clamped) return;
            _engine.Settings.BroadcastRateLimitKBps = clamped;
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public int BroadcastMinCwnd
    {
        get => _engine.Settings.BroadcastMinCwnd;
        set
        {
            int clamped = Math.Clamp(value, 1, 32);
            if (_engine.Settings.BroadcastMinCwnd == clamped) return;
            _engine.Settings.BroadcastMinCwnd = clamped;
            if (_engine.Settings.BroadcastMaxCwnd < clamped)
            {
                _engine.Settings.BroadcastMaxCwnd = clamped;
                OnPropertyChanged(nameof(BroadcastMaxCwnd));
            }
            if (_engine.Settings.BroadcastInitialCwnd < clamped)
            {
                _engine.Settings.BroadcastInitialCwnd = clamped;
                OnPropertyChanged(nameof(BroadcastInitialCwnd));
            }
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public int BroadcastInitialCwnd
    {
        get => _engine.Settings.BroadcastInitialCwnd;
        set
        {
            int clamped = Math.Clamp(value, _engine.Settings.BroadcastMinCwnd, Math.Max(_engine.Settings.BroadcastMinCwnd, _engine.Settings.BroadcastMaxCwnd));
            if (_engine.Settings.BroadcastInitialCwnd == clamped) return;
            _engine.Settings.BroadcastInitialCwnd = clamped;
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public int BroadcastMaxCwnd
    {
        get => _engine.Settings.BroadcastMaxCwnd;
        set
        {
            int clamped = Math.Clamp(value, Math.Max(4, _engine.Settings.BroadcastMinCwnd), 64);
            if (_engine.Settings.BroadcastMaxCwnd == clamped) return;
            _engine.Settings.BroadcastMaxCwnd = clamped;
            if (_engine.Settings.BroadcastInitialCwnd > clamped)
            {
                _engine.Settings.BroadcastInitialCwnd = clamped;
                OnPropertyChanged(nameof(BroadcastInitialCwnd));
            }
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public int BroadcastMinRtoMs
    {
        get => _engine.Settings.BroadcastMinRtoMs;
        set
        {
            int clamped = Math.Clamp(value, 150, 2000);
            if (_engine.Settings.BroadcastMinRtoMs == clamped) return;
            _engine.Settings.BroadcastMinRtoMs = clamped;
            if (_engine.Settings.BroadcastMaxRtoMs < clamped)
            {
                _engine.Settings.BroadcastMaxRtoMs = Math.Max(clamped, 500);
                OnPropertyChanged(nameof(BroadcastMaxRtoMs));
            }
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public int BroadcastMaxRtoMs
    {
        get => _engine.Settings.BroadcastMaxRtoMs;
        set
        {
            int clamped = Math.Clamp(value, Math.Max(500, _engine.Settings.BroadcastMinRtoMs), 10000);
            if (_engine.Settings.BroadcastMaxRtoMs == clamped) return;
            _engine.Settings.BroadcastMaxRtoMs = clamped;
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public int BroadcastRtoMarginMs
    {
        get => _engine.Settings.BroadcastRtoMarginMs;
        set
        {
            int clamped = Math.Clamp(value, 50, 1000);
            if (_engine.Settings.BroadcastRtoMarginMs == clamped) return;
            _engine.Settings.BroadcastRtoMarginMs = clamped;
            OnPropertyChanged();
            _engine.SaveSettings();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _engine.Settings.MinimizeToTrayOnClose;
        set { _engine.Settings.MinimizeToTrayOnClose = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool ShowDesktopNotifications
    {
        get => _engine.Settings.ShowDesktopNotifications;
        set { _engine.Settings.ShowDesktopNotifications = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool PlayNotificationSound
    {
        get => _engine.Settings.PlayNotificationSound;
        set { _engine.Settings.PlayNotificationSound = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool SaveChatHistory
    {
        get => _engine.Settings.SaveChatHistory;
        set { _engine.Settings.SaveChatHistory = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool KeepRecalledFilesOnDisk
    {
        get => _engine.Settings.KeepRecalledFilesOnDisk;
        set { _engine.Settings.KeepRecalledFilesOnDisk = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool ConfirmBeforeRecallOrDelete
    {
        get => _engine.Settings.ConfirmBeforeRecallOrDelete;
        set { _engine.Settings.ConfirmBeforeRecallOrDelete = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public bool EnableGlobalCaptureHotkey
    {
        get => _engine.Settings.EnableGlobalCaptureHotkey;
        set
        {
            _engine.Settings.EnableGlobalCaptureHotkey = value;
            OnPropertyChanged();
            _engine.SaveSettings();
            GlobalCaptureHotkeyChanged?.Invoke();
        }
    }

    public bool CaptureHideWindow
    {
        get => _engine.Settings.CaptureHideWindow;
        set { _engine.Settings.CaptureHideWindow = value; OnPropertyChanged(); _engine.SaveSettings(); }
    }

    public string UdpDiscoveryStatus => _engine.IsUdpDiscoveryListening
        ? LocalizationService.Instance.Format("Diagnostics.ListeningPort", _engine.Settings.DiscoveryPort)
        : LocalizationService.Instance.Format("Diagnostics.DiscoveryRestricted", _engine.DiscoveryError ?? LocalizationService.Instance["Diagnostics.DiscoveryOutboundOnly"]);

    public string TcpListenerStatus => _engine.IsTcpListening
        ? LocalizationService.Instance.Format("Diagnostics.ListeningPort", _engine.BoundTcpPort)
        : LocalizationService.Instance.Format("Diagnostics.TcpBlocked", _engine.TcpListenError ?? LocalizationService.Instance["Diagnostics.TcpBindFailed"]);

    public string RudpStatus => LocalizationService.Instance.Format("Diagnostics.RudpBound", _engine.BoundUdpTransportPort);
    public string DatabasePath => _engine.DatabasePath;

    // Shared & App-level Commands
    public ICommand SwitchTabCommand { get; }
    public ICommand SwitchRoomTabCommand { get; }
    public ICommand CloseRoomTabCommand { get; }
    public ICommand BackToPeersCommand { get; }
    public ICommand PopOutPeerCommand { get; }
    public ICommand ConnectPeerItemCommand { get; }
    public ICommand DisconnectPeerItemCommand { get; }
    public ICommand QuickToggleThemeCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand ToggleManualAddCommand { get; }
    public ICommand ResetChatFontSizeCommand { get; }
    public ICommand AddManualPeerCommand { get; }
    public ICommand OpenSaveFolderCommand { get; }
    public ICommand BrowseSaveFolderCommand { get; }
    public ICommand CopyMessageTextCommand { get; }
    public ICommand RecallMessageCommand { get; }
    public ICommand ResendMessageCommand { get; }
    public ICommand EditResendMessageCommand { get; }
    public ICommand DeleteLocalMessageCommand { get; }
    public ICommand ToggleReactionCommand { get; }
    public ICommand ReplyMessageCommand { get; }
    public ICommand EditMessageCommand { get; }
    public ICommand TogglePinMessageCommand { get; }
    public ICommand ToggleExpandMessageCommand { get; }
    public ICommand CopyCodeBlockCommand { get; }
    public ICommand SaveCodeBlockCommand { get; }
    public ICommand SaveMessageTextCommand { get; }
    public ICommand OpenLinkCommand { get; }
    public ICommand CopyLinkCommand { get; }
    public ICommand JumpToMessageCommand { get; }
    public ICommand PauseTransferCommand { get; }
    public ICommand ResumeTransferCommand { get; }
    public ICommand CopyImageCommand { get; }
    public ICommand CopyFileToClipboardCommand { get; }
    public ICommand CopyFilePathCommand { get; }
    public ICommand OpenImagePreviewCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand OpenContainingFolderCommand { get; }
    public ICommand CancelTransferCommand { get; }
    public ICommand RetryTransferCommand { get; }
    public ICommand RemoveTransferCommand { get; }
    public ICommand ClearFinishedTransfersCommand { get; }
    public ICommand ApproveTransferCommand { get; }
    public ICommand RejectTransferCommand { get; }
    public ICommand ApplyAccentCommand { get; }
    public ICommand RestartNetworkCommand { get; }
    public ICommand RefreshDiagnosticsCommand { get; }
    public ICommand CopyDiagnosticLogsCommand { get; }
    public ICommand ClearDiagnosticLogsCommand { get; }
    public ICommand RemoveOfflinePeerCommand { get; }
    public ICommand ResetBroadcastTuningCommand { get; }
    public ICommand AddBroadcastFilesCommand { get; }
    public ICommand ClearBroadcastFilesCommand { get; }
    public ICommand SendBroadcastCommand { get; }
    public ICommand RefreshMediaDevicesCommand { get; }
    public ICommand ToggleMediaTestCommand { get; }
    public ICommand TestSpeakerToneCommand { get; }
    public ICommand OpenDebugLogFolderCommand { get; }

    public MainViewModel(LanMessengerEngine engine, TrayAndToastService tray)
    {
        _engine = engine;
        _tray = tray;
        _dispatcher = WpfApp.Current.Dispatcher;
        CallManager = new CallManagerService(engine);
        Games = new GamesViewModel(engine, this);
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

        SwitchTabCommand = new RelayCommand(p =>
        {
            if (p is NavTab tab) CurrentTab = tab;
            else if (p is string s && Enum.TryParse<NavTab>(s, out var parsed)) CurrentTab = parsed;
        });

        SwitchRoomTabCommand = new RelayCommand(p =>
        {
            if (p is ChatRoomViewModel room)
            {
                ActiveRoom = room;
                if (!room.Peer.IsConnected && room.Peer.IsOnline && !room.Peer.IsManuallyDisconnected)
                    _ = room.ConnectAsync();
            }
        });

        CloseRoomTabCommand = new RelayCommand(p =>
        {
            if (p is ChatRoomViewModel room)
                CloseRoomTab(room);
        });

        BackToPeersCommand = new RelayCommand(() => IsCompactShowingPeerList = true);

        PopOutPeerCommand = new RelayCommand(p =>
        {
            var peer = p as PeerViewModel ?? SelectedPeer;
            if (peer is not null)
            {
                var room = GetOrCreateRoom(peer);
                PopOutRoom(room);
            }
        });

        ConnectPeerItemCommand = new AsyncRelayCommand(async p =>
        {
            if (p is PeerViewModel peer)
            {
                try
                {
                    await _engine.ConnectPeerAsync(peer.DeviceId);
                }
                catch (Exception ex)
                {
                    StatusBanner = LocalizationService.Instance.Format("Status.ConnectFailed", peer.EffectiveName, LocalizationService.Instance.TranslateCoreMessage(ex.Message));
                }
            }
        });

        DisconnectPeerItemCommand = new RelayCommand(p =>
        {
            if (p is PeerViewModel peer)
                _engine.DisconnectPeer(peer.DeviceId);
        });

        QuickToggleThemeCommand = new RelayCommand(() =>
        {
            int idx = Array.IndexOf(AvailableThemes, SelectedTheme);
            SelectedTheme = AvailableThemes[(idx + 1) % AvailableThemes.Length];
        });

        RescanCommand = new AsyncRelayCommand(async () =>
        {
            StatusBanner = LocalizationService.Instance["Status.ScanningPeers"];
            await _engine.RescanAsync();
            await Task.Delay(500);
            StatusBanner = LocalizationService.Instance.Format("Status.ScanCompleted", Peers.Count(p => p.IsOnline));
        });

        ToggleManualAddCommand = new RelayCommand(() => ShowManualAddBox = !ShowManualAddBox);
        ResetChatFontSizeCommand = new RelayCommand(() => ChatFontSize = 13.5);

        AddManualPeerCommand = new RelayCommand(() =>
        {
            string raw = ManualIpInput.Trim();
            if (string.IsNullOrWhiteSpace(raw)) return;
            var parts = raw.Split(':');
            string ip = parts[0].Trim();
            int tcp = parts.Length > 1 && int.TryParse(parts[1], out int p) ? p : 45679;
            var peer = _engine.AddManualPeer(ip, tcp, _engine.Settings.UdpTransportPort);
            ManualIpInput = string.Empty;
            ShowManualAddBox = false;
            var vm = Peers.FirstOrDefault(x => x.DeviceId == peer.DeviceId);
            if (vm is not null) SelectedPeer = vm;
            _ = _engine.ConnectPeerAsync(peer.DeviceId);
        });

        OpenSaveFolderCommand = new RelayCommand(() => OpenFolderInExplorer(DefaultSaveDirectory));
        BrowseSaveFolderCommand = new RelayCommand(BrowseSaveFolder);

        CopyMessageTextCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg && !string.IsNullOrEmpty(msg.Text) && !msg.IsRecalled)
            {
                WpfClipboard.SetText(msg.Text);
                StatusBanner = LocalizationService.Instance["Status.CopiedText"];
            }
        });

        RecallMessageCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not ChatMessageViewModel msg || !msg.CanRecall)
                return;

            if (ConfirmBeforeRecallOrDelete)
            {
                var owner = WpfApp.Current.MainWindow;
                var res = System.Windows.MessageBox.Show(
                    owner,
                    LocalizationService.Instance["Chat.ConfirmRecallPrompt"],
                    "AiLocalShare",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes) return;
            }

            if (msg.IsText)
                msg.RecalledDraftText = msg.Text;

            bool ok = await _engine.RecallMessageAsync(msg.Model.PeerDeviceId, msg.Id);
            if (ok)
                StatusBanner = LocalizationService.Instance["Status.RecalledSuccess"];
        });

        ResendMessageCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not ChatMessageViewModel msg || msg.IsRecalled)
                return;

            if (msg.IsFileOrImage)
            {
                RetryTransferCommand?.Execute(msg);
                return;
            }

            if (msg.IsText)
            {
                bool retryExisting = msg.IsTextFailed;
                try
                {
                    if (retryExisting)
                        await _engine.ResendFailedTextMessageAsync(msg.Model.PeerDeviceId, msg.Id);
                    else
                        await _engine.SendTextAsync(msg.Model.PeerDeviceId, msg.Text);
                    StatusBanner = string.Empty;
                }
                catch (Exception ex)
                {
                    StatusBanner = LocalizationService.Instance.Format("Status.SendMessageFailed", LocalizationService.Instance.TranslateCoreMessage(ex.Message));
                    if (retryExisting && _rooms.TryGetValue(msg.Model.PeerDeviceId, out var r))
                        r.RefreshMessageDelivery(msg.Id);
                }
            }
        });

        EditResendMessageCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg && msg.CanEditResend && _rooms.TryGetValue(msg.Model.PeerDeviceId, out var r))
                r.EditAndResendMessage(msg);
        });

        DeleteLocalMessageCommand = new RelayCommand(p =>
        {
            if (p is not ChatMessageViewModel msg)
                return;

            if (ConfirmBeforeRecallOrDelete)
            {
                var owner = WpfApp.Current.MainWindow;
                var res = System.Windows.MessageBox.Show(
                    owner,
                    LocalizationService.Instance["Chat.ConfirmDeletePrompt"],
                    "AiLocalShare",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (res != MessageBoxResult.Yes) return;
            }

            if (_engine.DeleteMessageLocally(msg.Model.PeerDeviceId, msg.Id))
                StatusBanner = LocalizationService.Instance["Status.DeletedLocalSuccess"];
        });

        ToggleReactionCommand = new AsyncRelayCommand(async p =>
        {
            if (p is ReactionPillViewModel pill)
            {
                if (_rooms.TryGetValue(pill.ParentMessage.Model.PeerDeviceId, out var r))
                    await r.ToggleReactionAsync(pill.ParentMessage, pill.Emoji);
                else
                {
                    string next = pill.IsMine ? string.Empty : pill.Emoji;
                    await _engine.SetMessageReactionAsync(pill.ParentMessage.Model.PeerDeviceId, pill.ParentMessage.Id, next);
                }
            }
        });

        ReplyMessageCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg && _rooms.TryGetValue(msg.Model.PeerDeviceId, out var r))
                r.BeginReply(msg);
        });

        EditMessageCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg && _rooms.TryGetValue(msg.Model.PeerDeviceId, out var r))
                r.BeginEdit(msg);
        });

        TogglePinMessageCommand = new AsyncRelayCommand(async p =>
        {
            if (p is ChatMessageViewModel msg && msg.CanPin)
                await _engine.SetMessagePinnedAsync(msg.Model.PeerDeviceId, msg.Id, !msg.IsPinned);
        });

        ToggleExpandMessageCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg)
                msg.IsExpanded = !msg.IsExpanded;
        });

        CopyCodeBlockCommand = new RelayCommand(p =>
        {
            string? text = p switch
            {
                ChatSegmentViewModel seg => seg.Text,
                string s => s,
                _ => null
            };
            if (!string.IsNullOrEmpty(text))
            {
                try
                {
                    System.Windows.Clipboard.SetText(text);
                    StatusBanner = "已複製程式碼到剪貼簿";
                }
                catch { }
            }
        });

        SaveCodeBlockCommand = new RelayCommand(p =>
        {
            if (p is not ChatSegmentViewModel seg) return;
            string ext = seg.Language.ToLowerInvariant() switch
            {
                "cs" or "csharp" => ".cs",
                "json" => ".json",
                "xml" or "xaml" => ".xml",
                "py" or "python" => ".py",
                "js" => ".js",
                "ts" => ".ts",
                "ps1" or "powershell" => ".ps1",
                "sql" => ".sql",
                "md" => ".md",
                _ => ".txt"
            };
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"snippet_{DateTime.Now:yyyyMMdd_HHmmss}{ext}",
                Filter = $"Code (*{ext})|*{ext}|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                try { File.WriteAllText(dlg.FileName, seg.Text); } catch { }
            }
        });

        SaveMessageTextCommand = new RelayCommand(p =>
        {
            if (p is not ChatMessageViewModel msg || string.IsNullOrEmpty(msg.Text)) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"message_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
                Filter = "Text (*.txt)|*.txt|Markdown (*.md)|*.md|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                try { File.WriteAllText(dlg.FileName, msg.Text); } catch { }
            }
        });

        OpenLinkCommand = new RelayCommand(p =>
        {
            string? url = p switch
            {
                ChatLinkItem li => li.Url,
                string s => s,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
                catch { }
            }
        });

        CopyLinkCommand = new RelayCommand(p =>
        {
            string? url = p switch
            {
                ChatLinkItem li => li.Url,
                string s => s,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(url))
            {
                try { System.Windows.Clipboard.SetText(url); } catch { }
            }
        });

        JumpToMessageCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg && _rooms.TryGetValue(msg.Model.PeerDeviceId, out var r))
                r.JumpToMessage(msg.Id);
            else if (p is ChatLinkItem li && ActiveRoom is not null)
                ActiveRoom.JumpToMessage(li.MessageId);
        });

        PauseTransferCommand = new AsyncRelayCommand(async p =>
        {
            string? id = p switch
            {
                ChatMessageViewModel m => m.TransferId,
                TransferViewModel t => t.TransferId,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(id))
                await _engine.PauseTransferAsync(id);
        });

        ResumeTransferCommand = new AsyncRelayCommand(async p =>
        {
            string? id = p switch
            {
                ChatMessageViewModel m => m.TransferId,
                TransferViewModel t => t.TransferId,
                _ => null
            };
            string? peerId = p switch
            {
                ChatMessageViewModel m => m.Model.PeerDeviceId,
                TransferViewModel t => t.Model.PeerDeviceId,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(id))
                await _engine.ResumeTransferAsync(id, peerId);
        });

        CopyImageCommand = new RelayCommand(p =>
        {
            if (p is ChatMessageViewModel msg && !string.IsNullOrWhiteSpace(msg.LocalFilePath) && File.Exists(msg.LocalFilePath))
            {
                try
                {
                    var bmp = new BitmapImage(new Uri(msg.LocalFilePath, UriKind.Absolute));
                    WpfClipboard.SetImage(bmp);
                    StatusBanner = LocalizationService.Instance["Status.CopiedImage"];
                }
                catch { }
            }
        });

        OpenFileCommand = new RelayCommand(p =>
        {
            string? path = ExtractPath(p);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                Process.Start("explorer.exe", path);
            else
                StatusBanner = LocalizationService.Instance["Status.FileNotFound"];
        });

        OpenContainingFolderCommand = new RelayCommand(p =>
        {
            string? path = ExtractPath(p);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(Path.GetDirectoryName(path) ?? ""))
                OpenFolderInExplorer(Path.GetDirectoryName(path)!);
            else
                OpenFolderInExplorer(DefaultSaveDirectory);
        });

        CopyFileToClipboardCommand = new RelayCommand(p =>
        {
            string? path = ExtractPath(p);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                WpfClipboard.SetFileDropList(new StringCollection { path });
                StatusBanner = LocalizationService.Instance["Status.CopiedFile"];
            }
            else
            {
                StatusBanner = LocalizationService.Instance["Status.FileNotFoundCannotCopy"];
            }
        });

        CopyFilePathCommand = new RelayCommand(p =>
        {
            string? path = ExtractPath(p);
            if (!string.IsNullOrWhiteSpace(path))
            {
                WpfClipboard.SetText(path);
                StatusBanner = LocalizationService.Instance["Status.CopiedPath"];
            }
        });

        OpenImagePreviewCommand = new RelayCommand(p =>
        {
            string? path = ExtractPath(p);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var win = new ImagePreviewWindow(path) { Owner = WpfApp.Current.MainWindow };
                win.Show();
            }
        });

        CancelTransferCommand = new AsyncRelayCommand(async p =>
        {
            string? id = p switch
            {
                ChatMessageViewModel m => m.TransferId,
                TransferViewModel t => t.TransferId,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(id))
                await _engine.CancelTransferAsync(id);
        });

        RemoveTransferCommand = new RelayCommand(p =>
        {
            if (p is not TransferViewModel t || !t.CanRemove)
                return;

            var loc = LocalizationService.Instance;
            var existingFiles = ConfirmDeleteDialog.GetExistingFilePaths([t.LocalPath]);
            var result = ConfirmDeleteDialog.Show(
                WpfApp.Current?.MainWindow,
                loc["Transfers.RemoveConfirmTitle"],
                loc.Format("Transfers.RemoveConfirmMessage", t.FileDisplayName),
                confirmText: loc["ClearDialog.Delete"],
                deletableLocalFileCount: existingFiles.Count);

            if (!result.Confirmed) return;

            _engine.DeleteTransfer(t.TransferId);
            Transfers.Remove(t);

            if (result.DeleteLocalFiles && existingFiles.Count > 0)
            {
                var (deleted, failed) = ConfirmDeleteDialog.TryDeleteFiles(existingFiles);
                StatusBanner = failed > 0
                    ? loc.Format("ClearDialog.DeletedWithErrors", deleted, failed)
                    : loc.Format("ClearDialog.RemovedWithFiles", 1, deleted);
            }
            else
            {
                StatusBanner = loc.Format("Transfers.RemovedSingleStatus", t.FileDisplayName);
            }
            CommandManager.InvalidateRequerySuggested();
        });

        ClearFinishedTransfersCommand = new RelayCommand(() =>
        {
            var targets = Transfers.Where(t => t.CanRemove).ToList();
            if (targets.Count == 0) return;

            var loc = LocalizationService.Instance;
            var existingFiles = ConfirmDeleteDialog.GetExistingFilePaths(targets.Select(t => t.LocalPath));
            var result = ConfirmDeleteDialog.Show(
                WpfApp.Current?.MainWindow,
                loc["Transfers.ClearConfirmTitle"],
                loc.Format("Transfers.ClearConfirmMessage", targets.Count),
                confirmText: loc["ClearDialog.Clear"],
                deletableLocalFileCount: existingFiles.Count);

            if (!result.Confirmed) return;

            _engine.ClearFinishedTransfers();
            foreach (var t in targets)
                Transfers.Remove(t);

            if (result.DeleteLocalFiles && existingFiles.Count > 0)
            {
                var (deleted, failed) = ConfirmDeleteDialog.TryDeleteFiles(existingFiles);
                StatusBanner = failed > 0
                    ? loc.Format("ClearDialog.DeletedWithErrors", deleted, failed)
                    : loc.Format("ClearDialog.RemovedWithFiles", targets.Count, deleted);
            }
            else
            {
                StatusBanner = loc.Format("Transfers.ClearedStatus", targets.Count);
            }
            CommandManager.InvalidateRequerySuggested();
        }, () => Transfers.Any(t => t.CanRemove));

        RetryTransferCommand = new AsyncRelayCommand(async p =>
        {
            string? peerId = p switch
            {
                ChatMessageViewModel m => m.Model.PeerDeviceId,
                TransferViewModel t => t.Model.PeerDeviceId,
                _ => null
            };
            string? path = ExtractPath(p);
            if (string.IsNullOrWhiteSpace(peerId) || string.IsNullOrWhiteSpace(path))
                return;

            if (!File.Exists(path) && !Directory.Exists(path))
            {
                StatusBanner = LocalizationService.Instance["Status.OriginalFileNotFound"];
                return;
            }

            try
            {
                StatusBanner = LocalizationService.Instance.Format("Status.Resending", Path.GetFileName(path));
                await _engine.SendFilesOrFoldersAsync(peerId, [path]);
                StatusBanner = string.Empty;
            }
            catch (Exception ex)
            {
                StatusBanner = LocalizationService.Instance.Format("Status.ResendFailed", LocalizationService.Instance.TranslateCoreMessage(ex.Message));
            }
        });

        ApproveTransferCommand = new AsyncRelayCommand(async p =>
        {
            if (p is ChatMessageViewModel m && m.TransferId is not null)
                await _engine.ApproveIncomingTransferAsync(m.TransferId, true);
        });

        RejectTransferCommand = new AsyncRelayCommand(async p =>
        {
            if (p is ChatMessageViewModel m && m.TransferId is not null)
                await _engine.ApproveIncomingTransferAsync(m.TransferId, false);
        });

        ApplyAccentCommand = new RelayCommand(p =>
        {
            if (p is string hex) SelectedAccent = hex;
        });

        RestartNetworkCommand = new RelayCommand(() =>
        {
            _engine.Stop();
            _engine.Start();
            RefreshDiagnostics();
            StatusBanner = LocalizationService.Instance["Status.NetworkRestarted"];
        });

        RefreshDiagnosticsCommand = new RelayCommand(() =>
        {
            RefreshDiagnostics();
            _engine.LogNetworkCapabilitySummary("refresh");
        });

        CopyDiagnosticLogsCommand = new RelayCommand(() =>
        {
            try
            {
                if (_diagDirty)
                    RefreshDiagnosticLogsText();
                if (!string.IsNullOrEmpty(DiagnosticLogsText))
                {
                    System.Windows.Clipboard.SetText(DiagnosticLogsText);
                    StatusBanner = LocalizationService.Instance["Diagnostics.LogsCopied"];
                }
            }
            catch
            {
                // Clipboard may be temporarily locked by another process
            }
        });

        ClearDiagnosticLogsCommand = new RelayCommand(() =>
        {
            _engine.ClearDiagnostics();
            lock (_diagLock)
            {
                _diagBuffer.Clear();
                _diagDirty = false;
            }
            DiagnosticLogsText = string.Empty;
        });

        RemoveOfflinePeerCommand = new RelayCommand(p =>
        {
            if (p is not PeerViewModel vm) return;
            if (!_engine.RemoveOfflinePeer(vm.DeviceId)) return;
            Peers.Remove(vm);
            if (_rooms.Remove(vm.DeviceId, out var room))
            {
                OpenRooms.Remove(room);
                room.Dispose();
            }
            RefreshFilteredPeers();
        });

        ResetBroadcastTuningCommand = new RelayCommand(() =>
        {
            var d = BroadcastRudpTuning.Default;
            _engine.Settings.BroadcastRateLimitKBps = 96;
            _engine.Settings.BroadcastMinCwnd = d.MinCwnd;
            _engine.Settings.BroadcastInitialCwnd = d.InitialCwnd;
            _engine.Settings.BroadcastMaxCwnd = d.MaxCwnd;
            _engine.Settings.BroadcastMinRtoMs = d.MinRtoMs;
            _engine.Settings.BroadcastMaxRtoMs = d.MaxRtoMs;
            _engine.Settings.BroadcastRtoMarginMs = d.RtoMarginMs;
            _engine.SaveSettings();
            OnPropertyChanged(nameof(BroadcastRateLimitKBps));
            OnPropertyChanged(nameof(BroadcastMinCwnd));
            OnPropertyChanged(nameof(BroadcastInitialCwnd));
            OnPropertyChanged(nameof(BroadcastMaxCwnd));
            OnPropertyChanged(nameof(BroadcastMinRtoMs));
            OnPropertyChanged(nameof(BroadcastMaxRtoMs));
            OnPropertyChanged(nameof(BroadcastRtoMarginMs));
        });

        AddBroadcastFilesCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = LocalizationService.Instance["Dialog.BroadcastFilesTitle"] };
            if (dlg.ShowDialog() == true)
            {
                foreach (string f in dlg.FileNames)
                    if (!BroadcastQueuedPaths.Contains(f)) BroadcastQueuedPaths.Add(f);
            }
        });

        ClearBroadcastFilesCommand = new RelayCommand(() => BroadcastQueuedPaths.Clear());
        SendBroadcastCommand = new AsyncRelayCommand(SendBroadcastAsync);
        RefreshMediaDevicesCommand = new RelayCommand(RefreshMediaDevicesAndCapabilities);
        ToggleMediaTestCommand = new RelayCommand(() =>
        {
            if (IsTestingMediaDevices)
            {
                CallManager.StopSettingsPreview();
                IsTestingMediaDevices = false;
            }
            else
            {
                CallManager.StartSettingsPreview(_engine.Settings.PreferredCameraId, _engine.Settings.PreferredMicId);
                IsTestingMediaDevices = true;
            }
        });
        TestSpeakerToneCommand = new RelayCommand(() => AudioEnginePipeline.PlayTestTone());
        OpenDebugLogFolderCommand = new RelayCommand(() =>
        {
            string logFile = _engine.FileLogger.CurrentLogFilePath;
            if (File.Exists(logFile))
                Process.Start("explorer.exe", $"/select,\"{logFile}\"");
            else
                OpenFolderInExplorer(_engine.FileLogger.LogDirectory);
        });

        CallManager.IncomingCallArrived += (peerId, invite) =>
        {
            _incomingCallToast?.DismissWithoutAction();
            string sub = invite.VideoEnabled
                ? LocalizationService.Instance["Call.IncomingVideoSubtitle"]
                : LocalizationService.Instance["Call.IncomingAudioSubtitle"];

            _incomingCallToast = new IncomingCallToastWindow(
                CallManager.RemoteDisplayName,
                CallManager.RemoteInitials,
                sub,
                isVideoCall: invite.VideoEnabled,
                onAccept: async withVideo =>
                {
                    try
                    {
                        var mw = WpfApp.Current.MainWindow;
                        if (mw is not null)
                        {
                            if (!mw.IsVisible) mw.Show();
                            if (mw.WindowState == WindowState.Minimized) mw.WindowState = WindowState.Normal;
                            mw.Activate();
                        }

                        var peerVm = Peers.FirstOrDefault(p => string.Equals(p.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
                        if (peerVm is not null)
                        {
                            CurrentTab = NavTab.Chat;
                            ActivateRoomForPeer(peerVm);
                            if (ActiveRoom is not null)
                                ActiveRoom.ActiveSubTab = RoomSubTab.Video;
                        }
                        await CallManager.AcceptIncomingCallAsync(withVideo);
                    }
                    catch (Exception ex)
                    {
                        _engine.FileLogger.WriteException("ToastOnAccept", ex);
                    }
                },
                onDecline: async () =>
                {
                    try { await CallManager.RejectIncomingCallAsync(); }
                    catch (Exception ex) { _engine.FileLogger.WriteException("ToastOnDecline", ex); }
                });
            _incomingCallToast.Show();
        };

        CallManager.CallStateChanged += (_, state) =>
        {
            if (state != CallState.IncomingRinging)
            {
                _incomingCallToast?.DismissWithoutAction();
                _incomingCallToast = null;
            }
        };

        CallManager.CallToastNotice += msg => StatusBanner = msg;

        // Engine event subscriptions
        _engine.PeerUpdated += peer => _dispatcher.BeginInvoke(() => UpsertPeer(peer));
        _engine.PeerMerged += (oldId, newId) => _dispatcher.BeginInvoke(() => OnPeerMerged(oldId, newId));
        _engine.MessageReceived += msg => _dispatcher.BeginInvoke(() => OnEngineMessageReceived(msg));
        _engine.MessageQueued += msg =>
        {
            if (_dispatcher.CheckAccess()) OnEngineMessageQueued(msg);
            else _dispatcher.BeginInvoke(() => OnEngineMessageQueued(msg));
        };
        _engine.MessageStateChanged += (peerId, msgId) =>
        {
            if (_dispatcher.CheckAccess()) OnEngineMessageDelivered(peerId, msgId);
            else _dispatcher.BeginInvoke(() => OnEngineMessageDelivered(peerId, msgId));
        };
        _engine.MessageDelivered += (peerId, msgId) => _dispatcher.BeginInvoke(() => OnEngineMessageDelivered(peerId, msgId));
        _engine.MessageRecalled += (peerId, msgId) => _dispatcher.BeginInvoke(() => OnEngineMessageRecalled(peerId, msgId));
        _engine.MessageDeletedLocally += (peerId, msgId) => _dispatcher.BeginInvoke(() => OnEngineMessageDeletedLocally(peerId, msgId));
        _engine.MessageReactionUpdated += (peerId, msgId) => _dispatcher.BeginInvoke(() => OnEngineMessageReactionUpdated(peerId, msgId));
        _engine.MessageEdited += (peerId, msgId) => _dispatcher.BeginInvoke(() => OnEngineMessageEdited(peerId, msgId));
        _engine.MessagePinUpdated += (peerId, msgId) => _dispatcher.BeginInvoke(() => OnEngineMessagePinUpdated(peerId, msgId));
        _engine.TransferAdded += item =>
        {
            var snap = CloneTransferSnapshot(item);
            _dispatcher.BeginInvoke(() => UpsertTransfer(snap));
        };
        _engine.TransferUpdated += item =>
        {
            var snap = CloneTransferSnapshot(item);
            _dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => UpsertTransfer(snap));
        };
        _diagFlushTimer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromMilliseconds(300),
            System.Windows.Threading.DispatcherPriority.Background,
            (_, _) =>
            {
                if (_diagDirty && IsDiagnosticsTab)
                    RefreshDiagnosticLogsText();
            },
            _dispatcher);
        _diagFlushTimer.Stop();

        _engine.DiagnosticLogged += evt =>
        {
            lock (_diagLock)
            {
                _diagBuffer.AddFirst(evt);
                while (_diagBuffer.Count > 200)
                    _diagBuffer.RemoveLast();
            }
            _diagDirty = true;
        };

        foreach (var peer in _engine.GetPeers())
        {
            var vm = UpsertPeer(peer);
            var last = _engine.GetChatHistory(peer.DeviceId).LastOrDefault();
            vm.UpdateLastMessage(last);
        }

        foreach (var transfer in _engine.GetRecentTransfers())
            Transfers.Add(new TransferViewModel(transfer));
        lock (_diagLock)
        {
            foreach (var evt in _engine.GetDiagnostics().Reverse())
            {
                _diagBuffer.AddLast(evt);
                if (_diagBuffer.Count >= 200) break;
            }
        }
        _diagDirty = true;
        RefreshDiagnosticLogsText();

        RefreshDiagnostics();
    }

    public AppSettings Settings => _engine.Settings;

    private bool _isTestingMediaDevices;
    public bool IsTestingMediaDevices
    {
        get => _isTestingMediaDevices;
        set
        {
            if (SetProperty(ref _isTestingMediaDevices, value))
                OnPropertyChanged(nameof(MediaTestButtonLabel));
        }
    }

    public string MediaTestButtonLabel => IsTestingMediaDevices
        ? LocalizationService.Instance["Settings.MediaStopTest"]
        : LocalizationService.Instance["Settings.MediaStartTest"];

    public string SelectedCameraId
    {
        get => _engine.Settings.PreferredCameraId;
        set
        {
            if (_engine.Settings.PreferredCameraId != (value ?? string.Empty))
            {
                _engine.Settings.PreferredCameraId = value ?? string.Empty;
                _engine.SaveSettings();
                OnPropertyChanged();
                if (IsTestingMediaDevices)
                    CallManager.StartSettingsPreview(_engine.Settings.PreferredCameraId, _engine.Settings.PreferredMicId);
            }
        }
    }

    public string SelectedMicId
    {
        get => _engine.Settings.PreferredMicId;
        set
        {
            if (_engine.Settings.PreferredMicId != (value ?? string.Empty))
            {
                _engine.Settings.PreferredMicId = value ?? string.Empty;
                _engine.SaveSettings();
                OnPropertyChanged();
                if (IsTestingMediaDevices)
                    CallManager.StartSettingsPreview(_engine.Settings.PreferredCameraId, _engine.Settings.PreferredMicId);
            }
        }
    }

    public string SelectedSpeakerId
    {
        get => _engine.Settings.PreferredSpeakerId;
        set
        {
            if (_engine.Settings.PreferredSpeakerId != (value ?? string.Empty))
            {
                _engine.Settings.PreferredSpeakerId = value ?? string.Empty;
                _engine.SaveSettings();
                OnPropertyChanged();
            }
        }
    }

    public MediaTransportProtocol SelectedMediaTransport
    {
        get => _engine.Settings.MediaTransport;
        set { if (_engine.Settings.MediaTransport != value) { _engine.Settings.MediaTransport = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public VideoCodecType SelectedVideoCodec
    {
        get => _engine.Settings.PreferredVideoCodec;
        set { if (_engine.Settings.PreferredVideoCodec != value) { _engine.Settings.PreferredVideoCodec = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public AudioCodecType SelectedAudioCodec
    {
        get => _engine.Settings.PreferredAudioCodec;
        set { if (_engine.Settings.PreferredAudioCodec != value) { _engine.Settings.PreferredAudioCodec = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public VideoResolutionPreset SelectedVideoResolution
    {
        get => _engine.Settings.VideoResolution;
        set { if (_engine.Settings.VideoResolution != value) { _engine.Settings.VideoResolution = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public int SelectedVideoFps
    {
        get => _engine.Settings.VideoFps;
        set { if (_engine.Settings.VideoFps != value) { _engine.Settings.VideoFps = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public int VideoBitrateKbps
    {
        get => _engine.Settings.VideoBitrateKbps;
        set { int v = Math.Clamp(value, 300, 15000); if (_engine.Settings.VideoBitrateKbps != v) { _engine.Settings.VideoBitrateKbps = v; _engine.SaveSettings(); OnPropertyChanged(); OnPropertyChanged(nameof(VideoBitrateLabel)); } }
    }

    public string VideoBitrateLabel => $"{VideoBitrateKbps} kbps";

    public int AudioBitrateKbps
    {
        get => _engine.Settings.AudioBitrateKbps;
        set { int v = Math.Clamp(value, 16, 256); if (_engine.Settings.AudioBitrateKbps != v) { _engine.Settings.AudioBitrateKbps = v; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool EnableHardwareAccel
    {
        get => _engine.Settings.EnableHardwareAccel;
        set { if (_engine.Settings.EnableHardwareAccel != value) { _engine.Settings.EnableHardwareAccel = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool EnableAudioAec
    {
        get => _engine.Settings.EnableAudioAec;
        set { if (_engine.Settings.EnableAudioAec != value) { _engine.Settings.EnableAudioAec = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool EnableAdaptiveBitrate
    {
        get => _engine.Settings.EnableAdaptiveBitrate;
        set { if (_engine.Settings.EnableAdaptiveBitrate != value) { _engine.Settings.EnableAdaptiveBitrate = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool MirrorLocalPreview
    {
        get => _engine.Settings.MirrorLocalPreview;
        set { if (_engine.Settings.MirrorLocalPreview != value) { _engine.Settings.MirrorLocalPreview = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool PushToTalkEnabled
    {
        get => _engine.Settings.PushToTalkEnabled;
        set { if (_engine.Settings.PushToTalkEnabled != value) { _engine.Settings.PushToTalkEnabled = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool ShareSystemAudioDefault
    {
        get => _engine.Settings.ShareSystemAudioDefault;
        set { if (_engine.Settings.ShareSystemAudioDefault != value) { _engine.Settings.ShareSystemAudioDefault = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public double SystemAudioVolume
    {
        get => _engine.Settings.SystemAudioVolume;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 2), 0.0, 2.0);
            if (Math.Abs(_engine.Settings.SystemAudioVolume - clamped) < 0.01) return;
            _engine.Settings.SystemAudioVolume = clamped;
            CallManager.SetSystemAudioVolume(clamped);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SystemAudioVolumeLabel));
        }
    }

    public string SystemAudioVolumeLabel => $"{Math.Round(SystemAudioVolume * 100)}%";

    public int MediaUdpPort
    {
        get => _engine.Settings.MediaUdpPort;
        set { if (value is > 0 and <= 65535 && _engine.Settings.MediaUdpPort != value) { _engine.Settings.MediaUdpPort = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public int MediaTcpPort
    {
        get => _engine.Settings.MediaTcpPort;
        set { if (value is > 0 and <= 65535 && _engine.Settings.MediaTcpPort != value) { _engine.Settings.MediaTcpPort = value; _engine.SaveSettings(); OnPropertyChanged(); } }
    }

    public bool EnableDebugLog
    {
        get => _engine.Settings.EnableDebugLog;
        set
        {
            if (_engine.Settings.EnableDebugLog != value)
            {
                _engine.Settings.EnableDebugLog = value;
                _engine.SaveSettings();
                if (value) _engine.FileLogger.Write("SYS", "Debug file logging enabled by user.");
                OnPropertyChanged();
            }
        }
    }

    public string DebugLogFilePath => _engine.FileLogger.CurrentLogFilePath;

    public void RefreshMediaDevicesAndCapabilities()
    {
        _ = Task.Run(() =>
        {
            var cams = WindowsMediaProbe.EnumerateCameras();
            var mics = WindowsMediaProbe.EnumerateAudioDevices(MediaDeviceKind.Microphone);
            var spks = WindowsMediaProbe.EnumerateAudioDevices(MediaDeviceKind.Speaker);
            var caps = WindowsMediaProbe.ProbeNativeCodecs();

            _dispatcher.BeginInvoke(() =>
            {
                AvailableCameras.Clear();
                foreach (var c in cams) AvailableCameras.Add(c);
                if (string.IsNullOrEmpty(SelectedCameraId) && AvailableCameras.Count > 0)
                {
                    _engine.Settings.PreferredCameraId = AvailableCameras[0].Id;
                    OnPropertyChanged(nameof(SelectedCameraId));
                }

                AvailableMicrophones.Clear();
                foreach (var m in mics) AvailableMicrophones.Add(m);
                if (string.IsNullOrEmpty(SelectedMicId) && AvailableMicrophones.Count > 0)
                {
                    _engine.Settings.PreferredMicId = AvailableMicrophones[0].Id;
                    OnPropertyChanged(nameof(SelectedMicId));
                }

                AvailableSpeakers.Clear();
                foreach (var s in spks) AvailableSpeakers.Add(s);
                if (string.IsNullOrEmpty(SelectedSpeakerId) && AvailableSpeakers.Count > 0)
                {
                    _engine.Settings.PreferredSpeakerId = AvailableSpeakers[0].Id;
                    OnPropertyChanged(nameof(SelectedSpeakerId));
                }

                NativeCodecCapabilities.Clear();
                foreach (var cap in caps) NativeCodecCapabilities.Add(cap);
            });
        });
    }

    public void AdjustChatFontSize(double delta) => ChatFontSize += delta;

    public ChatRoomViewModel GetOrCreateRoom(PeerViewModel peer)
    {
        if (_rooms.TryGetValue(peer.DeviceId, out var existing))
            return existing;

        var room = new ChatRoomViewModel(peer, _engine, this);
        _rooms[peer.DeviceId] = room;
        return room;
    }

    public void ActivateRoomForPeer(PeerViewModel peer)
    {
        var room = GetOrCreateRoom(peer);
        if (!OpenRooms.Contains(room))
            OpenRooms.Add(room);

        ActiveRoom = room;
        IsCompactShowingPeerList = false;
        if (!peer.IsConnected && peer.IsOnline && !peer.IsManuallyDisconnected)
            _ = room.ConnectAsync();
    }

    public void CloseRoomTab(ChatRoomViewModel room)
    {
        int idx = OpenRooms.IndexOf(room);
        if (idx < 0) return;
        OpenRooms.RemoveAt(idx);

        if (ReferenceEquals(ActiveRoom, room))
        {
            ActiveRoom = OpenRooms.Count > 0
                ? OpenRooms[Math.Min(idx, OpenRooms.Count - 1)]
                : null;
            if (ActiveRoom is null)
            {
                _selectedPeer = null;
                OnPropertyChanged(nameof(SelectedPeer));
            }
        }
    }

    public void PopOutRoom(ChatRoomViewModel room)
    {
        if (_poppedWindows.TryGetValue(room.PeerDeviceId, out var existingWin))
        {
            if (existingWin.WindowState == WindowState.Minimized)
                existingWin.WindowState = WindowState.Normal;
            existingWin.Activate();
            existingWin.Focus();
            return;
        }

        var win = new ChatRoomWindow(room);
        _poppedWindows[room.PeerDeviceId] = win;
        win.Closed += (_, _) => _poppedWindows.Remove(room.PeerDeviceId);
        win.Activated += (_, _) => _engine.MarkPeerRead(room.PeerDeviceId);
        win.Show();

        if (!room.Peer.IsConnected && room.Peer.IsOnline && !room.Peer.IsManuallyDisconnected)
            _ = room.ConnectAsync();
    }

    public void OpenWhiteboardForPeer(string peerDeviceId)
    {
        if (_whiteboardWindows.TryGetValue(peerDeviceId, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        ChatRoomViewModel? room = null;
        if (!_rooms.TryGetValue(peerDeviceId, out room))
        {
            var peer = Peers.FirstOrDefault(p => p.DeviceId == peerDeviceId);
            if (peer is not null)
            {
                ActivateRoomForPeer(peer);
                _rooms.TryGetValue(peerDeviceId, out room);
            }
        }

        WhiteboardViewModel wbVm = room is not null
            ? room.GetOrCreateWhiteboard()
            : new WhiteboardViewModel(peerDeviceId, "本機草稿白板", _engine);

        var win = new WhiteboardWindow(wbVm, _engine);
        _whiteboardWindows[peerDeviceId] = win;
        win.Closed += (_, _) => _whiteboardWindows.Remove(peerDeviceId);
        win.Show();
    }

    public async Task TriggerGlobalScreenshotToWhiteboardAsync(bool regionMode)
    {
        var result = await ScreenCaptureService.CaptureAsync(regionMode, countdownSeconds: 0, CaptureHideWindow);
        if (result is null) return;

        // If user has an independent WhiteboardWindow open, route there; otherwise switch active room to Whiteboard tab!
        if (ActiveRoom is not null && !_whiteboardWindows.ContainsKey(ActiveRoom.PeerDeviceId))
        {
            CurrentTab = NavTab.Chat;
            ActiveRoom.IsWhiteboardOpen = true;
            var wbVm = ActiveRoom.GetOrCreateWhiteboard();
            await _dispatcher.InvokeAsync(async () =>
            {
                await wbVm.RequestScreenshotPasteAsync(result.PngBytes, result.PixelWidth, result.PixelHeight);
            });
            return;
        }

        string targetId = ActiveRoom?.PeerDeviceId
            ?? _whiteboardWindows.Keys.FirstOrDefault()
            ?? SelectedPeer?.DeviceId
            ?? "local-scratch";

        if (!_whiteboardWindows.ContainsKey(targetId))
            OpenWhiteboardForPeer(targetId);

        if (_whiteboardWindows.TryGetValue(targetId, out var wbWin))
        {
            if (wbWin.WindowState == WindowState.Minimized)
                wbWin.WindowState = WindowState.Normal;
            wbWin.Activate();
            await wbWin.BoardControl.PasteCapturedScreenshotAsync(result.PngBytes, result.PixelWidth, result.PixelHeight);
        }
    }

    public void CloseAllPoppedWindows()
    {
        foreach (var win in _poppedWindows.Values.ToList())
            win.Close();
        _poppedWindows.Clear();

        foreach (var win in _whiteboardWindows.Values.ToList())
            win.Close();
        _whiteboardWindows.Clear();
    }

    public void SelectPeerById(string peerDeviceId)
    {
        CurrentTab = NavTab.Chat;
        var found = Peers.FirstOrDefault(p => p.DeviceId == peerDeviceId);
        if (found is null)
        {
            var model = _engine.GetPeers().FirstOrDefault(p => p.DeviceId == peerDeviceId);
            if (model is not null)
                found = UpsertPeer(model);
        }

        if (found is not null)
        {
            SelectedPeer = found;
            ActivateRoomForPeer(found);
        }
    }

    private static string? ExtractPath(object? p) => p switch
    {
        ChatMessageViewModel m => m.LocalFilePath,
        TransferViewModel t => t.LocalPath,
        string s => s,
        _ => null
    };

    private async Task SendBroadcastAsync()
    {
        var targets = Peers.Where(p => p.IsSelectedForBroadcast).ToList();
        if (targets.Count == 0)
        {
            StatusBanner = LocalizationService.Instance["Status.BroadcastSelectPeer"];
            return;
        }

        string text = BroadcastText.Trim();
        var files = BroadcastQueuedPaths.ToList();
        if (string.IsNullOrEmpty(text) && files.Count == 0)
        {
            StatusBanner = LocalizationService.Instance["Status.BroadcastEmptyContent"];
            return;
        }

        StatusBanner = LocalizationService.Instance.Format("Status.Broadcasting", targets.Count);
        int success = 0;
        foreach (var peer in targets)
        {
            try
            {
                if (!string.IsNullOrEmpty(text))
                    await _engine.SendTextAsync(peer.DeviceId, text);
                if (files.Count > 0)
                    await _engine.SendFilesOrFoldersAsync(peer.DeviceId, files);
                success++;
            }
            catch { }
        }

        BroadcastText = string.Empty;
        BroadcastQueuedPaths.Clear();
        StatusBanner = LocalizationService.Instance.Format("Status.BroadcastDone", success, targets.Count);
    }

    private void BrowseSaveFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = LocalizationService.Instance["Dialog.SelectSaveFolderTitle"],
            InitialDirectory = Directory.Exists(DefaultSaveDirectory) ? DefaultSaveDirectory : null
        };
        if (dlg.ShowDialog() == true)
            DefaultSaveDirectory = dlg.FolderName;
    }

    private static void OpenFolderInExplorer(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }
        catch { }
    }

    private void SaveAndBroadcast()
    {
        _engine.SaveSettings();
        _ = _engine.RescanAsync();
    }

    private PeerViewModel UpsertPeer(PeerInfo peer)
    {
        var existing = Peers.FirstOrDefault(p => p.DeviceId == peer.DeviceId);
        if (existing is null)
        {
            existing = new PeerViewModel(peer);
            Peers.Add(existing);
        }
        else
        {
            existing.UpdateFrom(peer);
        }

        RefreshFilteredPeers();
        OnPropertyChanged(nameof(OtherUnreadCount));
        return existing;
    }

    private void OnPeerMerged(string oldManualId, string realDeviceId)
    {
        var oldPeer = Peers.FirstOrDefault(p => p.DeviceId == oldManualId);
        if (oldPeer is not null)
            Peers.Remove(oldPeer);

        if (_rooms.Remove(oldManualId, out var oldRoom))
        {
            OpenRooms.Remove(oldRoom);
            oldRoom.Dispose();
        }

        RefreshFilteredPeers();
        OnPropertyChanged(nameof(OtherUnreadCount));

        var realPeer = Peers.FirstOrDefault(p => p.DeviceId == realDeviceId);
        if (realPeer is not null && (SelectedPeer?.DeviceId == oldManualId || ActiveRoom?.PeerDeviceId == oldManualId))
            SelectedPeer = realPeer;
    }

    private void RefreshFilteredPeers()
    {
        var previousSelected = _selectedPeer;
        string q = PeerFilterText.Trim();

        // Hide stale offline cached duplicates (same MachineName + IP, different DeviceId) when an online instance exists.
        // Chat history & trust records are NOT deleted and never silently transferred to the new DeviceId; searching reveals archived entries.
        var onlineKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(q))
        {
            foreach (var op in Peers)
            {
                if (op.IsOnline && !string.IsNullOrWhiteSpace(op.MachineName) && !string.IsNullOrWhiteSpace(op.Model.IpAddress))
                    onlineKeys.Add($"{op.MachineName}|{op.Model.IpAddress}");
            }
        }

        var sorted = Peers
            .Where(p =>
            {
                if (string.IsNullOrEmpty(q))
                {
                    if (!p.IsOnline && !p.IsConnected && !p.IsPinned && p.UnreadCount == 0 &&
                        !string.IsNullOrWhiteSpace(p.MachineName) && !string.IsNullOrWhiteSpace(p.Model.IpAddress) &&
                        onlineKeys.Contains($"{p.MachineName}|{p.Model.IpAddress}"))
                    {
                        return false;
                    }
                    return true;
                }
                return p.EffectiveName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || p.IpAddress.Contains(q, StringComparison.OrdinalIgnoreCase);
            })
            .OrderByDescending(p => p.IsPinned)
            .ThenByDescending(p => p.IsOnline)
            .ThenByDescending(p => p.UnreadCount)
            .ThenBy(p => p.EffectiveName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Update FilteredPeers in-place to avoid ListBox.SelectedItem resetting to null every 3.5s
        for (int i = FilteredPeers.Count - 1; i >= 0; i--)
        {
            if (!sorted.Contains(FilteredPeers[i]))
                FilteredPeers.RemoveAt(i);
        }

        for (int targetIdx = 0; targetIdx < sorted.Count; targetIdx++)
        {
            var item = sorted[targetIdx];
            int currentIdx = FilteredPeers.IndexOf(item);
            if (currentIdx < 0)
                FilteredPeers.Insert(targetIdx, item);
            else if (currentIdx != targetIdx)
                FilteredPeers.Move(currentIdx, targetIdx);
        }

        if (previousSelected is not null && FilteredPeers.Contains(previousSelected) && !ReferenceEquals(_selectedPeer, previousSelected))
        {
            _selectedPeer = previousSelected;
            OnPropertyChanged(nameof(SelectedPeer));
        }
    }

    private void OnEngineMessageReceived(ChatMessage msg)
    {
        var peerVm = Peers.FirstOrDefault(p => p.DeviceId == msg.PeerDeviceId);
        if (peerVm is null)
        {
            var model = _engine.GetPeers().FirstOrDefault(p => p.DeviceId == msg.PeerDeviceId);
            if (model is not null)
                peerVm = UpsertPeer(model);
        }

        if (peerVm is not null)
        {
            peerVm.UpdateLastMessage(msg);
            bool existed = _rooms.ContainsKey(msg.PeerDeviceId);
            var room = GetOrCreateRoom(peerVm);

            if (!msg.IsOutgoing && !OpenRooms.Contains(room))
                OpenRooms.Add(room);

            if (existed)
                room.AppendIncomingOrSentMessage(msg);

            if (!msg.IsOutgoing && ActiveRoom is null)
                ActiveRoom = room;
        }

        bool isFocusedInPopout = _poppedWindows.TryGetValue(msg.PeerDeviceId, out var popWin) && popWin.IsActive;
        bool isFocusedInMain = WpfApp.Current.MainWindow is { IsVisible: true, IsActive: true }
                               && ActiveRoom?.PeerDeviceId == msg.PeerDeviceId;

        if (isFocusedInPopout || isFocusedInMain)
        {
            _engine.MarkPeerRead(msg.PeerDeviceId);
            return;
        }

        if (!msg.IsOutgoing && ShowDesktopNotifications)
        {
            string senderName = peerVm?.EffectiveName ?? LocalizationService.Instance["Peer.DefaultName"];
            string initials = peerVm?.Initials ?? "AL";
            string preview = msg.Kind == ChatMessageKind.Text ? msg.Text : LocalizationService.Instance.Format("Notification.FileSentPreview", msg.FileName);
            _tray.ShowNotification(senderName, preview, initials, msg.PeerDeviceId, PlayNotificationSound);
        }
    }

    private void OnEngineMessageQueued(ChatMessage msg)
    {
        var peerVm = Peers.FirstOrDefault(p => p.DeviceId == msg.PeerDeviceId);
        peerVm?.UpdateLastMessage(msg);

        if (_rooms.TryGetValue(msg.PeerDeviceId, out var room))
            room.AppendIncomingOrSentMessage(msg);
    }

    private void OnEngineMessageDelivered(string peerId, string msgId)
    {
        if (_rooms.TryGetValue(peerId, out var room))
            room.RefreshMessageDelivery(msgId);
    }

    private void OnEngineMessageRecalled(string peerId, string msgId)
    {
        if (_rooms.TryGetValue(peerId, out var room))
            room.ApplyMessageRecalled(msgId);
        else
        {
            var peerVm = Peers.FirstOrDefault(p => p.DeviceId == peerId);
            peerVm?.UpdateLastMessage(_engine.GetChatHistory(peerId).LastOrDefault());
        }
    }

    private void OnEngineMessageDeletedLocally(string peerId, string msgId)
    {
        if (_rooms.TryGetValue(peerId, out var room))
            room.ApplyMessageDeletedLocally(msgId);
        else
        {
            var peerVm = Peers.FirstOrDefault(p => p.DeviceId == peerId);
            peerVm?.UpdateLastMessage(_engine.GetChatHistory(peerId).LastOrDefault());
        }
    }

    private void OnEngineMessageReactionUpdated(string peerId, string msgId)
    {
        // Quiet update: no toast, no sound, no unread bump
        if (_rooms.TryGetValue(peerId, out var room))
            room.ApplyMessageReactionUpdated(msgId);
    }

    private void OnEngineMessageEdited(string peerId, string msgId)
    {
        if (_rooms.TryGetValue(peerId, out var room))
            room.ApplyMessageEdited(msgId);
        else
        {
            var peerVm = Peers.FirstOrDefault(p => p.DeviceId == peerId);
            peerVm?.UpdateLastMessage(_engine.GetChatHistory(peerId).LastOrDefault());
        }
    }

    private void OnEngineMessagePinUpdated(string peerId, string msgId)
    {
        if (_rooms.TryGetValue(peerId, out var room))
            room.ApplyMessagePinUpdated(msgId);
    }

    public bool ScreenShareAutoSystemAudio
    {
        get => _engine.Settings.ScreenShareAutoSystemAudio;
        set
        {
            if (_engine.Settings.ScreenShareAutoSystemAudio != value)
            {
                _engine.Settings.ScreenShareAutoSystemAudio = value;
                _engine.SaveSettings();
                OnPropertyChanged();
            }
        }
    }

    public bool ScreenShareCameraPipEnabled
    {
        get => _engine.Settings.ScreenShareCameraPipEnabled;
        set
        {
            if (_engine.Settings.ScreenShareCameraPipEnabled != value)
            {
                _engine.Settings.ScreenShareCameraPipEnabled = value;
                _engine.SaveSettings();
                CallManager.SetScreenShareCameraPip(value);
                OnPropertyChanged();
            }
        }
    }

    public string[] PipCornerOptions { get; } = ["BottomRight", "BottomLeft", "TopRight", "TopLeft"];
    public string ScreenShareCameraPipCorner
    {
        get => _engine.Settings.ScreenShareCameraPipCorner;
        set
        {
            if (_engine.Settings.ScreenShareCameraPipCorner != value)
            {
                _engine.Settings.ScreenShareCameraPipCorner = value;
                _engine.SaveSettings();
                CallManager.NotifyPipConfigChanged();
                OnPropertyChanged();
            }
        }
    }

    public string[] PipSizeOptions { get; } = ["Small", "Medium", "Large"];
    public string ScreenShareCameraPipSize
    {
        get => _engine.Settings.ScreenShareCameraPipSize;
        set
        {
            if (_engine.Settings.ScreenShareCameraPipSize != value)
            {
                _engine.Settings.ScreenShareCameraPipSize = value;
                _engine.SaveSettings();
                CallManager.NotifyPipConfigChanged();
                OnPropertyChanged();
            }
        }
    }

    private static FileTransferItem CloneTransferSnapshot(FileTransferItem item) => new()
    {
        TransferId = item.TransferId,
        BatchId = item.BatchId,
        PeerDeviceId = item.PeerDeviceId,
        PeerName = item.PeerName,
        IsOutgoing = item.IsOutgoing,
        FileName = item.FileName,
        RelativePath = item.RelativePath,
        RootFolderName = item.RootFolderName,
        TotalBytes = item.TotalBytes,
        TransferredBytes = item.TransferredBytes,
        BytesPerSecond = item.BytesPerSecond,
        EtaSeconds = item.EtaSeconds,
        Sha256 = item.Sha256,
        LocalPath = item.LocalPath,
        State = item.State,
        ErrorMessage = item.ErrorMessage,
        CreatedUtc = item.CreatedUtc,
        CompletedUtc = item.CompletedUtc,
        IsImage = item.IsImage,
        IsVoiceMessage = item.IsVoiceMessage,
        VoiceDurationSeconds = item.VoiceDurationSeconds,
        VoiceWaveformJson = item.VoiceWaveformJson
    };

    private void UpsertTransfer(FileTransferItem item)
    {
        var existing = Transfers.FirstOrDefault(t => t.TransferId == item.TransferId);
        if (existing is null)
            Transfers.Insert(0, new TransferViewModel(item));
        else
            existing.UpdateFrom(item);

        if (_rooms.TryGetValue(item.PeerDeviceId, out var room))
            room.RefreshTransferMessage(item);
    }

    private void RefreshDiagnosticLogsText()
    {
        _diagDirty = false;
        var sb = new System.Text.StringBuilder(200 * 120);
        lock (_diagLock)
        {
            foreach (var e in _diagBuffer)
            {
                if (sb.Length > 0)
                    sb.AppendLine();
                sb.Append(e.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"))
                  .Append(" [")
                  .Append(e.Category)
                  .Append("] ")
                  .Append(e.Message);
            }
        }
        DiagnosticLogsText = sb.ToString();
    }

    private void RefreshDiagnostics()
    {
        LocalInterfaces.Clear();
        foreach (var nic in NetworkInterfacesHelper.GetActiveIPv4Endpoints())
            LocalInterfaces.Add(nic);

        OnPropertyChanged(nameof(UdpDiscoveryStatus));
        OnPropertyChanged(nameof(TcpListenerStatus));
        OnPropertyChanged(nameof(RudpStatus));
        OnPropertyChanged(nameof(SelfPrimaryIp));
    }

    private void OnLanguageChanged()
    {
        _dispatcher.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(LanguageOptions));
            OnPropertyChanged(nameof(SelectedLanguage));
            OnPropertyChanged(nameof(ThemeOptions));
            OnPropertyChanged(nameof(SelectedTheme));
            OnPropertyChanged(nameof(DuplicatePolicyOptions));
            OnPropertyChanged(nameof(DuplicatePolicy));
            OnPropertyChanged(nameof(TransportOptions));
            OnPropertyChanged(nameof(SelectedTransportPreference));
            OnPropertyChanged(nameof(AccentPresets));
            OnPropertyChanged(nameof(UdpDiscoveryStatus));
            OnPropertyChanged(nameof(TcpListenerStatus));
            OnPropertyChanged(nameof(RudpStatus));
            OnPropertyChanged(nameof(ChatZoomButtonText));

            foreach (var p in Peers) p.RefreshLocalization();
            foreach (var t in Transfers) t.RefreshLocalization();
            foreach (var r in _rooms.Values) r.RefreshLocalization();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _incomingCallToast?.DismissWithoutAction();
        CallManager.Dispose();
        Games.Dispose();
        foreach (var room in _rooms.Values)
            room.Dispose();
        _rooms.Clear();
    }
}
