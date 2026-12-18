using System.Runtime.InteropServices;
using AiLocalShare.App.Media.Native;
using AiLocalShare.Core.Models;

namespace AiLocalShare.App.Media;

internal sealed class D3D11MediaContext : IDisposable
{
    public IntPtr D3DDevicePtr { get; private set; }
    public IntPtr D3DContextPtr { get; private set; }
    public IMFDXGIDeviceManager? DeviceManager { get; private set; }
    public uint ResetToken { get; private set; }

    public D3D11MediaContext()
    {
        try
        {
            // D3D11_CREATE_DEVICE_BGRA_SUPPORT (0x20) | D3D11_CREATE_DEVICE_VIDEO_SUPPORT (0x800)
            const uint flags = 0x20 | 0x800;
            uint[] levels = [0xB100, 0xB000, 0xA100, 0xA000]; // 11.1, 11.0, 10.1, 10.0
            int hr = MfNative.D3D11CreateDevice(
                IntPtr.Zero,
                1 /* D3D_DRIVER_TYPE_HARDWARE */,
                IntPtr.Zero,
                flags,
                levels,
                (uint)levels.Length,
                7 /* D3D11_SDK_VERSION */,
                out IntPtr dev,
                out _,
                out IntPtr ctx);

            if (hr < 0 || dev == IntPtr.Zero) return;

            D3DDevicePtr = dev;
            D3DContextPtr = ctx;

            object devObj = Marshal.GetObjectForIUnknown(dev);
            if (devObj is ID3D10Multithread mt)
                mt.SetMultithreadProtected(true);

            if (MfNative.MFCreateDXGIDeviceManager(out uint token, out var mgr) >= 0 && mgr is not null)
            {
                ResetToken = token;
                if (mgr.ResetDevice(devObj, token) >= 0)
                    DeviceManager = mgr;
                else
                    Marshal.ReleaseComObject(mgr);
            }
        }
        catch
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        if (DeviceManager is not null)
        {
            try { Marshal.ReleaseComObject(DeviceManager); } catch { }
            DeviceManager = null;
        }
        if (D3DContextPtr != IntPtr.Zero)
        {
            try { Marshal.Release(D3DContextPtr); } catch { }
            D3DContextPtr = IntPtr.Zero;
        }
        if (D3DDevicePtr != IntPtr.Zero)
        {
            try { Marshal.Release(D3DDevicePtr); } catch { }
            D3DDevicePtr = IntPtr.Zero;
        }
    }
}

public sealed record EncodedVideoPacket(byte[] Data, bool IsKeyframe, VideoCodecType Codec);

public sealed record DecodedVideoFrame(int Width, int Height, byte[] BgraData);

public sealed class VideoEncoderSession : IDisposable
{
    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private D3D11MediaContext? _d3d;
    private IMFTransform? _mft;
    private IMFMediaEventGenerator? _eventGen;
    private bool _isAsync;
    private int _asyncNeedInputCount;
    private bool _mftProvidesSamples;
    private uint _outBufMinSize;
    private long _sampleTime100Ns;
    private bool _forceNextKeyframe = true;
    private byte[]? _cachedSeqHeader;
    private bool _disposed;

