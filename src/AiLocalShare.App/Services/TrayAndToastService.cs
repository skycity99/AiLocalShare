using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Windows;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Views;
using Forms = System.Windows.Forms;

namespace AiLocalShare.App.Services;

public sealed class TrayAndToastService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private ToastWindow? _activeToast;
    private bool _disposed;

    public event Action? OpenWindowRequested;
    public event Action? RescanRequested;
    public event Action? ExitRequested;
    public event Action<string>? ToastPeerClicked;

    public TrayAndToastService()
    {
        _trayIcon = CreateAppIcon();

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Visible = true
        };

        RebuildTrayMenu();
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

        _notifyIcon.DoubleClick += (_, _) => OpenWindowRequested?.Invoke();
    }

    private void OnLanguageChanged()
    {
        if (_disposed) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(RebuildTrayMenu);
    }

    private void RebuildTrayMenu()
    {
        if (_disposed) return;
        var loc = LocalizationService.Instance;
        var oldMenu = _notifyIcon.ContextMenuStrip;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(loc["Tray.Open"], null, (_, _) => OpenWindowRequested?.Invoke());
        menu.Items.Add(loc["Tray.Rescan"], null, (_, _) => RescanRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(loc["Tray.Exit"], null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon.ContextMenuStrip = menu;
        _notifyIcon.Text = loc["Tray.Tooltip"];
        oldMenu?.Dispose();
    }

    public void ShowNotification(string title, string body, string initials, string peerDeviceId, bool playSound)
    {
        if (playSound)
        {
            try { SystemSounds.Asterisk.Play(); } catch { }
        }

        if (_disposed) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            try
            {
                _activeToast?.Close();
                _activeToast = new ToastWindow(title, body, initials, peerDeviceId, id => ToastPeerClicked?.Invoke(id));
                _activeToast.Show();
            }
            catch
            {
                try { _notifyIcon.ShowBalloonTip(3000, title, body, Forms.ToolTipIcon.Info); } catch { }
            }
        });
    }

    private static Icon CreateAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo is not null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s, 32, 32);
            }
        }
        catch { }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new LinearGradientBrush(
            new Rectangle(0, 0, 32, 32),
            Color.FromArgb(91, 95, 199),
            Color.FromArgb(0, 120, 212),
            45f);
        g.FillEllipse(bgBrush, 1, 1, 30, 30);

        using var pen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, 9, 13, 22, 13);
        g.DrawLine(pen, 18, 9, 22, 13);
        g.DrawLine(pen, 22, 19, 9, 19);
        g.DrawLine(pen, 13, 23, 9, 19);

        IntPtr hIcon = bmp.GetHicon();
        return (Icon)Icon.FromHandle(hIcon).Clone();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
