using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using AiLocalShare.Core.Crypto;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Network;

public readonly record struct BroadcastRudpTuning(
    int MinCwnd,
    int InitialCwnd,
    int MaxCwnd,
    int MinRtoMs,
    int MaxRtoMs,
    int RtoMarginMs)
{
    public static BroadcastRudpTuning Default => new(
        MinCwnd: 4,
        InitialCwnd: 8,
        MaxCwnd: 24,
        MinRtoMs: 450,
        MaxRtoMs: 3000,
        RtoMarginMs: 150);

    public BroadcastRudpTuning Clamped()
    {
        int minC = Math.Clamp(MinCwnd, 1, 32);
        int maxC = Math.Clamp(MaxCwnd, minC, 64);
        int initC = Math.Clamp(InitialCwnd, minC, maxC);
        int minR = Math.Clamp(MinRtoMs, 150, 2000);
        int maxR = Math.Clamp(MaxRtoMs, Math.Max(minR, 500), 10000);
        int margin = Math.Clamp(RtoMarginMs, 50, 1000);
        return new BroadcastRudpTuning(minC, initC, maxC, minR, maxR, margin);
    }

    public static BroadcastRudpTuning FromSettings(AppSettings s) =>
        new BroadcastRudpTuning(
            s.BroadcastMinCwnd,
            s.BroadcastInitialCwnd,
            s.BroadcastMaxCwnd,
            s.BroadcastMinRtoMs,
            s.BroadcastMaxRtoMs,
            s.BroadcastRtoMarginMs).Clamped();
}

public enum BroadcastRudpPacketType : byte
{
    Probe = 1,
    ProbeAck = 2,
    Syn = 3,
    SynAck = 4,
    Data = 5,
    Ack = 6,
    Fin = 7
}

/// <summary>
/// Reliable, rate-paced transport over UDP Multicast / Limited Broadcast (reusing DiscoveryPort 45678
/// via 'R','B' magic demux) for corporate Wi-Fi environments where cross-subnet Unicast is blocked.
/// Always picks a single working route (preferring Multicast 239.255.45.78 over 255.255.255.255).
/// </summary>
public sealed class BroadcastUdpTransport : IDisposable
{
    public const int HeaderSize = 42;
    public const int MaxPayloadBytes = 1100; // 42 + 1100 = 1142 <= 1500 MTU (no IP fragmentation)
    public const byte RouteMulticast = 0;
    public const byte RouteLimitedBroadcast = 1;

    private readonly string _localDeviceId;
    private readonly ulong _localTag;
    private readonly int _port;
    private readonly Func<byte[], IPEndPoint, Task> _sendRawAsync;
    private readonly Func<int> _getRateLimitKBps;
    private readonly Func<BroadcastRudpTuning> _getTuning;
    private readonly Action<string, string> _log;
    private readonly IPEndPoint _multicastEndPoint;
    private readonly IPEndPoint _limitedBroadcastEndPoint;

    private readonly ConcurrentDictionary<ulong, BroadcastUdpStream> _streams = new();
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<byte>> _pendingProbes = new();
    private long _echoFilteredCount;
    private long _otherDstFilteredCount;
    private long _badCrcCount;
    private long _lastEchoFiltered;
    private long _lastOtherDstFiltered;
    private long _lastBadCrc;
    private bool _isStarted;
    private bool _disposed;

    public (long DeltaEcho, long DeltaOtherDst, long DeltaBadCrc) TakeNoiseSnapshot()
    {
        long e = Interlocked.Read(ref _echoFilteredCount);
        long o = Interlocked.Read(ref _otherDstFilteredCount);
        long b = Interlocked.Read(ref _badCrcCount);
        return (
            Math.Max(0, e - Interlocked.Exchange(ref _lastEchoFiltered, e)),
            Math.Max(0, o - Interlocked.Exchange(ref _lastOtherDstFiltered, o)),
            Math.Max(0, b - Interlocked.Exchange(ref _lastBadCrc, b)));
    }

    public int Port => _port;
    public ulong LocalTag => _localTag;
    public bool IsRunning => _isStarted && !_disposed;

    public event Action<IPEndPoint, BroadcastUdpStream>? IncomingSession;

