using System.Runtime.InteropServices;

namespace AiLocalShare.App.Services;

/// <summary>
/// Ultra-lightweight zero-asset procedural neon arcade synthesizer (WinMM waveOut 44.1kHz 16-bit PCM).
/// Supports 20 simultaneous polyphonic voices with pentatonic combo/chain pitch escalation,
/// sub-bass drops, crystal chimes, laser sweeps, and graceful silent fallback if no audio device exists.
/// </summary>
public sealed class GameSynthAudio : IDisposable
{
    public static GameSynthAudio Instance { get; } = new();

    private enum WaveKind : byte { Sine, Triangle, Square, Noise }

    private struct Voice
    {
        public bool Active;
        public WaveKind Wave;
        public double FreqStart, FreqEnd;
        public double Phase;
        public double Elapsed, Duration, Delay;
        public double Gain;
        public double Attack;
    }

    private const int SampleRate = 44100;
    private const int Channels = 1;
    private const int BufferSamples = 1024; // ~23ms low-latency slice
    private const int BufferCount = 3;
    private const int MaxVoices = 24;

    // C-major pentatonic frequencies spanning 2+ octaves for exhilarating combo/chain pitch climb!
    private static readonly double[] Pentatonic =
    [
        523.25, 587.33, 659.25, 783.99, 880.00,
        1046.50, 1174.66, 1318.51, 1567.98, 1760.00,
        2093.00, 2349.32
    ];

    private readonly object _voiceLock = new();
    private readonly Voice[] _voices = new Voice[MaxVoices];
    private readonly Random _noiseRng = new(1337);
    private nint _hWaveOut;
    private Thread? _mixThread;
    private volatile bool _running;
    private volatile bool _enabled = true;
    private volatile float _masterVolume = 0.42f;
    private bool _disposed;

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public float MasterVolume
    {
        get => _masterVolume;
        set => _masterVolume = Math.Clamp(value, 0f, 1f);
    }

    private GameSynthAudio() { }

    private void EnsureStarted()
    {
        if (_running || _disposed || !_enabled) return;
        lock (_voiceLock)
        {
            if (_running || _disposed) return;
            try
            {
                var fmt = new WaveFormatEx
                {
                    wFormatTag = 1, // PCM
                    nChannels = Channels,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = 16,
                    nBlockAlign = Channels * 2,
                    nAvgBytesPerSec = SampleRate * Channels * 2,
                    cbSize = 0
                };
                int mm = waveOutOpen(out _hWaveOut, -1, ref fmt, 0, 0, 0);
                if (mm != 0 || _hWaveOut == 0)
                {
                    _hWaveOut = 0;
                    return;
                }
                _running = true;
                _mixThread = new Thread(MixLoop)
                {
                    IsBackground = true,
                    Name = "GameSynthAudioMixer",
                    Priority = ThreadPriority.AboveNormal
                };
                _mixThread.Start();
            }
            catch
            {
                _hWaveOut = 0;
            }
        }
    }

    private void SpawnVoice(WaveKind wave, double freqStart, double freqEnd, double durationSec, double gain, double delaySec = 0, double attackSec = 0.005)
    {
        if (!_enabled || _disposed) return;
        EnsureStarted();
        if (!_running) return;
        lock (_voiceLock)
        {
            int slot = -1;
            double oldest = -1;
            for (int i = 0; i < MaxVoices; i++)
            {
                if (!_voices[i].Active) { slot = i; break; }
                double progress = _voices[i].Elapsed / Math.Max(0.01, _voices[i].Duration);
                if (progress > oldest) { oldest = progress; slot = i; }
            }
            if (slot < 0) return;
            _voices[slot] = new Voice
            {
                Active = true,
                Wave = wave,
                FreqStart = freqStart,
                FreqEnd = freqEnd,
                Phase = 0,
                Elapsed = 0,
                Duration = Math.Max(0.02, durationSec),
                Delay = Math.Max(0, delaySec),
                Gain = Math.Clamp(gain, 0.02, 0.9),
                Attack = Math.Max(0.002, attackSec)
            };
        }
    }

    // ==================== Arcade Sound Presets ====================

    public void PlayLock(bool hardDrop = false)
    {
        if (hardDrop)
        {
            SpawnVoice(WaveKind.Triangle, 195, 58, 0.095, 0.42, attackSec: 0.002);
            SpawnVoice(WaveKind.Noise, 0, 0, 0.045, 0.14, attackSec: 0.002);
        }
        else
        {
            SpawnVoice(WaveKind.Triangle, 165, 92, 0.055, 0.24, attackSec: 0.002);
        }
    }

