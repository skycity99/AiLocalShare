using System.IO;
using System.Runtime.InteropServices;
using AiLocalShare.App.Media.Native;

namespace AiLocalShare.App.Media;

/// <summary>
/// Records real-time call video (BGRA -> H.264) and audio (PCM -> AAC) directly to a standard .mp4 file
/// using Windows built-in Media Foundation IMFSinkWriter (zero third-party tools).
/// </summary>
public sealed class Mp4CallRecorder : IDisposable
{
    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private readonly object _pcmLock = new();
    private readonly List<byte> _localPcmFifo = new(96000);
    private readonly List<byte> _remotePcmFifo = new(96000);
    private CancellationTokenSource? _audioCts;
    private Task? _audioTask;
    private IMFSinkWriter? _writer;
    private uint _videoStreamIdx;
    private uint _audioStreamIdx;
    private int _width;
    private int _height;
    private int _fps;
    private long _startTicks;
    private long _lastVideoPts = -1;
    private long _audioPts100Ns;
    private bool _disposed;

    private const int BytesPerSampleFrame = AudioEnginePipeline.Channels * (AudioEnginePipeline.BitsPerSample / 8); // 4
    private const int MixFrameBytes = AudioEnginePipeline.PcmFrameBytes; // 3840 (20ms @ 48kHz stereo 16-bit)
    private const long MixFrameDuration100Ns = 200_000L; // 20ms
    private const int MaxFifoBytes = AudioEnginePipeline.SampleRate * BytesPerSampleFrame / 2; // 500ms cap

    public bool IsRecording { get; private set; }
    public string? OutputFilePath { get; private set; }

    public Mp4CallRecorder(Action<string, string> log) => _log = log;