    public BroadcastUdpTransport(
        string localDeviceId,
        int port,
        Func<byte[], IPEndPoint, Task> sendRawAsync,
        Func<int> getRateLimitKBps,
        Action<string, string> log,
        IPAddress? multicastGroup = null,
        IPAddress? broadcastAddress = null,
        Func<BroadcastRudpTuning>? getTuning = null)
    {
        _localDeviceId = localDeviceId;
        _localTag = ComputeDeviceTag(localDeviceId);
        _port = port;
        _sendRawAsync = sendRawAsync;
        _getRateLimitKBps = getRateLimitKBps;
        _getTuning = getTuning ?? (() => BroadcastRudpTuning.Default);
        _log = log;
        _multicastEndPoint = new IPEndPoint(multicastGroup ?? UdpDiscoveryService.MulticastGroup, port);
        _limitedBroadcastEndPoint = new IPEndPoint(broadcastAddress ?? IPAddress.Broadcast, port);
    }

    public BroadcastRudpTuning GetTuning() => _getTuning().Clamped();

    public static ulong ComputeDeviceTag(string deviceId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(deviceId ?? string.Empty));
        return BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(0, 8));
    }

    public static string RouteName(byte routeFlag) =>
        routeFlag == RouteMulticast ? "MULTICAST" : "LIMITED_BCAST";

    public IPEndPoint GetRouteEndPoint(byte routeFlag) =>
        routeFlag == RouteMulticast ? _multicastEndPoint : _limitedBroadcastEndPoint;

    public void Start()
    {
        _isStarted = true;
        _log("NET", $"Broadcast RUDP ready on port {_port} (Multicast={_multicastEndPoint}, LimitedBcast={_limitedBroadcastEndPoint}, RateLimit={GetClampedRateLimitKBps()} KB/s)");
    }

    public void Stop()
    {
        _isStarted = false;
        foreach (var kv in _pendingProbes)
            kv.Value.TrySetCanceled();
        _pendingProbes.Clear();

        foreach (var kv in _streams)
            kv.Value.Dispose();
        _streams.Clear();
    }

    public int GetClampedRateLimitKBps() => Math.Clamp(_getRateLimitKBps(), 16, 512);

    public async Task<BroadcastUdpStream> ConnectAsync(string remoteDeviceId, CancellationToken ct)
    {
        if (!IsRunning)
            throw new InvalidOperationException("Broadcast UDP transport is not running.");

        ulong remoteTag = ComputeDeviceTag(remoteDeviceId);
        if (remoteTag == _localTag)
            throw new InvalidOperationException("Cannot connect broadcast transport to self.");

        byte selectedRoute = await ProbeBestRouteAsync(remoteTag, ct).ConfigureAwait(false);
        _log("BRUDP", $"Selected single route {RouteName(selectedRoute)} ({GetRouteEndPoint(selectedRoute)}) for peer {remoteDeviceId[..Math.Min(8, remoteDeviceId.Length)]}");

        if (_streams.TryRemove(remoteTag, out var existing))
            existing.CloseWithoutRemoteFin();

        var stream = new BroadcastUdpStream(this, remoteTag, selectedRoute, _log);
        _streams[remoteTag] = stream;

        try
        {
            await stream.ConnectHandshakeAsync(ct).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            UnregisterStream(remoteTag, stream);
            stream.Dispose();
            throw;
        }
    }

    public bool HasLiveInboundStream(string remoteDeviceId)
    {
        ulong remoteTag = ComputeDeviceTag(remoteDeviceId);
        return _streams.TryGetValue(remoteTag, out var existing) && !existing.IsClosed && existing.HasRemoteEpoch;
    }

    private async Task<byte> ProbeBestRouteAsync(ulong remoteTag, CancellationToken ct)
    {
        // Prefer Multicast first (IGMP-snooping friendly on enterprise Wi-Fi), then fall back to Limited Broadcast
        if (await TryProbeRouteAsync(remoteTag, RouteMulticast, attempts: 2, waitMs: 380, ct).ConfigureAwait(false))
            return RouteMulticast;

        _log("BRUDP", $"Multicast probe got no ack; trying LIMITED_BCAST ({_limitedBroadcastEndPoint}).");
        if (await TryProbeRouteAsync(remoteTag, RouteLimitedBroadcast, attempts: 2, waitMs: 480, ct).ConfigureAwait(false))
            return RouteLimitedBroadcast;

        _log("NET", $"Broadcast RUDP probe FAILED on both MULTICAST and LIMITED_BCAST for tag {remoteTag:X16}");
        throw new TimeoutException("Broadcast/Multicast probe timed out (neither MULTICAST nor LIMITED_BCAST replied).");
    }

    private async Task<bool> TryProbeRouteAsync(ulong remoteTag, byte routeFlag, int attempts, int waitMs, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingProbes[remoteTag] = tcs;
        try
        {
            var ep = GetRouteEndPoint(routeFlag);
            for (int i = 0; i < attempts && !ct.IsCancellationRequested; i++)
            {
                var pkt = BuildPacket(BroadcastRudpPacketType.Probe, routeFlag, _localTag, remoteTag, 0, 0, 0, 0, ReadOnlySpan<byte>.Empty);
                await SendRawAsync(ep, pkt).ConfigureAwait(false);

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(waitMs);
                try
                {
                    byte ackRoute = await tcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
                    if (ackRoute == routeFlag)
                        return true;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Retry next attempt
                }
            }
            return false;
        }
        finally
        {
            _pendingProbes.TryRemove(remoteTag, out _);
        }
    }

    public void ProcessIncomingDatagram(byte[] buffer, IPEndPoint remoteEndPoint)
    {
        if (!_isStarted || _disposed)
            return;

        if (!TryParsePacket(buffer, out var type, out byte routeFlag, out ulong srcTag, out ulong dstTag,
                out uint epoch, out uint seq, out uint ack, out uint sackMask, out var payload))
        {
            Interlocked.Increment(ref _badCrcCount);
            return;
        }

        // O(1) self-echo suppression & target filtering on shared broadcast domain
        if (srcTag == _localTag)
        {
            Interlocked.Increment(ref _echoFilteredCount);
            return;
        }
        if (dstTag != _localTag)
        {
            Interlocked.Increment(ref _otherDstFilteredCount);
            return;
        }

        if (routeFlag is not (RouteMulticast or RouteLimitedBroadcast))
            routeFlag = RouteLimitedBroadcast;

        if (type == BroadcastRudpPacketType.Probe)
        {
            // Echo ProbeAck ONLY over the exact same route so initiator verifies bidirectional support
            var ackPkt = BuildPacket(BroadcastRudpPacketType.ProbeAck, routeFlag, _localTag, srcTag, 0, 0, 0, 0, ReadOnlySpan<byte>.Empty);
            _ = SendRawAsync(GetRouteEndPoint(routeFlag), ackPkt);
            return;
        }

        if (type == BroadcastRudpPacketType.ProbeAck)
        {
            if (_pendingProbes.TryGetValue(srcTag, out var waiter))
                waiter.TrySetResult(routeFlag);
            return;
        }

        if (!_streams.TryGetValue(srcTag, out var stream) || stream.IsClosed)
        {
            if (type is BroadcastRudpPacketType.Syn or BroadcastRudpPacketType.SynAck)
            {
                stream = new BroadcastUdpStream(this, srcTag, routeFlag, _log);
                _streams[srcTag] = stream;
                stream.ProcessPacket(type, routeFlag, epoch, seq, ack, sackMask, payload);
                IncomingSession?.Invoke(remoteEndPoint, stream);
            }
            return;
        }

        if (type == BroadcastRudpPacketType.Syn && stream.HasRemoteEpoch && !stream.MatchesIncomingSynEpoch(epoch))
        {
            _log("BRUDP", $"Peer tag {srcTag:X16} started new epoch {epoch}; replacing stale broadcast stream.");
            _streams.TryRemove(srcTag, out _);
            stream.CloseWithoutRemoteFin();
            stream = new BroadcastUdpStream(this, srcTag, routeFlag, _log);
            _streams[srcTag] = stream;
            stream.ProcessPacket(type, routeFlag, epoch, seq, ack, sackMask, payload);
            IncomingSession?.Invoke(remoteEndPoint, stream);
            return;
        }

        stream.ProcessPacket(type, routeFlag, epoch, seq, ack, sackMask, payload);
    }

    internal Task SendRawAsync(IPEndPoint targetEndPoint, byte[] datagram) =>
        _sendRawAsync(datagram, targetEndPoint);

    internal void UnregisterStream(ulong remoteTag, BroadcastUdpStream stream)
    {
        if (_streams.TryGetValue(remoteTag, out var current) && ReferenceEquals(current, stream))
            _streams.TryRemove(remoteTag, out _);
    }

    public static byte[] BuildPacket(
        BroadcastRudpPacketType type,
        byte routeFlag,
        ulong srcTag,
        ulong dstTag,
        uint epoch,
        uint seqNo,
        uint ackNo,
        uint sackMask,
        ReadOnlySpan<byte> payload)
    {
        var buf = new byte[HeaderSize + payload.Length];
        buf[0] = (byte)'R';
        buf[1] = (byte)'B';
        buf[2] = (byte)type;
        buf[3] = routeFlag;
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(4, 8), srcTag);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(12, 8), dstTag);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(20, 4), epoch);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(24, 4), seqNo);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(28, 4), ackNo);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(32, 4), sackMask);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(36, 2), (ushort)payload.Length);
        payload.CopyTo(buf.AsSpan(HeaderSize));

        uint crc = Crc32Helper.Compute(buf.AsSpan(0, 38), payload);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(38, 4), crc);
        return buf;
    }

    public static bool TryParsePacket(
        byte[] buffer,
        out BroadcastRudpPacketType type,
        out byte routeFlag,
        out ulong srcTag,
        out ulong dstTag,
        out uint epoch,
        out uint seqNo,
        out uint ackNo,
        out uint sackMask,
        out byte[] payload)
    {
        type = default;
        routeFlag = 0;
        srcTag = dstTag = 0;
        epoch = seqNo = ackNo = sackMask = 0;
        payload = [];

        if (buffer.Length < HeaderSize)
            return false;
        if (buffer[0] != (byte)'R' || buffer[1] != (byte)'B')
            return false;

        type = (BroadcastRudpPacketType)buffer[2];
        routeFlag = buffer[3];
        srcTag = BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(4, 8));
        dstTag = BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(12, 8));
        epoch = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(20, 4));
        seqNo = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(24, 4));
        ackNo = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(28, 4));
        sackMask = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(32, 4));
        ushort len = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(36, 2));
        uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(38, 4));

        if (len > MaxPayloadBytes || buffer.Length != HeaderSize + len)
            return false;

        var payloadSpan = buffer.AsSpan(HeaderSize, len);
        if (Crc32Helper.Compute(buffer.AsSpan(0, 38), payloadSpan) != expectedCrc)
            return false;

        payload = len == 0 ? [] : payloadSpan.ToArray();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

