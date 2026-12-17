using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Services;
using AiLocalShare.App.Themes;
using AiLocalShare.App.ViewModels;
using AiLocalShare.Core;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App;

public partial class App : WpfApp
{
    private static readonly string InstanceScopeHash = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}"))).Substring(0, 16);

    private static readonly string MutexName = $"Local\\AiLocalShare_SingleInstance_{InstanceScopeHash}";
    private static readonly string PipeName = $"AiLocalShare_ActivatePipe_{InstanceScopeHash}";

    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeCts;
    private LanMessengerEngine? _engine;
    private TrayAndToastService? _tray;
    private MainViewModel? _mainVm;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (!TryAcquireSingleInstance())
        {
            SignalExistingInstanceToActivate();
            Shutdown(0);
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _engine = new LanMessengerEngine();
        LocalizationService.Instance.SetLanguage(_engine.Settings.Language);
        ThemeManager.ApplyTheme(_engine.Settings.ThemeName, _engine.Settings.AccentColor);

        _tray = new TrayAndToastService();
        _mainVm = new MainViewModel(_engine, _tray);
        _mainWindow = new MainWindow(_mainVm, _engine.Settings);

        _tray.OpenWindowRequested += () => Dispatcher.BeginInvoke(ShowAndActivateMainWindow);
        _tray.RescanRequested += () => _ = _engine.RescanAsync();
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);
        _tray.ToastPeerClicked += peerId => Dispatcher.BeginInvoke(() =>
        {
            ShowAndActivateMainWindow();
            _mainVm.SelectPeerById(peerId);
        });

        StartActivationPipeServer();
        _engine.Start();
        _mainWindow.Show();
    }

    private bool TryAcquireSingleInstance()
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: false, MutexName);
        try
        {
            return _singleInstanceMutex.WaitOne(0, false);
        }
        catch (AbandonedMutexException)
        {
            // Previous instance terminated unexpectedly; we now own the mutex
            return true;
        }
    }

    private static void SignalExistingInstanceToActivate()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1200);
            using var writer = new StreamWriter(client, Encoding.UTF8);
            writer.WriteLine("ACTIVATE");
            writer.Flush();
        }
        catch
        {
            // Existing instance busy or shutting down
        }
    }

    private void StartActivationPipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.Equals(line, "ACTIVATE", StringComparison.Ordinal))
                        _ = Dispatcher.BeginInvoke(ShowAndActivateMainWindow);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, ct);
    }

    private void ShowAndActivateMainWindow()
    {
        if (_mainWindow is null) return;
        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    public void ExitApplication()
    {
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        _mainVm?.CloseAllPoppedWindows();
        _mainWindow?.ForceClose();
        _mainVm?.Dispose();
        _engine?.Dispose();
        _tray?.Dispose();

        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        Shutdown();
    }
}