    public VideoCodecType ActualCodec { get; private set; }
    public string BackendName { get; private set; } = "None";
    public bool IsHardware { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Fps { get; private set; }
    public int BitrateKbps { get; private set; }

    public VideoEncoderSession(Action<string, string> log)
    {
        _log = log;
    }

    public bool Initialize(VideoCodecType requestedCodec, int width, int height, int fps, int bitrateKbps, bool preferHardware)
        => MfNative.RunInMta(() =>
    {
        lock (_lock)
        {
            _disposed = false;
            _cachedSeqHeader = null;
            _forceNextKeyframe = true;
            CleanupMft();
            MfNative.EnsureMfStarted();

            Width = width;
            Height = height;
            Fps = Math.Clamp(fps, 5, 60);
            BitrateKbps = Math.Clamp(bitrateKbps, 200, 20000);
            _sampleTime100Ns = 0;

            if (preferHardware && _d3d is null)
                _d3d = new D3D11MediaContext();

            // Try requested codec, then fallback to H264 if unavailable
            var candidates = requestedCodec == VideoCodecType.H264
                ? new[] { VideoCodecType.H264 }
                : new[] { requestedCodec, VideoCodecType.H264 };

            foreach (var candidate in candidates)
            {
                if (TryInitWithCodec(candidate, preferHardware))
                {
                    ActualCodec = candidate;
                    _log("VENC", $"Video encoder ready: {ActualCodec} via {BackendName} (HW={IsHardware}, {Width}x{Height}@{Fps}, {BitrateKbps} kbps)");
                    return true;
                }

                if (preferHardware && TryInitWithCodec(candidate, preferHardware: false))
                {
                    ActualCodec = candidate;
                    _log("VENC", $"Video encoder ready (SW fallback): {ActualCodec} via {BackendName}");
                    return true;
                }
            }

            _log("VENC", "Failed to initialize any Media Foundation video encoder.");
            return false;
        }
    });

    private bool TryInitWithCodec(VideoCodecType codec, bool preferHardware)
    {
        Guid subtype = CodecToGuid(codec);
        var mft = WindowsMediaProbe.ActivateBestMft(
            MfGuids.MFT_CATEGORY_VIDEO_ENCODER,
            MfGuids.MFMediaType_Video,
            subtype,
            isOutputMatch: true,
            preferHardware: preferHardware,
            out string name,
            out bool isHw);

        if (mft is null) return false;

        try
        {
            _isAsync = false;
            _asyncNeedInputCount = 0;
            if (mft.GetAttributes(out var attrs) >= 0 && attrs is not null)
            {
                try
                {
                    var kAsync = MfGuids.MF_TRANSFORM_ASYNC;
                    if (attrs.GetUINT32(ref kAsync, out uint asyncVal) >= 0 && asyncVal != 0)
                    {
                        _isAsync = true;
                        var kUnlock = MfGuids.MF_TRANSFORM_ASYNC_UNLOCK;
                        attrs.SetUINT32(ref kUnlock, 1);
                    }

                    if (preferHardware && _d3d?.DeviceManager is not null)
                    {
                        var kD3d = MfGuids.MF_SA_D3D11_AWARE;
                        if (attrs.GetUINT32(ref kD3d, out uint aware) >= 0 && aware != 0)
                        {
                            IntPtr unkMgr = Marshal.GetIUnknownForObject(_d3d.DeviceManager);
                            try
                            {
                                if (mft.ProcessMessage(MfConstants.MFT_MESSAGE_SET_D3D_MANAGER, unkMgr) >= 0)
                                    isHw = true;
                            }
                            finally { Marshal.Release(unkMgr); }
                        }
                    }
                }
                finally { Marshal.ReleaseComObject(attrs); }
            }

            // Configure Output Type first (required by MF video encoders)
            if (MfNative.MFCreateMediaType(out var outType) < 0 || outType is null)
                throw new InvalidOperationException("MFCreateMediaType failed");
            try
            {
                var kMajor = MfGuids.MF_MT_MAJOR_TYPE;
                var vMajor = MfGuids.MFMediaType_Video;
                var kSub = MfGuids.MF_MT_SUBTYPE;
                var kSize = MfGuids.MF_MT_FRAME_SIZE;
                var kRate = MfGuids.MF_MT_FRAME_RATE;
                var kPar = MfGuids.MF_MT_PIXEL_ASPECT_RATIO;
                var kInt = MfGuids.MF_MT_INTERLACE_MODE;
                var kBr = MfGuids.MF_MT_AVG_BITRATE;

                outType.SetGUID(ref kMajor, ref vMajor);
                outType.SetGUID(ref kSub, ref subtype);
                outType.SetUINT64(ref kSize, MfNative.PackUInt32Pair((uint)Width, (uint)Height));
                outType.SetUINT64(ref kRate, MfNative.PackUInt32Pair((uint)Fps, 1));
                outType.SetUINT64(ref kPar, MfNative.PackUInt32Pair(1, 1));
                outType.SetUINT32(ref kInt, 2 /* MFVideoInterlace_Progressive */);
                outType.SetUINT32(ref kBr, (uint)(BitrateKbps * 1000));

                if (codec == VideoCodecType.H264)
                {
                    var kProf = MfGuids.MF_MT_MPEG2_PROFILE;
                    outType.SetUINT32(ref kProf, 77 /* eAVEncH264VProfile_Main */);
                }

                int hr = mft.SetOutputType(0, outType, 0);
                if (hr < 0 && codec == VideoCodecType.H264)
                {
                    var kProf = MfGuids.MF_MT_MPEG2_PROFILE;
                    outType.DeleteItem(ref kProf);
                    hr = mft.SetOutputType(0, outType, 0);
                }
                if (hr < 0) return false;
            }
            finally { Marshal.ReleaseComObject(outType); }

            // Configure Input Type (NV12)
            if (MfNative.MFCreateMediaType(out var inType) < 0 || inType is null)
                return false;
            try
            {
                var kMajor = MfGuids.MF_MT_MAJOR_TYPE;
                var vMajor = MfGuids.MFMediaType_Video;
                var kSub = MfGuids.MF_MT_SUBTYPE;
                var vSub = MfGuids.MFVideoFormat_NV12;
                var kSize = MfGuids.MF_MT_FRAME_SIZE;
                var kRate = MfGuids.MF_MT_FRAME_RATE;
                var kPar = MfGuids.MF_MT_PIXEL_ASPECT_RATIO;
                var kInt = MfGuids.MF_MT_INTERLACE_MODE;

                inType.SetGUID(ref kMajor, ref vMajor);
                inType.SetGUID(ref kSub, ref vSub);
                inType.SetUINT64(ref kSize, MfNative.PackUInt32Pair((uint)Width, (uint)Height));
                inType.SetUINT64(ref kRate, MfNative.PackUInt32Pair((uint)Fps, 1));
                inType.SetUINT64(ref kPar, MfNative.PackUInt32Pair(1, 1));
                inType.SetUINT32(ref kInt, 2);

                if (mft.SetInputType(0, inType, 0) < 0)
                    return false;
            }
            finally { Marshal.ReleaseComObject(inType); }

            ConfigureCodecApi(mft, BitrateKbps, Fps);

            mft.GetOutputStreamInfo(0, out var outInfo);
            _mftProvidesSamples = (outInfo.dwFlags & 0x100 /* MFT_OUTPUT_STREAM_PROVIDES_SAMPLES */) != 0;
            _outBufMinSize = Math.Max(outInfo.cbSize, (uint)(Width * Height));

            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);

            _mft = mft;
            BackendName = name;
            IsHardware = isHw;
            if (_isAsync && mft is IMFMediaEventGenerator gen)
                _eventGen = gen;

            return true;
        }
        catch
        {
            try { Marshal.ReleaseComObject(mft); } catch { }
            return false;
        }
    }