public sealed class BroadcastUdpStream : Stream
{
    private const int MaxReceiveBuffer = 64;
    private const int MaxRetries = 20;

    private sealed class InFlightPacket
    {
        public required uint SeqNo { get; init; }
        public required byte[] Datagram { get; init; }
        public required DateTime FirstSentUtc { get; init; }
        public DateTime LastSentUtc { get; set; }
        public int RetryCount { get; set; }
        public int GapHits { get; set; }
    }

    private readonly BroadcastUdpTransport _transport;
    private readonly ulong _remoteTag;
    private readonly Action<string, string> _log;
    private readonly uint _localEpoch = (uint)Random.Shared.Next(1, int.MaxValue);

    private readonly ConcurrentDictionary<uint, InFlightPacket> _txInFlight = new();
    private readonly SemaphoreSlim _windowWaitSignal = new(0);
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private readonly object _rxLock = new();
    private readonly object _ccLock = new();
    private readonly object _paceLock = new();
    private readonly Dictionary<uint, byte[]> _rxOutOfOrder = new();
    private readonly Channel<byte[]> _rxChannel = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<bool> _handshakeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _maintenanceTask;

    private byte _activeRoute;
    private uint _remoteEpoch;
    private bool _hasRemoteEpoch;
    private uint _nextTxSeq;
    private uint _rxNextExpected;
    private byte[]? _currentReadChunk;
    private int _currentReadOffset;