    public bool Start(string outputFilePath, int width, int height, int fps, bool preferHardware = true)
        => MfNative.RunInMta(() =>
    {
        Stop();
        lock (_lock)
        {
            try
            {
                MfNative.EnsureMfStarted();
                Directory.CreateDirectory(Path.GetDirectoryName(outputFilePath)!);

                IMFAttributes? attrs = null;
                if (preferHardware)
                {
                    MfNative.MFCreateAttributes(out attrs, 1);
                    if (attrs is not null)
                    {
                        var kHw = MfGuids.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS;
                        attrs.SetUINT32(ref kHw, 1);
                    }
                }

                int hr = MfNative.MFCreateSinkWriterFromURL(outputFilePath, IntPtr.Zero, attrs, out var writer);
                if (attrs is not null) Marshal.ReleaseComObject(attrs);
                if (hr < 0 || writer is null)
                {
                    _log("REC", $"MFCreateSinkWriterFromURL failed: 0x{hr:X8}");
                    return false;
                }

                _width = width;
                _height = height;
                _fps = Math.Clamp(fps, 10, 60);

                // 1. Video stream (H.264 output, RGB32 input)
                MfNative.MFCreateMediaType(out var vOut);
                try
                {
                    var kMaj = MfGuids.MF_MT_MAJOR_TYPE;
                    var vMaj = MfGuids.MFMediaType_Video;
                    var kSub = MfGuids.MF_MT_SUBTYPE;
                    var vSub = MfGuids.MFVideoFormat_H264;
                    var kSize = MfGuids.MF_MT_FRAME_SIZE;
                    var kRate = MfGuids.MF_MT_FRAME_RATE;
                    var kPar = MfGuids.MF_MT_PIXEL_ASPECT_RATIO;
                    var kInt = MfGuids.MF_MT_INTERLACE_MODE;
                    var kBr = MfGuids.MF_MT_AVG_BITRATE;

                    vOut.SetGUID(ref kMaj, ref vMaj);
                    vOut.SetGUID(ref kSub, ref vSub);
                    vOut.SetUINT64(ref kSize, MfNative.PackUInt32Pair((uint)_width, (uint)_height));
                    vOut.SetUINT64(ref kRate, MfNative.PackUInt32Pair((uint)_fps, 1));
                    vOut.SetUINT64(ref kPar, MfNative.PackUInt32Pair(1, 1));
                    vOut.SetUINT32(ref kInt, 2);
                    vOut.SetUINT32(ref kBr, 3_000_000);
                    if (writer.AddStream(vOut, out _videoStreamIdx) < 0)
                        throw new InvalidOperationException("Failed to add H.264 stream");
                }
                finally { Marshal.ReleaseComObject(vOut); }

                MfNative.MFCreateMediaType(out var vIn);
                try
                {
                    var kMaj = MfGuids.MF_MT_MAJOR_TYPE;
                    var vMaj = MfGuids.MFMediaType_Video;
                    var kSub = MfGuids.MF_MT_SUBTYPE;
                    var vSub = MfGuids.MFVideoFormat_RGB32;
                    var kSize = MfGuids.MF_MT_FRAME_SIZE;
                    var kRate = MfGuids.MF_MT_FRAME_RATE;
                    var kPar = MfGuids.MF_MT_PIXEL_ASPECT_RATIO;
                    var kInt = MfGuids.MF_MT_INTERLACE_MODE;

                    vIn.SetGUID(ref kMaj, ref vMaj);
                    vIn.SetGUID(ref kSub, ref vSub);
                    vIn.SetUINT64(ref kSize, MfNative.PackUInt32Pair((uint)_width, (uint)_height));
                    vIn.SetUINT64(ref kRate, MfNative.PackUInt32Pair((uint)_fps, 1));
                    vIn.SetUINT64(ref kPar, MfNative.PackUInt32Pair(1, 1));
                    vIn.SetUINT32(ref kInt, 2);
                    if (writer.SetInputMediaType(_videoStreamIdx, vIn, null) < 0)
                        throw new InvalidOperationException("Failed to set RGB32 input type");
                }
                finally { Marshal.ReleaseComObject(vIn); }

                // 2. Audio stream (AAC output, PCM input)
                MfNative.MFCreateMediaType(out var aOut);
                try
                {
                    var kMaj = MfGuids.MF_MT_MAJOR_TYPE;
                    var vMaj = MfGuids.MFMediaType_Audio;
                    var kSub = MfGuids.MF_MT_SUBTYPE;
                    var vSub = MfGuids.MFAudioFormat_AAC;
                    var kCh = MfGuids.MF_MT_AUDIO_NUM_CHANNELS;
                    var kSr = MfGuids.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    var kBits = MfGuids.MF_MT_AUDIO_BITS_PER_SAMPLE;
                    var kAvg = MfGuids.MF_MT_AUDIO_AVG_BYTES_PER_SECOND;

                    aOut.SetGUID(ref kMaj, ref vMaj);
                    aOut.SetGUID(ref kSub, ref vSub);
                    aOut.SetUINT32(ref kCh, AudioEnginePipeline.Channels);
                    aOut.SetUINT32(ref kSr, AudioEnginePipeline.SampleRate);
                    aOut.SetUINT32(ref kBits, AudioEnginePipeline.BitsPerSample);
                    aOut.SetUINT32(ref kAvg, 16000); // 128 kbps
                    if (writer.AddStream(aOut, out _audioStreamIdx) < 0)
                        throw new InvalidOperationException("Failed to add AAC stream");
                }
                finally { Marshal.ReleaseComObject(aOut); }

                MfNative.MFCreateMediaType(out var aIn);
                try
                {
                    AudioMftEncoder.SetAudioPcmType(aIn);
                    if (writer.SetInputMediaType(_audioStreamIdx, aIn, null) < 0)
                        throw new InvalidOperationException("Failed to set PCM input type");
                }
                finally { Marshal.ReleaseComObject(aIn); }

                if (writer.BeginWriting() < 0)
                    throw new InvalidOperationException("SinkWriter BeginWriting failed");

                _writer = writer;
                _startTicks = Environment.TickCount64;
                _lastVideoPts = -1;
                _audioPts100Ns = 0;
                lock (_pcmLock)
                {
                    _localPcmFifo.Clear();
                    _remotePcmFifo.Clear();
                }
                OutputFilePath = outputFilePath;
                IsRecording = true;

                _audioCts = new CancellationTokenSource();
                var act = _audioCts.Token;
                _audioTask = Task.Run(() => AudioMixLoop(act), act);

                _log("REC", $"Recording started: {outputFilePath}");
                return true;
            }
            catch (Exception ex)
            {
                _log("REC", $"Start recording failed: {ex.Message}");
                IsRecording = false;
                if (_writer is not null)
                {
                    try { Marshal.ReleaseComObject(_writer); } catch { }
                    _writer = null;
                }
                return false;
            }
        }
    });

