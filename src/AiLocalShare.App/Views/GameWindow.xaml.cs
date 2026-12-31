using System.Windows;
using AiLocalShare.App.ViewModels;

namespace AiLocalShare.App.Views;

public partial class GameWindow : Window
{
    public GameWindow(GamesViewModel vm)
    {
        InitializeComponent();
        PoppedGamesView.IsPoppedHost = true;
        DataContext = vm;
        PoppedGamesView.DataContext = vm;
    }
}