    // Conservative RTT/RTO + AIMD + pacing for enterprise Wi-Fi broadcast/multicast
    private readonly UdpStreamPerfCounters _perf = new();
    private double _srttMs = 200;
    private double _rttVarMs = 80;
    private bool _hasRttSample;
    private int _cwnd;
    private int _cleanAckAcc;
    private DateTime _lastCongestionShrinkUtc = DateTime.MinValue;
    private DateTime _lastAckSentUtc = DateTime.MinValue;
    private DateTime _nextTxAllowedUtc = DateTime.MinValue;
    private int _unackedRxCount;
    private DateTime _lastInboundUtc = DateTime.UtcNow;
    private DateTime _lastOutboundUtc = DateTime.UtcNow;

    public bool IsConnected { get; private set; }
    public bool IsClosed { get; private set; }
    public byte ActiveRoute => _activeRoute;
    public string RouteLabel => BroadcastUdpTransport.RouteName(_activeRoute);
    public int RttMs => (int)Math.Round(_srttMs);
    public int CurrentRtoMs
    {
        get
        {
            var t = _transport.GetTuning();
            // Guarantee a safety floor over SRTT so low-variance Wi-Fi DTIM round trips do not trigger spurious RTOs
            double rto = Math.Max(_srttMs + Math.Max(4.0 * _rttVarMs, t.RtoMarginMs), _srttMs * 1.6);
            return Math.Clamp((int)Math.Round(rto), t.MinRtoMs, t.MaxRtoMs);
        }
    }
    public int Cwnd
    {
        get
        {
            var t = _transport.GetTuning();
            return Math.Clamp(Volatile.Read(ref _cwnd), t.MinCwnd, t.MaxCwnd);
        }
    }
    public long PacketsSent => _perf.TotalTxPackets;
    public long PacketsRetransmitted => _perf.TotalRetransmits;