    public void WriteVideoFrame(byte[] bgraData, int width, int height)
        => MfNative.RunInMta(() =>
    {
        lock (_lock)
        {
            if (!IsRecording || _writer is null) return;
            if (width != _width || height != _height) return;

            try
            {
                if (MfNative.MFCreateSample(out var sample) < 0 || sample is null) return;
                try
                {
                    if (MfNative.MFCreateMemoryBuffer((uint)bgraData.Length, out var buf) < 0 || buf is null) return;
                    try
                    {
                        if (buf.Lock(out IntPtr ptr, out _, out _) >= 0)
                        {
                            try
                            {
                                // Media Foundation MFVideoFormat_RGB32 expects bottom-up row order by default
                                int rowBytes = width * 4;
                                for (int y = 0; y < height; y++)
                                {
                                    int srcOffset = (height - 1 - y) * rowBytes;
                                    Marshal.Copy(bgraData, srcOffset, ptr + y * rowBytes, rowBytes);
                                }
                                buf.SetCurrentLength((uint)(rowBytes * height));
                            }
                            finally { buf.Unlock(); }
                        }
                        sample.AddBuffer(buf);
                    }
                    finally { Marshal.ReleaseComObject(buf); }

                    long pts = (Environment.TickCount64 - _startTicks) * 10_000L;
                    if (_lastVideoPts >= 0 && pts <= _lastVideoPts)
                        pts = _lastVideoPts + 10_000L;
                    _lastVideoPts = pts;
                    long dur = 10_000_000L / Math.Max(1, _fps);
                    sample.SetSampleTime(pts);
                    sample.SetSampleDuration(dur);
                    _writer.WriteSample(_videoStreamIdx, sample);
                }
                finally { Marshal.ReleaseComObject(sample); }
            }
            catch { }
        }
    });

    /// <summary>
    /// Enqueues local microphone/system-audio PCM (48kHz stereo 16-bit LE) for real-time mixing.
    /// Non-blocking so WASAPI capture threads never stall on Media Foundation encoding.
    /// </summary>
    public void PushLocalAudioPcm(byte[] pcmData) => EnqueuePcm(_localPcmFifo, pcmData);

    /// <summary>
    /// Enqueues remote playback PCM (48kHz stereo 16-bit LE) for real-time mixing.
    /// Non-blocking so WASAPI render threads never stall on Media Foundation encoding.
    /// </summary>
    public void PushRemoteAudioPcm(byte[] pcmData) => EnqueuePcm(_remotePcmFifo, pcmData);

    private void EnqueuePcm(List<byte> fifo, byte[] pcmData)
    {
        if (!IsRecording || pcmData.Length < BytesPerSampleFrame) return;
        int alignedLen = pcmData.Length & ~(BytesPerSampleFrame - 1);
        if (alignedLen <= 0) return;

        lock (_pcmLock)
        {
            if (fifo.Count + alignedLen > MaxFifoBytes)
            {
                int excess = (fifo.Count + alignedLen - MaxFifoBytes + BytesPerSampleFrame - 1) & ~(BytesPerSampleFrame - 1);
                int drop = Math.Min(excess, fifo.Count);
                if (drop > 0) fifo.RemoveRange(0, drop);
            }
            for (int i = 0; i < alignedLen; i++)
                fifo.Add(pcmData[i]);
        }
    }

