using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using AiLocalShare.App.Localization;
using System.Windows.Input;
using AiLocalShare.App.ViewModels;
using WpfClipboard = System.Windows.Clipboard;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AiLocalShare.App.Views;

public partial class ChatRoomControl : WpfUserControl
{
    public static readonly DependencyProperty ShowBackButtonProperty = DependencyProperty.Register(
        nameof(ShowBackButton), typeof(bool), typeof(ChatRoomControl), new PropertyMetadata(false));

    public static readonly DependencyProperty OtherUnreadCountProperty = DependencyProperty.Register(
        nameof(OtherUnreadCount), typeof(int), typeof(ChatRoomControl), new PropertyMetadata(0));

    public static readonly DependencyProperty IsNarrowHeaderProperty = DependencyProperty.Register(
        nameof(IsNarrowHeader), typeof(bool), typeof(ChatRoomControl), new PropertyMetadata(false));

    public static readonly DependencyProperty IsCompactSearchOpenProperty = DependencyProperty.Register(
        nameof(IsCompactSearchOpen), typeof(bool), typeof(ChatRoomControl), new PropertyMetadata(false));

    public bool ShowBackButton
    {
        get => (bool)GetValue(ShowBackButtonProperty);
        set => SetValue(ShowBackButtonProperty, value);
    }

    public int OtherUnreadCount
    {
        get => (int)GetValue(OtherUnreadCountProperty);
        set => SetValue(OtherUnreadCountProperty, value);
    }

    public bool IsNarrowHeader
    {
        get => (bool)GetValue(IsNarrowHeaderProperty);
        set => SetValue(IsNarrowHeaderProperty, value);
    }

    public bool IsCompactSearchOpen
    {
        get => (bool)GetValue(IsCompactSearchOpenProperty);
        set => SetValue(IsCompactSearchOpenProperty, value);
    }

    public event EventHandler? BackRequested;

    private ChatRoomViewModel? _boundRoom;
    private ChatMessageViewModel? _reactionTargetMessage;
    private Media.VoiceMessageService? _voiceRecorder;
    private System.Windows.Threading.DispatcherTimer? _voiceRecordTimer;
    private System.Windows.Media.MediaPlayer? _voicePlayer;
    private ChatMessageViewModel? _playingVoiceMsg;
    private System.Windows.Threading.DispatcherTimer? _voicePlayTimer;
    private bool _showPopOutButton = true;
    private bool _draggingMiniPip;
    private System.Windows.Point _miniPipDragStart;
    private double _miniPipOrigX;
    private double _miniPipOrigY;

    public bool ShowPopOutButton
    {
        get => _showPopOutButton;
        set => _showPopOutButton = value;
    }

