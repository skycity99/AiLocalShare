using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace AiLocalShare.App.Views;

public partial class ToastWindow : Window
{
    private readonly string _peerDeviceId;
    private readonly Action<string> _onClick;
    private readonly DispatcherTimer _autoCloseTimer;

    public ToastWindow(string title, string body, string initials, string peerDeviceId, Action<string> onClick)
    {
        InitializeComponent();
        _peerDeviceId = peerDeviceId;
        _onClick = onClick;

        TitleText.Text = title;
        BodyText.Text = body;
        InitialsText.Text = initials;

        Loaded += (_, _) => PositionBottomRight();

        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            Close();
        };
        _autoCloseTimer.Start();
    }

    private void PositionBottomRight()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - 12;
        Top = workArea.Bottom - ActualHeight - 12;
    }

    private void OnToastClicked(object sender, MouseButtonEventArgs e)
    {
        _autoCloseTimer.Stop();
        Close();
        _onClick(_peerDeviceId);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _autoCloseTimer.Stop();
        Close();
    }
}