    private void AudioMixLoop(CancellationToken ct)
    {
        var localBuf = new byte[MixFrameBytes];
        var remoteBuf = new byte[MixFrameBytes];
        var mixBuf = new byte[MixFrameBytes];

        while (!ct.IsCancellationRequested)
        {
            long elapsed100Ns = (Environment.TickCount64 - _startTicks) * 10_000L;

            // Emit 20ms mixed frames on a steady clock synchronized with video PTS
            while (!ct.IsCancellationRequested && _audioPts100Ns + MixFrameDuration100Ns <= elapsed100Ns)
            {
                Array.Clear(localBuf, 0, MixFrameBytes);
                Array.Clear(remoteBuf, 0, MixFrameBytes);

                lock (_pcmLock)
                {
                    DrainAligned(_localPcmFifo, localBuf);
                    DrainAligned(_remotePcmFifo, remoteBuf);
                }

                // Sample-by-sample 16-bit signed LE mix with saturation clamping (no wraparound crackle)
                int sampleCount = MixFrameBytes / 2;
                for (int i = 0; i < sampleCount; i++)
                {
                    int off = i * 2;
                    int sL = (short)(localBuf[off] | (localBuf[off + 1] << 8));
                    int sR = (short)(remoteBuf[off] | (remoteBuf[off + 1] << 8));
                    int mixed = Math.Clamp(sL + sR, short.MinValue, short.MaxValue);
                    mixBuf[off] = (byte)(mixed & 0xFF);
                    mixBuf[off + 1] = (byte)((mixed >> 8) & 0xFF);
                }

                WriteMixedAudioFrame(mixBuf, _audioPts100Ns, MixFrameDuration100Ns);
                _audioPts100Ns += MixFrameDuration100Ns;
            }

            try { Task.Delay(8, ct).Wait(ct); } catch { break; }
        }
    }

    private static void DrainAligned(List<byte> fifo, byte[] dst)
    {
        if (fifo.Count == 0) return;
        int take = Math.Min(dst.Length, fifo.Count) & ~(BytesPerSampleFrame - 1);
        if (take <= 0) return;
        fifo.CopyTo(0, dst, 0, take);
        fifo.RemoveRange(0, take);
    }

    private void WriteMixedAudioFrame(byte[] pcmData, long pts100Ns, long duration100Ns)
    {
        lock (_lock)
        {
            if (!IsRecording || _writer is null) return;
            try
            {
                if (MfNative.MFCreateSample(out var sample) < 0 || sample is null) return;
                try
                {
                    if (MfNative.MFCreateMemoryBuffer((uint)pcmData.Length, out var buf) < 0 || buf is null) return;
                    try
                    {
                        if (buf.Lock(out IntPtr ptr, out _, out _) >= 0)
                        {
                            try
                            {
                                Marshal.Copy(pcmData, 0, ptr, pcmData.Length);
                                buf.SetCurrentLength((uint)pcmData.Length);
                            }
                            finally { buf.Unlock(); }
                        }
                        sample.AddBuffer(buf);
                    }
                    finally { Marshal.ReleaseComObject(buf); }

                    sample.SetSampleTime(pts100Ns);
                    sample.SetSampleDuration(duration100Ns);
                    _writer.WriteSample(_audioStreamIdx, sample);
                }
                finally { Marshal.ReleaseComObject(sample); }
            }
            catch { }
        }
    }

    public void WriteAudioPcm(byte[] pcmData)
        => PushLocalAudioPcm(pcmData);

    public string? Stop()
    {
        Task? audioWait = null;
        CancellationTokenSource? ctsToDispose = null;
        lock (_lock)
        {
            IsRecording = false;
            ctsToDispose = _audioCts;
            audioWait = _audioTask;
            _audioCts = null;
            _audioTask = null;
        }

        try { ctsToDispose?.Cancel(); } catch { }
        try { audioWait?.Wait(600); } catch { }
        try { ctsToDispose?.Dispose(); } catch { }

        return MfNative.RunInMta(() =>
        {
            lock (_lock)
            {
                string? path = OutputFilePath;
                if (_writer is not null)
                {
                    try { _writer.Finalize(); } catch { }
                    try { Marshal.ReleaseComObject(_writer); } catch { }
                    _writer = null;
                    _log("REC", $"Recording saved: {path}");
                }
                lock (_pcmLock)
                {
                    _localPcmFifo.Clear();
                    _remotePcmFifo.Clear();
                }
                return path;
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
