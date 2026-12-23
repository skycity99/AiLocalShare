using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AiLocalShare.App.Services;

public static class WindowPlacementHelper
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    /// <summary>
    /// Clamps window size to the current screen's WorkArea (excluding the Windows Taskbar)
    /// and centers the window within that WorkArea.
    /// </summary>
    public static void ClampAndCenterInWorkArea(Window window, double desiredWidth, double desiredHeight)
    {
        var workArea = SystemParameters.WorkArea;
        double maxW = Math.Max(320, workArea.Width - 16);
        double maxH = Math.Max(240, workArea.Height - 16);

        if (window.MinWidth > maxW) window.MinWidth = maxW;
        if (window.MinHeight > maxH) window.MinHeight = maxH;

        window.Width = Math.Clamp(desiredWidth, window.MinWidth, maxW);
        window.Height = Math.Clamp(desiredHeight, window.MinHeight, maxH);

        window.Left = workArea.Left + (workArea.Width - window.Width) / 2.0;
        window.Top = workArea.Top + (workArea.Height - window.Height) / 2.0;
    }

    /// <summary>
    /// Computes a minimum window width equal to the given ratio (default 23%) of the
    /// monitor currently hosting the window, converted from physical pixels to WPF DIPs.
    /// </summary>
    public static double GetCurrentMonitorMinWidth(Window window, double ratio = 0.23, double floorDip = 320.0)
    {
        double monitorDipWidth = SystemParameters.WorkArea.Width;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    double dpiScaleX = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
                    if (dpiScaleX <= 0) dpiScaleX = 1.0;
                    double physWidth = Math.Abs(info.rcMonitor.right - info.rcMonitor.left);
                    monitorDipWidth = physWidth / dpiScaleX;
                }
            }
        }
        return Math.Max(floorDip, Math.Round(monitorDipWidth * ratio));
    }

    /// <summary>
    /// Hooks WM_GETMINMAXINFO so WindowChrome windows never cover the Windows Taskbar when maximized.
    /// </summary>
    public static void AttachTaskbarSafeMaximize(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        };
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            WmGetMinMaxInfoHandler(hwnd, lParam);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static void WmGetMinMaxInfoHandler(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);

        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                RECT rcWork = monitorInfo.rcWork;
                RECT rcMonitor = monitorInfo.rcMonitor;

                mmi.ptMaxPosition.x = Math.Abs(rcWork.left - rcMonitor.left);
                mmi.ptMaxPosition.y = Math.Abs(rcWork.top - rcMonitor.top);
                mmi.ptMaxSize.x = Math.Abs(rcWork.right - rcWork.left);
                mmi.ptMaxSize.y = Math.Abs(rcWork.bottom - rcWork.top);
            }
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
