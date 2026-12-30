using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.Core;
using AiLocalShare.Core.Models;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App.ViewModels;

public enum RoomSubTab
{
    Chat,
    Whiteboard,
    Video
}

/// <summary>
/// Isolated per-peer chat room state (A↔B, A↔C, A↔D each have their own independent instance).
/// Can be hosted inside MainWindow's tab view and/or popped out into an independent ChatRoomWindow.
/// </summary>
public sealed class ChatRoomViewModel : ObservableObject, IDisposable
{
    private readonly LanMessengerEngine _engine;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _typingStopTimer;
    private WhiteboardViewModel? _whiteboard;
    private bool _isTypingSent;
    private bool _disposed;

    public MainViewModel Host { get; }
    public PeerViewModel Peer { get; }
    public string PeerDeviceId => Peer.DeviceId;

    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];
    public ObservableCollection<ChatMessageViewModel> PinnedMessages { get; } = [];
    public ObservableCollection<ChatMessageViewModel> MediaImages { get; } = [];
    public ObservableCollection<ChatMessageViewModel> MediaFiles { get; } = [];
    public ObservableCollection<ChatLinkItem> MediaLinks { get; } = [];

    // Reply / Edit compose state (#1)
    private ChatMessageViewModel? _replyingToMessage;
    public ChatMessageViewModel? ReplyingToMessage
    {
        get => _replyingToMessage;
        set
        {
            if (SetProperty(ref _replyingToMessage, value))
            {
                if (value is not null) EditingMessage = null;
                OnPropertyChanged(nameof(HasReplyDraft));
                OnPropertyChanged(nameof(ComposeBannerVisible));
                OnPropertyChanged(nameof(ComposeBannerHeader));
                OnPropertyChanged(nameof(ComposeBannerPreview));
            }
        }
    }

    private ChatMessageViewModel? _editingMessage;
    public ChatMessageViewModel? EditingMessage
    {
        get => _editingMessage;
        set
        {
            if (SetProperty(ref _editingMessage, value))
            {
                if (value is not null) _replyingToMessage = null;
                OnPropertyChanged(nameof(ReplyingToMessage));
                OnPropertyChanged(nameof(HasReplyDraft));
                OnPropertyChanged(nameof(IsEditingMessage));
                OnPropertyChanged(nameof(ComposeBannerVisible));
                OnPropertyChanged(nameof(ComposeBannerHeader));
                OnPropertyChanged(nameof(ComposeBannerPreview));
                OnPropertyChanged(nameof(SendButtonLabel));
            }
        }
    }

    public bool HasReplyDraft => ReplyingToMessage is not null;
    public bool IsEditingMessage => EditingMessage is not null;
    public bool ComposeBannerVisible => HasReplyDraft || IsEditingMessage;
    public string ComposeBannerHeader => IsEditingMessage
        ? "正在編輯訊息"
        : ReplyingToMessage is not null
            ? $"正在回覆 {(ReplyingToMessage.IsOutgoing ? _engine.Settings.DisplayName : Peer.EffectiveName)}"
            : string.Empty;
    public string ComposeBannerPreview => IsEditingMessage
        ? (EditingMessage?.Text.Replace('\r', ' ').Replace('\n', ' ') ?? string.Empty)
        : ReplyingToMessage is not null
            ? (ReplyingToMessage.IsText
                ? ReplyingToMessage.Text.Replace('\r', ' ').Replace('\n', ' ')
                : ReplyingToMessage.FileTitle)
            : string.Empty;
    public string SendButtonLabel => IsEditingMessage ? "儲存" : LocalizationService.Instance["Chat.Send"];

    // Pinned bar (#2) - supports cycling & dropdown list when multiple messages are pinned
    private int _activePinnedIndex;
    public bool HasPinnedMessages => PinnedMessages.Count > 0;
    public bool HasMultiplePinnedMessages => PinnedMessages.Count > 1;
    public ChatMessageViewModel? LatestPinnedMessage => PinnedMessages.Count == 0
        ? null
        : PinnedMessages[Math.Clamp(_activePinnedIndex, 0, PinnedMessages.Count - 1)];
    public string PinnedBarSender => LatestPinnedMessage is null
        ? string.Empty
        : (LatestPinnedMessage.IsOutgoing ? _engine.Settings.DisplayName : Peer.EffectiveName);
    public string PinnedBarText => LatestPinnedMessage is null
        ? string.Empty
        : LatestPinnedMessage.IsText
            ? LatestPinnedMessage.Text.Replace('\r', ' ').Replace('\n', ' ').Trim()
            : LatestPinnedMessage.FileTitle;
    public string PinnedCountLabel => PinnedMessages.Count > 1
        ? $"{Math.Clamp(_activePinnedIndex, 0, PinnedMessages.Count - 1) + 1}/{PinnedMessages.Count}"
        : string.Empty;

    private bool _isPinnedListOpen;
    public bool IsPinnedListOpen
    {
        get => _isPinnedListOpen;
        set => SetProperty(ref _isPinnedListOpen, value);
    }

    // Right Media/Files/Links Sidebar (#2)
    private bool _isMediaSidebarOpen;
    public bool IsMediaSidebarOpen
    {
        get => _isMediaSidebarOpen;
        set
        {
            if (SetProperty(ref _isMediaSidebarOpen, value) && value)
                RefreshMediaSidebar();
        }
    }

    private string _mediaFilterTab = "Images"; // Images | Files | Links
    public string MediaFilterTab
    {
        get => _mediaFilterTab;
        set
        {
            if (SetProperty(ref _mediaFilterTab, value))
            {
                OnPropertyChanged(nameof(IsMediaImagesTab));
                OnPropertyChanged(nameof(IsMediaFilesTab));
                OnPropertyChanged(nameof(IsMediaLinksTab));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public bool IsMediaImagesTab => MediaFilterTab == "Images";
    public bool IsMediaFilesTab => MediaFilterTab == "Files";
    public bool IsMediaLinksTab => MediaFilterTab == "Links";

    private string _mediaFileFilterText = string.Empty;
    public string MediaFileFilterText
    {
        get => _mediaFileFilterText;
        set
        {
            if (SetProperty(ref _mediaFileFilterText, value))
                RefreshMediaSidebar();
        }
    }

    // Voice recording state (#4)
    private bool _isRecordingVoice;
    public bool IsRecordingVoice
    {
        get => _isRecordingVoice;
        set => SetProperty(ref _isRecordingVoice, value);
    }

    private string _voiceRecordElapsedText = "0:00";
    public string VoiceRecordElapsedText
    {
        get => _voiceRecordElapsedText;
        set => SetProperty(ref _voiceRecordElapsedText, value);
    }

    private double _voiceRecordLevel;
    public double VoiceRecordLevel
    {
        get => _voiceRecordLevel;
        set => SetProperty(ref _voiceRecordLevel, value);
    }

    private string _draftText = string.Empty;
    public string DraftText
    {
        get => _draftText;
        set
        {
            if (SetProperty(ref _draftText, value))
                HandleComposeTyping();
        }
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                ReloadMessages();
        }
    }

    private bool _showConnectionDetails;
    public bool ShowConnectionDetails
    {
        get => _showConnectionDetails;
        set => SetProperty(ref _showConnectionDetails, value);
    }

    private bool _isDragOver;
    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetProperty(ref _isDragOver, value);
    }

    private string _statusBanner = string.Empty;
    public string StatusBanner
    {
        get => _statusBanner;
        set => SetProperty(ref _statusBanner, value);
    }

    private bool _isPoppedOut;
    public bool IsPoppedOut
    {
        get => _isPoppedOut;
        set => SetProperty(ref _isPoppedOut, value);
    }

    private bool _isActiveInMain;
    public bool IsActiveInMain
    {
        get => _isActiveInMain;
        set => SetProperty(ref _isActiveInMain, value);
    }

    private RoomSubTab _activeSubTab = RoomSubTab.Chat;
    public RoomSubTab ActiveSubTab
    {
        get => _activeSubTab;
        set
        {
            if (SetProperty(ref _activeSubTab, value))
            {
                OnPropertyChanged(nameof(IsChatSubTab));
                OnPropertyChanged(nameof(IsWhiteboardOpen));
                OnPropertyChanged(nameof(IsVideoSubTab));
                OnPropertyChanged(nameof(ShowMiniPip));
                if (value == RoomSubTab.Whiteboard) HasWhiteboardActivity = false;
            }
        }
    }

    public bool IsWhiteboardOpen
    {
        get => ActiveSubTab == RoomSubTab.Whiteboard;
        set => ActiveSubTab = value ? RoomSubTab.Whiteboard : RoomSubTab.Chat;
    }

    public bool IsChatSubTab => ActiveSubTab == RoomSubTab.Chat;
    public bool IsVideoSubTab => ActiveSubTab == RoomSubTab.Video;

    private bool _isCallActiveInRoom;
    public bool IsCallActiveInRoom
    {
        get => _isCallActiveInRoom;
        set
        {
            if (SetProperty(ref _isCallActiveInRoom, value))
            {
                OnPropertyChanged(nameof(ShowMiniPip));
                OnPropertyChanged(nameof(IsVideoCallActiveInRoom));
                OnPropertyChanged(nameof(IsAudioCallActiveInRoom));
            }
        }
    }

    public bool IsVideoCallActiveInRoom => IsCallActiveInRoom && Host.CallManager.IsCameraEnabled;
    public bool IsAudioCallActiveInRoom => IsCallActiveInRoom && !Host.CallManager.IsCameraEnabled;

    public bool ShowMiniPip => IsCallActiveInRoom && !IsVideoSubTab;

    private bool _hasWhiteboardActivity;
    public bool HasWhiteboardActivity
    {
        get => _hasWhiteboardActivity;
        set => SetProperty(ref _hasWhiteboardActivity, value);
    }

    public ICommand SendTextCommand { get; }
    public ICommand PickAndSendFilesCommand { get; }
    public ICommand PickAndSendFolderCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand TogglePinCommand { get; }
    public ICommand ClearHistoryCommand { get; }
    public ICommand ToggleConnectionDetailsCommand { get; }
    public ICommand TrustPeerCommand { get; }
    public ICommand ResetPeerTrustCommand { get; }
    public ICommand PopOutCommand { get; }
    public ICommand SelectChatSubTabCommand { get; }
    public ICommand SelectWhiteboardSubTabCommand { get; }
    public ICommand SelectVideoSubTabCommand { get; }
    public ICommand PopOutWhiteboardCommand { get; }
    public ICommand StartVideoCallCommand { get; }
    public ICommand StartAudioCallCommand { get; }
    public ICommand CancelComposeBannerCommand { get; }
    public ICommand ToggleMediaSidebarCommand { get; }
    public ICommand SelectMediaTabCommand { get; }
    public ICommand ClearCurrentMediaTabCommand { get; }
    public ICommand RemoveMediaItemCommand { get; }
    public ICommand QuickScreenshotCommand { get; }
    public ICommand UnpinLatestCommand { get; }
    public ICommand PrevPinnedCommand { get; }
    public ICommand NextPinnedCommand { get; }
    public ICommand TogglePinnedListCommand { get; }
    public ICommand UnpinMessageCommand { get; }

    public WhiteboardViewModel GetOrCreateWhiteboard() =>
        _whiteboard ??= new WhiteboardViewModel(PeerDeviceId, Peer.EffectiveName, _engine);

    public event Action? ScrollToBottomRequested;
    public event Action? FocusComposeRequested;
    public event Action<string>? JumpToMessageRequested;

    public ChatRoomViewModel(PeerViewModel peer, LanMessengerEngine engine, MainViewModel host)
    {
        Peer = peer;
        _engine = engine;
        Host = host;
        _dispatcher = WpfApp.Current.Dispatcher;

        _typingStopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _typingStopTimer.Tick += async (_, _) =>
        {
            _typingStopTimer.Stop();
            if (_isTypingSent)
            {
                _isTypingSent = false;
                await _engine.SendTypingAsync(PeerDeviceId, false);
            }
        };

        SendTextCommand = new AsyncRelayCommand(SendCurrentTextAsync);
        PickAndSendFilesCommand = new AsyncRelayCommand(PickAndSendFilesAsync);
        PickAndSendFolderCommand = new AsyncRelayCommand(PickAndSendFolderAsync);
        ConnectCommand = new AsyncRelayCommand(ConnectAsync);
        DisconnectCommand = new RelayCommand(() =>
        {
            _engine.DisconnectPeer(PeerDeviceId);
            StatusBanner = LocalizationService.Instance["Status.ManualDisconnected"];
        });
        TogglePinCommand = new RelayCommand(() => _engine.TogglePinPeer(PeerDeviceId));
        ClearHistoryCommand = new RelayCommand(() =>
        {
            _engine.ClearChatHistory(PeerDeviceId);
            Messages.Clear();
            Peer.UpdateLastMessage(null);
        });
        ToggleConnectionDetailsCommand = new RelayCommand(() => ShowConnectionDetails = !ShowConnectionDetails);
        TrustPeerCommand = new RelayCommand(() =>
        {
            _engine.TrustPeerIdentity(PeerDeviceId);
            StatusBanner = LocalizationService.Instance["Security.TrustSavedStatus"];
        });
        ResetPeerTrustCommand = new RelayCommand(() =>
        {
            _engine.ResetPeerTrust(PeerDeviceId);
            StatusBanner = LocalizationService.Instance["Security.TrustResetStatus"];
        });
        PopOutCommand = new RelayCommand(() => Host.PopOutRoom(this));
        SelectChatSubTabCommand = new RelayCommand(() => ActiveSubTab = RoomSubTab.Chat);
        SelectWhiteboardSubTabCommand = new RelayCommand(() => ActiveSubTab = RoomSubTab.Whiteboard);
        SelectVideoSubTabCommand = new RelayCommand(() => ActiveSubTab = RoomSubTab.Video);
        PopOutWhiteboardCommand = new RelayCommand(() => Host.OpenWhiteboardForPeer(PeerDeviceId));
        StartVideoCallCommand = new AsyncRelayCommand(() => StartCallAsync(true));
        StartAudioCallCommand = new AsyncRelayCommand(() => StartCallAsync(false));
        CancelComposeBannerCommand = new RelayCommand(() =>
        {
            if (IsEditingMessage) DraftText = string.Empty;
            EditingMessage = null;
            ReplyingToMessage = null;
        });
        ToggleMediaSidebarCommand = new RelayCommand(() => IsMediaSidebarOpen = !IsMediaSidebarOpen);
        SelectMediaTabCommand = new RelayCommand(p => { if (p is string t) MediaFilterTab = t; });
        ClearCurrentMediaTabCommand = new RelayCommand(ClearCurrentMediaTab, CanClearCurrentMediaTab);
        RemoveMediaItemCommand = new RelayCommand(p => RemoveMediaItem(p));
        QuickScreenshotCommand = new AsyncRelayCommand(CaptureAndEditScreenshotAsync);
        UnpinLatestCommand = new AsyncRelayCommand(async () =>
        {
            var latest = LatestPinnedMessage;
            if (latest is not null)
                await _engine.SetMessagePinnedAsync(PeerDeviceId, latest.Id, false);
        });
        PrevPinnedCommand = new RelayCommand(() =>
        {
            if (PinnedMessages.Count <= 1) return;
            _activePinnedIndex = (_activePinnedIndex - 1 + PinnedMessages.Count) % PinnedMessages.Count;
            NotifyPinnedBarProperties();
        });
        NextPinnedCommand = new RelayCommand(() =>
        {
            if (PinnedMessages.Count <= 1) return;
            _activePinnedIndex = (_activePinnedIndex + 1) % PinnedMessages.Count;
            NotifyPinnedBarProperties();
        });
        TogglePinnedListCommand = new RelayCommand(() => IsPinnedListOpen = !IsPinnedListOpen);
        UnpinMessageCommand = new AsyncRelayCommand(async p =>
        {
            if (p is ChatMessageViewModel msg)
                await _engine.SetMessagePinnedAsync(PeerDeviceId, msg.Id, false);
        });

        _engine.WhiteboardOpReceived += OnEngineWhiteboardActivity;
        Host.CallManager.CallStateChanged += OnCallStateChanged;
        Host.CallManager.PropertyChanged += OnCallManagerPropertyChanged;
        ReloadMessages();
    }

    private void OnCallManagerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Services.CallManagerService.IsCameraEnabled) && IsCallActiveInRoom)
        {
            OnPropertyChanged(nameof(IsVideoCallActiveInRoom));
            OnPropertyChanged(nameof(IsAudioCallActiveInRoom));
        }
    }

    public async Task StartCallAsync(bool videoEnabled)
    {
        ActiveSubTab = RoomSubTab.Video;
        await Host.CallManager.StartCallAsync(PeerDeviceId, Peer.EffectiveName, Peer.Initials, videoEnabled);
    }

    private void OnCallStateChanged(string peerId, CallState state)
    {
        bool match = string.Equals(peerId, PeerDeviceId, StringComparison.OrdinalIgnoreCase);
        bool live = match && state is CallState.OutgoingRinging or CallState.Connecting or CallState.Active;
        IsCallActiveInRoom = live;
        if (match && state is CallState.Connecting or CallState.Active)
            ActiveSubTab = RoomSubTab.Video;
    }

    private void OnEngineWhiteboardActivity(string peerId, AiLocalShare.Core.Whiteboard.WhiteboardOpMessage op)
    {
        if (string.Equals(peerId, PeerDeviceId, StringComparison.OrdinalIgnoreCase) && !IsWhiteboardOpen)
            _dispatcher.BeginInvoke(() => HasWhiteboardActivity = true);
    }

    public void ReloadMessages()
    {
        Messages.Clear();
        string q = SearchText.Trim();
        var history = string.IsNullOrEmpty(q)
            ? _engine.GetChatHistory(PeerDeviceId)
            : _engine.SearchChatMessages(PeerDeviceId, q);

        DateTime? prevDate = null;
        foreach (var msg in history)
        {
            var localDate = msg.TimestampUtc.ToLocalTime().Date;
            var vm = CreateMessageVm(msg);
            if (prevDate != localDate)
            {
                vm.ShowDateHeader = true;
                vm.DateHeaderText = FormatDateHeader(localDate);
                prevDate = localDate;
            }
            Messages.Add(vm);
        }

        Peer.UpdateLastMessage(history.LastOrDefault());
        RefreshPinnedMessages();
        if (IsMediaSidebarOpen) RefreshMediaSidebar();
        ScrollToBottomRequested?.Invoke();
    }

    public void RefreshPinnedMessages()
    {
        string? prevActiveId = LatestPinnedMessage?.Id;
        PinnedMessages.Clear();
        foreach (var m in Messages.Where(x => x.IsPinned).OrderByDescending(x => x.Model.PinnedUtc ?? x.Model.TimestampUtc))
            PinnedMessages.Add(m);

        if (PinnedMessages.Count == 0)
        {
            _activePinnedIndex = 0;
            IsPinnedListOpen = false;
        }
        else if (prevActiveId is not null)
        {
            int found = PinnedMessages.ToList().FindIndex(x => x.Id == prevActiveId);
            _activePinnedIndex = found >= 0 ? found : 0;
        }
        else
        {
            _activePinnedIndex = 0;
        }
        NotifyPinnedBarProperties();
    }

    private void NotifyPinnedBarProperties()
    {
        OnPropertyChanged(nameof(HasPinnedMessages));
        OnPropertyChanged(nameof(HasMultiplePinnedMessages));
        OnPropertyChanged(nameof(LatestPinnedMessage));
        OnPropertyChanged(nameof(PinnedBarSender));
        OnPropertyChanged(nameof(PinnedBarText));
        OnPropertyChanged(nameof(PinnedCountLabel));
    }

    public void RefreshMediaSidebar()
    {
        MediaImages.Clear();
        MediaFiles.Clear();
        MediaLinks.Clear();

        string filter = MediaFileFilterText.Trim();
        foreach (var vm in Messages.Reverse())
        {
            if (vm.IsRecalled) continue;
            if (vm.Model.Kind == ChatMessageKind.Image && vm.IsTransferCompleted)
                MediaImages.Add(vm);
            else if (vm.Model.Kind == ChatMessageKind.File)
            {
                if (string.IsNullOrEmpty(filter) ||
                    vm.FileTitle.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    MediaFiles.Add(vm);
            }
            else if (vm.Model.Kind == ChatMessageKind.Text)
            {
                foreach (string url in AiLocalShare.Core.Helpers.CodeBlockParser.ExtractUrls(vm.Text))
                {
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    {
                        MediaLinks.Add(new ChatLinkItem
                        {
                            Url = url,
                            DisplayHost = uri.Host,
                            TimestampText = vm.TimestampText,
                            MessageId = vm.Id
                        });
                    }
                }
            }
        }
    }

    private bool CanClearCurrentMediaTab() => MediaFilterTab switch
    {
        "Images" => MediaImages.Count > 0,
        "Files" => MediaFiles.Count > 0,
        "Links" => MediaLinks.Count > 0,
        _ => false
    };

    private void ClearCurrentMediaTab()
    {
        var loc = LocalizationService.Instance;
        if (MediaFilterTab == "Links")
        {
            var msgIds = MediaLinks.Select(l => l.MessageId).Distinct(StringComparer.Ordinal).ToList();
            if (msgIds.Count == 0) return;

            var res = AiLocalShare.App.Views.ConfirmDeleteDialog.Show(
                null,
                loc["Media.ClearLinksTitle"],
                loc.Format("Media.ClearLinksMessage", MediaLinks.Count, msgIds.Count),
                confirmText: loc["ClearDialog.Clear"],
                warningText: loc["Media.LinksDeleteWarning"]);
            if (!res.Confirmed) return;

            foreach (string id in msgIds)
                _engine.DeleteMessageLocally(PeerDeviceId, id);

            RefreshMediaSidebar();
            StatusBanner = loc.Format("Media.ClearedStatus", msgIds.Count);
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        var items = MediaFilterTab == "Images" ? MediaImages.ToList() : MediaFiles.ToList();
        if (items.Count == 0) return;

        string titleKey = MediaFilterTab == "Images" ? "Media.ClearImagesTitle" : "Media.ClearFilesTitle";
        string msgKey = MediaFilterTab == "Images" ? "Media.ClearImagesMessage" : "Media.ClearFilesMessage";
        var existingFiles = AiLocalShare.App.Views.ConfirmDeleteDialog.GetExistingFilePaths(items.Select(m => m.LocalFilePath));

        var result = AiLocalShare.App.Views.ConfirmDeleteDialog.Show(
            null,
            loc[titleKey],
            loc.Format(msgKey, items.Count),
            confirmText: loc["ClearDialog.Clear"],
            warningText: loc["Media.LocalMessageWarning"],
            deletableLocalFileCount: existingFiles.Count);

        if (!result.Confirmed) return;

        foreach (var item in items)
            _engine.DeleteMessageLocally(PeerDeviceId, item.Id);

        RefreshMediaSidebar();
        if (result.DeleteLocalFiles && existingFiles.Count > 0)
        {
            var (deleted, failed) = AiLocalShare.App.Views.ConfirmDeleteDialog.TryDeleteFiles(existingFiles);
            StatusBanner = failed > 0
                ? loc.Format("ClearDialog.DeletedWithErrors", deleted, failed)
                : loc.Format("ClearDialog.RemovedWithFiles", items.Count, deleted);
        }
        else
        {
            StatusBanner = loc.Format("Media.ClearedStatus", items.Count);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    public void RemoveMediaItem(object? parameter)
    {
        var loc = LocalizationService.Instance;
        if (parameter is ChatLinkItem link)
        {
            var res = AiLocalShare.App.Views.ConfirmDeleteDialog.Show(
                null,
                loc["Media.RemoveLinkTitle"],
                loc.Format("Media.RemoveLinkMessage", link.DisplayHost),
                confirmText: loc["ClearDialog.Delete"],
                warningText: loc["Media.LinksDeleteWarning"]);
            if (!res.Confirmed) return;

            _engine.DeleteMessageLocally(PeerDeviceId, link.MessageId);
            RefreshMediaSidebar();
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        if (parameter is not ChatMessageViewModel msg)
            return;

        var existingFiles = AiLocalShare.App.Views.ConfirmDeleteDialog.GetExistingFilePaths([msg.LocalFilePath]);
        string displayName = !string.IsNullOrWhiteSpace(msg.FileTitle) ? msg.FileTitle : loc["Media.ItemFallback"];
        var result = AiLocalShare.App.Views.ConfirmDeleteDialog.Show(
            null,
            loc["Media.RemoveItemTitle"],
            loc.Format("Media.RemoveItemMessage", displayName),
            confirmText: loc["ClearDialog.Delete"],
            warningText: loc["Media.LocalMessageWarning"],
            deletableLocalFileCount: existingFiles.Count);

        if (!result.Confirmed) return;

        _engine.DeleteMessageLocally(PeerDeviceId, msg.Id);
        RefreshMediaSidebar();

        if (result.DeleteLocalFiles && existingFiles.Count > 0)
        {
            var (deleted, failed) = AiLocalShare.App.Views.ConfirmDeleteDialog.TryDeleteFiles(existingFiles);
            StatusBanner = failed > 0
                ? loc.Format("ClearDialog.DeletedWithErrors", deleted, failed)
                : loc.Format("ClearDialog.RemovedWithFiles", 1, deleted);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    public void BeginReply(ChatMessageViewModel msg)
    {
        if (msg.IsRecalled) return;
        ReplyingToMessage = msg;
        ActiveSubTab = RoomSubTab.Chat;
        FocusComposeRequested?.Invoke();
    }

    public void BeginEdit(ChatMessageViewModel msg)
    {
        if (!msg.CanEdit) return;
        EditingMessage = msg;
        DraftText = msg.Text;
        ActiveSubTab = RoomSubTab.Chat;
        FocusComposeRequested?.Invoke();
    }

    public void ApplyMessageEdited(string msgId)
    {
        var vm = Messages.FirstOrDefault(m => m.Id == msgId);
        vm?.RefreshFromModel();
        if (vm?.IsPinned == true) RefreshPinnedMessages();
        if (Messages.LastOrDefault()?.Id == msgId && vm is not null)
            Peer.UpdateLastMessage(vm.Model);
    }

    public void ApplyMessagePinUpdated(string msgId)
    {
        var vm = Messages.FirstOrDefault(m => m.Id == msgId);
        vm?.RefreshFromModel();
        RefreshPinnedMessages();
    }

    public void JumpToMessage(string messageId)
    {
        ActiveSubTab = RoomSubTab.Chat;
        JumpToMessageRequested?.Invoke(messageId);
    }

    private async Task CaptureAndEditScreenshotAsync()
    {
        try
        {
            var res = await Services.ScreenCaptureService.CaptureAsync(
                regionMode: true,
                countdownSeconds: 0,
                hideAppWindows: _engine.Settings.CaptureHideWindow);
            if (res is null) return;

            var editor = new Views.CaptureQuickEditorWindow(
                res.PngBytes,
                res.PixelWidth,
                res.PixelHeight,
                canSendToChat: true,
                canPasteWhiteboard: true,
                defaultAction: _engine.Settings.ScreenshotDefaultAction,
                settings: _engine.Settings,
                saveSettings: () => _engine.SaveSettings());
            if (editor.ShowDialog() == true)
            {
                switch (editor.SelectedAction)
                {
                    case Views.CaptureEditorAction.SendToChat:
                        await HandlePastedImageBytesAsync(editor.ResultPngBytes);
                        break;
                    case Views.CaptureEditorAction.PasteToWhiteboard:
                        GetOrCreateWhiteboard().InsertImageBytes(editor.ResultPngBytes, editor.ResultWidth, editor.ResultHeight);
                        ActiveSubTab = RoomSubTab.Whiteboard;
                        break;
                    case Views.CaptureEditorAction.CopyToClipboard:
                        StatusBanner = "已複製標註截圖到剪貼簿";
                        break;
                    case Views.CaptureEditorAction.SaveFile:
                        StatusBanner = "已儲存標註截圖";
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            StatusBanner = $"截圖失敗：{ex.Message}";
        }
    }

    public void AppendIncomingOrSentMessage(ChatMessage msg)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => AppendIncomingOrSentMessage(msg));
            return;
        }

        Peer.UpdateLastMessage(msg);

        // If a search filter is active and doesn't match, skip adding to filtered view
        string q = SearchText.Trim();
        if (!string.IsNullOrEmpty(q))
        {
            bool match = msg.Text.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                         (msg.FileName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!match) return;
        }

        if (Messages.All(m => m.Id != msg.Id))
        {
            var vm = CreateMessageVm(msg);
            var localDate = msg.TimestampUtc.ToLocalTime().Date;
            var lastDate = Messages.LastOrDefault()?.Model.TimestampUtc.ToLocalTime().Date;
            if (lastDate != localDate)
            {
                vm.ShowDateHeader = true;
                vm.DateHeaderText = FormatDateHeader(localDate);
            }
            Messages.Add(vm);
            if (IsMediaSidebarOpen && (msg.Kind is ChatMessageKind.Image or ChatMessageKind.File || msg.Text.Contains("http", StringComparison.OrdinalIgnoreCase)))
                RefreshMediaSidebar();
            ScrollToBottomRequested?.Invoke();
        }
    }

    public void RefreshMessageDelivery(string msgId)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => RefreshMessageDelivery(msgId));
            return;
        }

        var vm = Messages.FirstOrDefault(m => m.Id == msgId);
        vm?.RefreshFromModel();
    }

    public void ApplyMessageRecalled(string msgId)
    {
        var vm = Messages.FirstOrDefault(m => m.Id == msgId);
        vm?.RefreshFromModel();
        RefreshPinnedMessages();
        if (IsMediaSidebarOpen) RefreshMediaSidebar();
        if (Messages.LastOrDefault()?.Id == msgId && vm is not null)
            Peer.UpdateLastMessage(vm.Model);
    }

    public void ApplyMessageReactionUpdated(string msgId)
    {
        var vm = Messages.FirstOrDefault(m => m.Id == msgId);
        vm?.RefreshReactions();
    }

    public async Task ToggleReactionAsync(ChatMessageViewModel msg, string emoji)
    {
        if (msg.IsRecalled || string.IsNullOrWhiteSpace(emoji))
            return;

        string target = string.Equals(msg.MyReactionEmoji, emoji, StringComparison.Ordinal)
            ? string.Empty // Clicking same emoji removes reaction
            : emoji;

        await _engine.SetMessageReactionAsync(PeerDeviceId, msg.Id, target);
    }

    private ChatMessageViewModel CreateMessageVm(ChatMessage msg) =>
        new(msg, _engine.Settings.DeviceId, _ => Peer.EffectiveName);

    public void ApplyMessageDeletedLocally(string msgId)
    {
        var vm = Messages.FirstOrDefault(m => m.Id == msgId);
        if (vm is null) return;

        int idx = Messages.IndexOf(vm);
        Messages.RemoveAt(idx);

        DateTime? prevDate = idx > 0 ? Messages[idx - 1].Model.TimestampUtc.ToLocalTime().Date : null;
        if (idx < Messages.Count)
        {
            var nextVm = Messages[idx];
            var nextDate = nextVm.Model.TimestampUtc.ToLocalTime().Date;
            bool needHeader = prevDate != nextDate;
            if (nextVm.ShowDateHeader != needHeader)
            {
                nextVm.ShowDateHeader = needHeader;
                nextVm.DateHeaderText = needHeader ? FormatDateHeader(nextDate) : string.Empty;
                nextVm.RefreshFromModel();
            }
        }

        Peer.UpdateLastMessage(Messages.LastOrDefault()?.Model);
        RefreshPinnedMessages();
        if (IsMediaSidebarOpen) RefreshMediaSidebar();
    }

    public void EditAndResendMessage(ChatMessageViewModel msg)
    {
        string? text = msg.IsRecalled ? msg.RecalledDraftText : msg.Text;
        if (string.IsNullOrEmpty(text)) return;
        DraftText = text;
        ActiveSubTab = RoomSubTab.Chat;
        FocusComposeRequested?.Invoke();
    }

    public void RefreshTransferMessage(FileTransferItem item)
    {
        var vm = Messages.FirstOrDefault(m => m.TransferId == item.TransferId);
        if (vm is null) return;
        vm.Model.TransferState = item.State;
        vm.Model.LocalFilePath = item.LocalPath;
        vm.Model.ProgressPercent = item.TotalBytes > 0 ? item.TransferredBytes * 100.0 / item.TotalBytes : 100;
        vm.Model.BytesPerSecond = item.BytesPerSecond;
        vm.Model.TransferError = item.ErrorMessage;
        vm.RefreshFromModel();
        if (IsMediaSidebarOpen && item.State == TransferState.Completed)
            RefreshMediaSidebar();
    }

    public async Task ConnectAsync()
    {
        try
        {
            StatusBanner = LocalizationService.Instance.Format("Status.ConnectingTo", Peer.EffectiveName);
            await _engine.ConnectPeerAsync(PeerDeviceId);
            StatusBanner = string.Empty;
        }
        catch (Exception ex)
        {
            StatusBanner = LocalizationService.Instance.Format("Status.ConnectFailed", Peer.EffectiveName, LocalizationService.Instance.TranslateCoreMessage(ex.Message));
        }
    }

    public async Task SendCurrentTextAsync()
    {
        string text = DraftText.Trim();
        if (string.IsNullOrEmpty(text)) return;

        var editing = EditingMessage;
        var replyTo = ReplyingToMessage?.Model;

        DraftText = string.Empty;
        EditingMessage = null;
        ReplyingToMessage = null;
        _typingStopTimer.Stop();
        _isTypingSent = false;
        _ = _engine.SendTypingAsync(PeerDeviceId, false);

        try
        {
            if (editing is not null)
            {
                await _engine.EditMessageAsync(PeerDeviceId, editing.Id, text);
            }
            else
            {
                await _engine.SendTextAsync(PeerDeviceId, text, replyTo);
            }
            StatusBanner = string.Empty;
        }
        catch (Exception ex)
        {
            StatusBanner = LocalizationService.Instance.Format("Status.SendMessageFailed", LocalizationService.Instance.TranslateCoreMessage(ex.Message));
        }
    }

    public async Task HandleDroppedPathsAsync(IEnumerable<string> paths)
    {
        var pathList = paths.ToList();
        if (pathList.Count == 0) return;

        try
        {
            StatusBanner = LocalizationService.Instance.Format("Status.SendingItems", pathList.Count, Peer.EffectiveName);
            await _engine.SendFilesOrFoldersAsync(PeerDeviceId, pathList);
            StatusBanner = string.Empty;
        }
        catch (Exception ex)
        {
            StatusBanner = LocalizationService.Instance.Format("Status.SendFailed", LocalizationService.Instance.TranslateCoreMessage(ex.Message));
        }
    }

    public async Task HandlePastedImageAsync(BitmapSource image)
    {
        var encoded = Services.ClipboardImageHelper.EncodeBitmapSourceToOpaqueSafePng(image);
        if (encoded is not null)
            await HandlePastedImageBytesAsync(encoded.Value.PngBytes);
    }

    public async Task HandlePastedImageBytesAsync(byte[] pngBytes)
    {
        try
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "AiLocalShare_Clip");
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, $"Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..4]}.png");

            await File.WriteAllBytesAsync(filePath, pngBytes);
            await _engine.SendFilesOrFoldersAsync(PeerDeviceId, [filePath]);
        }
        catch (Exception ex)
        {
            StatusBanner = LocalizationService.Instance.Format("Status.PasteImageFailed", LocalizationService.Instance.TranslateCoreMessage(ex.Message));
        }
    }

    public void RenamePeer(string newAlias) => _engine.SetPeerAlias(PeerDeviceId, newAlias);

    private async Task PickAndSendFilesAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = LocalizationService.Instance.Format("Dialog.SendFilesTitle", Peer.EffectiveName)
        };
        if (dlg.ShowDialog() == true)
            await HandleDroppedPathsAsync(dlg.FileNames);
    }

    private async Task PickAndSendFolderAsync()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Multiselect = true,
            Title = LocalizationService.Instance.Format("Dialog.SendFolderTitle", Peer.EffectiveName)
        };
        if (dlg.ShowDialog() == true)
            await HandleDroppedPathsAsync(dlg.FolderNames);
    }

    private void HandleComposeTyping()
    {
        if (!string.IsNullOrWhiteSpace(DraftText))
        {
            if (!_isTypingSent)
            {
                _isTypingSent = true;
                _ = _engine.SendTypingAsync(PeerDeviceId, true);
            }
            _typingStopTimer.Stop();
            _typingStopTimer.Start();
        }
    }

    public void RefreshLocalization()
    {
        foreach (var msgVm in Messages)
        {
            if (msgVm.ShowDateHeader)
                msgVm.DateHeaderText = FormatDateHeader(msgVm.Model.TimestampUtc.ToLocalTime().Date);
            msgVm.RefreshLocalization();
        }
    }

    private static string FormatDateHeader(DateTime localDate)
    {
        var today = DateTime.Now.Date;
        if (localDate == today) return LocalizationService.Instance["Message.Today"];
        if (localDate == today.AddDays(-1)) return LocalizationService.Instance["Message.Yesterday"];
        return localDate.ToString("yyyy/MM/dd");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.WhiteboardOpReceived -= OnEngineWhiteboardActivity;
        Host.CallManager.CallStateChanged -= OnCallStateChanged;
        Host.CallManager.PropertyChanged -= OnCallManagerPropertyChanged;
        _typingStopTimer.Stop();
        _whiteboard?.Dispose();
    }
}
