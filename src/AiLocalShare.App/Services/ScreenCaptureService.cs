using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using AiLocalShare.App.Views;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App.Services;

public sealed class ScreenCaptureResult
{
    public required byte[] PngBytes { get; init; }
    public required int PixelWidth { get; init; }
    public required int PixelHeight { get; init; }
}

/// <summary>
/// DPI-aware screen capture & global hotkey manager (Win32 RegisterHotKey).
/// Supports immediate / countdown (3s/5s) full-screen or region capture, plus optional auto-hide of app windows.
/// </summary>
public sealed class ScreenCaptureService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const int HotkeyRegionId = 9101;
    private const int HotkeyFullId = 9102;

    private HwndSource? _hwndSource;
    private bool _registered;

    public event Action? GlobalRegionCaptureTriggered;
    public event Action? GlobalFullCaptureTriggered;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void AttachGlobalHotkeys(Window ownerWindow, bool enable)
    {
        DetachGlobalHotkeys();
        if (!enable) return;

        var helper = new WindowInteropHelper(ownerWindow);
        IntPtr hwnd = helper.Handle;
        if (hwnd == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        // Ctrl+Shift+A = Region capture, Ctrl+Shift+F = Full screen capture
        bool r1 = RegisterHotKey(hwnd, HotkeyRegionId, ModControl | ModShift, (uint)Keys.A);
        bool r2 = RegisterHotKey(hwnd, HotkeyFullId, ModControl | ModShift, (uint)Keys.F);
        _registered = r1 || r2;
    }

    public void DetachGlobalHotkeys()
    {
        if (_hwndSource is not null)
        {
            if (_registered && _hwndSource.Handle != IntPtr.Zero)
            {
                try { UnregisterHotKey(_hwndSource.Handle, HotkeyRegionId); } catch { }
                try { UnregisterHotKey(_hwndSource.Handle, HotkeyFullId); } catch { }
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
            _registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyRegionId)
            {
                GlobalRegionCaptureTriggered?.Invoke();
                handled = true;
            }
            else if (id == HotkeyFullId)
            {
                GlobalFullCaptureTriggered?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public static async Task<ScreenCaptureResult?> CaptureAsync(
        bool regionMode,
        int countdownSeconds,
        bool hideAppWindows)
    {
        var hiddenWindows = new List<(Window Win, WindowState PrevState)>();
        try
        {
            if (hideAppWindows && WpfApp.Current is not null)
            {
                foreach (Window w in WpfApp.Current.Windows)
                {
                    if (w.IsVisible && w is not CaptureCountdownWindow)
                    {
                        hiddenWindows.Add((w, w.WindowState));
                        w.Hide();
                    }
                }
                await Task.Delay(180);
            }

            if (countdownSeconds > 0)
            {
                var hud = new CaptureCountdownWindow(countdownSeconds, regionMode);
                hud.Show();
                for (int rem = countdownSeconds; rem > 0; rem--)
                {
                    if (hud.IsCancelled)
                    {
                        hud.Close();
                        return null;
                    }
                    hud.UpdateRemaining(rem);
                    await Task.Delay(1000);
                }
                if (hud.IsCancelled)
                {
                    hud.Close();
                    return null;
                }
                hud.Close();
                await Task.Delay(120);
            }

            if (regionMode)
            {
                var overlay = new RegionCaptureOverlayWindow();
                bool? ok = overlay.ShowDialog();
                if (ok == true && overlay.CapturedPngBytes is not null)
                {
                    return new ScreenCaptureResult
                    {
                        PngBytes = overlay.CapturedPngBytes,
                        PixelWidth = overlay.CapturedPixelWidth,
                        PixelHeight = overlay.CapturedPixelHeight
                    };
                }
                return null;
            }
            else
            {
                var bounds = SystemInformation.VirtualScreen;
                int w = Math.Max(1, bounds.Width);
                int h = Math.Max(1, bounds.Height);
                using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);
                }
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                return new ScreenCaptureResult
                {
                    PngBytes = ms.ToArray(),
                    PixelWidth = w,
                    PixelHeight = h
                };
            }
        }
        finally
        {
            foreach (var (win, prev) in hiddenWindows)
            {
                try
                {
                    win.Show();
                    if (win.WindowState == WindowState.Minimized)
                        win.WindowState = prev;
                    win.Activate();
                }
                catch { }
            }
        }
    }

    public void Dispose() => DetachGlobalHotkeys();
}