    public void PlayStoneTap()
    {
        SpawnVoice(WaveKind.Sine, 620, 310, 0.065, 0.28, attackSec: 0.002);
        SpawnVoice(WaveKind.Triangle, 1180, 740, 0.045, 0.16, attackSec: 0.002);
    }

    public void PlayDominoFlip(int flipCount, bool isCorner)
    {
        PlayStoneTap();
        int n = Math.Clamp(flipCount, 1, 7);
        for (int i = 0; i < n; i++)
        {
            double f = Pentatonic[Math.Clamp(i, 0, Pentatonic.Length - 1)];
            SpawnVoice(WaveKind.Triangle, f, f * 1.03, 0.11, 0.18, delaySec: 0.042 + i * 0.038, attackSec: 0.003);
        }
        if (isCorner || flipCount >= 6)
        {
            SpawnVoice(WaveKind.Sine, 155, 52, 0.26, 0.36, delaySec: 0.03, attackSec: 0.004);
            SpawnVoice(WaveKind.Sine, 1567.98, 2093.0, 0.28, 0.20, delaySec: 0.05);
        }
    }

    public void PlayCardFlip(bool isHighRank)
    {
        SpawnVoice(WaveKind.Triangle, 420, 780, 0.085, 0.26, attackSec: 0.003);
        if (isHighRank)
        {
            SpawnVoice(WaveKind.Sine, 1046.50, 1567.98, 0.22, 0.24, delaySec: 0.04);
            SpawnVoice(WaveKind.Sine, 1318.51, 2093.0, 0.26, 0.18, delaySec: 0.08);
        }
    }

    public void PlayCannonShot()
    {
        SpawnVoice(WaveKind.Square, 980, 210, 0.16, 0.24, attackSec: 0.002);
        SpawnVoice(WaveKind.Sine, 170, 44, 0.30, 0.44, delaySec: 0.06, attackSec: 0.003);
        SpawnVoice(WaveKind.Noise, 0, 0, 0.14, 0.22, delaySec: 0.06, attackSec: 0.002);
    }

    public void PlayGiantSlayer()
    {
        SpawnVoice(WaveKind.Sine, 145, 38, 0.38, 0.48, attackSec: 0.004);
        double[] chord = [523.25, 659.25, 783.99, 1046.50, 1567.98];
        for (int i = 0; i < chord.Length; i++)
            SpawnVoice(WaveKind.Triangle, chord[i], chord[i] * 1.01, 0.34, 0.22, delaySec: 0.04 + i * 0.045);
    }

    public void PlayClear(int stepIndex, int tier = 1)
    {
        int idx = Math.Clamp(stepIndex, 0, Pentatonic.Length - 1);
        double f = Pentatonic[idx];
        SpawnVoice(WaveKind.Triangle, f, f * 1.015, 0.22 + tier * 0.04, 0.34);
        SpawnVoice(WaveKind.Sine, f * 1.5, f * 1.51, 0.26 + tier * 0.05, 0.22, delaySec: 0.022);
        if (tier >= 2)
            SpawnVoice(WaveKind.Sine, f * 2.0, f * 2.02, 0.30, 0.18, delaySec: 0.045);
        if (tier >= 3)
        {
            // Punchy sub-bass drop + electric sparkle!
            SpawnVoice(WaveKind.Sine, 130, 44, 0.32, 0.46, attackSec: 0.004);
            SpawnVoice(WaveKind.Square, f * 0.5, f, 0.18, 0.12, delaySec: 0.03);
        }
    }

    public void PlayMerge(int maxTile)
    {
        int pow = maxTile > 1 ? Math.Clamp((int)Math.Round(Math.Log2(maxTile)) - 2, 0, Pentatonic.Length - 1) : 0;
        int tier = maxTile >= 512 ? 3 : maxTile >= 128 ? 2 : 1;
        PlayClear(pow, tier);
    }

    public void PlayEat(int tier = 1)
    {
        double f = tier >= 3 ? 880 : tier == 2 ? 740 : 620;
        SpawnVoice(WaveKind.Sine, f, f * 1.38, 0.11, 0.28);
        if (tier >= 2)
            SpawnVoice(WaveKind.Triangle, f * 1.5, f * 2.0, 0.15, 0.22, delaySec: 0.04);
    }

    public void PlayAttack()
    {
        SpawnVoice(WaveKind.Square, 360, 1180, 0.15, 0.16);
        SpawnVoice(WaveKind.Sine, 540, 1480, 0.18, 0.22, delaySec: 0.02);
    }

