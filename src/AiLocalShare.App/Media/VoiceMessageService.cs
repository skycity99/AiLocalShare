using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using AiLocalShare.App.Media.Native;

namespace AiLocalShare.App.Media;

public sealed record VoiceRecordingResult(
    string FilePath,
    double DurationSeconds,
    string WaveformJson,
    float[] WaveformPeaks);

/// <summary>
/// Pure Windows-native voice message recorder: captures microphone PCM via WASAPI,
/// encodes directly to standard AAC (.m4a) using Media Foundation IMFSinkWriter
/// (reusing the same pipeline as Mp4CallRecorder), and computes normalized waveform peaks.
/// </summary>
public sealed class VoiceMessageService : IDisposable
{
    public const int MaxDurationSeconds = 180;
    public const double MinDurationSeconds = 0.5;
    private const int SampleRate = AudioEnginePipeline.SampleRate;       // 48000
    private const int Channels = AudioEnginePipeline.Channels;           // 2
    private const int BitsPerSample = AudioEnginePipeline.BitsPerSample; // 16
    private const int BytesPerSampleFrame = Channels * (BitsPerSample / 8); // 4
    private const int ChunkBytes = AudioEnginePipeline.PcmFrameBytes;    // 3840 (20ms)

    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private MemoryStream? _pcmBuffer;
    private DateTime _startedUtc;
    private bool _disposed;

    public bool IsRecording { get; private set; }
    public float CurrentLevel { get; private set; }
    public double ElapsedSeconds => IsRecording ? (DateTime.UtcNow - _startedUtc).TotalSeconds : 0;

    public event Action<float>? LevelChanged;
    public event Action? MaxDurationReached;

    public VoiceMessageService(Action<string, string> log) => _log = log;

    public bool StartRecording(string? preferredMicId = null)
    {
        lock (_lock)
        {
            if (_disposed || IsRecording) return false;
            _pcmBuffer = new MemoryStream(SampleRate * BytesPerSampleFrame * 10);
            _cts = new CancellationTokenSource();
            _startedUtc = DateTime.UtcNow;
            IsRecording = true;
            CurrentLevel = 0;

            var ct = _cts.Token;
            var buf = _pcmBuffer;
            _captureTask = Task.Run(() => CaptureLoop(preferredMicId ?? string.Empty, buf, ct), ct);
            return true;
        }
    }

    public void CancelRecording()
    {
        Task? toWait = null;
        lock (_lock)
        {
            if (!IsRecording) return;
            IsRecording = false;
            try { _cts?.Cancel(); } catch { }
            toWait = _captureTask;
            _captureTask = null;
        }
        try { toWait?.Wait(1000); } catch { }
        lock (_lock)
        {
            _pcmBuffer?.Dispose();
            _pcmBuffer = null;
            _cts?.Dispose();
            _cts = null;
            CurrentLevel = 0;
        }
    }

    public async Task<VoiceRecordingResult?> StopAndEncodeAsync()
    {
        Task? toWait;
        MemoryStream? pcmStream;
        lock (_lock)
        {
            if (!IsRecording) return null;
            IsRecording = false;
            try { _cts?.Cancel(); } catch { }
            toWait = _captureTask;
            _captureTask = null;
            pcmStream = _pcmBuffer;
            _pcmBuffer = null;
        }

        if (toWait is not null)
        {
            try { await toWait.ConfigureAwait(false); } catch { }
        }

        lock (_lock)
        {
            _cts?.Dispose();
            _cts = null;
            CurrentLevel = 0;
        }

        if (pcmStream is null) return null;
        byte[] pcmBytes;
        using (pcmStream)
        {
            pcmBytes = pcmStream.ToArray();
        }

        double durationSec = (double)pcmBytes.Length / (SampleRate * BytesPerSampleFrame);
        if (durationSec < MinDurationSeconds || pcmBytes.Length < ChunkBytes)
        {
            _log("VOICE", $"Recording too short ({durationSec:F2}s), discarded.");
            return null;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "AiLocalShare_Voice");
        Directory.CreateDirectory(tempDir);
        string outPath = Path.Combine(tempDir, $"Voice_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..4]}.m4a");

        bool ok = await Task.Run(() => EncodePcmToAacM4a(pcmBytes, outPath)).ConfigureAwait(false);
        if (!ok || !File.Exists(outPath))
            return null;

        float[] peaks = ComputeWaveformPeaks(pcmBytes, barCount: 36);
        string waveJson = JsonSerializer.Serialize(peaks);
        _log("VOICE", $"Encoded AAC voice message: {Path.GetFileName(outPath)} ({durationSec:F1}s, {new FileInfo(outPath).Length} bytes)");
        return new VoiceRecordingResult(outPath, Math.Round(durationSec, 2), waveJson, peaks);
    }