    private static void ConfigureCodecApi(IMFTransform mft, int bitrateKbps, int fps)
    {
        if (mft is not ICodecAPI api) return;
        try
        {
            var kLowLat = MfGuids.CODECAPI_AVLowLatencyMode;
            var pvTrue = PropVariant.FromUInt32(1);
            api.SetValue(ref kLowLat, ref pvTrue);

            var kRc = MfGuids.CODECAPI_AVEncCommonRateControlMode;
            var pvCbr = PropVariant.FromUInt32(0 /* CBR */);
            api.SetValue(ref kRc, ref pvCbr);

            var kBr = MfGuids.CODECAPI_AVEncCommonMeanBitRate;
            var pvBr = PropVariant.FromUInt32((uint)(bitrateKbps * 1000));
            api.SetValue(ref kBr, ref pvBr);

            var kGop = MfGuids.CODECAPI_AVEncMPVGOPSize;
            var pvGop = PropVariant.FromUInt32((uint)Math.Clamp(fps, 15, 60));
            api.SetValue(ref kGop, ref pvGop);
        }
        catch { }
    }

    public void RequestKeyframe() => _forceNextKeyframe = true;

    public void UpdateBitrate(int newBitrateKbps)
    {
        lock (_lock)
        {
            BitrateKbps = Math.Clamp(newBitrateKbps, 200, 20000);
            if (_mft is ICodecAPI api)
            {
                try
                {
                    var kBr = MfGuids.CODECAPI_AVEncCommonMeanBitRate;
                    var pv = PropVariant.FromUInt32((uint)(BitrateKbps * 1000));
                    api.SetValue(ref kBr, ref pv);
                }
                catch { }
            }
        }
    }

    public List<EncodedVideoPacket> EncodeFrame(byte[] bgraFrame)
        => MfNative.RunInMta(() =>
    {
        var output = new List<EncodedVideoPacket>();
        lock (_lock)
        {
            if (_disposed || _mft is null) return output;

            if (_forceNextKeyframe && _mft is ICodecAPI api)
            {
                _forceNextKeyframe = false;
                try
                {
                    var kIdr = MfGuids.CODECAPI_AVEncVideoForceKeyFrame;
                    var pv = PropVariant.FromUInt32(1);
                    api.SetValue(ref kIdr, ref pv);
                }
                catch { }
            }

            if (_isAsync && _eventGen is not null)
            {
                int wait = _sampleTime100Ns == 0 ? 80 : 8;
                PumpAsyncEvents(output, waitMs: wait);
                if (_asyncNeedInputCount <= 0)
                    return output; // Encoder backpressure, skip feeding this frame
            }

            byte[] nv12 = VideoColorConverter.BgraToNv12(bgraFrame, Width, Height);
            if (MfNative.MFCreateSample(out var inSample) < 0 || inSample is null) return output;
            try
            {
                if (MfNative.MFCreateMemoryBuffer((uint)nv12.Length, out var inBuf) < 0 || inBuf is null) return output;
                try
                {
                    if (inBuf.Lock(out IntPtr dstPtr, out _, out _) >= 0)
                    {
                        try
                        {
                            Marshal.Copy(nv12, 0, dstPtr, nv12.Length);
                            inBuf.SetCurrentLength((uint)nv12.Length);
                        }
                        finally { inBuf.Unlock(); }
                    }
                    inSample.AddBuffer(inBuf);
                }
                finally { Marshal.ReleaseComObject(inBuf); }

                long duration = 10_000_000L / Math.Max(1, Fps);
                inSample.SetSampleTime(_sampleTime100Ns);
                inSample.SetSampleDuration(duration);
                _sampleTime100Ns += duration;

                int hr = _mft.ProcessInput(0, inSample, 0);
                if (hr >= 0)
                {
                    if (_isAsync) _asyncNeedInputCount = Math.Max(0, _asyncNeedInputCount - 1);
                }
                else
                {
                    _log("VENC", $"ProcessInput failed: 0x{hr:X8}");
                }
            }
            finally { Marshal.ReleaseComObject(inSample); }

            if (_isAsync && _eventGen is not null)
            {
                PumpAsyncEvents(output, waitMs: _sampleTime100Ns <= 400_000 ? 40 : 15);
            }
            else
            {
                DrainSyncOutput(output);
            }
        }
        return output;
    });