    public UdpStreamPerfSnapshot GetPerfSnapshotAndResetInterval()
    {
        var t = _transport.GetTuning();
        return _perf.TakeIntervalSnapshot(
            RttMs,
            (int)Math.Round(_rttVarMs),
            CurrentRtoMs,
            Cwnd,
            t.MaxCwnd,
            _txInFlight.Count);
    }

    public BroadcastUdpStream(BroadcastUdpTransport transport, ulong remoteTag, byte initialRoute, Action<string, string> log)
    {
        _transport = transport;
        _remoteTag = remoteTag;
        _activeRoute = initialRoute;
        _cwnd = transport.GetTuning().InitialCwnd;
        _log = log;
        _maintenanceTask = Task.Run(() => MaintenanceLoopAsync(_cts.Token));
    }

    internal bool HasRemoteEpoch => _hasRemoteEpoch;
    internal bool MatchesIncomingSynEpoch(uint epoch) => !_hasRemoteEpoch || _remoteEpoch == epoch;

    private IPEndPoint TargetEndPoint => _transport.GetRouteEndPoint(_activeRoute);

    internal async Task ConnectHandshakeAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(4);

        while (DateTime.UtcNow < deadline && !linked.IsCancellationRequested && !IsConnected)
        {
            var syn = BroadcastUdpTransport.BuildPacket(
                BroadcastRudpPacketType.Syn, _activeRoute, _transport.LocalTag, _remoteTag, _localEpoch, 0, 0, 0, ReadOnlySpan<byte>.Empty);
            await _transport.SendRawAsync(TargetEndPoint, syn).ConfigureAwait(false);
            _lastOutboundUtc = DateTime.UtcNow;

            var delayTask = Task.Delay(300, linked.Token);
            var completed = await Task.WhenAny(_handshakeTcs.Task, delayTask).ConfigureAwait(false);
            if (completed == _handshakeTcs.Task)
                break;
        }

        if (!IsConnected)
        {
            _log("NET", $"Broadcast RUDP ({RouteLabel}) -> tag {_remoteTag:X16}: FAILED (handshake timeout)");
            throw new TimeoutException($"Broadcast RUDP handshake timed out ({RouteLabel}).");
        }