    public void PlaySpecial()
    {
        SpawnVoice(WaveKind.Triangle, 440, 1760, 0.26, 0.28);
        SpawnVoice(WaveKind.Sine, 659.25, 1318.5, 0.32, 0.24, delaySec: 0.04);
        SpawnVoice(WaveKind.Sine, 140, 52, 0.28, 0.36);
    }

    public void PlayVictory()
    {
        double[] chord = [523.25, 659.25, 783.99, 1046.50];
        for (int i = 0; i < chord.Length; i++)
        {
            SpawnVoice(WaveKind.Triangle, chord[i], chord[i] * 1.005, 0.36 + i * 0.06, 0.26, delaySec: i * 0.085);
            SpawnVoice(WaveKind.Sine, chord[i] * 2.0, chord[i] * 2.01, 0.32, 0.14, delaySec: i * 0.085 + 0.02);
        }
    }

    public void PlayKo()
    {
        SpawnVoice(WaveKind.Square, 280, 62, 0.38, 0.24);
        SpawnVoice(WaveKind.Noise, 0, 0, 0.22, 0.22, attackSec: 0.003);
        SpawnVoice(WaveKind.Sine, 160, 40, 0.45, 0.38, delaySec: 0.04);
    }

    public void PlayPinballPaddle(bool boosted = false)
    {
        double f = boosted ? 520 : 340;
        SpawnVoice(WaveKind.Triangle, f, f * 1.45, 0.075, 0.26, attackSec: 0.002);
        SpawnVoice(WaveKind.Sine, f * 1.5, f * 1.85, 0.055, 0.16, attackSec: 0.002);
    }

    public void PlayPinballBumper(int combo = 1)
    {
        int idx = Math.Clamp(combo - 1, 0, Pentatonic.Length - 1);
        double f = Pentatonic[idx];
        SpawnVoice(WaveKind.Sine, f * 1.5, f * 2.0, 0.11, 0.30, attackSec: 0.002);
        SpawnVoice(WaveKind.Triangle, f, f * 1.02, 0.14, 0.22, delaySec: 0.015);
    }

    public void PlayPinballSmash()
    {
        SpawnVoice(WaveKind.Sine, 150, 38, 0.34, 0.52, attackSec: 0.002);
        SpawnVoice(WaveKind.Square, 420, 1280, 0.18, 0.20, attackSec: 0.002);
        SpawnVoice(WaveKind.Noise, 0, 0, 0.16, 0.28, attackSec: 0.002);
        SpawnVoice(WaveKind.Triangle, 880, 1760, 0.22, 0.24, delaySec: 0.03);
    }

    public void PlayPinballLaser()
    {
        SpawnVoice(WaveKind.Square, 1480, 380, 0.08, 0.14, attackSec: 0.002);
    }

    public void PlayPinballShield()
    {
        SpawnVoice(WaveKind.Sine, 440, 880, 0.16, 0.28);
        SpawnVoice(WaveKind.Triangle, 660, 1320, 0.18, 0.22, delaySec: 0.025);
    }

    public void PlayPinballChaosSurge(int ballCount)
    {
        int notes = ballCount >= 12 ? 5 : 3;
        for (int i = 0; i < notes; i++)
        {
            double f = Pentatonic[Math.Min(Pentatonic.Length - 1, i * 2 + 2)];
            SpawnVoice(WaveKind.Triangle, f, f * 1.15, 0.22, 0.24, delaySec: i * 0.04);
        }
        SpawnVoice(WaveKind.Sine, 180, 62, 0.28, 0.34);
    }