    private void PumpAsyncEvents(List<EncodedVideoPacket> output, int waitMs)
    {
        if (_eventGen is null || _mft is null) return;
        long deadline = Environment.TickCount64 + waitMs;

        while (true)
        {
            int hr = _eventGen.GetEvent(MfConstants.MF_EVENT_FLAG_NO_WAIT, out var evt);
            if (hr < 0 || evt is null)
            {
                if (output.Count == 0 && _asyncNeedInputCount == 0 && Environment.TickCount64 < deadline)
                {
                    Thread.Sleep(1);
                    continue;
                }
                break;
            }

            try
            {
                evt.GetType(out uint evType);
                if (evType == MfConstants.METransformNeedInput)
                {
                    _asyncNeedInputCount++;
                }
                else if (evType == MfConstants.METransformHaveOutput)
                {
                    TryProcessOneOutput(output);
                }
            }
            finally { Marshal.ReleaseComObject(evt); }
        }
    }

    private void DrainSyncOutput(List<EncodedVideoPacket> output)
    {
        while (TryProcessOneOutput(output)) { }
    }

    private bool TryProcessOneOutput(List<EncodedVideoPacket> output)
    {
        if (_mft is null) return false;

        IMFSample? outSample = null;
        IMFMediaBuffer? outBuf = null;
        var outBuffer = new MFT_OUTPUT_DATA_BUFFER();

        try
        {
            if (!_mftProvidesSamples)
            {
                if (MfNative.MFCreateSample(out outSample) < 0 || outSample is null) return false;
                if (MfNative.MFCreateMemoryBuffer(_outBufMinSize, out outBuf) < 0 || outBuf is null) return false;
                outSample.AddBuffer(outBuf);
                outBuffer.pSample = Marshal.GetIUnknownForObject(outSample);
            }

            int hr = _mft.ProcessOutput(0, 1, ref outBuffer, out _);
            if (hr == MfConstants.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                if (_mft.GetOutputAvailableType(0, 0, out var updatedOut) >= 0 && updatedOut is not null)
                {
                    try { _mft.SetOutputType(0, updatedOut, 0); }
                    finally { Marshal.ReleaseComObject(updatedOut); }
                }
                _mft.GetOutputStreamInfo(0, out var outInfo);
                _mftProvidesSamples = (outInfo.dwFlags & 0x100) != 0;
                _outBufMinSize = Math.Max(outInfo.cbSize, (uint)(Width * Height));
                TryCaptureSequenceHeader();
                return _isAsync ? false : TryProcessOneOutput(output);
            }
            if (hr == MfConstants.MF_E_TRANSFORM_NEED_MORE_INPUT || hr == unchecked((int)0x8000FFFF))
                return false;
            if (hr < 0)
            {
                _log("VENC", $"ProcessOutput failed: 0x{hr:X8}");
                return false;
            }

            IMFSample? produced = outSample;
            if (_mftProvidesSamples && outBuffer.pSample != IntPtr.Zero)
                produced = (IMFSample)Marshal.GetObjectForIUnknown(outBuffer.pSample);

            if (produced is not null && produced.ConvertToContiguousBuffer(out var contig) >= 0 && contig is not null)
            {
                try
                {
                    if (contig.Lock(out IntPtr pData, out _, out uint len) >= 0 && len > 0)
                    {
                        try
                        {
                            var bytes = new byte[len];
                            Marshal.Copy(pData, bytes, 0, (int)len);

                            bool isKey = false;
                            var kClean = MfGuids.MFSampleExtension_CleanPoint;
                            if (produced.GetUINT32(ref kClean, out uint clean) >= 0 && clean != 0)
                                isKey = true;
                            else
                                isKey = DetectEncodedKeyframe(ActualCodec, bytes);

                            if (isKey)
                            {
                                bool hasSps = ContainsSpsNal(ActualCodec, bytes);
                                if (hasSps && _cachedSeqHeader is null)
                                    _cachedSeqHeader = ExtractSpsPpsPrefix(ActualCodec, bytes);
                                else if (!hasSps && _cachedSeqHeader is { Length: > 0 })
                                {
                                    var combined = new byte[_cachedSeqHeader.Length + bytes.Length];
                                    Buffer.BlockCopy(_cachedSeqHeader, 0, combined, 0, _cachedSeqHeader.Length);
                                    Buffer.BlockCopy(bytes, 0, combined, _cachedSeqHeader.Length, bytes.Length);
                                    bytes = combined;
                                }
                            }

                            output.Add(new EncodedVideoPacket(bytes, isKey, ActualCodec));
                        }
                        finally { contig.Unlock(); }
                    }
                }
                finally { Marshal.ReleaseComObject(contig); }
            }

            return true;
        }
        finally
        {
            if (outBuffer.pSample != IntPtr.Zero)
                Marshal.Release(outBuffer.pSample);
            if (outBuffer.pEvents != IntPtr.Zero)
                Marshal.Release(outBuffer.pEvents);
            if (outBuf is not null) Marshal.ReleaseComObject(outBuf);
            if (outSample is not null) Marshal.ReleaseComObject(outSample);
        }
    }

