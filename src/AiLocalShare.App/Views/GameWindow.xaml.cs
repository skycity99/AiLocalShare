using System.Windows;
using AiLocalShare.App.ViewModels;

namespace AiLocalShare.App.Views;

public partial class GameWindow : Window
{
    public GameWindow(GamesViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        PoppedGamesView.DataContext = vm;
    }
}
