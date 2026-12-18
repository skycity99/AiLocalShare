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
    private ChatRoomViewModel? _boundRoom;

    public bool ShowPopOutButton
    {
        get => PopOutBtn.Visibility == Visibility.Visible;
        set => PopOutBtn.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public ChatRoomControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundRoom is not null)
        {
            _boundRoom.ScrollToBottomRequested -= ScrollToBottom;
            if (_boundRoom.Messages is INotifyCollectionChanged oldNcc)
                oldNcc.CollectionChanged -= OnMessagesChanged;
        }

        _boundRoom = DataContext as ChatRoomViewModel;
        if (_boundRoom is not null)
        {
            _boundRoom.ScrollToBottomRequested += ScrollToBottom;
            if (_boundRoom.Messages is INotifyCollectionChanged newNcc)
                newNcc.CollectionChanged += OnMessagesChanged;
            EmbeddedWhiteboard.BindWithEngine(_boundRoom.GetOrCreateWhiteboard(), _boundRoom.Host.Engine);
            ScrollToBottom();
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScrollToBottom();

    private void OnSelectChatSubTabClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is not null)
            _boundRoom.IsWhiteboardOpen = false;
    }

    private void OnSelectWhiteboardSubTabClicked(object sender, RoutedEventArgs e)
    {
        if (_boundRoom is not null)
        {
            _boundRoom.IsWhiteboardOpen = true;
            Dispatcher.BeginInvoke(() => EmbeddedWhiteboard.Focus());
        }
    }

    private void ScrollToBottom()
    {
        Dispatcher.BeginInvoke(() => ChatScrollViewer.ScrollToEnd());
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
        if (_boundRoom is null || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        if (e.Key is Key.D0 or Key.NumPad0)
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

    private void OnComposePreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_boundRoom is null) return;
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (_boundRoom.SendTextCommand.CanExecute(null))
                _boundRoom.SendTextCommand.Execute(null);
        }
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
        else if (WpfClipboard.ContainsImage())
        {
            e.Handled = true;
            var img = WpfClipboard.GetImage();
            if (img is not null)
                await _boundRoom.HandlePastedImageAsync(img);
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