    private void TryCaptureSequenceHeader()
    {
        if (_mft is null) return;
        try
        {
            if (_mft.GetOutputCurrentType(0, out var cur) >= 0 && cur is not null)
            {
                try
                {
                    // MF_MT_MPEG_SEQUENCE_HEADER {3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3}
                    var kSeq = new Guid("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
                    if (cur.GetBlobSize(ref kSeq, out uint sz) >= 0 && sz > 0 && sz < 4096)
                    {
                        var hdr = new byte[sz];
                        if (cur.GetBlob(ref kSeq, hdr, sz, out _) >= 0)
                            _cachedSeqHeader = hdr;
                    }
                }
                finally { Marshal.ReleaseComObject(cur); }
            }
        }
        catch { }
    }

    private static bool ContainsSpsNal(VideoCodecType codec, byte[] data)
    {
        if (codec != VideoCodecType.H264 && codec != VideoCodecType.H265) return false;
        for (int i = 0; i + 4 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 &&
                ((data[i + 2] == 1 && i + 3 < data.Length) || (data[i + 2] == 0 && data[i + 3] == 1)))
            {
                int nalIdx = data[i + 2] == 1 ? i + 3 : i + 4;
                if (nalIdx < data.Length)
                {
                    if (codec == VideoCodecType.H264 && (data[nalIdx] & 0x1F) == 7) return true;
                    if (codec == VideoCodecType.H265 && ((data[nalIdx] >> 1) & 0x3F) is 32 or 33) return true;
                }
            }
        }
        return false;
    }

    private static byte[]? ExtractSpsPpsPrefix(VideoCodecType codec, byte[] data)
    {
        if (codec != VideoCodecType.H264) return null;
        int endOfHeaders = 0;
        for (int i = 0; i + 4 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 &&
                ((data[i + 2] == 1 && i + 3 < data.Length) || (data[i + 2] == 0 && data[i + 3] == 1)))
            {
                int nalIdx = data[i + 2] == 1 ? i + 3 : i + 4;
                if (nalIdx < data.Length)
                {
                    int t = data[nalIdx] & 0x1F;
                    if (t == 5)
                    {
                        endOfHeaders = i;
                        break;
                    }
                }
            }
        }
        if (endOfHeaders > 8 && endOfHeaders < 512)
        {
            var hdr = new byte[endOfHeaders];
            Buffer.BlockCopy(data, 0, hdr, 0, endOfHeaders);
            return hdr;
        }
        return null;
    }

    private static bool DetectEncodedKeyframe(VideoCodecType codec, byte[] data)
    {
        if (codec == VideoCodecType.H264)
        {
            for (int i = 0; i + 4 < data.Length; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 &&
                    ((data[i + 2] == 1 && i + 3 < data.Length) || (data[i + 2] == 0 && data[i + 3] == 1)))
                {
                    int nalIdx = data[i + 2] == 1 ? i + 3 : i + 4;
                    if (nalIdx < data.Length)
                    {
                        int nalType = data[nalIdx] & 0x1F;
                        if (nalType is 5 or 7) return true; // IDR or SPS
                    }
                }
            }
        }
        else if (codec == VideoCodecType.H265)
        {
            for (int i = 0; i + 4 < data.Length; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 &&
                    ((data[i + 2] == 1 && i + 3 < data.Length) || (data[i + 2] == 0 && data[i + 3] == 1)))
                {
                    int nalIdx = data[i + 2] == 1 ? i + 3 : i + 4;
                    if (nalIdx < data.Length)
                    {
                        int nalType = (data[nalIdx] >> 1) & 0x3F;
                        if (nalType is 19 or 20 or 32) return true; // IDR / VPS
                    }
                }
            }
        }
        return false;
    }

    internal static Guid CodecToGuid(VideoCodecType codec) => codec switch
    {
        VideoCodecType.H264 => MfGuids.MFVideoFormat_H264,
        VideoCodecType.H265 => MfGuids.MFVideoFormat_HEVC,
        VideoCodecType.Vp8 => MfGuids.MFVideoFormat_VP80,
        VideoCodecType.Vp9 => MfGuids.MFVideoFormat_VP90,
        _ => MfGuids.MFVideoFormat_H264
    };

    private void CleanupMft()
    {
        if (_mft is not null)
        {
            try { _mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_END_OF_STREAM, IntPtr.Zero); } catch { }
            try { _mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_END_STREAMING, IntPtr.Zero); } catch { }
            try { Marshal.ReleaseComObject(_mft); } catch { }
            _mft = null;
        }
        _eventGen = null;
    }

    public void Dispose()
        => MfNative.RunInMta(() =>
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CleanupMft();
            _d3d?.Dispose();
            _d3d = null;
        }
    });
}

public sealed class VideoDecoderSession : IDisposable
{
    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private D3D11MediaContext? _d3d;
    private IMFTransform? _mft;
    private IMFMediaEventGenerator? _eventGen;
    private bool _isAsync;
    private int _asyncNeedInputCount;
    private bool _mftProvidesSamples;
    private uint _outBufMinSize;
    private Guid _outputSubtype = MfGuids.MFVideoFormat_NV12;
    private long _pts;
    private bool _disposed;

    public VideoCodecType Codec { get; private set; }
    public string BackendName { get; private set; } = "None";
    public bool IsHardware { get; private set; }
    public int Width { get; private set; } = 1280;
    public int Height { get; private set; } = 720;

    public VideoDecoderSession(Action<string, string> log)
    {
        _log = log;
    }