    public ChatRoomControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) =>
        {
            StopActiveVoicePlayback();
            CancelActiveVoiceRecording();
        };
        ChatEmojiPicker.EmojiPicked += async args =>
        {
            if (_boundRoom is null) return;
            EmojiPickerControl.InsertInto(ComposeBox, args.Emoji);
            _boundRoom.DraftText = ComposeBox.Text;
            if (!args.StayOpen)
                ChatEmojiPopup.IsOpen = false;
            if (args.SubmitImmediately)
                await _boundRoom.SendCurrentTextAsync();
        };
        ReactionEmojiPicker.EmojiPicked += async args =>
        {
            ReactionEmojiPopup.IsOpen = false;
            var target = _reactionTargetMessage;
            _reactionTargetMessage = null;
            if (_boundRoom is null || target is null) return;
            await _boundRoom.ToggleReactionAsync(target, args.Emoji);
        };
    }

    private async void OnQuickReactionClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg)
            return;
        if (fe.Tag is not string emoji || string.IsNullOrWhiteSpace(emoji))
            return;
        await _boundRoom.ToggleReactionAsync(msg, emoji);
    }

    private void OnAddReactionClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement anchor || anchor.DataContext is not ChatMessageViewModel msg)
            return;
        OpenReactionPopup(anchor, msg);
    }

    private void OnBubbleContextAddReactionClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not System.Windows.Controls.MenuItem mi || mi.DataContext is not ChatMessageViewModel msg)
            return;
        var anchor = (mi.Parent as System.Windows.Controls.ContextMenu)?.PlacementTarget as FrameworkElement ?? this;
        OpenReactionPopup(anchor, msg);
    }

    private void OpenReactionPopup(FrameworkElement anchor, ChatMessageViewModel msg)
    {
        if (_boundRoom is null || msg.IsRecalled) return;
        _reactionTargetMessage = msg;
        ReactionEmojiPopup.PlacementTarget = anchor;
        ReactionEmojiPopup.IsOpen = true;
        ReactionEmojiPicker.RefreshView();
    }

    private void OnReactionEmojiPopupClosed(object? sender, EventArgs e)
    {
        _reactionTargetMessage = null;
    }

    private void OnChatEmojiClicked(object sender, RoutedEventArgs e)
    {
        ChatEmojiPopup.IsOpen = !ChatEmojiPopup.IsOpen;
        if (ChatEmojiPopup.IsOpen)
            ChatEmojiPicker.RefreshView();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundRoom is not null)
        {
            StopActiveVoicePlayback();
            CancelActiveVoiceRecording();
            _boundRoom.ScrollToBottomRequested -= ScrollToBottom;
            _boundRoom.FocusComposeRequested -= FocusComposeBox;
            _boundRoom.JumpToMessageRequested -= JumpToMessage;
            _boundRoom.PropertyChanged -= OnRoomPropertyChanged;
            if (_boundRoom.Messages is INotifyCollectionChanged oldNcc)
                oldNcc.CollectionChanged -= OnMessagesChanged;
        }

        _boundRoom = DataContext as ChatRoomViewModel;
        if (_boundRoom is not null)
        {
            _boundRoom.ScrollToBottomRequested += ScrollToBottom;
            _boundRoom.FocusComposeRequested += FocusComposeBox;
            _boundRoom.JumpToMessageRequested += JumpToMessage;
            _boundRoom.PropertyChanged += OnRoomPropertyChanged;
            if (_boundRoom.Messages is INotifyCollectionChanged newNcc)
                newNcc.CollectionChanged += OnMessagesChanged;
            EmbeddedWhiteboard.BindWithEngine(_boundRoom.GetOrCreateWhiteboard(), _boundRoom.Host.Engine);
            ChatEmojiPicker.BindEngine(_boundRoom.Host.Engine, allowQuickSend: true, isReactionMode: false);
            ReactionEmojiPicker.BindEngine(_boundRoom.Host.Engine, allowQuickSend: false, isReactionMode: true);
            UpdateCompactSubTabLabel();
            ScrollToBottom();
        }
    }

    private void OnRoomPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatRoomViewModel.IsEditingMessage) or nameof(ChatRoomViewModel.SendButtonLabel))
        {
            if (ActualWidth >= 480 && _boundRoom is not null)
                SendBtn.Content = _boundRoom.SendButtonLabel;
        }
        if (e.PropertyName is nameof(ChatRoomViewModel.ActiveSubTab) or nameof(ChatRoomViewModel.IsChatSubTab)
            or nameof(ChatRoomViewModel.IsWhiteboardOpen) or nameof(ChatRoomViewModel.IsVideoSubTab))
        {
            UpdateCompactSubTabLabel();
            if (_boundRoom is not null && !_boundRoom.IsChatSubTab && IsCompactSearchOpen)
                IsCompactSearchOpen = false;
        }
    }

    private void OnChatControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        double h = e.NewSize.Height;

        bool narrow = w < 620;
        if (IsNarrowHeader != narrow)
        {
            IsNarrowHeader = narrow;
            UpdateCompactSubTabLabel();
        }

        // Responsive ComposeBar
        ComposeHintText.Visibility = w < 560 ? Visibility.Collapsed : Visibility.Visible;
        bool ultraNarrow = w < 480;
        ComposeAttachInline.Visibility = ultraNarrow ? Visibility.Collapsed : Visibility.Visible;
        ComposeAttachMoreBtn.Visibility = ultraNarrow ? Visibility.Visible : Visibility.Collapsed;
        if (ultraNarrow)
        {
            SendBtn.Content = "➤";
            SendBtn.Padding = new Thickness(14, 0, 14, 0);
        }
        else
        {
            SendBtn.Content = LocalizationService.Instance["Chat.Send"];
            SendBtn.Padding = new Thickness(20, 0, 20, 0);
        }

        // Responsive MiniPiP sizing & re-clamp
        if (w > 0 && h > 0)
        {
            bool smallPip = w < 560;
            double pipW = smallPip ? 168 : 252;
            double pipH = smallPip ? 104 : 158;
            MiniPipWindow.Width = pipW;
            MiniPipWindow.Height = pipH;
            MiniPipTransform.X = Math.Clamp(MiniPipTransform.X, Math.Min(0, -(w - pipW - 28)), 10);
            MiniPipTransform.Y = Math.Clamp(MiniPipTransform.Y, Math.Min(0, -(h - pipH - 120)), 60);
        }
    }

    private void OnComposeAttachMoreClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement anchor) return;
        var loc = LocalizationService.Instance;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = anchor };
        var filesItem = new System.Windows.Controls.MenuItem { Header = $"📎  {loc["Chat.PickFilesToolTip"]}" };
        filesItem.Click += (_, _) => _boundRoom.PickAndSendFilesCommand.Execute(null);
        menu.Items.Add(filesItem);
        var folderItem = new System.Windows.Controls.MenuItem { Header = $"📁  {loc["Chat.PickFolderToolTip"]}" };
        folderItem.Click += (_, _) => _boundRoom.PickAndSendFolderCommand.Execute(null);
        menu.Items.Add(folderItem);
        menu.IsOpen = true;
    }

    private void OnBackButtonClicked(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void OnCompactSubTabDropdownClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement anchor) return;
        var loc = LocalizationService.Instance;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = anchor };

        var chatItem = new System.Windows.Controls.MenuItem { Header = $"💬  {loc["Chat.SubTabChat"]}", IsChecked = _boundRoom.IsChatSubTab };
        chatItem.Click += (_, _) => _boundRoom.ActiveSubTab = RoomSubTab.Chat;
        menu.Items.Add(chatItem);

        var wbItem = new System.Windows.Controls.MenuItem { Header = $"🎨  {loc["Chat.SubTabWhiteboard"]}", IsChecked = _boundRoom.IsWhiteboardOpen };
        wbItem.Click += (_, _) => { _boundRoom.ActiveSubTab = RoomSubTab.Whiteboard; Dispatcher.BeginInvoke(() => EmbeddedWhiteboard.Focus()); };
        menu.Items.Add(wbItem);

        var vidItem = new System.Windows.Controls.MenuItem { Header = $"📹  {loc["Chat.SubTabVideo"]}", IsChecked = _boundRoom.IsVideoSubTab };
        vidItem.Click += (_, _) => _boundRoom.ActiveSubTab = RoomSubTab.Video;
        menu.Items.Add(vidItem);

        menu.IsOpen = true;
    }

    private void OnSearchToggleClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || !_boundRoom.IsChatSubTab) return;
        IsCompactSearchOpen = !IsCompactSearchOpen;
        if (IsCompactSearchOpen)
            Dispatcher.BeginInvoke(() => CompactSearchBox.Focus());
    }

    private void OnCloseCompactSearchClicked(object sender, RoutedEventArgs e)
    {
        IsCompactSearchOpen = false;
        if (_boundRoom is not null)
            _boundRoom.SearchText = string.Empty;
    }

    private void UpdateCompactSubTabLabel()
    {
        if (_boundRoom is null) return;
        CompactSubTabBtn.ApplyTemplate();
        if (CompactSubTabBtn.Template.FindName("CompactSubTabText", CompactSubTabBtn) is TextBlock tb)
        {
            var loc = LocalizationService.Instance;
            tb.Text = _boundRoom.ActiveSubTab switch
            {
                RoomSubTab.Whiteboard => loc["Chat.SubTabWhiteboard"],
                RoomSubTab.Video => loc["Chat.SubTabVideo"],
                _ => loc["Chat.SubTabChat"]
            };
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScrollToBottom();

    private void OnSelectChatSubTabClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is not null)
            _boundRoom.ActiveSubTab = RoomSubTab.Chat;
    }

    private void OnSelectWhiteboardSubTabClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is not null)
        {
            _boundRoom.ActiveSubTab = RoomSubTab.Whiteboard;
            Dispatcher.BeginInvoke(() => EmbeddedWhiteboard.Focus());
        }
    }

    private void OnSelectVideoSubTabClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is not null)
            _boundRoom.ActiveSubTab = RoomSubTab.Video;
    }

    private void OnMoreActionsClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement anchor) return;

        var loc = LocalizationService.Instance;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = anchor };

        if (IsNarrowHeader)
        {
            if (_boundRoom.IsChatSubTab)
            {
                var searchItem = new System.Windows.Controls.MenuItem { Header = $"🔍  {loc["Chat.SearchInChat"]}" };
                searchItem.Click += (_, _) =>
                {
                    IsCompactSearchOpen = true;
                    Dispatcher.BeginInvoke(() => CompactSearchBox.Focus());
                };
                menu.Items.Add(searchItem);
            }

            var vidCall = new System.Windows.Controls.MenuItem { Header = loc["Call.StartVideoCall"] };
            vidCall.Click += (_, _) => _boundRoom.StartVideoCallCommand.Execute(null);
            menu.Items.Add(vidCall);

            var audCall = new System.Windows.Controls.MenuItem { Header = loc["Call.StartAudioCall"] };
            audCall.Click += (_, _) => _boundRoom.StartAudioCallCommand.Execute(null);
            menu.Items.Add(audCall);

            if (_boundRoom.Peer.IsDisconnected)
            {
                var conn = new System.Windows.Controls.MenuItem { Header = $"🔌  {loc["Peers.Connect"]}" };
                conn.Click += (_, _) => _boundRoom.ConnectCommand.Execute(null);
                menu.Items.Add(conn);
            }

            menu.Items.Add(new System.Windows.Controls.Separator());
        }

        if (_boundRoom.Peer.IsConnected)
        {
            var reconnect = new System.Windows.Controls.MenuItem { Header = $"🔄  {loc["Chat.Reconnect"]}" };
            reconnect.Click += (_, _) => _boundRoom.ConnectCommand.Execute(null);
            menu.Items.Add(reconnect);

            var disconnect = new System.Windows.Controls.MenuItem { Header = $"⏏  {loc["Peers.Disconnect"]}" };
            disconnect.Click += (_, _) => _boundRoom.DisconnectCommand.Execute(null);
            menu.Items.Add(disconnect);

            menu.Items.Add(new System.Windows.Controls.Separator());
        }

        if (_showPopOutButton)
        {
            var popChat = new System.Windows.Controls.MenuItem { Header = $"⧉  {loc["Chat.PopOut"]}" };
            popChat.Click += (_, _) => _boundRoom.PopOutCommand.Execute(null);
            menu.Items.Add(popChat);
        }

        var popWb = new System.Windows.Controls.MenuItem { Header = "🖼  獨立白板視窗" };
        popWb.Click += (_, _) => _boundRoom.PopOutWhiteboardCommand.Execute(null);
        menu.Items.Add(popWb);

        menu.Items.Add(new System.Windows.Controls.Separator());

        var pin = new System.Windows.Controls.MenuItem
        {
            Header = _boundRoom.Peer.IsPinned ? "📌  取消置頂聯絡人" : "📌  置頂聯絡人"
        };
        pin.Click += (_, _) => _boundRoom.TogglePinCommand.Execute(null);
        menu.Items.Add(pin);

        var rename = new System.Windows.Controls.MenuItem { Header = $"📝  {loc["Chat.RenameToolTip"]}" };
        rename.Click += (_, _) => OnRenamePeerClicked(anchor, e);
        menu.Items.Add(rename);

        var clear = new System.Windows.Controls.MenuItem { Header = $"🗑  {loc["Chat.ClearHistoryToolTip"]}" };
        clear.Click += (_, _) => _boundRoom.ClearHistoryCommand.Execute(null);
        menu.Items.Add(clear);

        menu.IsOpen = true;
    }

    private void OnMiniPipMicClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _boundRoom?.Host.CallManager.ToggleMicMute();
    }

    private void OnMiniPipSystemAudioClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _boundRoom?.Host.CallManager.ToggleSystemAudio();
    }

    private void OnMiniPipCamClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _boundRoom?.Host.CallManager.ToggleCamera();
    }

    private async void OnMiniPipHangupClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_boundRoom is not null)
            await _boundRoom.Host.CallManager.HangupAsync();
    }

    private void OnMiniPipMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement fe && fe.TemplatedParent is System.Windows.Controls.Button) return;
        _draggingMiniPip = true;
        _miniPipDragStart = e.GetPosition(this);
        _miniPipOrigX = MiniPipTransform.X;
        _miniPipOrigY = MiniPipTransform.Y;
        MiniPipWindow.CaptureMouse();
    }

    private void OnMiniPipMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_draggingMiniPip) return;
        var pos = e.GetPosition(this);
        MiniPipTransform.X = Math.Clamp(_miniPipOrigX + (pos.X - _miniPipDragStart.X), Math.Min(0, -(ActualWidth - MiniPipWindow.Width - 28)), 10);
        MiniPipTransform.Y = Math.Clamp(_miniPipOrigY + (pos.Y - _miniPipDragStart.Y), Math.Min(0, -(ActualHeight - MiniPipWindow.Height - 120)), 60);
    }

    private void OnMiniPipMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingMiniPip) return;
        _draggingMiniPip = false;
        MiniPipWindow.ReleaseMouseCapture();
    }

    private void ScrollToBottom()
    {
        Dispatcher.BeginInvoke(() => ChatScrollViewer.ScrollToEnd());
    }

    private void FocusComposeBox()
    {
        Dispatcher.BeginInvoke(() =>
        {
            ComposeBox.Focus();
            ComposeBox.CaretPosition = ComposeBox.Document.ContentEnd;
        });
    }

    private void OnMessageMoreActionsClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement anchor || anchor.DataContext is not ChatMessageViewModel msg)
            return;

        var loc = LocalizationService.Instance;
        var host = _boundRoom.Host;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = anchor };

        if (!msg.IsRecalled)
        {
            var reactItem = new System.Windows.Controls.MenuItem { Header = $"😊  {loc["Reaction.ChooseEmoji"]}" };
            reactItem.Click += (_, _) => OpenReactionPopup(anchor, msg);
            menu.Items.Add(reactItem);

            var replyItem = new System.Windows.Controls.MenuItem { Header = "↩  回覆" };
            replyItem.Click += (_, _) => host.ReplyMessageCommand.Execute(msg);
            menu.Items.Add(replyItem);

            if (msg.CanPin)
            {
                var pinItem = new System.Windows.Controls.MenuItem { Header = $"📌  {msg.PinMenuHeader}" };
                pinItem.Click += (_, _) => host.TogglePinMessageCommand.Execute(msg);
                menu.Items.Add(pinItem);
            }

            menu.Items.Add(new System.Windows.Controls.Separator());
        }

        if (msg.CanEdit)
        {
            var editItem = new System.Windows.Controls.MenuItem { Header = "✎  編輯訊息" };
            editItem.Click += (_, _) => host.EditMessageCommand.Execute(msg);
            menu.Items.Add(editItem);
        }

        if (msg.IsText)
        {
            var copyItem = new System.Windows.Controls.MenuItem { Header = $"📋  {loc["Chat.CopyTextToolTip"]}" };
            copyItem.Click += (_, _) => host.CopyMessageTextCommand.Execute(msg);
            menu.Items.Add(copyItem);

            var saveItem = new System.Windows.Controls.MenuItem { Header = "💾  存成 .txt 檔案" };
            saveItem.Click += (_, _) => host.SaveMessageTextCommand.Execute(msg);
            menu.Items.Add(saveItem);
        }

        if (msg.CanResendAny)
        {
            var resendItem = new System.Windows.Controls.MenuItem { Header = loc["Chat.ResendMessage"] };
            resendItem.Click += (_, _) => host.ResendMessageCommand.Execute(msg);
            menu.Items.Add(resendItem);
        }

        if (msg.CanEditResend)
        {
            var editResendItem = new System.Windows.Controls.MenuItem { Header = loc["Chat.EditResendMessage"] };
            editResendItem.Click += (_, _) => host.EditResendMessageCommand.Execute(msg);
            menu.Items.Add(editResendItem);
        }

        if (msg.CanRecall)
        {
            if (menu.Items.Count > 0)
                menu.Items.Add(new System.Windows.Controls.Separator());
            var recallItem = new System.Windows.Controls.MenuItem { Header = loc["Chat.RecallMessage"] };
            recallItem.Click += (_, _) => host.RecallMessageCommand.Execute(msg);
            menu.Items.Add(recallItem);
        }

        if (menu.Items.Count > 0)
            menu.Items.Add(new System.Windows.Controls.Separator());

        var deleteItem = new System.Windows.Controls.MenuItem
        {
            Header = loc["Chat.DeleteLocalMessage"],
            Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush")
        };
        deleteItem.Click += (_, _) => host.DeleteLocalMessageCommand.Execute(msg);
        menu.Items.Add(deleteItem);

        menu.IsOpen = true;
    }

    private void OnChatPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_boundRoom is not null && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            _boundRoom.Host.AdjustChatFontSize(e.Delta > 0 ? 1.0 : -1.0);
        }
    }

    private void OnControlPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_boundRoom is null) return;

        if (_boundRoom.IsVideoSubTab && _boundRoom.Host.PushToTalkEnabled && e.Key == Key.Space)
        {
            _boundRoom.Host.CallManager.SetPushToTalkHeld(true);
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        if (e.Key == Key.M && _boundRoom.IsCallActiveInRoom)
        {
            _boundRoom.Host.CallManager.ToggleMicMute();
            e.Handled = true;
        }
        else if (e.Key == Key.E && _boundRoom.IsChatSubTab)
        {
            e.Handled = true;
            OnChatEmojiClicked(sender, e);
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            _boundRoom.Host.ChatFontSize = 13.5;
            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add)
        {
            _boundRoom.Host.AdjustChatFontSize(1.0);
            e.Handled = true;
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            _boundRoom.Host.AdjustChatFontSize(-1.0);
            e.Handled = true;
        }
    }

    private void OnControlPreviewKeyUp(object sender, WpfKeyEventArgs e)
    {
        if (_boundRoom is not null && _boundRoom.IsVideoSubTab && e.Key == Key.Space)
            _boundRoom.Host.CallManager.SetPushToTalkHeld(false);
    }

    private void OnFileCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (_boundRoom is not null && sender is FrameworkElement fe && fe.DataContext is ChatMessageViewModel msg)
        {
            if (msg.IsTransferCompleted)
                _boundRoom.Host.OpenFileCommand.Execute(msg);
        }
    }

    private void OnImageCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (_boundRoom is not null && sender is FrameworkElement fe && fe.DataContext is ChatMessageViewModel msg)
            _boundRoom.Host.OpenImagePreviewCommand.Execute(msg);
    }

    private void OnRemoveMediaImageClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_boundRoom is not null && sender is FrameworkElement fe && fe.DataContext is ChatMessageViewModel msg)
            _boundRoom.RemoveMediaItem(msg);
    }

    private void OnRemoveMediaFileClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_boundRoom is not null && sender is FrameworkElement fe && fe.DataContext is ChatMessageViewModel msg)
            _boundRoom.RemoveMediaItem(msg);
    }

    private void OnComposePreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_boundRoom is null) return;
        if (e.Key == Key.Escape && _boundRoom.ComposeBannerVisible)
        {
            e.Handled = true;
            _boundRoom.CancelComposeBannerCommand.Execute(null);
            return;
        }
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (_boundRoom.SendTextCommand.CanExecute(null))
                _boundRoom.SendTextCommand.Execute(null);
        }
    }

    private void OnReplyQuoteClicked(object sender, MouseButtonEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg)
            return;
        if (string.IsNullOrWhiteSpace(msg.ReplyToMessageId)) return;
        e.Handled = true;
        JumpToMessage(msg.ReplyToMessageId);
    }

    private void OnPinnedBarClicked(object sender, MouseButtonEventArgs e)
    {
        var pinned = _boundRoom?.LatestPinnedMessage;
        if (pinned is null) return;
        JumpToMessage(pinned.Id);
    }

    private void OnPinnedPopupItemClicked(object sender, MouseButtonEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg)
            return;
        _boundRoom.IsPinnedListOpen = false;
        JumpToMessage(msg.Id);
    }

    private void OnPinnedPopupUnpinClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg)
            return;
        _boundRoom.UnpinMessageCommand.Execute(msg);
    }

    private async void JumpToMessage(string messageId)
    {
        if (_boundRoom is null || string.IsNullOrWhiteSpace(messageId)) return;
        var target = _boundRoom.Messages.FirstOrDefault(m => m.Id == messageId);
        if (target is null)
        {
            _boundRoom.StatusBanner = "找不到原始訊息（可能已被刪除或不在目前篩選結果中）。";
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            MessagesItemsControl.UpdateLayout();
            if (MessagesItemsControl.ItemContainerGenerator.ContainerFromItem(target) is FrameworkElement container)
                container.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);

        target.IsHighlighted = true;
        await Task.Delay(1400);
        target.IsHighlighted = false;
    }

    private void OnCodeBlockRichTextLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RichTextBox rtb || rtb.Tag is not ChatSegmentViewModel seg)
            return;
        bool isDark = true;
        double fontSize = _boundRoom?.Host.ChatFontSize ?? 13.0;
        rtb.Document = LightweightSyntaxHighlighter.BuildDocument(seg.Text, seg.Language, isDark, fontSize);
    }

    private void OnVoiceToggleClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null) return;
        if (_boundRoom.Host.CallManager.State == AiLocalShare.Core.Models.CallState.Active)
        {
            _boundRoom.StatusBanner = "通話進行中無法同時錄製語音訊息。";
            return;
        }

        if (_voiceRecorder is { IsRecording: true })
        {
            OnVoiceStopSendClicked(sender, e);
            return;
        }

        _voiceRecorder ??= new Media.VoiceMessageService((cat, msg) => _boundRoom?.Host.Engine.LogMediaDiagnostic(cat, msg));
        _voiceRecorder.LevelChanged -= OnVoiceLevelChanged;
        _voiceRecorder.LevelChanged += OnVoiceLevelChanged;
        _voiceRecorder.MaxDurationReached -= OnVoiceMaxDuration;
        _voiceRecorder.MaxDurationReached += OnVoiceMaxDuration;

        if (!_voiceRecorder.StartRecording(_boundRoom.Host.Engine.Settings.PreferredMicId))
        {
            _boundRoom.StatusBanner = "無法啟動麥克風錄音。";
            return;
        }

        _boundRoom.IsRecordingVoice = true;
        _boundRoom.VoiceRecordElapsedText = "0:00";
        _voiceRecordTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _voiceRecordTimer.Tick -= OnVoiceRecordTick;
        _voiceRecordTimer.Tick += OnVoiceRecordTick;
        _voiceRecordTimer.Start();
    }

    private void OnVoiceLevelChanged(float level)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_boundRoom is not null && _boundRoom.IsRecordingVoice)
                _boundRoom.VoiceRecordLevel = level;
        });
    }

    private void OnVoiceRecordTick(object? sender, EventArgs e)
    {
        if (_boundRoom is null || _voiceRecorder is null || !_voiceRecorder.IsRecording)
        {
            _voiceRecordTimer?.Stop();
            return;
        }
        var ts = TimeSpan.FromSeconds(_voiceRecorder.ElapsedSeconds);
        _boundRoom.VoiceRecordElapsedText = $"{(int)ts.TotalMinutes}:{ts.Seconds:00}";
    }

    private void OnVoiceMaxDuration() => Dispatcher.BeginInvoke(() => OnVoiceStopSendClicked(this, new RoutedEventArgs()));

    private void OnVoiceCancelClicked(object sender, RoutedEventArgs e) => CancelActiveVoiceRecording();

    private void CancelActiveVoiceRecording()
    {
        _voiceRecordTimer?.Stop();
        _voiceRecorder?.CancelRecording();
        if (_boundRoom is not null)
        {
            _boundRoom.IsRecordingVoice = false;
            _boundRoom.VoiceRecordLevel = 0;
        }
    }

    private async void OnVoiceStopSendClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null || _voiceRecorder is null) return;
        _voiceRecordTimer?.Stop();
        _boundRoom.IsRecordingVoice = false;
        _boundRoom.VoiceRecordLevel = 0;

        var res = await _voiceRecorder.StopAndEncodeAsync();
        if (res is null)
        {
            _boundRoom.StatusBanner = "錄音時間過短或編碼失敗，已捨棄。";
            return;
        }

        try
        {
            await _boundRoom.Host.Engine.SendVoiceMessageAsync(
                _boundRoom.PeerDeviceId,
                res.FilePath,
                res.DurationSeconds,
                res.WaveformJson);
            _boundRoom.StatusBanner = string.Empty;
        }
        catch (Exception ex)
        {
            _boundRoom.StatusBanner = $"傳送語音訊息失敗：{ex.Message}";
        }
    }

    private void OnVoicePlayToggleClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg)
            return;

        if (string.IsNullOrWhiteSpace(msg.LocalFilePath) || !System.IO.File.Exists(msg.LocalFilePath))
            return;

        if (ReferenceEquals(_playingVoiceMsg, msg) && _voicePlayer is not null)
        {
            if (msg.IsVoicePlaying)
            {
                _voicePlayer.Pause();
                msg.IsVoicePlaying = false;
                _voicePlayTimer?.Stop();
            }
            else
            {
                _voicePlayer.SpeedRatio = msg.VoiceSpeed;
                _voicePlayer.Play();
                msg.IsVoicePlaying = true;
                _voicePlayTimer?.Start();
            }
            return;
        }

        StopActiveVoicePlayback();
        _playingVoiceMsg = msg;
        _voicePlayer = new System.Windows.Media.MediaPlayer();
        _voicePlayer.Open(new Uri(msg.LocalFilePath, UriKind.Absolute));
        _voicePlayer.SpeedRatio = msg.VoiceSpeed;
        _voicePlayer.MediaEnded += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_playingVoiceMsg, msg))
                {
                    msg.IsVoicePlaying = false;
                    msg.VoiceProgressRatio = 0;
                    _voicePlayTimer?.Stop();
                    _voicePlayer?.Stop();
                }
            });
        };
        _voicePlayer.Play();
        msg.IsVoicePlaying = true;

        _voicePlayTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _voicePlayTimer.Tick -= OnVoicePlayTick;
        _voicePlayTimer.Tick += OnVoicePlayTick;
        _voicePlayTimer.Start();
    }

    private void OnVoicePlayTick(object? sender, EventArgs e)
    {
        if (_playingVoiceMsg is null || _voicePlayer is null) return;
        if (_voicePlayer.NaturalDuration.HasTimeSpan)
        {
            double total = _voicePlayer.NaturalDuration.TimeSpan.TotalSeconds;
            if (total > 0.01)
                _playingVoiceMsg.VoiceProgressRatio = _voicePlayer.Position.TotalSeconds / total;
        }
    }

    private void OnVoiceWaveformSeekClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg) return;
        if (!ReferenceEquals(_playingVoiceMsg, msg) || _voicePlayer is null || !_voicePlayer.NaturalDuration.HasTimeSpan)
            return;
        double ratio = Math.Clamp(e.GetPosition(fe).X / Math.Max(1, fe.ActualWidth), 0, 1);
        _voicePlayer.Position = TimeSpan.FromSeconds(_voicePlayer.NaturalDuration.TimeSpan.TotalSeconds * ratio);
        msg.VoiceProgressRatio = ratio;
    }

    private void OnVoiceSpeedClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not ChatMessageViewModel msg) return;
        msg.VoiceSpeed = msg.VoiceSpeed switch
        {
            < 1.2 => 1.5,
            < 1.8 => 2.0,
            _ => 1.0
        };
        if (ReferenceEquals(_playingVoiceMsg, msg) && _voicePlayer is not null)
            _voicePlayer.SpeedRatio = msg.VoiceSpeed;
    }

    private void StopActiveVoicePlayback()
    {
        _voicePlayTimer?.Stop();
        if (_playingVoiceMsg is not null)
            _playingVoiceMsg.IsVoicePlaying = false;
        _playingVoiceMsg = null;
        try
        {
            _voicePlayer?.Stop();
            _voicePlayer?.Close();
        }
        catch { }
        _voicePlayer = null;
    }

    private async void OnComposePreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (_boundRoom is null || e.Command != ApplicationCommands.Paste) return;

        if (WpfClipboard.ContainsFileDropList())
        {
            e.Handled = true;
            var files = WpfClipboard.GetFileDropList().Cast<string>().ToList();
            await _boundRoom.HandleDroppedPathsAsync(files);
        }
        else if (Services.ClipboardImageHelper.HasClipboardImage())
        {
            e.Handled = true;
            var clipImg = Services.ClipboardImageHelper.TryExtractClipboardImagePng();
            if (clipImg is { } extracted)
                await _boundRoom.HandlePastedImageBytesAsync(extracted.PngBytes);
        }
    }

    private void OnChatDragEnter(object sender, WpfDragEventArgs e)
    {
        if (_boundRoom is null) return;
        if (e.Data.GetDataPresent(WpfDataFormats.FileDrop))
        {
            e.Effects = WpfDragDropEffects.Copy;
            _boundRoom.IsDragOver = true;
        }
        else
        {
            e.Effects = WpfDragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnChatDragOver(object sender, WpfDragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(WpfDataFormats.FileDrop)
            ? WpfDragDropEffects.Copy
            : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private void OnChatDragLeave(object sender, WpfDragEventArgs e)
    {
        if (_boundRoom is not null)
            _boundRoom.IsDragOver = false;
    }

    private async void OnChatDrop(object sender, WpfDragEventArgs e)
    {
        if (_boundRoom is null) return;
        _boundRoom.IsDragOver = false;
        if (!e.Data.GetDataPresent(WpfDataFormats.FileDrop)) return;

        if (e.Data.GetData(WpfDataFormats.FileDrop) is string[] paths && paths.Length > 0)
            await _boundRoom.HandleDroppedPathsAsync(paths);
    }

    private void OnRenamePeerClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is null) return;

        var loc = LocalizationService.Instance;
        var owner = Window.GetWindow(this);
        var dialog = new Window
        {
            Title = loc["Chat.RenameDialogTitle"],
            Width = 380,
            Height = 165,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Background = (System.Windows.Media.Brush)FindResource("BgSecondaryBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = loc["Chat.RenameDialogPrompt"],
            Margin = new Thickness(0, 0, 0, 8)
        });

        var box = new System.Windows.Controls.TextBox
        {
            Text = _boundRoom.Peer.EffectiveName,
            Style = (Style)FindResource("ModernTextBoxStyle"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        box.SelectAll();
        root.Children.Add(box);

        var btnRow = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var okBtn = new System.Windows.Controls.Button
        {
            Content = loc["Chat.DialogOk"],
            IsDefault = true,
            Style = (Style)FindResource("PrimaryButtonStyle"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        okBtn.Click += (_, _) => { dialog.DialogResult = true; dialog.Close(); };

        var cancelBtn = new System.Windows.Controls.Button
        {
            Content = loc["Chat.DialogCancel"],
            IsCancel = true,
            Style = (Style)FindResource("SecondaryButtonStyle")
        };

        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        root.Children.Add(btnRow);
        dialog.Content = root;

        if (dialog.ShowDialog() == true)
            _boundRoom.RenamePeer(box.Text);
    }
}
