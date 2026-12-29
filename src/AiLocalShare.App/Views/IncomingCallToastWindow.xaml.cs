using System.Windows;
using System.Windows.Threading;

namespace AiLocalShare.App.Views;

public partial class IncomingCallToastWindow : Window
{
    private readonly Action<bool> _onAccept;
    private readonly Action _onDecline;
    private readonly DispatcherTimer _timeoutTimer;

    public IncomingCallToastWindow(
        string callerName,
        string initials,
        string subtitle,
        bool isVideoCall,
        Action<bool> onAccept,
        Action onDecline)
    {
        InitializeComponent();
        CallerNameText.Text = callerName;
        InitialsText.Text = initials;
        CallSubtitleText.Text = subtitle;
        _onAccept = onAccept;
        _onDecline = onDecline;

        if (!isVideoCall)
        {
            AcceptVideoBtn.Visibility = Visibility.Collapsed;
            ActionGrid.Columns = 2;
            AcceptAudioBtn.Style = (Style)FindResource("PrimaryButtonStyle");
            AcceptAudioBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
            AcceptAudioBtn.Margin = new Thickness(0, 0, 6, 0);
            DeclineBtn.Margin = new Thickness(6, 0, 0, 0);
        }

        Loaded += (_, _) =>
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - ActualWidth - 12;
            Top = workArea.Bottom - ActualHeight - 12;
        };

        _timeoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
        _timeoutTimer.Tick += (_, _) =>
        {
            _timeoutTimer.Stop();
            Close();
            _onDecline();
        };
        _timeoutTimer.Start();
    }

    public void DismissWithoutAction()
    {
        _timeoutTimer.Stop();
        Close();
    }

    private void OnAcceptVideoClicked(object sender, RoutedEventArgs e)
    {
        _timeoutTimer.Stop();
        Close();
        _onAccept(true);
    }

    private void OnAcceptAudioClicked(object sender, RoutedEventArgs e)
    {
        _timeoutTimer.Stop();
        Close();
        _onAccept(false);
    }

    private void OnDeclineClicked(object sender, RoutedEventArgs e)
    {
        _timeoutTimer.Stop();
        Close();
        _onDecline();
    }
}
