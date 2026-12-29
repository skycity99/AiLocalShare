using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.Core.Models;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace AiLocalShare.App.Media;

public sealed class ScreenSharePickerItem
{
    public required ScreenShareTarget Target { get; init; }
    public ImageSource? Thumbnail { get; set; }
    public ImageSource? AppIcon { get; set; }
}

/// <summary>
/// Win32 monitor/window enumerator, thumbnail/icon generator, cursor drawer,
/// and aspect-ratio-preserving BGRA32 letterbox scaler shared by WGC and GDI capture paths.
/// </summary>
public static class ScreenShareEnumerator
{
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;
    private const int GwlExStyle = -20;
    private const int GclpHicon = -14;
    private const int GclpHiconSm = -34;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;
    private const uint MonitorInfoPrimary = 1;
    private const uint PwRenderFullContent = 0x00000002;
    private const uint CursorShowing = 0x00000001;
    private const uint DiNormal = 0x0003;
    private const uint WmGetIcon = 0x007F;
    private const nint IconSmall2 = 2;
    private const nint IconBig = 1;
    private const uint SmtoAbortIfHung = 0x0002;

    private static readonly HashSet<string> ExcludedWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "NotifyIconOverflowWindow",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "Button"
    };

    public static List<ScreenShareTarget> EnumerateMonitors()
    {
        var list = new List<ScreenShareTarget>();
        int idx = 0;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMon, ref info))
            {
                int left = info.rcMonitor.left;
                int top = info.rcMonitor.top;
                int w = Math.Max(1, info.rcMonitor.right - info.rcMonitor.left);
                int h = Math.Max(1, info.rcMonitor.bottom - info.rcMonitor.top);
                bool isPrimary = (info.dwFlags & MonitorInfoPrimary) != 0;
                idx++;
                string displayName = isPrimary ? $"螢幕 {idx}（主螢幕）" : $"螢幕 {idx}";
                string sub = $"{w} × {h}";

                list.Add(new ScreenShareTarget(
                    Kind: ScreenShareTargetKind.Monitor,
                    Handle: hMon,
                    Id: $"mon:{info.szDevice}",
                    DisplayName: displayName,
                    SubLabel: sub,
                    Width: w,
                    Height: h,
                    IsPrimary: isPrimary,
                    IsMinimized: false,
                    IsCurrentApp: false,
                    Left: left,
                    Top: top));
            }
            return true;
        }, IntPtr.Zero);

        return list
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Left)
            .ThenBy(m => m.Top)
            .Select((m, i) =>
            {
                int num = i + 1;
                string name = m.IsPrimary ? $"螢幕 {num}（主螢幕）" : $"螢幕 {num}";
                return m with { DisplayName = name };
            })
            .ToList();
    }

    public static List<ScreenShareTarget> EnumerateWindows(IReadOnlySet<nint>? excludedHwnds = null)
    {
        var list = new List<ScreenShareTarget>();
        uint currentPid = (uint)Environment.ProcessId;
        var titleBuf = new StringBuilder(512);
        var classBuf = new StringBuilder(256);

        EnumWindows((IntPtr hwnd, IntPtr _) =>
        {
            if (excludedHwnds is not null && excludedHwnds.Contains(hwnd))
                return true;

            if (!IsWindowVisible(hwnd))
                return true;

            int textLen = GetWindowTextLengthW(hwnd);
            if (textLen <= 0)
                return true;

            classBuf.Clear();
            GetClassNameW(hwnd, classBuf, classBuf.Capacity);
            string cls = classBuf.ToString();
            if (ExcludedWindowClasses.Contains(cls))
                return true;

            // Skip DWM-cloaked background windows (UWP suspended apps, virtual desktops, etc.)
            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            long exStyle = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
            bool isToolWin = (exStyle & WsExToolWindow) != 0;
            bool isAppWin = (exStyle & WsExAppWindow) != 0;
            if (isToolWin && !isAppWin)
                return true;

            // Skip owned popup windows unless explicitly flagged as app window
            if (GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero && !isAppWin)
                return true;

            bool isMinimized = IsIconic(hwnd);
            int left = 0, top = 0, w = 0, h = 0;

            if (!isMinimized)
            {
                if (!TryGetWindowPhysicalBounds(hwnd, out var rect))
                    return true;
                left = rect.left;
                top = rect.top;
                w = rect.right - rect.left;
                h = rect.bottom - rect.top;
                if (w < 80 || h < 60)
                    return true;
            }

            titleBuf.Clear();
            GetWindowTextW(hwnd, titleBuf, titleBuf.Capacity);
            string title = titleBuf.ToString().Trim();
            if (string.IsNullOrEmpty(title))
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            bool isCurrentApp = pid == currentPid;
            string procName = TryGetProcessFriendlyName(pid);
            string sub = !isMinimized
                ? (string.IsNullOrEmpty(procName) ? $"{w} × {h}" : $"{procName} · {w} × {h}")
                : (string.IsNullOrEmpty(procName) ? "已最小化" : $"{procName} · 已最小化");

            list.Add(new ScreenShareTarget(
                Kind: ScreenShareTargetKind.Window,
                Handle: hwnd,
                Id: $"win:{hwnd}",
                DisplayName: title,
                SubLabel: sub,
                Width: Math.Max(0, w),
                Height: Math.Max(0, h),
                IsPrimary: false,
                IsMinimized: isMinimized,
                IsCurrentApp: isCurrentApp,
                Left: left,
                Top: top));

            return true;
        }, IntPtr.Zero);

        // Keep natural z-order, gently placing non-minimized before minimized
        return list
            .OrderBy(w => w.IsMinimized)
            .ThenBy(w => w.IsCurrentApp)
            .ToList();
    }

    public static bool TryGetWindowPhysicalBounds(nint hwnd, out RECT rect)
    {
        if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out rect, Marshal.SizeOf<RECT>()) == 0 &&
            rect.right > rect.left && rect.bottom > rect.top)
        {
            return true;
        }
        return GetWindowRect(hwnd, out rect) && rect.right > rect.left && rect.bottom > rect.top;
    }

    public static bool TryGetMonitorPhysicalBounds(nint hMonitor, out RECT rect)
    {
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (GetMonitorInfoW(hMonitor, ref info))
        {
            rect = info.rcMonitor;
            return rect.right > rect.left && rect.bottom > rect.top;
        }
        rect = default;
        return false;
    }

    public static bool IsWindowAlive(nint hwnd) => hwnd != 0 && IsWindow(hwnd);
    public static bool IsWindowMinimized(nint hwnd) => hwnd != 0 && IsIconic(hwnd);

    public static ImageSource? CaptureThumbnail(ScreenShareTarget target, int maxWidth = 320, int maxHeight = 180)
    {
        try
        {
            if (target.Kind == ScreenShareTargetKind.Monitor)
            {
                if (!TryGetMonitorPhysicalBounds(target.Handle, out var rect))
                    return null;
                int sw = Math.Max(1, rect.right - rect.left);
                int sh = Math.Max(1, rect.bottom - rect.top);
                using var raw = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(raw))
                {
                    g.CopyFromScreen(rect.left, rect.top, 0, 0, new System.Drawing.Size(sw, sh), CopyPixelOperation.SourceCopy);
                }
                return CreateFrozenLetterboxThumbnail(raw, maxWidth, maxHeight);
            }
            else
            {
                if (target.IsMinimized || !IsWindowAlive(target.Handle) || IsWindowMinimized(target.Handle))
                    return null;

                if (!GetWindowRect(target.Handle, out var rect))
                    return null;
                int sw = Math.Max(1, rect.right - rect.left);
                int sh = Math.Max(1, rect.bottom - rect.top);
                if (sw < 16 || sh < 16)
                    return null;

                using var raw = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
                bool ok = false;
                using (var g = Graphics.FromImage(raw))
                {
                    if (!target.IsCurrentApp)
                    {
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            ok = PrintWindow(target.Handle, hdc, PwRenderFullContent);
                            if (!ok)
                                ok = PrintWindow(target.Handle, hdc, 0);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }

                    if (!ok)
                    {
                        g.CopyFromScreen(rect.left, rect.top, 0, 0, new System.Drawing.Size(sw, sh), CopyPixelOperation.SourceCopy);
                    }
                }
                return CreateFrozenLetterboxThumbnail(raw, maxWidth, maxHeight);
            }
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? TryGetWindowIcon(nint hwnd)
    {
        try
        {
            IntPtr hIcon = IntPtr.Zero;
            if (SendMessageTimeoutW(hwnd, WmGetIcon, IconSmall2, 0, SmtoAbortIfHung, 80, out hIcon) == IntPtr.Zero || hIcon == IntPtr.Zero)
                SendMessageTimeoutW(hwnd, WmGetIcon, IconBig, 0, SmtoAbortIfHung, 80, out hIcon);

            if (hIcon == IntPtr.Zero)
                hIcon = GetClassLongPtrW(hwnd, GclpHiconSm);
            if (hIcon == IntPtr.Zero)
                hIcon = GetClassLongPtrW(hwnd, GclpHicon);

            if (hIcon != IntPtr.Zero)
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(24, 24));
                src.Freeze();
                return src;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                string? exe = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe))
                {
                    using var ico = Icon.ExtractAssociatedIcon(exe);
                    if (ico is not null)
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(
                            ico.Handle,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromWidthAndHeight(24, 24));
                        src.Freeze();
                        return src;
                    }
                }
            }
            catch { }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Draws the current system cursor onto a Graphics surface whose origin maps to (originX, originY) in screen pixels.
    /// </summary>
    public static void DrawCursorOnGraphics(Graphics g, int originX, int originY)
    {
        try
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci) || (ci.flags & CursorShowing) == 0 || ci.hCursor == IntPtr.Zero)
                return;

            int x = ci.ptScreenPos.x - originX;
            int y = ci.ptScreenPos.y - originY;
            if (GetIconInfo(ci.hCursor, out var iconInfo))
            {
                x -= iconInfo.xHotspot;
                y -= iconInfo.yHotspot;
                if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
                if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
            }

            IntPtr hdc = g.GetHdc();
            try
            {
                DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DiNormal);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        catch { }
    }

    /// <summary>
    /// Scales a raw top-down BGRA32 buffer into dstW x dstH preserving aspect ratio (centered on black).
    /// </summary>
    public static unsafe void ScaleLetterboxBgra(
        IntPtr srcPtr,
        int srcW,
        int srcH,
        int srcRowPitch,
        byte[] dst,
        int dstW,
        int dstH)
    {
        if (srcPtr == IntPtr.Zero || srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0)
            return;

        double scale = Math.Min((double)dstW / srcW, (double)dstH / srcH);
        int drawW = Math.Clamp((int)Math.Round(srcW * scale), 1, dstW);
        int drawH = Math.Clamp((int)Math.Round(srcH * scale), 1, dstH);
        int offX = (dstW - drawW) / 2;
        int offY = (dstH - drawH) / 2;

        byte* sBase = (byte*)srcPtr;
        fixed (byte* dBase = dst)
        {
            uint* dPx = (uint*)dBase;
            int totalPx = dstW * dstH;

            // Fast clear to opaque black only if letterboxed, otherwise overwrite every pixel below
            if (offX > 0 || offY > 0 || drawW < dstW || drawH < dstH)
            {
                for (int i = 0; i < totalPx; i++)
                    dPx[i] = 0xFF000000u;
            }

            // Fast 1:1 row copy when dimensions match exactly
            if (drawW == srcW && drawH == srcH && offX == 0 && offY == 0 && dstW == srcW && dstH == srcH)
            {
                int rowBytes = dstW * 4;
                for (int y = 0; y < dstH; y++)
                {
                    Buffer.MemoryCopy(sBase + y * srcRowPitch, dBase + y * rowBytes, rowBytes, rowBytes);
                    uint* row = (uint*)(dBase + y * rowBytes);
                    for (int x = 0; x < dstW; x++)
                        row[x] |= 0xFF000000u;
                }
                return;
            }

            // Bilinear scaling gives crisp readable text for downscaled desktop/window shares
            double invScaleX = (double)srcW / drawW;
            double invScaleY = (double)srcH / drawH;

            for (int dy = 0; dy < drawH; dy++)
            {
                double fy = (dy + 0.5) * invScaleY - 0.5;
                int y0 = Math.Clamp((int)Math.Floor(fy), 0, srcH - 1);
                int y1 = Math.Min(y0 + 1, srcH - 1);
                float wy = (float)Math.Clamp(fy - y0, 0.0, 1.0);
                float wy0 = 1f - wy;

                byte* sRow0 = sBase + y0 * srcRowPitch;
                byte* sRow1 = sBase + y1 * srcRowPitch;
                uint* dRow = dPx + (offY + dy) * dstW + offX;

                for (int dx = 0; dx < drawW; dx++)
                {
                    double fx = (dx + 0.5) * invScaleX - 0.5;
                    int x0 = Math.Clamp((int)Math.Floor(fx), 0, srcW - 1);
                    int x1 = Math.Min(x0 + 1, srcW - 1);
                    float wx = (float)Math.Clamp(fx - x0, 0.0, 1.0);
                    float wx0 = 1f - wx;

                    byte* p00 = sRow0 + x0 * 4;
                    byte* p10 = sRow0 + x1 * 4;
                    byte* p01 = sRow1 + x0 * 4;
                    byte* p11 = sRow1 + x1 * 4;

                    float w00 = wx0 * wy0;
                    float w10 = wx * wy0;
                    float w01 = wx0 * wy;
                    float w11 = wx * wy;

                    uint b = (uint)(p00[0] * w00 + p10[0] * w10 + p01[0] * w01 + p11[0] * w11 + 0.5f);
                    uint g = (uint)(p00[1] * w00 + p10[1] * w10 + p01[1] * w01 + p11[1] * w11 + 0.5f);
                    uint r = (uint)(p00[2] * w00 + p10[2] * w10 + p01[2] * w01 + p11[2] * w11 + 0.5f);

                    dRow[dx] = 0xFF000000u | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    private static BitmapSource CreateFrozenLetterboxThumbnail(Bitmap raw, int dstW, int dstH)
    {
        using var thumb = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(thumb))
        {
            g.Clear(System.Drawing.Color.FromArgb(255, 16, 18, 24));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            double scale = Math.Min((double)dstW / raw.Width, (double)dstH / raw.Height);
            int dw = Math.Max(1, (int)Math.Round(raw.Width * scale));
            int dh = Math.Max(1, (int)Math.Round(raw.Height * scale));
            int ox = (dstW - dw) / 2;
            int oy = (dstH - dh) / 2;
            g.DrawImage(raw, ox, oy, dw, dh);
        }

        var rect = new Rectangle(0, 0, dstW, dstH);
        var data = thumb.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var src = BitmapSource.Create(
                dstW, dstH, 96, 96,
                PixelFormats.Bgra32, null,
                data.Scan0, data.Stride * dstH, data.Stride);
            src.Freeze();
            return src;
        }
        finally
        {
            thumb.UnlockBits(data);
        }
    }

    private static string TryGetProcessFriendlyName(uint pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool CaptureWindowGdi(nint hwnd, out Bitmap? bitmap, out int originX, out int originY)
    {
        bitmap = null;
        originX = 0;
        originY = 0;

        if (!IsWindowAlive(hwnd) || IsWindowMinimized(hwnd))
            return false;

        if (!GetWindowRect(hwnd, out var rect))
            return false;

        int sw = rect.right - rect.left;
        int sh = rect.bottom - rect.top;
        if (sw < 16 || sh < 16)
            return false;

        originX = rect.left;
        originY = rect.top;

        var bmp = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(bmp);
            bool ok = false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != (uint)Environment.ProcessId)
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    ok = PrintWindow(hwnd, hdc, PwRenderFullContent);
                    if (!ok) ok = PrintWindow(hwnd, hdc, 0);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            if (!ok)
                g.CopyFromScreen(rect.left, rect.top, 0, 0, new System.Drawing.Size(sw, sh), CopyPixelOperation.SourceCopy);

            bitmap = bmp;
            return true;
        }
        catch
        {
            bmp.Dispose();
            return false;
        }
    }

    // ---- Win32 Interop ----

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern IntPtr GetClassLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }
}