    private void MixLoop()
    {
        var buffers = new short[BufferCount][];
        var pins = new GCHandle[BufferCount];
        var headers = new WaveHdr[BufferCount];
        var hdrPins = new GCHandle[BufferCount];

        try
        {
            for (int b = 0; b < BufferCount; b++)
            {
                buffers[b] = new short[BufferSamples];
                pins[b] = GCHandle.Alloc(buffers[b], GCHandleType.Pinned);
                headers[b] = new WaveHdr
                {
                    lpData = pins[b].AddrOfPinnedObject(),
                    dwBufferLength = BufferSamples * 2
                };
                hdrPins[b] = GCHandle.Alloc(headers[b], GCHandleType.Pinned);
                waveOutPrepareHeader(_hWaveOut, hdrPins[b].AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
                if (!FillAndWrite(buffers[b], hdrPins[b].AddrOfPinnedObject(), out _))
                {
                    _running = false;
                    break;
                }
            }

            int idleBuffers = 0;
            while (_running)
            {
                bool anyWritten = false;
                for (int b = 0; b < BufferCount; b++)
                {
                    var hdr = Marshal.PtrToStructure<WaveHdr>(hdrPins[b].AddrOfPinnedObject());
                    if ((hdr.dwFlags & WHDR_DONE) != 0)
                    {
                        if (!FillAndWrite(buffers[b], hdrPins[b].AddrOfPinnedObject(), out bool hadAudio))
                        {
                            _running = false;
                            break;
                        }
                        anyWritten = true;
                        idleBuffers = hadAudio ? 0 : idleBuffers + 1;
                    }
                }
                // Auto-suspend WinMM audio thread after ~2.5s of complete silence or mute (0% idle CPU & releases audio handle!)
                if (idleBuffers >= 110 || !_enabled)
                {
                    lock (_voiceLock)
                    {
                        bool anyPending = false;
                        if (_enabled)
                            for (int v = 0; v < MaxVoices; v++) if (_voices[v].Active) { anyPending = true; break; }
                        if (!anyPending)
                        {
                            _running = false;
                            break;
                        }
                        idleBuffers = 0;
                    }
                }
                if (!anyWritten) Thread.Sleep(8);
            }
        }
        catch { }
        finally
        {
            try
            {
                if (_hWaveOut != 0)
                {
                    waveOutReset(_hWaveOut);
                    for (int b = 0; b < BufferCount; b++)
                    {
                        if (hdrPins[b].IsAllocated)
                            waveOutUnprepareHeader(_hWaveOut, hdrPins[b].AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
                    }
                    waveOutClose(_hWaveOut);
                    _hWaveOut = 0;
                }
            }
            catch { }
            for (int b = 0; b < BufferCount; b++)
            {
                if (hdrPins[b].IsAllocated) hdrPins[b].Free();
                if (pins[b].IsAllocated) pins[b].Free();
            }
        }
    }

    private bool FillAndWrite(short[] pcm, nint hdrPtr, out bool hadAudio)
    {
        const double invSr = 1.0 / SampleRate;
        float vol = _enabled ? _masterVolume : 0f;
        hadAudio = false;

        lock (_voiceLock)
        {
            if (vol > 0.001f)
            {
                for (int v = 0; v < MaxVoices; v++)
                    if (_voices[v].Active) { hadAudio = true; break; }
            }

            if (!hadAudio)
            {
                Array.Clear(pcm);
            }
            else
            {
                for (int s = 0; s < BufferSamples; s++)
                {
                    double sum = 0;
                    for (int v = 0; v < MaxVoices; v++)
                    {
                        if (!_voices[v].Active) continue;
                        ref var vc = ref _voices[v];
                        if (vc.Delay > 0)
                        {
                            vc.Delay -= invSr;
                            continue;
                        }
                        vc.Elapsed += invSr;
                        if (vc.Elapsed >= vc.Duration)
                        {
                            vc.Active = false;
                            continue;
                        }
                        double t = vc.Elapsed / vc.Duration;
                        double env = vc.Elapsed < vc.Attack
                            ? vc.Elapsed / vc.Attack
                            : Math.Pow(1.0 - t, 1.8);
                        double freq = vc.FreqStart + (vc.FreqEnd - vc.FreqStart) * t;
                        vc.Phase += freq * invSr;
                        if (vc.Phase >= 1.0) vc.Phase -= Math.Floor(vc.Phase);

                        double sample = vc.Wave switch
                        {
                            WaveKind.Sine => Math.Sin(vc.Phase * Math.PI * 2.0),
                            WaveKind.Triangle => 1.0 - 4.0 * Math.Abs(vc.Phase - 0.5),
                            WaveKind.Square => vc.Phase < 0.5 ? 0.7 : -0.7,
                            _ => _noiseRng.NextDouble() * 2.0 - 1.0
                        };
                        sum += sample * env * vc.Gain;
                    }
                    double outVal = Math.Tanh(sum * vol) * 32000.0;
                    pcm[s] = (short)Math.Clamp(outVal, -32767, 32767);
                }
            }
        }

        return waveOutWrite(_hWaveOut, hdrPtr, Marshal.SizeOf<WaveHdr>()) == 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _mixThread?.Join(300); } catch { }
    }

    private const uint WHDR_DONE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public nint lpNext;
        public nint reserved;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out nint hWaveOut, int uDeviceID, ref WaveFormatEx lpFormat, nint dwCallback, nint dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint hWaveOut, nint lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint hWaveOut, nint lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(nint hWaveOut, nint lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutReset(nint hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutClose(nint hWaveOut);
}
