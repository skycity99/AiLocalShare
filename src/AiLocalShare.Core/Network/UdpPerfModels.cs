namespace AiLocalShare.Core.Network;

public readonly record struct UdpStreamPerfSnapshot(
    double WindowSeconds,
    double TxKBps,
    double RxKBps,
    double TxPps,
    double RxPps,
    long DeltaPacketsSent,
    long DeltaPacketsReceived,
    long DeltaBytesSent,
    long DeltaBytesReceived,
    int MinRttMs,
    int AvgRttMs,
    int MaxRttMs,
    int RttVarMs,
    int RtoMs,
    int Cwnd,
    int MaxCwnd,
    int InFlight,
    long DeltaRetransmits,
    long DeltaFastRetransmits,
    long DeltaRtoRetransmits,
    double RetransmitPercent,
    long DeltaOutOfOrder,
    long DeltaDuplicate,
    long DeltaPaceWaitMs,
    long DeltaWinWaitMs,
    bool HasTraffic);

public readonly record struct DiscoveryPerfSnapshot(
    long DeltaJsonRx,
    long DeltaJsonBad,
    long DeltaRbRx,
    long DeltaRbEchoFiltered,
    long DeltaRbOtherDstFiltered,
    long DeltaRbBadCrc,
    bool HasTraffic);

public readonly record struct MediaCallPerfSnapshot(
    string CallId,
    string Protocol,
    double WindowSeconds,
    double TxKBps,
    double RxKBps,
    double TxPps,
    double RxPps,
    long DeltaVideoOk,
    long DeltaVideoLost,
    long DeltaAudioOk,
    long DeltaAudioLost,
    double LossPercent,
    double JitterMs,
    long DeltaReassemblyDrops,
    long DeltaDecryptFailures,
    bool HasTraffic);

/// <summary>
/// Lock-free interval counter helper for UDP transport hot paths.
/// Hot paths perform only Interlocked increments/adds with zero allocations and zero logging.
/// </summary>
internal sealed class UdpStreamPerfCounters
{
    private long _txPackets;
    private long _rxPackets;
    private long _txBytes;
    private long _rxBytes;
    private long _fastRetx;
    private long _rtoRetx;
    private long _ooo;
    private long _dup;
    private long _paceWaitTicks;
    private long _winWaitTicks;
    private int _intervalMinRttMs = int.MaxValue;
    private int _intervalMaxRttMs = -1;

    private long _lastSnapshotTicks = Environment.TickCount64;
    private long _lastTxPackets;
    private long _lastRxPackets;
    private long _lastTxBytes;
    private long _lastRxBytes;
    private long _lastFastRetx;
    private long _lastRtoRetx;
    private long _lastOoo;
    private long _lastDup;
    private long _lastPaceWaitTicks;
    private long _lastWinWaitTicks;

    public long TotalTxPackets => Interlocked.Read(ref _txPackets);
    public long TotalRetransmits => Interlocked.Read(ref _fastRetx) + Interlocked.Read(ref _rtoRetx);

    public void RecordTxPacket(int bytes)
    {
        Interlocked.Increment(ref _txPackets);
        Interlocked.Add(ref _txBytes, bytes);
    }

    public void RecordRxPacket(int bytes)
    {
        Interlocked.Increment(ref _rxPackets);
        Interlocked.Add(ref _rxBytes, bytes);
    }

    public void RecordFastRetransmit(int bytes)
    {
        Interlocked.Increment(ref _fastRetx);
        Interlocked.Increment(ref _txPackets);
        Interlocked.Add(ref _txBytes, bytes);
    }

    public void RecordRtoRetransmit(int bytes)
    {
        Interlocked.Increment(ref _rtoRetx);
        Interlocked.Increment(ref _txPackets);
        Interlocked.Add(ref _txBytes, bytes);
    }

    public void RecordOutOfOrder() => Interlocked.Increment(ref _ooo);
    public void RecordDuplicate() => Interlocked.Increment(ref _dup);
    public void RecordPaceWaitMs(long ms) { if (ms > 0) Interlocked.Add(ref _paceWaitTicks, ms); }
    public void RecordWinWaitMs(long ms) { if (ms > 0) Interlocked.Add(ref _winWaitTicks, ms); }

    public void RecordRttSample(double sampleMs)
    {
        int rtt = (int)Math.Round(sampleMs);
        if (rtt < 0) return;

        int curMin;
        while (rtt < (curMin = Volatile.Read(ref _intervalMinRttMs)))
        {
            if (Interlocked.CompareExchange(ref _intervalMinRttMs, rtt, curMin) == curMin)
                break;
        }

        int curMax;
        while (rtt > (curMax = Volatile.Read(ref _intervalMaxRttMs)))
        {
            if (Interlocked.CompareExchange(ref _intervalMaxRttMs, rtt, curMax) == curMax)
                break;
        }
    }

