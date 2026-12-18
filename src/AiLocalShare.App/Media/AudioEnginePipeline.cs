using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AiLocalShare.App.Media.Native;
using AiLocalShare.Core.Models;

namespace AiLocalShare.App.Media;

public sealed record EncodedAudioPacket(byte[] Data, AudioCodecType Codec);

/// <summary>
/// Pure Windows-native WASAPI audio capture + Media Foundation (Opus / AAC / PCM) encode/decode
/// + WASAPI playback with jitter smoothing and adaptive echo suppression.
/// </summary>
public sealed class AudioEnginePipeline : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BitsPerSample = 16;
    public const int FrameDurationMs = 20;
    public const int SamplesPerFrame = SampleRate * FrameDurationMs / 1000; // 960
    public const int PcmFrameBytes = SamplesPerFrame * Channels * (BitsPerSample / 8); // 3840

    private readonly Action<string, string> _log;
    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private Task? _renderTask;

    private readonly ConcurrentQueue<(AudioCodecType Codec, byte[] Payload)> _incomingAudioQueue = new();
    private readonly ConcurrentQueue<byte[]> _loopbackAudioQueue = new();
    private CancellationTokenSource? _loopbackCts;
    private Task? _loopbackTask;
    private long _remotePlaybackEnergyTicks;
    private volatile float _remotePlaybackRms;
    private volatile bool _hasEncoderReady;
    private volatile bool _isRunningPipeline;
    private long _encodedAudioCount;
    private long _decodedAudioCount;
    private long _loopbackPcmFrames;
    private AudioCodecType _requestedCodec = AudioCodecType.Opus;
    private int _requestedBitrateKbps = 96;
    private bool _disposed;

    public string MicDeviceId { get; private set; } = string.Empty;
    public string SpeakerDeviceId { get; private set; } = string.Empty;
    public AudioCodecType RequestedCodec { get; private set; } = AudioCodecType.Opus;
    public AudioCodecType ActualCodec { get; private set; } = AudioCodecType.Opus;
    public int BitrateKbps { get; private set; } = 64;

    public volatile bool MicMuted;
    public volatile bool SpeakerMuted;
    public volatile bool EnableAec = true;
    public volatile bool PushToTalkMode;
    public volatile bool PushToTalkHeld;
    public volatile bool SystemAudioEnabled;
    public volatile float SystemAudioVolume = 1.0f;
    public volatile float SpeakerVolume = 1.0f;

    public float LocalInputLevel { get; private set; }
    public float RemoteOutputLevel { get; private set; }
    public bool IsSpeakingWhileMuted => MicMuted && LocalInputLevel > 0.08f;

    public event Action<EncodedAudioPacket>? AudioPacketEncoded;
    public event Action<byte[]>? LocalPcmCaptured;
    public event Action<byte[]>? RemotePcmPlayed;

    public AudioEnginePipeline(Action<string, string> log)
    {
        _log = log;
    }

    public void Start(string micId, string speakerId, AudioCodecType codec, int bitrateKbps, bool enableAec, bool receiveOnly = false, bool systemAudioEnabled = false)
    {
        Stop();

        lock (_lifecycleLock)
        {
            if (_disposed) return;
            MicDeviceId = micId;
            SpeakerDeviceId = speakerId;
            RequestedCodec = codec;
            _requestedCodec = codec;
            BitrateKbps = Math.Clamp(bitrateKbps, 16, 256);
            _requestedBitrateKbps = BitrateKbps;
            EnableAec = enableAec;
            SystemAudioEnabled = !receiveOnly && systemAudioEnabled;
            _isRunningPipeline = true;
            ActualCodec = codec == AudioCodecType.Opus ? AudioCodecType.Aac : codec;

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            if (!receiveOnly)
                _captureTask = Task.Run(() => CaptureLoop(ct), ct);
            _renderTask = Task.Run(() => RenderLoop(ct), ct);
            if (!receiveOnly && SystemAudioEnabled)
                StartLoopbackWorkerLocked();
        }
    }

    public void SetSystemAudioEnabled(bool enabled)
    {
        lock (_lifecycleLock)
        {
            SystemAudioEnabled = enabled;
            if (!_isRunningPipeline || _disposed) return;
            if (enabled)
                StartLoopbackWorkerLocked();
            else
                StopLoopbackWorkerLocked();
        }
    }

    private void StartLoopbackWorkerLocked()
    {
        if (_loopbackTask is not null && !_loopbackTask.IsCompleted) return;
        try { _loopbackCts?.Dispose(); } catch { }
        _loopbackCts = new CancellationTokenSource();
        var lct = _loopbackCts.Token;
        while (_loopbackAudioQueue.TryDequeue(out _)) { }
        _loopbackTask = Task.Run(() => LoopbackCaptureLoop(lct), lct);
    }

    private void StopLoopbackWorkerLocked()
    {
        try { _loopbackCts?.Cancel(); } catch { }
        while (_loopbackAudioQueue.TryDequeue(out _)) { }
    }

    public void StartMicTestOnly(string micId)
    {
        Stop();
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            MicDeviceId = micId;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _captureTask = Task.Run(() => CaptureLoop(ct, testLevelOnly: true), ct);
        }
    }

    public void Stop()
    {
        Task? cap = null;
        Task? ren = null;
        Task? lb = null;
        lock (_lifecycleLock)
        {
            _isRunningPipeline = false;
            try { _cts?.Cancel(); } catch { }
            try { _loopbackCts?.Cancel(); } catch { }
            cap = _captureTask;
            ren = _renderTask;
            lb = _loopbackTask;
            _captureTask = null;
            _renderTask = null;
            _loopbackTask = null;
        }

        try { cap?.Wait(600); } catch { }
        try { ren?.Wait(600); } catch { }
        try { lb?.Wait(600); } catch { }

        lock (_lifecycleLock)
        {
            _hasEncoderReady = false;
            while (_incomingAudioQueue.TryDequeue(out _)) { }
            while (_loopbackAudioQueue.TryDequeue(out _)) { }
            try { _cts?.Dispose(); } catch { }
            try { _loopbackCts?.Dispose(); } catch { }
            _cts = null;
            _loopbackCts = null;
            LocalInputLevel = 0;
            RemoteOutputLevel = 0;
        }
    }

    public void PushRemoteAudioPacket(AudioCodecType codec, byte[] payload)
    {
        if (_disposed || payload.Length == 0) return;

        while (_incomingAudioQueue.Count >= 10)
            _incomingAudioQueue.TryDequeue(out _);

        _incomingAudioQueue.Enqueue((codec, payload));
    }

    public static void PlayTestTone()
    {
        _ = Task.Run(() =>
        {
            try
            {
                var pcm = GenerateChimePcm(48000, 2, 0.35);
                PlayOneShotPcm(pcm);
            }
            catch { }
        });
    }

    private static byte[] GenerateChimePcm(int rate, int ch, double seconds)
    {
        int totalSamples = (int)(rate * seconds);
        var buf = new byte[totalSamples * ch * 2];
        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / rate;
            double env = Math.Sin(Math.PI * t / seconds);
            double freq = t < seconds * 0.5 ? 587.33 : 880.0; // D5 -> A5 chime
            short val = (short)(Math.Sin(2 * Math.PI * freq * t) * env * 9000);
            int idx = i * ch * 2;
            BitConverter.TryWriteBytes(buf.AsSpan(idx, 2), val);
            if (ch == 2)
                BitConverter.TryWriteBytes(buf.AsSpan(idx + 2, 2), val);
        }
        return buf;
    }

    private static void PlayOneShotPcm(byte[] pcm)
    {
        var enumerator = WasapiNative.CreateEnumerator();
        IMMDevice? dev = null;
        IAudioClient? client = null;
        IAudioRenderClient? render = null;
        IntPtr fmtPtr = IntPtr.Zero;

        try
        {
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out dev) < 0 || dev is null)
                return;
            var iidClient = WasapiConstants.IID_IAudioClient;
            if (dev.Activate(ref iidClient, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out object obj) < 0) return;
            client = (IAudioClient)obj;

            fmtPtr = AllocPcmWaveFormat(SampleRate, Channels, BitsPerSample);
            uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            if (client.Initialize(AudioClientShareMode.Shared, flags, 2_000_000, 0, fmtPtr, IntPtr.Zero) < 0) return;
            if (client.GetBufferSize(out uint bufFrames) < 0) return;

            var iidRender = WasapiConstants.IID_IAudioRenderClient;
            if (client.GetService(ref iidRender, out object rObj) < 0) return;
            render = (IAudioRenderClient)rObj;

            client.Start();
            int offset = 0;
            int bytesPerFrame = Channels * (BitsPerSample / 8);
            while (offset < pcm.Length)
            {
                client.GetCurrentPadding(out uint padding);
                uint avail = bufFrames - padding;
                if (avail > 0)
                {
                    uint framesToWrite = (uint)Math.Min(avail, (pcm.Length - offset) / bytesPerFrame);
                    if (framesToWrite > 0 && render.GetBuffer(framesToWrite, out IntPtr pData) >= 0)
                    {
                        int bytes = (int)(framesToWrite * bytesPerFrame);
                        Marshal.Copy(pcm, offset, pData, bytes);
                        render.ReleaseBuffer(framesToWrite, 0);
                        offset += bytes;
                    }
                }
                Thread.Sleep(10);
            }
            Thread.Sleep(120);
            client.Stop();
        }
        finally
        {
            if (fmtPtr != IntPtr.Zero) Marshal.FreeHGlobal(fmtPtr);
            if (render is not null) Marshal.ReleaseComObject(render);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (dev is not null) Marshal.ReleaseComObject(dev);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private void CaptureLoop(CancellationToken ct, bool testLevelOnly = false)
    {
        IntPtr avrt = WasapiNative.AvSetMmThreadCharacteristicsW("Pro Audio", out _);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capClient = null;
        AudioMftEncoder? localEncoder = null;
        IntPtr fmtPtr = IntPtr.Zero;

        try
        {
            if (!testLevelOnly)
            {
                localEncoder = new AudioMftEncoder(_log);
                ActualCodec = localEncoder.Initialize(_requestedCodec, _requestedBitrateKbps);
                _hasEncoderReady = true;
            }

            enumerator = WasapiNative.CreateEnumerator();
            int hr = string.IsNullOrWhiteSpace(MicDeviceId)
                ? enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eCommunications, out device)
                : enumerator.GetDevice(MicDeviceId, out device);

            if (hr < 0 || device is null)
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out device);

            if (device is null)
            {
                _log("AUDIO", "No microphone capture device available; running software clock for System Audio.");
                var silence = new byte[PcmFrameBytes];
                while (!ct.IsCancellationRequested)
                {
                    ProcessCapturedFrame(silence, testLevelOnly, localEncoder, noMicDevice: true);
                    Thread.Sleep(FrameDurationMs);
                }
                return;
            }

            var iidClient = WasapiConstants.IID_IAudioClient;
            if (device.Activate(ref iidClient, 1, IntPtr.Zero, out object clientObj) < 0) return;
            client = (IAudioClient)clientObj;

            fmtPtr = AllocPcmWaveFormat(SampleRate, Channels, BitsPerSample);
            uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            // 100ms shared buffer
            hr = client.Initialize(AudioClientShareMode.Shared, flags, 1_000_000, 0, fmtPtr, IntPtr.Zero);
            if (hr < 0)
            {
                _log("AUDIO", $"Capture IAudioClient.Initialize failed: 0x{hr:X8}");
                return;
            }

            var iidCap = WasapiConstants.IID_IAudioCaptureClient;
            if (client.GetService(ref iidCap, out object capObj) < 0) return;
            capClient = (IAudioCaptureClient)capObj;

            client.Start();
            _log("AUDIO", $"WASAPI Mic capture started ({SampleRate}Hz/{Channels}ch)");

            var accum = new byte[PcmFrameBytes * 4];
            int accumLen = 0;
            int bytesPerFrame = Channels * (BitsPerSample / 8);

            while (!ct.IsCancellationRequested)
            {
                if (capClient.GetNextPacketSize(out uint packetFrames) < 0) break;
                if (packetFrames == 0)
                {
                    Thread.Sleep(4);
                    continue;
                }

                while (packetFrames > 0 && !ct.IsCancellationRequested)
                {
                    hr = capClient.GetBuffer(out IntPtr pData, out uint numFrames, out uint bufFlags, out _, out _);
                    if (hr < 0) break;

                    int byteCount = (int)(numFrames * bytesPerFrame);
                    if (accumLen + byteCount > accum.Length)
                        Array.Resize(ref accum, accumLen + byteCount + PcmFrameBytes);

                    if ((bufFlags & 2 /* AUDCLNT_BUFFERFLAGS_SILENT */) != 0 || pData == IntPtr.Zero)
                        Array.Clear(accum, accumLen, byteCount);
                    else
                        Marshal.Copy(pData, accum, accumLen, byteCount);

                    accumLen += byteCount;
                    capClient.ReleaseBuffer(numFrames);

                    while (accumLen >= PcmFrameBytes)
                    {
                        var frame = new byte[PcmFrameBytes];
                        Buffer.BlockCopy(accum, 0, frame, 0, PcmFrameBytes);
                        Buffer.BlockCopy(accum, PcmFrameBytes, accum, 0, accumLen - PcmFrameBytes);
                        accumLen -= PcmFrameBytes;

                        ProcessCapturedFrame(frame, testLevelOnly, localEncoder);
                    }

                    if (capClient.GetNextPacketSize(out packetFrames) < 0) break;
                }
            }

            client.Stop();
        }
        catch (Exception ex)
        {
            _log("AUDIO", $"Capture loop error: {ex.Message}");
        }
        finally
        {
            _hasEncoderReady = false;
            localEncoder?.Dispose();
            if (fmtPtr != IntPtr.Zero) Marshal.FreeHGlobal(fmtPtr);
            if (capClient is not null) Marshal.ReleaseComObject(capClient);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            if (avrt != IntPtr.Zero) WasapiNative.AvRevertMmThreadCharacteristics(avrt);
        }
    }

    private void ProcessCapturedFrame(byte[] pcmFrame, bool testLevelOnly, AudioMftEncoder? encoder, bool noMicDevice = false)
    {
        float rms = noMicDevice ? 0f : ComputePcmRms(pcmFrame);
        LocalInputLevel = LocalInputLevel * 0.6f + Math.Min(1.0f, rms * 4.0f) * 0.4f;

        if (testLevelOnly) return;

        bool micActive = !noMicDevice && !(MicMuted || (PushToTalkMode && !PushToTalkHeld));
        bool sysActive = SystemAudioEnabled;

        if (!micActive && !sysActive)
        {
            while (_loopbackAudioQueue.TryDequeue(out _)) { }
            return;
        }

        byte[]? micSlice = null;
        if (micActive)
        {
            // Lightweight adaptive echo suppression when remote speaker is actively loud
            if (EnableAec && Environment.TickCount64 - Interlocked.Read(ref _remotePlaybackEnergyTicks) < 120)
            {
                float farRms = _remotePlaybackRms;
                if (farRms > 0.03f && rms < farRms * 0.9f)
                    ScalePcmInPlace(pcmFrame, 0.15f);
            }
            micSlice = pcmFrame;
        }

        byte[]? sysSlice = null;
        if (sysActive)
            _loopbackAudioQueue.TryDequeue(out sysSlice);

        if (micSlice is null && sysSlice is null)
            return;

        byte[] mixedPcm = MixPcm16(micSlice, sysSlice, SystemAudioVolume);

        LocalPcmCaptured?.Invoke(mixedPcm);

        if (encoder is not null && _hasEncoderReady)
        {
            var packets = encoder.Encode(mixedPcm);
            foreach (var pkt in packets)
            {
                long aEnc = Interlocked.Increment(ref _encodedAudioCount);
                if (aEnc <= 3 || aEnc % 150 == 0)
                    _log("AENC", $"Encoded AUDIO #{aEnc}: codec={ActualCodec}, bytes={pkt.Length}, mic={micActive}, sys={sysSlice is not null}");
                AudioPacketEncoded?.Invoke(new EncodedAudioPacket(pkt, ActualCodec));
            }
        }
    }

    private void LoopbackCaptureLoop(CancellationToken ct)
    {
        IntPtr avrt = WasapiNative.AvSetMmThreadCharacteristicsW("Pro Audio", out _);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capClient = null;
        IntPtr fmtPtr = IntPtr.Zero;
        bool fmtCoTask = false;

        try
        {
            int srcRate = SampleRate;
            int srcChannels = Channels;
            int srcBits = BitsPerSample;
            bool srcIsFloat = false;
            string modeLabel = "ProcessExcludeSelf";

            // 1. Prefer Windows 10 20348+ / Windows 11 process-isolated loopback (excludes our own remote voice)
            client = WasapiNative.TryCreateProcessLoopbackClient((uint)Environment.ProcessId);
            bool initialized = false;
            if (client is not null)
            {
                fmtPtr = AllocPcmWaveFormat(SampleRate, Channels, BitsPerSample);
                uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK
                           | WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                           | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                if (client.Initialize(AudioClientShareMode.Shared, flags, 1_000_000, 0, fmtPtr, IntPtr.Zero) >= 0)
                {
                    initialized = true;
                }
                else
                {
                    Marshal.FreeHGlobal(fmtPtr);
                    fmtPtr = AllocFloatWaveFormat(SampleRate, Channels);
                    srcBits = 32;
                    srcIsFloat = true;
                    if (client.Initialize(AudioClientShareMode.Shared, WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK, 1_000_000, 0, fmtPtr, IntPtr.Zero) >= 0)
                    {
                        initialized = true;
                    }
                    else
                    {
                        Marshal.ReleaseComObject(client);
                        client = null;
                        Marshal.FreeHGlobal(fmtPtr);
                        fmtPtr = IntPtr.Zero;
                    }
                }
            }

            // 2. Fallback to standard eRender endpoint loopback on older Windows builds
            if (!initialized)
            {
                modeLabel = "EndpointLoopback";
                srcBits = BitsPerSample;
                srcIsFloat = false;
                enumerator = WasapiNative.CreateEnumerator();
                int hr = string.IsNullOrWhiteSpace(SpeakerDeviceId)
                    ? enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device)
                    : enumerator.GetDevice(SpeakerDeviceId, out device);
                if (hr < 0 || device is null)
                    enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);
                if (device is null)
                {
                    _log("AUDIO", "Loopback failed: no render endpoint available.");
                    return;
                }

                var iidClient = WasapiConstants.IID_IAudioClient;
                if (device.Activate(ref iidClient, 1, IntPtr.Zero, out object clientObj) < 0) return;
                client = (IAudioClient)clientObj;

                fmtPtr = AllocPcmWaveFormat(SampleRate, Channels, BitsPerSample);
                uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK
                           | WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                           | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                if (client.Initialize(AudioClientShareMode.Shared, flags, 1_000_000, 0, fmtPtr, IntPtr.Zero) >= 0)
                {
                    initialized = true;
                }
                else
                {
                    Marshal.FreeHGlobal(fmtPtr);
                    fmtPtr = IntPtr.Zero;
                    if (client.GetMixFormat(out IntPtr mixPtr) >= 0 && mixPtr != IntPtr.Zero)
                    {
                        fmtPtr = mixPtr;
                        fmtCoTask = true;
                        ParseWaveFormat(mixPtr, out srcRate, out srcChannels, out srcBits, out srcIsFloat);
                        if (client.Initialize(AudioClientShareMode.Shared, WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK, 1_000_000, 0, fmtPtr, IntPtr.Zero) >= 0)
                            initialized = true;
                    }
                }
            }

            if (!initialized || client is null)
            {
                _log("AUDIO", "WASAPI System Audio loopback initialization failed.");
                return;
            }

            var iidCap = WasapiConstants.IID_IAudioCaptureClient;
            if (client.GetService(ref iidCap, out object capObj) < 0) return;
            capClient = (IAudioCaptureClient)capObj;

            client.Start();
            _log("AUDIO", $"WASAPI System Audio loopback started (mode={modeLabel}, fmt={srcRate}Hz/{srcChannels}ch/{srcBits}bit{(srcIsFloat ? "F" : "")})");

            var accum = new byte[PcmFrameBytes * 4];
            int accumLen = 0;

            while (!ct.IsCancellationRequested && SystemAudioEnabled)
            {
                if (capClient.GetNextPacketSize(out uint packetFrames) < 0) break;
                if (packetFrames == 0)
                {
                    Thread.Sleep(5);
                    continue;
                }

                while (packetFrames > 0 && !ct.IsCancellationRequested && SystemAudioEnabled)
                {
                    int hr = capClient.GetBuffer(out IntPtr pData, out uint numFrames, out uint bufFlags, out _, out _);
                    if (hr < 0) break;

                    try
                    {
                        if ((bufFlags & 2 /* AUDCLNT_BUFFERFLAGS_SILENT */) == 0 && pData != IntPtr.Zero && numFrames > 0)
                        {
                            byte[] converted = ConvertToPcm48kStereo16(pData, (int)numFrames, srcRate, srcChannels, srcBits, srcIsFloat);
                            if (accumLen + converted.Length > accum.Length)
                                Array.Resize(ref accum, accumLen + converted.Length + PcmFrameBytes);
                            Buffer.BlockCopy(converted, 0, accum, accumLen, converted.Length);
                            accumLen += converted.Length;

                            while (accumLen >= PcmFrameBytes)
                            {
                                var chunk = new byte[PcmFrameBytes];
                                Buffer.BlockCopy(accum, 0, chunk, 0, PcmFrameBytes);
                                Buffer.BlockCopy(accum, PcmFrameBytes, accum, 0, accumLen - PcmFrameBytes);
                                accumLen -= PcmFrameBytes;

                                while (_loopbackAudioQueue.Count >= 10)
                                    _loopbackAudioQueue.TryDequeue(out _);
                                _loopbackAudioQueue.Enqueue(chunk);
                                long lbN = Interlocked.Increment(ref _loopbackPcmFrames);
                                if (lbN <= 3 || lbN % 150 == 0)
                                    _log("AUDIO", $"Loopback captured frame #{lbN} (mode={modeLabel})");
                            }
                        }
                    }
                    finally
                    {
                        capClient.ReleaseBuffer(numFrames);
                    }

                    if (capClient.GetNextPacketSize(out packetFrames) < 0) break;
                }
            }

            client.Stop();
            _log("AUDIO", "WASAPI System Audio loopback stopped.");
        }
        catch (Exception ex)
        {
            _log("AUDIO", $"Loopback capture error: {ex.Message}");
        }
        finally
        {
            if (fmtPtr != IntPtr.Zero)
            {
                if (fmtCoTask) Marshal.FreeCoTaskMem(fmtPtr);
                else Marshal.FreeHGlobal(fmtPtr);
            }
            if (capClient is not null) Marshal.ReleaseComObject(capClient);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            if (avrt != IntPtr.Zero) WasapiNative.AvRevertMmThreadCharacteristics(avrt);
        }
    }

    public static byte[] MixPcm16(byte[]? micPcm, byte[]? sysPcm, float sysGain = 1.0f)
    {
        if (micPcm is null && sysPcm is null) return [];
        if (micPcm is not null && sysPcm is null) return micPcm;
        if (micPcm is null && sysPcm is not null)
        {
            if (Math.Abs(sysGain - 1.0f) <= 0.02f) return sysPcm;
            var scaled = new byte[sysPcm.Length];
            Buffer.BlockCopy(sysPcm, 0, scaled, 0, sysPcm.Length);
            ScalePcmInPlace(scaled, sysGain);
            return scaled;
        }

        int len = Math.Min(micPcm!.Length, sysPcm!.Length);
        var mixed = new byte[len];
        int samples = len / 2;
        for (int i = 0; i < samples; i++)
        {
            short m = BitConverter.ToInt16(micPcm, i * 2);
            short s = BitConverter.ToInt16(sysPcm, i * 2);
            int sum = m + (int)(s * sysGain);
            short clamped = (short)Math.Clamp(sum, short.MinValue, short.MaxValue);
            BitConverter.TryWriteBytes(mixed.AsSpan(i * 2, 2), clamped);
        }
        return mixed;
    }

    private static void ParseWaveFormat(IntPtr ptr, out int rate, out int ch, out int bits, out bool isFloat)
    {
        var wf = Marshal.PtrToStructure<WaveFormatEx>(ptr);
        rate = (int)wf.nSamplesPerSec;
        ch = wf.nChannels;
        bits = wf.wBitsPerSample;
        isFloat = wf.wFormatTag == WasapiConstants.WAVE_FORMAT_IEEE_FLOAT;
        if (wf.wFormatTag == WasapiConstants.WAVE_FORMAT_EXTENSIBLE && wf.cbSize >= 22)
        {
            var ext = Marshal.PtrToStructure<WaveFormatExtensible>(ptr);
            isFloat = ext.SubFormat == WasapiConstants.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
        }
    }

    private static unsafe byte[] ConvertToPcm48kStereo16(IntPtr pData, int numFrames, int srcRate, int srcCh, int srcBits, bool isFloat)
    {
        if (numFrames <= 0 || srcCh <= 0 || srcRate <= 0) return [];
        if (srcRate == SampleRate && srcCh == Channels && srcBits == BitsPerSample && !isFloat)
        {
            var direct = new byte[numFrames * Channels * 2];
            Marshal.Copy(pData, direct, 0, direct.Length);
            return direct;
        }

        int outFrames = srcRate == SampleRate
            ? numFrames
            : Math.Max(1, (int)((long)numFrames * SampleRate / srcRate));
        var output = new byte[outFrames * Channels * 2];
        byte* raw = (byte*)pData;
        int bytesPerSample = Math.Max(1, srcBits / 8);
        int srcBlockAlign = srcCh * bytesPerSample;

        short ReadSampleAsPcm16(int frameIdx, int chIdx)
        {
            byte* p = raw + frameIdx * srcBlockAlign + chIdx * bytesPerSample;
            if (isFloat && srcBits == 32)
            {
                float f = Math.Clamp(*(float*)p, -1f, 1f);
                return (short)(f * 32767f);
            }
            if (srcBits == 16)
                return *(short*)p;
            if (srcBits == 24)
            {
                int v = p[0] | (p[1] << 8) | ((sbyte)p[2] << 16);
                return (short)(v >> 8);
            }
            if (srcBits == 32)
            {
                int v = *(int*)p;
                return (short)(v >> 16);
            }
            return 0;
        }

        for (int i = 0; i < outFrames; i++)
        {
            int srcIdx = srcRate == SampleRate
                ? i
                : Math.Min(numFrames - 1, (int)((long)i * srcRate / SampleRate));
            short l = ReadSampleAsPcm16(srcIdx, 0);
            short r = srcCh >= 2 ? ReadSampleAsPcm16(srcIdx, 1) : l;
            int oIdx = i * 4;
            output[oIdx] = (byte)(l & 0xFF);
            output[oIdx + 1] = (byte)((l >> 8) & 0xFF);
            output[oIdx + 2] = (byte)(r & 0xFF);
            output[oIdx + 3] = (byte)((r >> 8) & 0xFF);
        }
        return output;
    }

    internal static IntPtr AllocFloatWaveFormat(int sampleRate, int channels)
    {
        int blockAlign = channels * 4;
        var wf = new WaveFormatEx
        {
            wFormatTag = WasapiConstants.WAVE_FORMAT_IEEE_FLOAT,
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRate,
            wBitsPerSample = 32,
            nBlockAlign = (ushort)blockAlign,
            nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
            cbSize = 0
        };
        IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
        Marshal.StructureToPtr(wf, ptr, false);
        return ptr;
    }

    private void RenderLoop(CancellationToken ct)
    {
        IntPtr avrt = WasapiNative.AvSetMmThreadCharacteristicsW("Pro Audio", out _);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioRenderClient? renderClient = null;
        AudioMftDecoder? localDecoder = null;
        IntPtr fmtPtr = IntPtr.Zero;

        try
        {
            localDecoder = new AudioMftDecoder(_log);
            enumerator = WasapiNative.CreateEnumerator();
            int hr = string.IsNullOrWhiteSpace(SpeakerDeviceId)
                ? enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eCommunications, out device)
                : enumerator.GetDevice(SpeakerDeviceId, out device);

            if (hr < 0 || device is null)
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);

            if (device is null)
            {
                _log("AUDIO", "No speaker render device available.");
                return;
            }

            var iidClient = WasapiConstants.IID_IAudioClient;
            if (device.Activate(ref iidClient, 1, IntPtr.Zero, out object clientObj) < 0) return;
            client = (IAudioClient)clientObj;

            fmtPtr = AllocPcmWaveFormat(SampleRate, Channels, BitsPerSample);
            uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            if (client.Initialize(AudioClientShareMode.Shared, flags, 1_000_000, 0, fmtPtr, IntPtr.Zero) < 0) return;
            if (client.GetBufferSize(out uint bufFrames) < 0) return;

            var iidRender = WasapiConstants.IID_IAudioRenderClient;
            if (client.GetService(ref iidRender, out object renderObj) < 0) return;
            renderClient = (IAudioRenderClient)renderObj;

            client.Start();
            _log("AUDIO", $"WASAPI Speaker playback started ({SampleRate}Hz/{Channels}ch)");

            int bytesPerFrame = Channels * (BitsPerSample / 8);
            var leftover = new byte[PcmFrameBytes * 4];
            int leftoverLen = 0;

            while (!ct.IsCancellationRequested)
            {
                while (_incomingAudioQueue.TryDequeue(out var item))
                {
                    byte[]? chunk = item.Codec == AudioCodecType.Pcm
                        ? item.Payload
                        : localDecoder.Decode(item.Codec, item.Payload);
                    if (chunk is null || chunk.Length == 0) continue;

                    long aDec = Interlocked.Increment(ref _decodedAudioCount);
                    if (aDec <= 3 || aDec % 150 == 0)
                        _log("ADEC", $"Decoded AUDIO #{aDec}: codec={item.Codec}, inLen={item.Payload.Length}, pcmBytes={chunk.Length}");

                    if (leftoverLen + chunk.Length > leftover.Length)
                        Array.Resize(ref leftover, leftoverLen + chunk.Length);
                    Buffer.BlockCopy(chunk, 0, leftover, leftoverLen, chunk.Length);
                    leftoverLen += chunk.Length;
                }

                if (client.GetCurrentPadding(out uint padding) < 0) break;
                uint availFrames = bufFrames - padding;

                if (leftoverLen > 0 && availFrames > 0)
                {
                    int availBytes = (int)(availFrames * bytesPerFrame);
                    int toWrite = Math.Min(leftoverLen, availBytes);
                    uint framesToWrite = (uint)(toWrite / bytesPerFrame);
                    int exactBytes = (int)(framesToWrite * bytesPerFrame);

                    if (framesToWrite > 0 && renderClient.GetBuffer(framesToWrite, out IntPtr pData) >= 0)
                    {
                        var outSlice = new byte[exactBytes];
                        Buffer.BlockCopy(leftover, 0, outSlice, 0, exactBytes);
                        Buffer.BlockCopy(leftover, exactBytes, leftover, 0, leftoverLen - exactBytes);
                        leftoverLen -= exactBytes;

                        float rms = ComputePcmRms(outSlice);
                        RemoteOutputLevel = RemoteOutputLevel * 0.6f + Math.Min(1.0f, rms * 4.0f) * 0.4f;
                        if (rms > 0.02f)
                        {
                            _remotePlaybackRms = rms;
                            Interlocked.Exchange(ref _remotePlaybackEnergyTicks, Environment.TickCount64);
                        }

                        if (SpeakerMuted)
                        {
                            Array.Clear(outSlice, 0, outSlice.Length);
                        }
                        else if (Math.Abs(SpeakerVolume - 1.0f) > 0.02f)
                        {
                            ScalePcmInPlace(outSlice, SpeakerVolume);
                        }

                        RemotePcmPlayed?.Invoke(outSlice);
                        Marshal.Copy(outSlice, 0, pData, exactBytes);
                        renderClient.ReleaseBuffer(framesToWrite, 0);
                    }
                }
                else
                {
                    RemoteOutputLevel *= 0.85f;
                }

                Thread.Sleep(5);
            }

            client.Stop();
        }
        catch (Exception ex)
        {
            _log("AUDIO", $"Render loop error: {ex.Message}");
        }
        finally
        {
            localDecoder?.Dispose();
            if (fmtPtr != IntPtr.Zero) Marshal.FreeHGlobal(fmtPtr);
            if (renderClient is not null) Marshal.ReleaseComObject(renderClient);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            if (avrt != IntPtr.Zero) WasapiNative.AvRevertMmThreadCharacteristics(avrt);
        }
    }

    private static float ComputePcmRms(byte[] pcm16)
    {
        int count = pcm16.Length / 2;
        if (count == 0) return 0f;
        double sumSq = 0;
        for (int i = 0; i < count; i++)
        {
            short s = BitConverter.ToInt16(pcm16, i * 2);
            double norm = s / 32768.0;
            sumSq += norm * norm;
        }
        return (float)Math.Sqrt(sumSq / count);
    }

    private static void ScalePcmInPlace(byte[] pcm16, float gain)
    {
        int count = pcm16.Length / 2;
        for (int i = 0; i < count; i++)
        {
            short s = BitConverter.ToInt16(pcm16, i * 2);
            int scaled = (int)(s * gain);
            short clamped = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
            BitConverter.TryWriteBytes(pcm16.AsSpan(i * 2, 2), clamped);
        }
    }

    internal static IntPtr AllocPcmWaveFormat(int sampleRate, int channels, int bitsPerSample)
    {
        int blockAlign = channels * (bitsPerSample / 8);
        var wf = new WaveFormatEx
        {
            wFormatTag = WasapiConstants.WAVE_FORMAT_PCM,
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRate,
            wBitsPerSample = (ushort)bitsPerSample,
            nBlockAlign = (ushort)blockAlign,
            nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
            cbSize = 0
        };
        IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
        Marshal.StructureToPtr(wf, ptr, false);
        return ptr;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

internal sealed class AudioMftEncoder : IDisposable
{
    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private IMFTransform? _mft;
    private AudioCodecType _codec = AudioCodecType.Pcm;
    private long _sampleTime;
    private uint _outMinSize = 4096;
    private bool _mftProvidesSamples;

    public AudioMftEncoder(Action<string, string> log) => _log = log;

    public AudioCodecType Initialize(AudioCodecType requested, int bitrateKbps)
        => MfNative.RunInMta(() =>
    {
        lock (_lock)
        {
            Cleanup();
            MfNative.EnsureMfStarted();

            if (requested == AudioCodecType.Pcm)
            {
                _codec = AudioCodecType.Pcm;
                return _codec;
            }

            // Try requested, then fallback chain (Opus -> AAC -> PCM)
            AudioCodecType[] chain = requested switch
            {
                AudioCodecType.Opus => [AudioCodecType.Opus, AudioCodecType.Aac, AudioCodecType.Pcm],
                AudioCodecType.Aac => [AudioCodecType.Aac, AudioCodecType.Opus, AudioCodecType.Pcm],
                _ => [AudioCodecType.Pcm]
            };

            foreach (var candidate in chain)
            {
                if (candidate == AudioCodecType.Pcm)
                {
                    _codec = AudioCodecType.Pcm;
                    _log("AENC", "Audio encoder fallback: Uncompressed PCM");
                    return _codec;
                }

                if (TryInitMft(candidate, bitrateKbps))
                {
                    _codec = candidate;
                    _log("AENC", $"Audio encoder ready: {_codec} ({bitrateKbps} kbps)");
                    return _codec;
                }
            }

            _codec = AudioCodecType.Pcm;
            return _codec;
        }
    });

    private bool TryInitMft(AudioCodecType codec, int bitrateKbps)
    {
        Guid sub = codec == AudioCodecType.Opus ? MfGuids.MFAudioFormat_Opus : MfGuids.MFAudioFormat_AAC;
        var mft = WindowsMediaProbe.ActivateBestMft(
            MfGuids.MFT_CATEGORY_AUDIO_ENCODER,
            MfGuids.MFMediaType_Audio,
            sub,
            isOutputMatch: true,
            preferHardware: false,
            out _,
            out _);

        if (mft is null) return false;

        try
        {
            if (MfNative.MFCreateMediaType(out var inType) < 0 || inType is null) return false;
            try
            {
                SetAudioPcmType(inType);
                if (mft.SetInputType(0, inType, 0) < 0) return false;
            }
            finally { Marshal.ReleaseComObject(inType); }

            bool outConfigured = false;
            for (uint i = 0; i < 32; i++)
            {
                if (mft.GetOutputAvailableType(0, i, out var avail) < 0 || avail is null) break;
                try
                {
                    var kSub = MfGuids.MF_MT_SUBTYPE;
                    var kRate = MfGuids.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    var kCh = MfGuids.MF_MT_AUDIO_NUM_CHANNELS;
                    if (avail.GetGUID(ref kSub, out Guid s) >= 0 && s == sub &&
                        avail.GetUINT32(ref kRate, out uint sr) >= 0 && sr == AudioEnginePipeline.SampleRate &&
                        avail.GetUINT32(ref kCh, out uint ch) >= 0 && ch == AudioEnginePipeline.Channels)
                    {
                        if (codec == AudioCodecType.Aac)
                        {
                            var kPayload = MfGuids.MF_MT_AAC_PAYLOAD_TYPE;
                            avail.SetUINT32(ref kPayload, 1 /* ADTS self-contained frames */);
                            uint requestedBps = (uint)(Math.Max(96, bitrateKbps) * 1000 / 8);
                            var kAvg = MfGuids.MF_MT_AUDIO_AVG_BYTES_PER_SECOND;
                            avail.SetUINT32(ref kAvg, requestedBps);
                            if (mft.SetOutputType(0, avail, 0) >= 0)
                            {
                                outConfigured = true;
                                break;
                            }
                            avail.SetUINT32(ref kAvg, 12000); // 96 kbps
                            if (mft.SetOutputType(0, avail, 0) >= 0)
                            {
                                outConfigured = true;
                                break;
                            }
                            avail.SetUINT32(ref kAvg, 16000); // 128 kbps
                            if (mft.SetOutputType(0, avail, 0) >= 0)
                            {
                                outConfigured = true;
                                break;
                            }
                        }
                        else
                        {
                            var kAvg = MfGuids.MF_MT_AUDIO_AVG_BYTES_PER_SECOND;
                            avail.SetUINT32(ref kAvg, (uint)(bitrateKbps * 1000 / 8));
                            if (mft.SetOutputType(0, avail, 0) >= 0)
                            {
                                outConfigured = true;
                                break;
                            }
                        }
                    }
                }
                finally { Marshal.ReleaseComObject(avail); }
            }

            if (!outConfigured) return false;

            mft.GetOutputStreamInfo(0, out var info);
            _mftProvidesSamples = (info.dwFlags & 0x100) != 0;
            _outMinSize = Math.Max(info.cbSize, 8192);
            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
            _mft = mft;
            return true;
        }
        catch
        {
            try { Marshal.ReleaseComObject(mft); } catch { }
            return false;
        }
    }

    public List<byte[]> Encode(byte[] pcmBytes)
        => MfNative.RunInMta(() =>
    {
        var list = new List<byte[]>();
        lock (_lock)
        {
            if (_codec == AudioCodecType.Pcm || _mft is null)
            {
                list.Add(pcmBytes);
                return list;
            }

            if (MfNative.MFCreateSample(out var sample) < 0 || sample is null) return list;
            try
            {
                if (MfNative.MFCreateMemoryBuffer((uint)pcmBytes.Length, out var buf) < 0 || buf is null) return list;
                try
                {
                    if (buf.Lock(out IntPtr ptr, out _, out _) >= 0)
                    {
                        try
                        {
                            Marshal.Copy(pcmBytes, 0, ptr, pcmBytes.Length);
                            buf.SetCurrentLength((uint)pcmBytes.Length);
                        }
                        finally { buf.Unlock(); }
                    }
                    sample.AddBuffer(buf);
                }
                finally { Marshal.ReleaseComObject(buf); }

                long dur = 200_000; // 20ms in 100ns units
                sample.SetSampleTime(_sampleTime);
                sample.SetSampleDuration(dur);
                _sampleTime += dur;

                if (_mft.ProcessInput(0, sample, 0) < 0) return list;
            }
            finally { Marshal.ReleaseComObject(sample); }

            while (true)
            {
                IMFSample? outSample = null;
                IMFMediaBuffer? outBuf = null;
                var bufOut = new MFT_OUTPUT_DATA_BUFFER();
                try
                {
                    if (!_mftProvidesSamples)
                    {
                        if (MfNative.MFCreateSample(out outSample) < 0 || outSample is null) break;
                        if (MfNative.MFCreateMemoryBuffer(_outMinSize, out outBuf) < 0 || outBuf is null) break;
                        outSample.AddBuffer(outBuf);
                        bufOut.pSample = Marshal.GetIUnknownForObject(outSample);
                    }

                    int hr = _mft.ProcessOutput(0, 1, ref bufOut, out _);
                    if (hr == MfConstants.MF_E_TRANSFORM_NEED_MORE_INPUT || hr < 0) break;

                    IMFSample? produced = outSample;
                    if (_mftProvidesSamples && bufOut.pSample != IntPtr.Zero)
                        produced = (IMFSample)Marshal.GetObjectForIUnknown(bufOut.pSample);

                    if (produced is not null && produced.ConvertToContiguousBuffer(out var cBuf) >= 0 && cBuf is not null)
                    {
                        try
                        {
                            if (cBuf.Lock(out IntPtr p, out _, out uint len) >= 0 && len > 0)
                            {
                                try
                                {
                                    var bytes = new byte[len];
                                    Marshal.Copy(p, bytes, 0, (int)len);
                                    list.Add(bytes);
                                }
                                finally { cBuf.Unlock(); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(cBuf); }
                    }
                }
                finally
                {
                    if (bufOut.pSample != IntPtr.Zero) Marshal.Release(bufOut.pSample);
                    if (bufOut.pEvents != IntPtr.Zero) Marshal.Release(bufOut.pEvents);
                    if (outBuf is not null) Marshal.ReleaseComObject(outBuf);
                    if (outSample is not null) Marshal.ReleaseComObject(outSample);
                }
            }
        }
        return list;
    });

    internal static void SetAudioPcmType(IMFMediaType type)
    {
        var kMaj = MfGuids.MF_MT_MAJOR_TYPE;
        var vMaj = MfGuids.MFMediaType_Audio;
        var kSub = MfGuids.MF_MT_SUBTYPE;
        var vSub = MfGuids.MFAudioFormat_PCM;
        var kCh = MfGuids.MF_MT_AUDIO_NUM_CHANNELS;
        var kSr = MfGuids.MF_MT_AUDIO_SAMPLES_PER_SECOND;
        var kBits = MfGuids.MF_MT_AUDIO_BITS_PER_SAMPLE;
        var kBlk = MfGuids.MF_MT_AUDIO_BLOCK_ALIGNMENT;
        var kAvg = MfGuids.MF_MT_AUDIO_AVG_BYTES_PER_SECOND;

        int blockAlign = AudioEnginePipeline.Channels * (AudioEnginePipeline.BitsPerSample / 8);
        type.SetGUID(ref kMaj, ref vMaj);
        type.SetGUID(ref kSub, ref vSub);
        type.SetUINT32(ref kCh, AudioEnginePipeline.Channels);
        type.SetUINT32(ref kSr, AudioEnginePipeline.SampleRate);
        type.SetUINT32(ref kBits, AudioEnginePipeline.BitsPerSample);
        type.SetUINT32(ref kBlk, (uint)blockAlign);
        type.SetUINT32(ref kAvg, (uint)(AudioEnginePipeline.SampleRate * blockAlign));
    }

    private void Cleanup()
    {
        if (_mft is not null)
        {
            try { Marshal.ReleaseComObject(_mft); } catch { }
            _mft = null;
        }
    }

    public void Dispose()
        => MfNative.RunInMta(() =>
    {
        lock (_lock) Cleanup();
    });
}

internal sealed class AudioMftDecoder : IDisposable
{
    private readonly Action<string, string> _log;
    private readonly object _lock = new();
    private IMFTransform? _mft;
    private AudioCodecType? _activeCodec;
    private uint _outMinSize = 16384;
    private bool _mftProvidesSamples;
    private bool _outputIsFloat;
    private long _pts;

    public AudioMftDecoder(Action<string, string> log) => _log = log;

    public byte[]? Decode(AudioCodecType codec, byte[] data)
        => MfNative.RunInMta(() =>
    {
        if (codec == AudioCodecType.Pcm) return data;

        lock (_lock)
        {
            if (_activeCodec != codec)
            {
                if (!InitDecoder(codec)) return null;
            }
            if (_mft is null) return null;

            if (MfNative.MFCreateSample(out var sample) < 0 || sample is null) return null;
            try
            {
                if (MfNative.MFCreateMemoryBuffer((uint)data.Length, out var buf) < 0 || buf is null) return null;
                try
                {
                    if (buf.Lock(out IntPtr ptr, out _, out _) >= 0)
                    {
                        try
                        {
                            Marshal.Copy(data, 0, ptr, data.Length);
                            buf.SetCurrentLength((uint)data.Length);
                        }
                        finally { buf.Unlock(); }
                    }
                    sample.AddBuffer(buf);
                }
                finally { Marshal.ReleaseComObject(buf); }

                sample.SetSampleTime(_pts);
                _pts += 200_000;
                int pHr = _mft.ProcessInput(0, sample, 0);
                if (pHr < 0)
                {
                    _log("ADEC", $"ProcessInput failed: 0x{pHr:X8}");
                    return null;
                }
            }
            finally { Marshal.ReleaseComObject(sample); }

            using var ms = new System.IO.MemoryStream();
            while (true)
            {
                IMFSample? outSample = null;
                IMFMediaBuffer? outBuf = null;
                var bufOut = new MFT_OUTPUT_DATA_BUFFER();
                try
                {
                    if (!_mftProvidesSamples)
                    {
                        if (MfNative.MFCreateSample(out outSample) < 0 || outSample is null) break;
                        if (MfNative.MFCreateMemoryBuffer(_outMinSize, out outBuf) < 0 || outBuf is null) break;
                        outSample.AddBuffer(outBuf);
                        bufOut.pSample = Marshal.GetIUnknownForObject(outSample);
                    }

                    int hr = _mft.ProcessOutput(0, 1, ref bufOut, out _);
                    if (hr == MfConstants.MF_E_TRANSFORM_STREAM_CHANGE)
                    {
                        NegotiatePcmOutput(_mft);
                        continue;
                    }
                    if (hr == MfConstants.MF_E_TRANSFORM_NEED_MORE_INPUT) break;
                    if (hr < 0)
                    {
                        _log("ADEC", $"ProcessOutput failed: 0x{hr:X8}");
                        break;
                    }

                    IMFSample? produced = outSample;
                    if (_mftProvidesSamples && bufOut.pSample != IntPtr.Zero)
                        produced = (IMFSample)Marshal.GetObjectForIUnknown(bufOut.pSample);

                    if (produced is not null && produced.ConvertToContiguousBuffer(out var cBuf) >= 0 && cBuf is not null)
                    {
                        try
                        {
                            if (cBuf.Lock(out IntPtr p, out _, out uint len) >= 0 && len > 0)
                            {
                                try
                                {
                                    var bytes = new byte[len];
                                    Marshal.Copy(p, bytes, 0, (int)len);
                                    if (_outputIsFloat)
                                        bytes = ConvertFloat32ToPcm16(bytes);
                                    ms.Write(bytes, 0, bytes.Length);
                                }
                                finally { cBuf.Unlock(); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(cBuf); }
                    }
                }
                finally
                {
                    if (bufOut.pSample != IntPtr.Zero) Marshal.Release(bufOut.pSample);
                    if (bufOut.pEvents != IntPtr.Zero) Marshal.Release(bufOut.pEvents);
                    if (outBuf is not null) Marshal.ReleaseComObject(outBuf);
                    if (outSample is not null) Marshal.ReleaseComObject(outSample);
                }
            }

            return ms.Length > 0 ? ms.ToArray() : null;
        }
    });

    private bool InitDecoder(AudioCodecType codec)
    {
        Cleanup();
        MfNative.EnsureMfStarted();

        Guid sub = codec == AudioCodecType.Opus ? MfGuids.MFAudioFormat_Opus : MfGuids.MFAudioFormat_AAC;
        var mft = WindowsMediaProbe.ActivateBestMft(
            MfGuids.MFT_CATEGORY_AUDIO_DECODER,
            MfGuids.MFMediaType_Audio,
            sub,
            isOutputMatch: false,
            preferHardware: false,
            out _,
            out _);
        if (mft is null)
        {
            _log("ADEC", $"No decoder MFT found for {codec}");
            return false;
        }

        try
        {
            if (MfNative.MFCreateMediaType(out var inType) < 0 || inType is null) return false;
            try
            {
                var kMaj = MfGuids.MF_MT_MAJOR_TYPE;
                var vMaj = MfGuids.MFMediaType_Audio;
                var kSub = MfGuids.MF_MT_SUBTYPE;
                var kCh = MfGuids.MF_MT_AUDIO_NUM_CHANNELS;
                var kSr = MfGuids.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                inType.SetGUID(ref kMaj, ref vMaj);
                inType.SetGUID(ref kSub, ref sub);
                inType.SetUINT32(ref kCh, AudioEnginePipeline.Channels);
                inType.SetUINT32(ref kSr, AudioEnginePipeline.SampleRate);
                if (codec == AudioCodecType.Aac)
                {
                    var kPayload = MfGuids.MF_MT_AAC_PAYLOAD_TYPE;
                    inType.SetUINT32(ref kPayload, 1 /* ADTS */);
                    // Microsoft AAC Audio Decoder MFT requires 14-byte HEAACWAVEINFO user data
                    // (wPayloadType=1, wAudioProfileLevelIndication=0xFE, AudioSpecificConfig=0x11 0x90 for 48kHz stereo AAC-LC)
                    var kUserData = MfGuids.MF_MT_USER_DATA;
                    byte[] userData = [0x01, 0x00, 0xFE, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x11, 0x90];
                    inType.SetBlob(ref kUserData, userData, (uint)userData.Length);
                }
                int inHr = mft.SetInputType(0, inType, 0);
                if (inHr < 0 && codec == AudioCodecType.Aac)
                {
                    var kUserData = MfGuids.MF_MT_USER_DATA;
                    inType.DeleteItem(ref kUserData);
                    inHr = mft.SetInputType(0, inType, 0);
                }
                if (inHr < 0)
                {
                    _log("ADEC", $"SetInputType({codec}) failed: 0x{inHr:X8}");
                    return false;
                }
            }
            finally { Marshal.ReleaseComObject(inType); }

            if (!NegotiatePcmOutput(mft))
            {
                _log("ADEC", $"NegotiatePcmOutput({codec}) failed");
                return false;
            }

            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            mft.ProcessMessage(MfConstants.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
            _mft = mft;
            _activeCodec = codec;
            _log("ADEC", $"Audio decoder ready: {codec} (floatOut={_outputIsFloat})");
            return true;
        }
        catch (Exception ex)
        {
            _log("ADEC", $"InitDecoder({codec}) exception: {ex.Message}");
            try { Marshal.ReleaseComObject(mft); } catch { }
            return false;
        }
    }

    private bool NegotiatePcmOutput(IMFTransform mft)
    {
        if (MfNative.MFCreateMediaType(out var outType) >= 0 && outType is not null)
        {
            try
            {
                AudioMftEncoder.SetAudioPcmType(outType);
                if (mft.SetOutputType(0, outType, 0) >= 0)
                {
                    _outputIsFloat = false;
                    mft.GetOutputStreamInfo(0, out var info);
                    _mftProvidesSamples = (info.dwFlags & 0x100) != 0;
                    _outMinSize = Math.Max(info.cbSize, 16384);
                    return true;
                }
            }
            finally { Marshal.ReleaseComObject(outType); }
        }

        // Fallback: enumerate decoder output available types (16-bit PCM or 32-bit IEEE Float)
        for (uint i = 0; i < 32; i++)
        {
            if (mft.GetOutputAvailableType(0, i, out var avail) < 0 || avail is null) break;
            try
            {
                var kSub = MfGuids.MF_MT_SUBTYPE;
                var kCh = MfGuids.MF_MT_AUDIO_NUM_CHANNELS;
                var kSr = MfGuids.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                if (avail.GetGUID(ref kSub, out Guid sub) >= 0 &&
                    (sub == MfGuids.MFAudioFormat_PCM || sub == MfGuids.MFAudioFormat_Float) &&
                    avail.GetUINT32(ref kCh, out uint ch) >= 0 && ch == AudioEnginePipeline.Channels &&
                    avail.GetUINT32(ref kSr, out uint sr) >= 0 && sr == AudioEnginePipeline.SampleRate)
                {
                    if (mft.SetOutputType(0, avail, 0) >= 0)
                    {
                        _outputIsFloat = sub == MfGuids.MFAudioFormat_Float;
                        mft.GetOutputStreamInfo(0, out var info);
                        _mftProvidesSamples = (info.dwFlags & 0x100) != 0;
                        _outMinSize = Math.Max(info.cbSize, 32768);
                        return true;
                    }
                }
            }
            finally { Marshal.ReleaseComObject(avail); }
        }
        return false;
    }

    private static byte[] ConvertFloat32ToPcm16(byte[] floatBytes)
    {
        int samples = floatBytes.Length / 4;
        var pcm = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            float f = Math.Clamp(BitConverter.ToSingle(floatBytes, i * 4), -1f, 1f);
            short s = (short)(f * 32767f);
            pcm[i * 2] = (byte)(s & 0xFF);
            pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return pcm;
    }

    private void Cleanup()
    {
        if (_mft is not null)
        {
            try { Marshal.ReleaseComObject(_mft); } catch { }
            _mft = null;
        }
        _activeCodec = null;
        _outputIsFloat = false;
    }

    public void Dispose()
        => MfNative.RunInMta(() =>
    {
        lock (_lock) Cleanup();
    });
}
