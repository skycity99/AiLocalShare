using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using AiLocalShare.App.Media.Native;
using AiLocalShare.Core.Models;

namespace AiLocalShare.App.Media;

public sealed class RawVideoFrame
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] BgraData { get; init; } // 4 bytes per pixel, top-down stride = Width * 4
    public required long TimestampMs { get; init; }
}

/// <summary>
/// Captures frames from either a Windows camera (Media Foundation IMFSourceReader)
/// or a selected desktop monitor / application window via Windows Graphics Capture (WGC)
/// with automatic GDI/PrintWindow fallback.
/// Outputs uniform top-down BGRA32 frames ready for both WPF preview and video encoding.
/// </summary>
public sealed class VideoCaptureSource : IDisposable
{
    private readonly Action<string, string> _log;
    private readonly object _stateLock = new();
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private bool _disposed;

    public string CameraId { get; private set; } = string.Empty;
    public VideoSourceMode SourceMode { get; private set; } = VideoSourceMode.Camera;
    public ScreenShareTarget? ActiveShareTarget { get; private set; }
    public int TargetWidth { get; private set; } = 1280;
    public int TargetHeight { get; private set; } = 720;
    public int TargetFps { get; private set; } = 30;
    public bool MirrorHorizontal { get; set; } = true;
    public int RotationDegrees { get; set; } = 0; // 0, 90, 180, 270
    public double BrightnessBoost { get; set; } = 0.0; // 0.0 .. 0.35
    public volatile bool HighFrequencyKeepalive;
    public bool IsRunning => _captureTask is not null && !_captureTask.IsCompleted;

    public event Action<RawVideoFrame>? FrameCaptured;
    public event Action<string>? CaptureError;
    public event Action? ShareTargetClosed;

    public VideoCaptureSource(Action<string, string> log)
    {
        _log = log;
    }

    public void Start(
        VideoSourceMode mode,
        string cameraId,
        int width,
        int height,
        int fps,
        ScreenShareTarget? shareTarget = null)
    {
        Stop();

        lock (_stateLock)
        {
            if (_disposed) return;
            SourceMode = mode;
            CameraId = cameraId;
            ActiveShareTarget = mode == VideoSourceMode.Screen ? shareTarget : null;
            TargetWidth = width;
            TargetHeight = height;
            TargetFps = Math.Clamp(fps, 5, 60);
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _captureTask = Task.Run(() => CaptureLoop(ct), ct);
        }
    }

    public void Stop()
    {
        Task? toWait = null;
        lock (_stateLock)
        {
            try { _cts?.Cancel(); } catch { }
            toWait = _captureTask;
            _captureTask = null;
        }

        if (toWait is not null)
        {
            try { toWait.Wait(1000); } catch { }
        }

        lock (_stateLock)
        {
            try { _cts?.Dispose(); } catch { }
            _cts = null;
        }
    }

    private void CaptureLoop(CancellationToken ct)
    {
        if (SourceMode == VideoSourceMode.Screen)
        {
            ScreenCaptureLoop(ct);
            return;
        }

        CameraCaptureLoop(ct);
    }

