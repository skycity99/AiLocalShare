using System.Windows;

namespace AiLocalShare.App.Views;

public partial class CaptureCountdownWindow : Window
{
    public bool IsCancelled { get; private set; }

    public CaptureCountdownWindow(int seconds, bool isRegion)
    {
        InitializeComponent();
        SecondsText.Text = seconds.ToString();
        ModeLabel.Text = isRegion ? "倒數區域截圖" : "倒數全螢幕截圖";

        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 20;
        Top = wa.Top + 20;
    }

    public void UpdateRemaining(int seconds)
    {
        SecondsText.Text = Math.Max(0, seconds).ToString();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        IsCancelled = true;
        Close();
    }
}