        _log("NET", $"Broadcast RUDP ({RouteLabel}) -> tag {_remoteTag:X16}: OK (RTT={RttMs}ms, RateLimit={_transport.GetClampedRateLimitKBps()}KB/s)");
    }

    internal void ProcessPacket(BroadcastRudpPacketType type, byte routeFlag, uint epoch, uint seq, uint ack, uint sackMask, byte[] payload)
    {
        if (IsClosed) return;
        _lastInboundUtc = DateTime.UtcNow;
        _activeRoute = routeFlag;
        _perf.RecordRxPacket(BroadcastUdpTransport.HeaderSize + payload.Length);

        switch (type)
        {
            case BroadcastRudpPacketType.Syn:
                if (!_hasRemoteEpoch || _remoteEpoch != epoch)
                {
                    _remoteEpoch = epoch;
                    _hasRemoteEpoch = true;
                }
                IsConnected = true;
                _handshakeTcs.TrySetResult(true);
                _ = SendControlAsync(BroadcastRudpPacketType.SynAck);
                break;

            case BroadcastRudpPacketType.SynAck:
                if (_hasRemoteEpoch && epoch != _remoteEpoch)
                    return;
                if (!_hasRemoteEpoch)
                {
                    _remoteEpoch = epoch;
                    _hasRemoteEpoch = true;
                }
                IsConnected = true;
                _handshakeTcs.TrySetResult(true);
                break;

            case BroadcastRudpPacketType.Ack:
                if (_hasRemoteEpoch && epoch != _remoteEpoch)
                    return;
                HandleAck(ack, sackMask);
                break;

            case BroadcastRudpPacketType.Data:
                if (_hasRemoteEpoch && epoch != _remoteEpoch)
                    return;
                if (!_hasRemoteEpoch)
                {
                    _remoteEpoch = epoch;
                    _hasRemoteEpoch = true;
                    IsConnected = true;
                    _handshakeTcs.TrySetResult(true);
                }
                HandleAck(ack, sackMask);
                HandleIncomingData(seq, payload);
                break;

            case BroadcastRudpPacketType.Fin:
                if (_hasRemoteEpoch && epoch != _remoteEpoch)
                    return;
                CloseStream(graceful: true);
                break;
        }
    }

    private void HandleAck(uint ackNo, uint sackMask)
    {
        var now = DateTime.UtcNow;
        var toRemove = new List<uint>();
        bool anyRemoved = false;

        foreach (var kv in _txInFlight)
        {
            uint seq = kv.Key;
            if (seq < ackNo)
            {
                toRemove.Add(seq);
                continue;
            }

            uint diff = seq - ackNo;
            if (diff is >= 1 and <= 32 && (sackMask & (1u << (int)(diff - 1))) != 0)
                toRemove.Add(seq);
        }

        int cleanSamples = 0;
        foreach (uint seq in toRemove)
        {
            if (_txInFlight.TryRemove(seq, out var pkt))
            {
                anyRemoved = true;
                if (pkt.RetryCount == 0)
                {
                    cleanSamples++;
                    double rtt = Math.Clamp((now - pkt.FirstSentUtc).TotalMilliseconds, 5.0, 2500.0);
                    UpdateRttSample(rtt);
                }
            }
        }

        // Fast retransmit (conservative threshold & cooldown for Wi-Fi broadcast)
        if (sackMask != 0 && _txInFlight.TryGetValue(ackNo, out var missingPkt))
        {
            missingPkt.GapHits++;
            if (missingPkt.GapHits >= 3 && (now - missingPkt.LastSentUtc).TotalMilliseconds >= 60)
            {
                missingPkt.GapHits = 0;
                missingPkt.RetryCount++;
                missingPkt.LastSentUtc = now;
                _perf.RecordFastRetransmit(missingPkt.Datagram.Length);
                ShrinkCwndOnLoss(now);
                _ = SendPacedAsync(missingPkt.Datagram, _cts.Token);
            }
        }

        if (cleanSamples > 0)
            GrowCwndOnCleanAck(cleanSamples);

        if (anyRemoved)
            _windowWaitSignal.Release();
    }

    private void UpdateRttSample(double sampleMs)
    {
        _perf.RecordRttSample(sampleMs);
        lock (_ccLock)
        {
            if (!_hasRttSample)
            {
                _srttMs = sampleMs;
                _rttVarMs = sampleMs / 2.0;
                _hasRttSample = true;
            }
            else
            {
                _rttVarMs = 0.75 * _rttVarMs + 0.25 * Math.Abs(_srttMs - sampleMs);
                _srttMs = 0.875 * _srttMs + 0.125 * sampleMs;
            }
        }
    }

    private void GrowCwndOnCleanAck(int ackedCount)
    {
        var t = _transport.GetTuning();
        lock (_ccLock)
        {
            _cleanAckAcc += ackedCount;
            if (_cwnd < t.MinCwnd)
                _cwnd = t.MinCwnd;
            if (_cleanAckAcc >= Math.Max(_cwnd * 2, 2))
            {
                _cleanAckAcc = 0;
                if (_cwnd < t.MaxCwnd)
                    _cwnd++;
            }
        }
    }

    private void ShrinkCwndOnLoss(DateTime now)
    {
        var t = _transport.GetTuning();
        lock (_ccLock)
        {
            if ((now - _lastCongestionShrinkUtc).TotalMilliseconds < Math.Max(_srttMs, 150))
                return;
            _lastCongestionShrinkUtc = now;
            _cwnd = Math.Clamp(_cwnd / 2, t.MinCwnd, t.MaxCwnd);
            _cleanAckAcc = 0;
        }
    }

    private void HandleIncomingData(uint seq, byte[] payload)
    {
        bool needImmediateAck = false;
        uint ackToSend;
        uint sackToSend;

        lock (_rxLock)
        {
            if (seq < _rxNextExpected)
            {
                _perf.RecordDuplicate();
                needImmediateAck = true;
            }
            else if (seq < _rxNextExpected + MaxReceiveBuffer)
            {
                if (seq == _rxNextExpected)
                {
                    _rxChannel.Writer.TryWrite(payload);
                    _rxNextExpected++;
                    _unackedRxCount++;

                    while (_rxOutOfOrder.Remove(_rxNextExpected, out var buffered))
                    {
                        _rxChannel.Writer.TryWrite(buffered);
                        _rxNextExpected++;
                        _unackedRxCount++;
                    }
                }
                else
                {
                    if (_rxOutOfOrder.TryAdd(seq, payload))
                        _perf.RecordOutOfOrder();
                    else
                        _perf.RecordDuplicate();
                    needImmediateAck = true;
                }
            }

            ackToSend = _rxNextExpected;
            sackToSend = ComputeSackMaskLocked();
            if (needImmediateAck || _unackedRxCount >= 2)
            {
                needImmediateAck = true;
                _unackedRxCount = 0;
            }
        }

        if (needImmediateAck)
        {
            var now = DateTime.UtcNow;
            _lastAckSentUtc = now;
            _lastOutboundUtc = now;
            var ackPkt = BroadcastUdpTransport.BuildPacket(
                BroadcastRudpPacketType.Ack, _activeRoute, _transport.LocalTag, _remoteTag, _localEpoch, 0, ackToSend, sackToSend, ReadOnlySpan<byte>.Empty);
            _ = _transport.SendRawAsync(TargetEndPoint, ackPkt);
        }
    }

    private uint ComputeSackMaskLocked()
    {
        uint mask = 0;
        for (int i = 0; i < 32; i++)
        {
            if (_rxOutOfOrder.ContainsKey(_rxNextExpected + 1 + (uint)i))
                mask |= 1u << i;
        }
        return mask;
    }

    private Task SendControlAsync(BroadcastRudpPacketType type)
    {
        uint ack;
        uint sack;
        lock (_rxLock)
        {
            ack = _rxNextExpected;
            sack = ComputeSackMaskLocked();
        }
        _lastOutboundUtc = DateTime.UtcNow;
        var pkt = BroadcastUdpTransport.BuildPacket(
            type, _activeRoute, _transport.LocalTag, _remoteTag, _localEpoch, 0, ack, sack, ReadOnlySpan<byte>.Empty);
        return _transport.SendRawAsync(TargetEndPoint, pkt);
    }

    private async Task SendPacedAsync(byte[] datagram, CancellationToken ct)
    {
        TimeSpan wait = TimeSpan.Zero;
        double bytesPerSec = _transport.GetClampedRateLimitKBps() * 1024.0;
        double spacingMs = datagram.Length * 1000.0 / bytesPerSec;

        lock (_paceLock)
        {
            var now = DateTime.UtcNow;
            if (_nextTxAllowedUtc > now)
            {
                wait = _nextTxAllowedUtc - now;
                _nextTxAllowedUtc = _nextTxAllowedUtc.AddMilliseconds(spacingMs);
            }
            else
            {
                _nextTxAllowedUtc = now.AddMilliseconds(spacingMs);
            }
        }

        if (wait > TimeSpan.Zero)
        {
            long start = Environment.TickCount64;
            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            _perf.RecordPaceWaitMs(Environment.TickCount64 - start);
        }

        if (!IsClosed)
            await _transport.SendRawAsync(TargetEndPoint, datagram).ConfigureAwait(false);
    }

    private async Task MaintenanceLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !IsClosed)
        {
            try
            {
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            var now = DateTime.UtcNow;

            // Delayed/coalesced ACK flush (30ms) to minimize reverse broadcast traffic
            bool flushAck = false;
            uint delayedAck = 0;
            uint delayedSack = 0;
            lock (_rxLock)
            {
                if (_unackedRxCount > 0 && (now - _lastAckSentUtc).TotalMilliseconds >= 30)
                {
                    flushAck = true;
                    _unackedRxCount = 0;
                    delayedAck = _rxNextExpected;
                    delayedSack = ComputeSackMaskLocked();
                }
            }
            if (flushAck)
            {
                _lastAckSentUtc = now;
                _lastOutboundUtc = now;
                var ackPkt = BroadcastUdpTransport.BuildPacket(
                    BroadcastRudpPacketType.Ack, _activeRoute, _transport.LocalTag, _remoteTag, _localEpoch, 0, delayedAck, delayedSack, ReadOnlySpan<byte>.Empty);
                await _transport.SendRawAsync(TargetEndPoint, ackPkt).ConfigureAwait(false);
            }

            // Generous dead-link timeout (20s) for Wi-Fi DTIM spikes
            if (IsConnected && (now - _lastInboundUtc).TotalSeconds >= 20)
            {
                _log("BRUDP", $"Keep-alive timeout (no packet for 20s) on {RouteLabel} to tag {_remoteTag:X16}");
                CloseStream(graceful: false);
                return;
            }

            int baseRto = CurrentRtoMs;
            int maxRto = _transport.GetTuning().MaxRtoMs;
            foreach (var kv in _txInFlight)
            {
                var pkt = kv.Value;
                int rtoMs = (int)Math.Min(baseRto * Math.Pow(1.5, Math.Min(pkt.RetryCount, 4)), maxRto);
                if ((now - pkt.LastSentUtc).TotalMilliseconds >= rtoMs)
                {
                    if (pkt.RetryCount >= MaxRetries)
                    {
                        _log("BRUDP", $"Link timeout ({RouteLabel}) to tag {_remoteTag:X16} at seq {pkt.SeqNo}");
                        CloseStream(graceful: false);
                        return;
                    }

                    pkt.RetryCount++;
                    pkt.LastSentUtc = now;
                    _perf.RecordRtoRetransmit(pkt.Datagram.Length);
                    ShrinkCwndOnLoss(now);
                    await SendPacedAsync(pkt.Datagram, ct).ConfigureAwait(false);
                }
            }

            // Light keepalive every 4.5s
            if (IsConnected && (now - _lastOutboundUtc).TotalSeconds >= 4.5)
            {
                await SendControlAsync(BroadcastRudpPacketType.Ack).ConfigureAwait(false);
            }
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (IsClosed)
            throw new IOException("Broadcast UDP stream is closed.");

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                if (IsClosed)
                    throw new IOException("Broadcast UDP stream closed during write.");

                while (_txInFlight.Count >= Cwnd && !IsClosed)
                {
                    long waitStart = Environment.TickCount64;
                    await _windowWaitSignal.WaitAsync(50, cancellationToken).ConfigureAwait(false);
                    _perf.RecordWinWaitMs(Environment.TickCount64 - waitStart);
                }

                if (IsClosed)
                    throw new IOException("Broadcast UDP stream closed during write.");

                int chunkLen = Math.Min(BroadcastUdpTransport.MaxPayloadBytes, buffer.Length - offset);
                uint seq = _nextTxSeq++;
                uint ack;
                uint sack;
                lock (_rxLock)
                {
                    ack = _rxNextExpected;
                    sack = ComputeSackMaskLocked();
                }

                var datagram = BroadcastUdpTransport.BuildPacket(
                    BroadcastRudpPacketType.Data,
                    _activeRoute,
                    _transport.LocalTag,
                    _remoteTag,
                    _localEpoch,
                    seq,
                    ack,
                    sack,
                    buffer.Span.Slice(offset, chunkLen));

                var now = DateTime.UtcNow;
                _txInFlight[seq] = new InFlightPacket
                {
                    SeqNo = seq,
                    Datagram = datagram,
                    FirstSentUtc = now,
                    LastSentUtc = now
                };

                _perf.RecordTxPacket(datagram.Length);
                _lastOutboundUtc = now;
                await SendPacedAsync(datagram, cancellationToken).ConfigureAwait(false);
                offset += chunkLen;
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (_currentReadChunk is not null && _currentReadOffset < _currentReadChunk.Length)
            {
                int avail = _currentReadChunk.Length - _currentReadOffset;
                int toCopy = Math.Min(avail, buffer.Length);
                _currentReadChunk.AsMemory(_currentReadOffset, toCopy).CopyTo(buffer);
                _currentReadOffset += toCopy;
                if (_currentReadOffset >= _currentReadChunk.Length)
                {
                    _currentReadChunk = null;
                    _currentReadOffset = 0;
                }
                return toCopy;
            }

            if (await _rxChannel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_rxChannel.Reader.TryRead(out var next))
                {
                    _currentReadChunk = next;
                    _currentReadOffset = 0;
                }
            }
            else
            {
                return 0;
            }
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    internal void CloseWithoutRemoteFin()
    {
        if (IsClosed) return;
        CloseStream(graceful: false);
        try { _cts.Dispose(); } catch { }
        try { _windowWaitSignal.Dispose(); } catch { }
        try { _writeLock.Dispose(); } catch { }
    }

    private void CloseStream(bool graceful)
    {
        if (IsClosed) return;
        IsClosed = true;
        IsConnected = false;

        if (graceful)
            _rxChannel.Writer.TryComplete();
        else
            _rxChannel.Writer.TryComplete(new IOException("Broadcast UDP connection lost."));

        _handshakeTcs.TrySetResult(false);
        _windowWaitSignal.Release(16);
        _cts.Cancel();
        _transport.UnregisterStream(_remoteTag, this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsClosed)
        {
            try
            {
                var fin = BroadcastUdpTransport.BuildPacket(
                    BroadcastRudpPacketType.Fin, _activeRoute, _transport.LocalTag, _remoteTag, _localEpoch, 0, 0, 0, ReadOnlySpan<byte>.Empty);
                _ = _transport.SendRawAsync(TargetEndPoint, fin);
                _ = _transport.SendRawAsync(TargetEndPoint, fin);
            }
            catch { }

            CloseStream(graceful: true);
            _cts.Dispose();
            _windowWaitSignal.Dispose();
            _writeLock.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();
}