    public bool Initialize(VideoCodecType codec, int width, int height, bool preferHardware)
        => MfNative.RunInMta(() =>
    {
        lock (_lock)
        {
            _disposed = false;
            _pts = 0;
            CleanupMft();
            MfNative.EnsureMfStarted();

            Codec = codec;
            Width = width;
            Height = height;

            if (preferHardware && _d3d is null)
                _d3d = new D3D11MediaContext();

            if (TryInitDecoder(codec, preferHardware))
            {
                _log("VDEC", $"Video decoder ready: {Codec} via {BackendName} (HW={IsHardware})");
                return true;
            }
            if (preferHardware && TryInitDecoder(codec, preferHardware: false))
            {
                _log("VDEC", $"Video decoder ready (SW fallback): {Codec} via {BackendName}");
                return true;
            }

            _log("VDEC", $"Failed to initialize decoder for {codec}");
            return false;
        }
    });

    private bool TryInitDecoder(VideoCodecType codec, bool preferHardware)
    {
        Guid subtype = VideoEncoderSession.CodecToGuid(codec);
        var mft = WindowsMediaProbe.ActivateBestMft(
            MfGuids.MFT_CATEGORY_VIDEO_DECODER,
            MfGuids.MFMediaType_Video,
            subtype,
            isOutputMatch: false,
            preferHardware: preferHardware,
            out string name,
            out bool isHw);

        if (mft is null) return false;

        try
        {
            _isAsync = false;
            _asyncNeedInputCount = 0;
            if (mft.GetAttributes(out var attrs) >= 0 && attrs is not null)
            {
                try
                {
                    var kAsync = MfGuids.MF_TRANSFORM_ASYNC;
                    if (attrs.GetUINT32(ref kAsync, out uint asyncVal) >= 0 && asyncVal != 0)
                    {
                        _isAsync = true;
                        var kUnlock = MfGuids.MF_TRANSFORM_ASYNC_UNLOCK;
                        attrs.SetUINT32(ref kUnlock, 1);
                    }

                    if (preferHardware && _d3d?.DeviceManager is not null)
                    {
                        var kD3d = MfGuids.MF_SA_D3D11_AWARE;
                        if (attrs.GetUINT32(ref kD3d, out uint aware) >= 0 && aware != 0)
                        {
                            IntPtr unkMgr = Marshal.GetIUnknownForObject(_d3d.DeviceManager);
                            try
                            {
                                if (mft.ProcessMessage(MfConstants.MFT_MESSAGE_SET_D3D_MANAGER, unkMgr) >= 0)
                                    isHw = true;
                            }
                            finally { Marshal.Release(unkMgr); }
                        }
                    }
                }
                finally { Marshal.ReleaseComObject(attrs); }
            }

            if (MfNative.MFCreateMediaType(out var inType) < 0 || inType is null) return false;
            try
            {
                var kMajor = MfGuids.MF_MT_MAJOR_TYPE;
                var vMajor = MfGuids.MFMediaType_Video;
                var kSub = MfGuids.MF_MT_SUBTYPE;
                var kSize = MfGuids.MF_MT_FRAME_SIZE;

                inType.SetGUID(ref kMajor, ref vMajor);
                inType.SetGUID(ref kSub, ref subtype);
                inType.SetUINT64(ref kSize, MfNative.PackUInt32Pair((uint)Width, (uint)Height));
                if (mft.SetInputType(0, inType, 0) < 0) return false;
            }
            finally { Marshal.ReleaseComObject(inType); }

            if (mft is ICodecAPI api)
            {
                try
                {
                    var kLowLat = MfGuids.CODECAPI_AVLowLatencyMode;
                    var pv = PropVariant.FromUInt32(1);
                    api.SetValue(ref kLowLat, ref pv);
                }
                catch { }
            }
            if (mft.GetAttributes(out var decAttrs) >= 0 && decAttrs is not null)
            {
                try
                {
                    var kLowLat = MfGuids.CODECAPI_AVLowLatencyMode;
                    decAttrs.SetUINT32(ref kLowLat, 1);
                }
                finally { Marshal.ReleaseComObject(decAttrs); }
            }

            if (!NegotiateOutputType(mft)) return false;

            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);

            _mft = mft;
            BackendName = name;
            IsHardware = isHw;
            if (_isAsync && mft is IMFMediaEventGenerator gen)
                _eventGen = gen;

            return true;
        }
        catch
        {
            try { Marshal.ReleaseComObject(mft); } catch { }
            return false;
        }
    }

    private bool NegotiateOutputType(IMFTransform mft)
    {
        for (uint i = 0; i < 32; i++)
        {
            if (mft.GetOutputAvailableType(0, i, out var avail) < 0 || avail is null) break;
            try
            {
                var kSub = MfGuids.MF_MT_SUBTYPE;
                if (avail.GetGUID(ref kSub, out Guid sub) >= 0)
                {
                    if (sub == MfGuids.MFVideoFormat_NV12 || sub == MfGuids.MFVideoFormat_RGB32 || sub == MfGuids.MFVideoFormat_YUY2)
                    {
                        if (mft.SetOutputType(0, avail, 0) >= 0)
                        {
                            _outputSubtype = sub;
                            var kSize = MfGuids.MF_MT_FRAME_SIZE;
                            if (avail.GetUINT64(ref kSize, out ulong packed) >= 0)
                            {
                                var (w, h) = MfNative.UnpackUInt32Pair(packed);
                                if (w > 0 && h > 0) { Width = (int)w; Height = (int)h; }
                            }
                            mft.GetOutputStreamInfo(0, out var info);
                            _mftProvidesSamples = (info.dwFlags & 0x100) != 0;
                            _outBufMinSize = Math.Max(info.cbSize, (uint)(Width * Height * 4));
                            return true;
                        }
                    }
                }
            }
            finally { Marshal.ReleaseComObject(avail); }
        }
        return false;
    }

    public List<DecodedVideoFrame> DecodeFrame(byte[] encodedBytes)
        => MfNative.RunInMta(() =>
    {
        var list = new List<DecodedVideoFrame>();
        lock (_lock)
        {
            if (_disposed || _mft is null || encodedBytes.Length == 0) return list;

            if (_isAsync && _eventGen is not null)
                PumpAsyncEvents(list, 3);

            if (MfNative.MFCreateSample(out var inSample) < 0 || inSample is null) return list;
            try
            {
                if (MfNative.MFCreateMemoryBuffer((uint)encodedBytes.Length, out var inBuf) < 0 || inBuf is null) return list;
                try
                {
                    if (inBuf.Lock(out IntPtr ptr, out _, out _) >= 0)
                    {
                        try
                        {
                            Marshal.Copy(encodedBytes, 0, ptr, encodedBytes.Length);
                            inBuf.SetCurrentLength((uint)encodedBytes.Length);
                        }
                        finally { inBuf.Unlock(); }
                    }
                    inSample.AddBuffer(inBuf);
                }
                finally { Marshal.ReleaseComObject(inBuf); }

                inSample.SetSampleTime(_pts);
                _pts += 333_333;

                int hr = _mft.ProcessInput(0, inSample, 0);
                if (hr >= 0)
                {
                    if (_isAsync) _asyncNeedInputCount = Math.Max(0, _asyncNeedInputCount - 1);
                }
                else
                {
                    _log("VDEC", $"ProcessInput failed: 0x{hr:X8}");
                }
            }
            finally { Marshal.ReleaseComObject(inSample); }

            if (_isAsync && _eventGen is not null)
                PumpAsyncEvents(list, 10);
            else
                while (TryProcessDecoderOutput(list)) { }
        }
        return list;
    });

    private void PumpAsyncEvents(List<DecodedVideoFrame> list, int waitMs)
    {
        if (_eventGen is null || _mft is null) return;
        long deadline = Environment.TickCount64 + waitMs;
        while (true)
        {
            int hr = _eventGen.GetEvent(MfConstants.MF_EVENT_FLAG_NO_WAIT, out var evt);
            if (hr < 0 || evt is null)
            {
                if (list.Count == 0 && Environment.TickCount64 < deadline) { Thread.Sleep(1); continue; }
                break;
            }
            try
            {
                evt.GetType(out uint evType);
                if (evType == MfConstants.METransformNeedInput) _asyncNeedInputCount++;
                else if (evType == MfConstants.METransformHaveOutput) TryProcessDecoderOutput(list);
            }
            finally { Marshal.ReleaseComObject(evt); }
        }
    }

    private bool TryProcessDecoderOutput(List<DecodedVideoFrame> list)
    {
        if (_mft is null) return false;

        IMFSample? outSample = null;
        IMFMediaBuffer? outBuf = null;
        var outBuffer = new MFT_OUTPUT_DATA_BUFFER();

        try
        {
            if (!_mftProvidesSamples)
            {
                if (MfNative.MFCreateSample(out outSample) < 0 || outSample is null) return false;
                if (MfNative.MFCreateMemoryBuffer(_outBufMinSize, out outBuf) < 0 || outBuf is null) return false;
                outSample.AddBuffer(outBuf);
                outBuffer.pSample = Marshal.GetIUnknownForObject(outSample);
            }

            int hr = _mft.ProcessOutput(0, 1, ref outBuffer, out _);
            if (hr == MfConstants.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                NegotiateOutputType(_mft);
                return true;
            }
            if (hr == MfConstants.MF_E_TRANSFORM_NEED_MORE_INPUT || hr == unchecked((int)0x8000FFFF))
                return false;
            if (hr < 0)
            {
                _log("VDEC", $"ProcessOutput failed: 0x{hr:X8}");
                return false;
            }

            IMFSample? produced = outSample;
            if (_mftProvidesSamples && outBuffer.pSample != IntPtr.Zero)
                produced = (IMFSample)Marshal.GetObjectForIUnknown(outBuffer.pSample);

            if (produced is not null && produced.ConvertToContiguousBuffer(out var contig) >= 0 && contig is not null)
            {
                try
                {
                    int lockHr = contig.Lock(out IntPtr pData, out _, out uint len);
                    if (lockHr < 0)
                    {
                        _log("VDEC", $"Decoder buffer Lock failed: 0x{lockHr:X8}");
                    }
                    else if (len > 0)
                    {
                        try
                        {
                            var raw = new byte[len];
                            Marshal.Copy(pData, raw, 0, (int)len);

                            byte[] bgra;
                            if (_outputSubtype == MfGuids.MFVideoFormat_RGB32)
                            {
                                bgra = raw;
                            }
                            else if (_outputSubtype == MfGuids.MFVideoFormat_YUY2)
                            {
                                bgra = VideoColorConverter.Yuy2ToBgra(raw, Width, Height);
                            }
                            else
                            {
                                bgra = VideoColorConverter.Nv12ToBgra(raw, Width, Height);
                            }
                            list.Add(new DecodedVideoFrame(Width, Height, bgra));
                        }
                        finally { contig.Unlock(); }
                    }
                }
                finally { Marshal.ReleaseComObject(contig); }
            }

            return true;
        }
        finally
        {
            if (outBuffer.pSample != IntPtr.Zero) Marshal.Release(outBuffer.pSample);
            if (outBuffer.pEvents != IntPtr.Zero) Marshal.Release(outBuffer.pEvents);
            if (outBuf is not null) Marshal.ReleaseComObject(outBuf);
            if (outSample is not null) Marshal.ReleaseComObject(outSample);
        }
    }

    private void CleanupMft()
    {
        if (_mft is not null)
        {
            try { _mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_END_OF_STREAM, IntPtr.Zero); } catch { }
            try { _mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_END_STREAMING, IntPtr.Zero); } catch { }
            try { Marshal.ReleaseComObject(_mft); } catch { }
            _mft = null;
        }
        _eventGen = null;
    }

    public void Dispose()
        => MfNative.RunInMta(() =>
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CleanupMft();
            _d3d?.Dispose();
            _d3d = null;
        }
    });
}