    public UdpStreamPerfSnapshot TakeIntervalSnapshot(
        int avgRttMs,
        int rttVarMs,
        int rtoMs,
        int cwnd,
        int maxCwnd,
        int inFlight)
    {
        long now = Environment.TickCount64;
        long prevTicks = Interlocked.Exchange(ref _lastSnapshotTicks, now);
        double winSec = Math.Max((now - prevTicks) / 1000.0, 0.001);

        long txPkt = Interlocked.Read(ref _txPackets);
        long rxPkt = Interlocked.Read(ref _rxPackets);
        long txBytes = Interlocked.Read(ref _txBytes);
        long rxBytes = Interlocked.Read(ref _rxBytes);
        long fastRetx = Interlocked.Read(ref _fastRetx);
        long rtoRetx = Interlocked.Read(ref _rtoRetx);
        long ooo = Interlocked.Read(ref _ooo);
        long dup = Interlocked.Read(ref _dup);
        long paceMs = Interlocked.Read(ref _paceWaitTicks);
        long winMs = Interlocked.Read(ref _winWaitTicks);

        long dTxPkt = Math.Max(0, txPkt - Interlocked.Exchange(ref _lastTxPackets, txPkt));
        long dRxPkt = Math.Max(0, rxPkt - Interlocked.Exchange(ref _lastRxPackets, rxPkt));
        long dTxBytes = Math.Max(0, txBytes - Interlocked.Exchange(ref _lastTxBytes, txBytes));
        long dRxBytes = Math.Max(0, rxBytes - Interlocked.Exchange(ref _lastRxBytes, rxBytes));
        long dFast = Math.Max(0, fastRetx - Interlocked.Exchange(ref _lastFastRetx, fastRetx));
        long dRto = Math.Max(0, rtoRetx - Interlocked.Exchange(ref _lastRtoRetx, rtoRetx));
        long dOoo = Math.Max(0, ooo - Interlocked.Exchange(ref _lastOoo, ooo));
        long dDup = Math.Max(0, dup - Interlocked.Exchange(ref _lastDup, dup));
        long dPace = Math.Max(0, paceMs - Interlocked.Exchange(ref _lastPaceWaitTicks, paceMs));
        long dWin = Math.Max(0, winMs - Interlocked.Exchange(ref _lastWinWaitTicks, winMs));

        int rawMin = Interlocked.Exchange(ref _intervalMinRttMs, int.MaxValue);
        int rawMax = Interlocked.Exchange(ref _intervalMaxRttMs, -1);
        int minRtt = rawMin == int.MaxValue ? avgRttMs : rawMin;
        int maxRtt = rawMax < 0 ? avgRttMs : rawMax;

        long dRetx = dFast + dRto;
        double retxPct = dTxPkt > 0 ? Math.Round(dRetx * 100.0 / dTxPkt, 2) : 0.0;
        bool hasTraffic = dTxBytes > 0 || dRxBytes > 0 || dTxPkt > 0 || dRxPkt > 0 || dRetx > 0 || dOoo > 0 || dDup > 0;

        return new UdpStreamPerfSnapshot(
            WindowSeconds: winSec,
            TxKBps: Math.Round(dTxBytes / 1024.0 / winSec, 1),
            RxKBps: Math.Round(dRxBytes / 1024.0 / winSec, 1),
            TxPps: Math.Round(dTxPkt / winSec, 1),
            RxPps: Math.Round(dRxPkt / winSec, 1),
            DeltaPacketsSent: dTxPkt,
            DeltaPacketsReceived: dRxPkt,
            DeltaBytesSent: dTxBytes,
            DeltaBytesReceived: dRxBytes,
            MinRttMs: minRtt,
            AvgRttMs: avgRttMs,
            MaxRttMs: maxRtt,
            RttVarMs: rttVarMs,
            RtoMs: rtoMs,
            Cwnd: cwnd,
            MaxCwnd: maxCwnd,
            InFlight: inFlight,
            DeltaRetransmits: dRetx,
            DeltaFastRetransmits: dFast,
            DeltaRtoRetransmits: dRto,
            RetransmitPercent: retxPct,
            DeltaOutOfOrder: dOoo,
            DeltaDuplicate: dDup,
            DeltaPaceWaitMs: dPace,
            DeltaWinWaitMs: dWin,
            HasTraffic: hasTraffic);
    }
}