    private void CameraCaptureLoop(CancellationToken ct)
    {
        object? mediaSource = null;
        IMFSourceReader? reader = null;

        try
        {
            MfNative.EnsureMfStarted();
            mediaSource = ActivateCameraSource(CameraId);
            if (mediaSource is null)
            {
                CaptureError?.Invoke("No camera device found.");
                _log("CAM", "No camera device available.");
                return;
            }

            MfNative.MFCreateAttributes(out var readerAttrs, 1);
            if (readerAttrs is not null)
            {
                var kProc = MfGuids.MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING;
                readerAttrs.SetUINT32(ref kProc, 1);
            }

            int hr = MfNative.MFCreateSourceReaderFromMediaSource(mediaSource, readerAttrs, out reader);
            if (readerAttrs is not null) Marshal.ReleaseComObject(readerAttrs);
            if (hr < 0 || reader is null)
            {
                CaptureError?.Invoke($"Failed to open camera (0x{hr:X8}).");
                _log("CAM", $"MFCreateSourceReaderFromMediaSource failed: 0x{hr:X8}");
                return;
            }

            // Configure desired output type (RGB32 at closest resolution <= TargetWidth x TargetHeight)
            var (actualW, actualH) = ConfigureCameraReaderType(reader, TargetWidth, TargetHeight, TargetFps);
            _log("CAM", $"Camera opened at {actualW}x{actualH}@{TargetFps}fps (requested {TargetWidth}x{TargetHeight})");

            int frameIntervalMs = Math.Max(15, 1000 / TargetFps);
            long lastEmitTicks = 0;

            while (!ct.IsCancellationRequested)
            {
                hr = reader.ReadSample(
                    MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM,
                    0,
                    out _,
                    out uint streamFlags,
                    out _,
                    out IMFSample? sample);

                if (hr < 0)
                {
                    CaptureError?.Invoke($"Camera read error (0x{hr:X8}).");
                    break;
                }

                if (sample is null)
                {
                    if ((streamFlags & MfConstants.MF_SOURCE_READERF_STREAMTICK) != 0)
                        continue;
                    Thread.Sleep(5);
                    continue;
                }

                try
                {
                    long now = Environment.TickCount64;
                    if (now - lastEmitTicks < frameIntervalMs - 2)
                        continue;

                    if (sample.ConvertToContiguousBuffer(out var buffer) >= 0 && buffer is not null)
                    {
                        try
                        {
                            if (buffer.Lock(out IntPtr ptr, out _, out uint curLen) >= 0)
                            {
                                try
                                {
                                    int strideBytes = actualH > 0 && curLen >= (uint)(actualW * actualH * 4)
                                        ? (int)(curLen / actualH)
                                        : actualW * 4;
                                    int expectedBytes = strideBytes * actualH;
                                    if (curLen >= expectedBytes && ptr != IntPtr.Zero)
                                    {
                                        var processed = CopyAndTransformBgra(
                                            ptr, actualW, actualH, strideBytes,
                                            TargetWidth, TargetHeight,
                                            MirrorHorizontal, RotationDegrees, BrightnessBoost);
                                        lastEmitTicks = now;
                                        FrameCaptured?.Invoke(new RawVideoFrame
                                        {
                                            Width = TargetWidth,
                                            Height = TargetHeight,
                                            BgraData = processed,
                                            TimestampMs = now
                                        });
                                    }
                                }
                                finally
                                {
                                    buffer.Unlock();
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(buffer);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }
            }
        }
        catch (Exception ex)
        {
            _log("CAM", $"Capture loop exception: {ex.Message}");
            CaptureError?.Invoke(ex.Message);
        }
        finally
        {
            if (reader is not null)
                try { Marshal.ReleaseComObject(reader); } catch { }
            if (mediaSource is not null)
                try { Marshal.ReleaseComObject(mediaSource); } catch { }
        }
    }

    private void ScreenCaptureLoop(CancellationToken ct)
    {
        var target = ActiveShareTarget;
        if (target is null)
        {
            target = ScreenShareEnumerator.EnumerateMonitors().FirstOrDefault();
            if (target is null)
            {
                var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                target = new ScreenShareTarget(
                    ScreenShareTargetKind.Monitor, 0, "mon:primary", "主螢幕",
                    $"{bounds.Width} × {bounds.Height}", bounds.Width, bounds.Height,
                    IsPrimary: true, Left: bounds.Left, Top: bounds.Top);
            }
        }

        int intervalMs = Math.Max(16, 1000 / TargetFps);

        // Prefer Windows Graphics Capture (WGC) for crisp occlusion-free window/desktop sharing
        if (target.Handle != 0 && WgcCaptureSession.IsSupported())
        {
            if (TryRunWgcLoop(target, intervalMs, ct))
                return;

            if (ct.IsCancellationRequested)
                return;

            _log("WGC", "Falling back to GDI/PrintWindow screen capture.");
        }

        GdiScreenCaptureLoop(target, intervalMs, ct);
    }

    private bool TryRunWgcLoop(ScreenShareTarget target, int intervalMs, CancellationToken ct)
    {
        using var wgc = new WgcCaptureSession(_log);
        long lastEmitTicks = 0;

        if (!wgc.Start(target, TargetWidth, TargetHeight))
            return false;

        _log("SCREEN", $"Screen share stream active (WGC): {target.Kind} '{target.DisplayName}' -> {TargetWidth}x{TargetHeight}@{TargetFps}fps");

        while (!ct.IsCancellationRequested && !wgc.IsClosed)
        {
            long start = Environment.TickCount64;

            if (target.Kind == ScreenShareTargetKind.Window && !ScreenShareEnumerator.IsWindowAlive(target.Handle))
            {
                _log("SCREEN", $"Shared target closed: '{target.DisplayName}'");
                ShareTargetClosed?.Invoke();
                break;
            }

            var frame = wgc.TryCaptureNextFrame();
            if (frame is not null)
            {
                lastEmitTicks = start;
                FrameCaptured?.Invoke(frame);
            }
            else if (wgc.LastFrameData is { Length: > 0 } last && start - lastEmitTicks >= (HighFrequencyKeepalive ? 66 : 600))
            {
                // Keepalive emit when static so late keyframes / UI always receive the latest image
                lastEmitTicks = start;
                FrameCaptured?.Invoke(new RawVideoFrame
                {
                    Width = wgc.LastFrameWidth,
                    Height = wgc.LastFrameHeight,
                    BgraData = last,
                    TimestampMs = start
                });
            }

            int elapsed = (int)(Environment.TickCount64 - start);
            int sleep = Math.Max(4, intervalMs - elapsed);
            try { Task.Delay(sleep, ct).Wait(ct); } catch { break; }
        }

        if (!ct.IsCancellationRequested && wgc.IsClosed)
        {
            _log("SCREEN", $"Shared target closed: '{target.DisplayName}'");
            ShareTargetClosed?.Invoke();
        }

        return true;
    }

    private void GdiScreenCaptureLoop(ScreenShareTarget target, int intervalMs, CancellationToken ct)
    {
        _log("SCREEN", $"Screen share stream active (GDI): {target.Kind} '{target.DisplayName}' -> {TargetWidth}x{TargetHeight}@{TargetFps}fps");

        int bufBytes = TargetWidth * TargetHeight * 4;
        var ringBuffers = new byte[4][];
        for (int i = 0; i < ringBuffers.Length; i++)
            ringBuffers[i] = new byte[bufBytes];
        int ringIdx = 0;
        byte[]? lastValidFrame = null;
        long lastEmitTicks = 0;

        Bitmap? monitorBmp = null;
        Graphics? monitorG = null;
        int monitorW = 0, monitorH = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long start = Environment.TickCount64;
                try
                {
                    if (target.Kind == ScreenShareTargetKind.Monitor)
                    {
                        ScreenShareEnumerator.RECT rect;
                        if (target.Handle == 0 || !ScreenShareEnumerator.TryGetMonitorPhysicalBounds(target.Handle, out rect))
                        {
                            var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                            rect = new ScreenShareEnumerator.RECT { left = b.Left, top = b.Top, right = b.Right, bottom = b.Bottom };
                        }

                        int sw = Math.Max(1, rect.right - rect.left);
                        int sh = Math.Max(1, rect.bottom - rect.top);
                        if (monitorBmp is null || monitorW != sw || monitorH != sh)
                        {
                            monitorG?.Dispose();
                            monitorBmp?.Dispose();
                            monitorW = sw;
                            monitorH = sh;
                            monitorBmp = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
                            monitorG = Graphics.FromImage(monitorBmp);
                        }

                        monitorG!.CopyFromScreen(rect.left, rect.top, 0, 0, new System.Drawing.Size(sw, sh), CopyPixelOperation.SourceCopy);
                        ScreenShareEnumerator.DrawCursorOnGraphics(monitorG, rect.left, rect.top);

                        var data = monitorBmp.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            byte[] dst = ringBuffers[ringIdx];
                            ringIdx = (ringIdx + 1) % ringBuffers.Length;
                            ScreenShareEnumerator.ScaleLetterboxBgra(data.Scan0, sw, sh, data.Stride, dst, TargetWidth, TargetHeight);
                            lastValidFrame = dst;
                            lastEmitTicks = start;
                            FrameCaptured?.Invoke(new RawVideoFrame
                            {
                                Width = TargetWidth,
                                Height = TargetHeight,
                                BgraData = dst,
                                TimestampMs = start
                            });
                        }
                        finally
                        {
                            monitorBmp.UnlockBits(data);
                        }
                    }
                    else
                    {
                        if (!ScreenShareEnumerator.IsWindowAlive(target.Handle))
                        {
                            _log("SCREEN", $"Shared window closed: '{target.DisplayName}'");
                            ShareTargetClosed?.Invoke();
                            break;
                        }

                        if (ScreenShareEnumerator.IsWindowMinimized(target.Handle))
                        {
                            if (lastValidFrame is not null && start - lastEmitTicks >= 600)
                            {
                                lastEmitTicks = start;
                                FrameCaptured?.Invoke(new RawVideoFrame
                                {
                                    Width = TargetWidth,
                                    Height = TargetHeight,
                                    BgraData = lastValidFrame,
                                    TimestampMs = start
                                });
                            }
                        }
                        else if (ScreenShareEnumerator.CaptureWindowGdi(target.Handle, out var winBmp, out int ox, out int oy) && winBmp is not null)
                        {
                            try
                            {
                                using (var gWin = Graphics.FromImage(winBmp))
                                    ScreenShareEnumerator.DrawCursorOnGraphics(gWin, ox, oy);

                                int sw = winBmp.Width;
                                int sh = winBmp.Height;
                                var data = winBmp.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                                try
                                {
                                    byte[] dst = ringBuffers[ringIdx];
                                    ringIdx = (ringIdx + 1) % ringBuffers.Length;
                                    ScreenShareEnumerator.ScaleLetterboxBgra(data.Scan0, sw, sh, data.Stride, dst, TargetWidth, TargetHeight);
                                    lastValidFrame = dst;
                                    lastEmitTicks = start;
                                    FrameCaptured?.Invoke(new RawVideoFrame
                                    {
                                        Width = TargetWidth,
                                        Height = TargetHeight,
                                        BgraData = dst,
                                        TimestampMs = start
                                    });
                                }
                                finally
                                {
                                    winBmp.UnlockBits(data);
                                }
                            }
                            finally
                            {
                                winBmp.Dispose();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log("SCREEN", $"Screen frame error: {ex.Message}");
                }

                int elapsed = (int)(Environment.TickCount64 - start);
                int sleep = intervalMs - elapsed;
                if (sleep > 1)
                {
                    try { Task.Delay(sleep, ct).Wait(ct); } catch { break; }
                }
            }
        }
        finally
        {
            monitorG?.Dispose();
            monitorBmp?.Dispose();
        }
    }

    public static string DiagnoseCameraFormat(string cameraId)
        => MfNative.RunInMta(() => DiagnoseCameraFormatInternal(cameraId));

    private static string DiagnoseCameraFormatInternal(string cameraId)
    {
        var sb = new System.Text.StringBuilder();
        object? mediaSource = null;
        IMFSourceReader? reader = null;
        try
        {
            MfNative.EnsureMfStarted();
            mediaSource = ActivateCameraSource(cameraId);
            if (mediaSource is null) return "DiagnoseCamera: no source";

            MfNative.MFCreateAttributes(out var attrs, 1);
            if (attrs is not null)
            {
                var kProc = MfGuids.MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING;
                attrs.SetUINT32(ref kProc, 1);
            }
            MfNative.MFCreateSourceReaderFromMediaSource(mediaSource, attrs, out reader);
            if (attrs is not null) Marshal.ReleaseComObject(attrs);
            if (reader is null) return "DiagnoseCamera: no reader";

            var (w, h) = ConfigureCameraReaderType(reader, 1280, 720, 30);
            sb.AppendLine($"DiagnoseCamera configured: {w}x{h}");

            if (reader.GetCurrentMediaType(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, out var cur) >= 0 && cur is not null)
            {
                try
                {
                    var kSub = MfGuids.MF_MT_SUBTYPE;
                    var kSize = MfGuids.MF_MT_FRAME_SIZE;
                    var kStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac5"); // MF_MT_DEFAULT_STRIDE
                    var kInt = MfGuids.MF_MT_INTERLACE_MODE;
                    cur.GetGUID(ref kSub, out Guid sub);
                    cur.GetUINT64(ref kSize, out ulong sz);
                    var (cw, ch) = MfNative.UnpackUInt32Pair(sz);
                    int hrStride = cur.GetUINT32(ref kStride, out uint stride);
                    cur.GetUINT32(ref kInt, out uint interlace);
                    sb.AppendLine($"CurrentMediaType: Sub={sub}, Size={cw}x{ch}, Stride={unchecked((int)stride)} (hr=0x{hrStride:X8}), Interlace={interlace}");
                }
                finally { Marshal.ReleaseComObject(cur); }
            }

            for (int attempt = 0; attempt < 15; attempt++)
            {
                int hr = reader.ReadSample(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out _, out _, out _, out var sample);
                if (hr >= 0 && sample is not null)
                {
                    try
                    {
                        if (sample.ConvertToContiguousBuffer(out var buf) >= 0 && buf is not null)
                        {
                            try
                            {
                                buf.GetCurrentLength(out uint len);
                                sb.AppendLine($"First sample len={len}, expected={w * h * 4}");
                            }
                            finally { Marshal.ReleaseComObject(buf); }
                            break;
                        }
                    }
                    finally { Marshal.ReleaseComObject(sample); }
                }
                Thread.Sleep(30);
            }
        }
        catch (Exception ex) { sb.AppendLine($"Diagnose error: {ex.Message}"); }
        finally
        {
            if (reader is not null) try { Marshal.ReleaseComObject(reader); } catch { }
            if (mediaSource is not null) try { Marshal.ReleaseComObject(mediaSource); } catch { }
        }
        return sb.ToString();
    }

    private static object? ActivateCameraSource(string preferredCameraId)
    {
        if (MfNative.MFCreateAttributes(out var attrs, 1) < 0 || attrs is null)
            return null;

        try
        {
            var keyType = MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE;
            var vidCap = MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID;
            attrs.SetGUID(ref keyType, ref vidCap);

            if (MfNative.MFEnumDeviceSources(attrs, out IntPtr ppDevices, out uint count) < 0 || ppDevices == IntPtr.Zero || count == 0)
            {
                if (ppDevices != IntPtr.Zero) Marshal.FreeCoTaskMem(ppDevices);
                return null;
            }

            object? chosen = null;
            try
            {
                for (uint i = 0; i < count; i++)
                {
                    IntPtr pAct = Marshal.ReadIntPtr(ppDevices, (int)(i * IntPtr.Size));
                    if (pAct == IntPtr.Zero) continue;
                    try
                    {
                        var act = (IMFActivate)Marshal.GetObjectForIUnknown(pAct);
                        try
                        {
                            string? sym = WindowsMediaProbe.GetAttrString(act, MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK);
                            bool match = string.IsNullOrWhiteSpace(preferredCameraId)
                                ? i == 0
                                : string.Equals(sym, preferredCameraId, StringComparison.OrdinalIgnoreCase);

                            if (match || (chosen is null && i == count - 1))
                            {
                                var iidUnknown = new Guid("00000000-0000-0000-C000-000000000046");
                                if (act.ActivateObject(ref iidUnknown, out object src) >= 0)
                                    chosen = src;
                                if (match && chosen is not null) break;
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(act);
                        }
                    }
                    finally
                    {
                        Marshal.Release(pAct);
                    }
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(ppDevices);
            }
            return chosen;
        }
        finally
        {
            Marshal.ReleaseComObject(attrs);
        }
    }

    private static (int Width, int Height) ConfigureCameraReaderType(IMFSourceReader reader, int targetW, int targetH, int targetFps)
    {
        int bestW = targetW;
        int bestH = targetH;
        uint bestScore = uint.MaxValue;
        IMFMediaType? bestNative = null;

        for (uint idx = 0; idx < 128; idx++)
        {
            if (reader.GetNativeMediaType(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, idx, out var nativeType) < 0 || nativeType is null)
                break;

            bool keepNative = false;
            try
            {
                var kSize = MfGuids.MF_MT_FRAME_SIZE;
                if (nativeType.GetUINT64(ref kSize, out ulong packed) >= 0)
                {
                    var (w, h) = MfNative.UnpackUInt32Pair(packed);
                    if (w > 0 && h > 0)
                    {
                        uint diff = (uint)(Math.Abs((int)w - targetW) + Math.Abs((int)h - targetH));
                        // Slight preference for resolutions >= target to avoid upscaling blur
                        if ((int)w < targetW || (int)h < targetH) diff += 50;
                        if (diff < bestScore)
                        {
                            bestScore = diff;
                            bestW = (int)w;
                            bestH = (int)h;
                            if (bestNative is not null) Marshal.ReleaseComObject(bestNative);
                            bestNative = nativeType;
                            keepNative = true;
                        }
                    }
                }
            }
            finally
            {
                if (!keepNative) Marshal.ReleaseComObject(nativeType);
            }
        }

        // First switch the camera hardware itself to the best matching native resolution/FPS
        if (bestNative is not null)
        {
            try
            {
                reader.SetCurrentMediaType(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, bestNative);
            }
            finally
            {
                Marshal.ReleaseComObject(bestNative);
            }
        }

        // Now request RGB32 output at that resolution via MF Video Processor
        if (MfNative.MFCreateMediaType(out var outType) >= 0 && outType is not null)
        {
            try
            {
                var kMajor = MfGuids.MF_MT_MAJOR_TYPE;
                var vMajor = MfGuids.MFMediaType_Video;
                var kSub = MfGuids.MF_MT_SUBTYPE;
                var vSub = MfGuids.MFVideoFormat_RGB32;
                var kSize = MfGuids.MF_MT_FRAME_SIZE;

                outType.SetGUID(ref kMajor, ref vMajor);
                outType.SetGUID(ref kSub, ref vSub);
                outType.SetUINT64(ref kSize, MfNative.PackUInt32Pair((uint)bestW, (uint)bestH));

                int hr = reader.SetCurrentMediaType(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, outType);
                if (hr < 0)
                {
                    outType.DeleteItem(ref kSize);
                    reader.SetCurrentMediaType(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, outType);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(outType);
            }
        }

        // Always read back the actual negotiated current media type dimensions
        if (reader.GetCurrentMediaType(MfConstants.MF_SOURCE_READER_FIRST_VIDEO_STREAM, out var cur) >= 0 && cur is not null)
        {
            try
            {
                var kSize = MfGuids.MF_MT_FRAME_SIZE;
                if (cur.GetUINT64(ref kSize, out ulong p) >= 0)
                {
                    var (cw, ch) = MfNative.UnpackUInt32Pair(p);
                    if (cw > 0 && ch > 0)
                    {
                        bestW = (int)cw;
                        bestH = (int)ch;
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(cur);
            }
        }

        return (bestW, bestH);
    }

    private static unsafe byte[] CopyAndTransformBgra(
        IntPtr srcPtr,
        int srcW,
        int srcH,
        int srcStrideBytes,
        int dstW,
        int dstH,
        bool mirror,
        int rotationDeg,
        double brightnessBoost)
    {
        var dst = new byte[dstW * dstH * 4];
        byte* sBase = (byte*)srcPtr;
        int boost = brightnessBoost > 0.001 ? (int)(brightnessBoost * 255.0) : 0;

        fixed (byte* dBase = dst)
        {
            uint* dPx = (uint*)dBase;

            for (int dy = 0; dy < dstH; dy++)
            {
                int syNorm = dy * srcH / dstH;
                for (int dx = 0; dx < dstW; dx++)
                {
                    int sxNorm = dx * srcW / dstW;
                    int sx = mirror ? (srcW - 1 - sxNorm) : sxNorm;
                    int sy = syNorm;

                    if (rotationDeg == 180)
                    {
                        sx = srcW - 1 - sx;
                        sy = srcH - 1 - sy;
                    }
                    else if (rotationDeg == 90)
                    {
                        int rx = sy * srcW / srcH;
                        int ry = (srcW - 1 - sx) * srcH / srcW;
                        sx = Math.Clamp(rx, 0, srcW - 1);
                        sy = Math.Clamp(ry, 0, srcH - 1);
                    }
                    else if (rotationDeg == 270)
                    {
                        int rx = (srcH - 1 - sy) * srcW / srcH;
                        int ry = sx * srcH / srcW;
                        sx = Math.Clamp(rx, 0, srcW - 1);
                        sy = Math.Clamp(ry, 0, srcH - 1);
                    }

                    uint pixel = *(uint*)(sBase + sy * srcStrideBytes + sx * 4) | 0xFF000000u;
                    if (boost > 0)
                    {
                        uint b = Math.Min(255u, (pixel & 0xFFu) + (uint)boost);
                        uint g = Math.Min(255u, ((pixel >> 8) & 0xFFu) + (uint)boost);
                        uint r = Math.Min(255u, ((pixel >> 16) & 0xFFu) + (uint)boost);
                        pixel = 0xFF000000u | (r << 16) | (g << 8) | b;
                    }
                    dPx[dy * dstW + dx] = pixel;
                }
            }
        }
        return dst;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
