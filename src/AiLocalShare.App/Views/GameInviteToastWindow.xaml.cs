using System.Windows;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;

namespace AiLocalShare.App.Views;

public partial class GameInviteToastWindow : Window
{
    private readonly Action<bool> _onDecision;
    private readonly DispatcherTimer _autoDismissTimer;
    private bool _decided;

    public GameInviteToastWindow(string peerName, string initials, int boardWidth, Action<bool> onDecision, string gameKind = "Tetris")
    {
        InitializeComponent();
        _onDecision = onDecision;
        PeerNameText.Text = peerName;
        InitialsText.Text = initials;
        string displayName = Core.Games.GameKindHelper.Parse(gameKind).GetDisplayName();
        DetailsText.Text = gameKind switch
        {
            "Gomoku" => LocalizationService.Instance.Format("Games.InviteDetailsGomoku", displayName, boardWidth),
            "Puyo" => LocalizationService.Instance.Format("Games.InviteDetailsGrid", displayName, boardWidth),
            "Columns" => LocalizationService.Instance.Format("Games.InviteDetailsGrid", displayName, boardWidth),
            _ => LocalizationService.Instance.Format("Games.InviteDetails", boardWidth)
        };

        Loaded += (_, _) => PositionBottomRight();
        Closed += (_, _) =>
        {
            _autoDismissTimer?.Stop();
            if (!_decided)
            {
                _decided = true;
                _onDecision(false);
            }
        };

        _autoDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
        _autoDismissTimer.Tick += (_, _) => Close();
        _autoDismissTimer.Start();
    }

    private void PositionBottomRight()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Right - ActualWidth - 14;
        Top = work.Bottom - ActualHeight - 14;
    }

    private void OnAcceptClicked(object sender, RoutedEventArgs e)
    {
        if (_decided) return;
        _decided = true;
        _autoDismissTimer.Stop();
        _onDecision(true);
        Close();
    }

    private void OnDeclineClicked(object sender, RoutedEventArgs e)
    {
        if (_decided) return;
        _decided = true;
        _autoDismissTimer.Stop();
        _onDecision(false);
        Close();
    }
}
