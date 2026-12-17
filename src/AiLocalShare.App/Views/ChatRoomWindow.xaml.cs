using System.Windows;
using AiLocalShare.App.Services;
using AiLocalShare.App.ViewModels;

namespace AiLocalShare.App.Views;

public partial class ChatRoomWindow : Window
{
    private readonly ChatRoomViewModel _room;

    public ChatRoomWindow(ChatRoomViewModel room)
    {
        InitializeComponent();
        _room = room;
        DataContext = room;
        RoomControl.ShowPopOutButton = false;
        room.IsPoppedOut = true;

        WindowPlacementHelper.AttachTaskbarSafeMaximize(this);
        WindowPlacementHelper.ClampAndCenterInWorkArea(this, 740, 640);
    }

    private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaxRestoreClicked(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            RootBorder.Margin = new Thickness(0);
            MaxBtn.Content = "❐";
        }
        else
        {
            RootBorder.Margin = new Thickness(0);
            MaxBtn.Content = "☐";
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _room.IsPoppedOut = false;
    }
}