internal static class VideoColorConverter
{
    public static unsafe byte[] BgraToNv12(byte[] bgra, int width, int height)
    {
        int ySize = width * height;
        var nv12 = new byte[ySize + (ySize / 2)];
        fixed (byte* src = bgra)
        fixed (byte* dst = nv12)
        {
            byte* yPlane = dst;
            byte* uvPlane = dst + ySize;

            for (int y = 0; y < height; y++)
            {
                byte* row = src + y * width * 4;
                int yRowOff = y * width;
                bool isEvenY = (y & 1) == 0;
                int uvRowOff = (y >> 1) * width;

                for (int x = 0; x < width; x++)
                {
                    int b = row[x * 4];
                    int g = row[x * 4 + 1];
                    int r = row[x * 4 + 2];

                    int yVal = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                    yPlane[yRowOff + x] = (byte)Math.Clamp(yVal, 0, 255);

                    if (isEvenY && (x & 1) == 0)
                    {
                        int uVal = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                        int vVal = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                        uvPlane[uvRowOff + x] = (byte)Math.Clamp(uVal, 0, 255);
                        uvPlane[uvRowOff + x + 1] = (byte)Math.Clamp(vVal, 0, 255);
                    }
                }
            }
        }
        return nv12;
    }

    public static unsafe byte[] Nv12ToBgra(byte[] nv12, int width, int height)
    {
        int ySize = width * height;
        var bgra = new byte[ySize * 4];
        if (nv12.Length < ySize + ySize / 2) return bgra;

        fixed (byte* src = nv12)
        fixed (byte* dst = bgra)
        {
            byte* yPlane = src;
            byte* uvPlane = src + ySize;

            for (int y = 0; y < height; y++)
            {
                int yRowOff = y * width;
                int uvRowOff = (y >> 1) * width;
                byte* dRow = dst + y * width * 4;

                for (int x = 0; x < width; x++)
                {
                    int c = yPlane[yRowOff + x] - 16;
                    int uvIdx = uvRowOff + (x & ~1);
                    int d = uvPlane[uvIdx] - 128;
                    int e = uvPlane[uvIdx + 1] - 128;

                    int r = (298 * c + 409 * e + 128) >> 8;
                    int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                    int b = (298 * c + 516 * d + 128) >> 8;

                    int di = x * 4;
                    dRow[di] = (byte)Math.Clamp(b, 0, 255);
                    dRow[di + 1] = (byte)Math.Clamp(g, 0, 255);
                    dRow[di + 2] = (byte)Math.Clamp(r, 0, 255);
                    dRow[di + 3] = 255;
                }
            }
        }
        return bgra;
    }

    public static unsafe byte[] Yuy2ToBgra(byte[] yuy2, int width, int height)
    {
        var bgra = new byte[width * height * 4];
        int pairs = Math.Min(yuy2.Length / 4, (width * height) / 2);
        fixed (byte* src = yuy2)
        fixed (byte* dst = bgra)
        {
            for (int i = 0; i < pairs; i++)
            {
                int y0 = src[i * 4] - 16;
                int u = src[i * 4 + 1] - 128;
                int y1 = src[i * 4 + 2] - 16;
                int v = src[i * 4 + 3] - 128;

                WriteYuvPixel(dst + i * 8, y0, u, v);
                WriteYuvPixel(dst + i * 8 + 4, y1, u, v);
            }
        }
        return bgra;

        static void WriteYuvPixel(byte* p, int c, int d, int e)
        {
            p[0] = (byte)Math.Clamp((298 * c + 516 * d + 128) >> 8, 0, 255);
            p[1] = (byte)Math.Clamp((298 * c - 100 * d - 208 * e + 128) >> 8, 0, 255);
            p[2] = (byte)Math.Clamp((298 * c + 409 * e + 128) >> 8, 0, 255);
            p[3] = 255;
        }
    }
}