    private void CaptureLoop(string micId, MemoryStream output, CancellationToken ct)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capClient = null;
        IntPtr fmtPtr = IntPtr.Zero;

        try
        {
            enumerator = WasapiNative.CreateEnumerator();
            int hr = string.IsNullOrWhiteSpace(micId)
                ? enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eCommunications, out device)
                : enumerator.GetDevice(micId, out device);

            if (hr < 0 || device is null)
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out device);

            if (device is null)
            {
                _log("VOICE", "No microphone available for voice message recording.");
                return;
            }

            var iidClient = WasapiConstants.IID_IAudioClient;
            if (device.Activate(ref iidClient, 1, IntPtr.Zero, out object clientObj) < 0) return;
            client = (IAudioClient)clientObj;

            fmtPtr = AudioEnginePipeline.AllocPcmWaveFormat(SampleRate, Channels, BitsPerSample);
            uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            if (client.Initialize(AudioClientShareMode.Shared, flags, 1_000_000, 0, fmtPtr, IntPtr.Zero) < 0)
                return;

            var iidCap = WasapiConstants.IID_IAudioCaptureClient;
            if (client.GetService(ref iidCap, out object capObj) < 0) return;
            capClient = (IAudioCaptureClient)capObj;

            client.Start();
            long maxBytes = MaxDurationSeconds * (long)SampleRate * BytesPerSampleFrame;
            long written = 0;
            byte[] reusableBuf = new byte[ChunkBytes * 4];

            while (!ct.IsCancellationRequested && written < maxBytes)
            {
                if (capClient.GetNextPacketSize(out uint packetFrames) < 0) break;
                if (packetFrames == 0)
                {
                    Thread.Sleep(8);
                    continue;
                }

                while (packetFrames > 0 && !ct.IsCancellationRequested && written < maxBytes)
                {
                    hr = capClient.GetBuffer(out IntPtr pData, out uint numFrames, out uint bufFlags, out _, out _);
                    if (hr < 0) break;

                    int byteCount = (int)(numFrames * BytesPerSampleFrame);
                    if (reusableBuf.Length < byteCount)
                        reusableBuf = new byte[byteCount];

                    if ((bufFlags & 2) != 0 || pData == IntPtr.Zero)
                        Array.Clear(reusableBuf, 0, byteCount);
                    else
                        Marshal.Copy(pData, reusableBuf, 0, byteCount);

                    capClient.ReleaseBuffer(numFrames);

                    lock (_lock)
                    {
                        if (!IsRecording) break;
                        output.Write(reusableBuf, 0, byteCount);
                    }
                    written += byteCount;

                    float rms = ComputeRms(reusableBuf, byteCount);
                    CurrentLevel = rms;
                    LevelChanged?.Invoke(rms);

                    if (capClient.GetNextPacketSize(out packetFrames) < 0) break;
                }
            }

            client.Stop();
            if (written >= maxBytes && IsRecording)
                MaxDurationReached?.Invoke();
        }
        catch (Exception ex)
        {
            _log("VOICE", $"Voice capture error: {ex.Message}");
        }
        finally
        {
            if (fmtPtr != IntPtr.Zero) Marshal.FreeHGlobal(fmtPtr);
            if (capClient is not null) try { Marshal.ReleaseComObject(capClient); } catch { }
            if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
            if (device is not null) try { Marshal.ReleaseComObject(device); } catch { }
            if (enumerator is not null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    private bool EncodePcmToAacM4a(byte[] pcmBytes, string outputPath)
        => MfNative.RunInMta(() =>
    {
        IMFSinkWriter? writer = null;
        try
        {
            MfNative.EnsureMfStarted();
            int hr = MfNative.MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, null, out writer);
            if (hr < 0 || writer is null)
            {
                _log("VOICE", $"MFCreateSinkWriterFromURL failed: 0x{hr:X8}");
                return false;
            }

            uint audioStreamIdx;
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
                aOut.SetUINT32(ref kCh, Channels);
                aOut.SetUINT32(ref kSr, SampleRate);
                aOut.SetUINT32(ref kBits, BitsPerSample);
                aOut.SetUINT32(ref kAvg, 12000); // 96 kbps AAC
                if (writer.AddStream(aOut, out audioStreamIdx) < 0)
                    throw new InvalidOperationException("Failed to add AAC stream.");
            }
            finally { Marshal.ReleaseComObject(aOut); }

            MfNative.MFCreateMediaType(out var aIn);
            try
            {
                AudioMftEncoder.SetAudioPcmType(aIn);
                if (writer.SetInputMediaType(audioStreamIdx, aIn, null) < 0)
                    throw new InvalidOperationException("Failed to set PCM input type.");
            }
            finally { Marshal.ReleaseComObject(aIn); }

            if (writer.BeginWriting() < 0)
                throw new InvalidOperationException("SinkWriter BeginWriting failed.");

            int offset = 0;
            long pts100Ns = 0;
            while (offset < pcmBytes.Length)
            {
                int count = Math.Min(ChunkBytes, pcmBytes.Length - offset);
                count &= ~(BytesPerSampleFrame - 1);
                if (count <= 0) break;

                long frames = count / BytesPerSampleFrame;
                long dur100Ns = frames * 10_000_000L / SampleRate;

                if (MfNative.MFCreateSample(out var sample) >= 0 && sample is not null)
                {
                    try
                    {
                        bool hasBuffer = false;
                        if (MfNative.MFCreateMemoryBuffer((uint)count, out var buf) >= 0 && buf is not null)
                        {
                            try
                            {
                                if (buf.Lock(out IntPtr pData, out _, out _) >= 0)
                                {
                                    try
                                    {
                                        Marshal.Copy(pcmBytes, offset, pData, count);
                                        buf.SetCurrentLength((uint)count);
                                        hasBuffer = true;
                                    }
                                    finally { buf.Unlock(); }
                                }
                                if (hasBuffer)
                                    sample.AddBuffer(buf);
                            }
                            finally { Marshal.ReleaseComObject(buf); }
                        }
                        if (hasBuffer)
                        {
                            sample.SetSampleTime(pts100Ns);
                            sample.SetSampleDuration(dur100Ns);
                            writer.WriteSample(audioStreamIdx, sample);
                        }
                    }
                    finally { Marshal.ReleaseComObject(sample); }
                }

                offset += count;
                pts100Ns += dur100Ns;
            }

            writer.Finalize();
            return true;
        }
        catch (Exception ex)
        {
            _log("VOICE", $"AAC encode failed: {ex.Message}");
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
            return false;
        }
        finally
        {
            if (writer is not null) try { Marshal.ReleaseComObject(writer); } catch { }
        }
    });

    private static float ComputeRms(byte[] pcm16, int length)
    {
        int samples = length / 2;
        if (samples == 0) return 0;
        double sum = 0;
        for (int i = 0; i < length - 1; i += 4)
        {
            short s = BitConverter.ToInt16(pcm16, i);
            double norm = s / 32768.0;
            sum += norm * norm;
        }
        return (float)Math.Clamp(Math.Sqrt(sum / Math.Max(1, samples / 2.0)) * 2.8, 0, 1);
    }

    public static float[] ComputeWaveformPeaks(byte[] pcm16, int barCount = 36)
    {
        var peaks = new float[barCount];
        int totalSamples = pcm16.Length / BytesPerSampleFrame;
        if (totalSamples <= 0) return peaks;

        int perBar = Math.Max(1, totalSamples / barCount);
        float maxPeak = 0.01f;
        for (int b = 0; b < barCount; b++)
        {
            int startSample = b * perBar;
            int endSample = Math.Min(totalSamples, startSample + perBar);
            float localMax = 0;
            for (int s = startSample; s < endSample; s += 8)
            {
                int byteIdx = s * BytesPerSampleFrame;
                if (byteIdx + 1 >= pcm16.Length) break;
                float amp = Math.Abs(BitConverter.ToInt16(pcm16, byteIdx)) / 32768f;
                if (amp > localMax) localMax = amp;
            }
            peaks[b] = localMax;
            if (localMax > maxPeak) maxPeak = localMax;
        }

        for (int b = 0; b < barCount; b++)
            peaks[b] = (float)Math.Round(Math.Clamp(peaks[b] / maxPeak, 0.12f, 1.0f), 2);
        return peaks;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelRecording();
    }
}
