using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using AiLocalShare.Core.Crypto;

namespace AiLocalShare.Core.Network;

public enum RudpPacketType : byte
{
    Punch = 1,
    Syn = 2,
    SynAck = 3,
    Data = 4,
    Ack = 5,
    Fin = 6
}

public sealed class ReliableUdpTransport : IDisposable
{
    public const int HeaderSize = 26;
    public const int MaxPayloadBytes = 1180; // 26 + 1180 = 1206 <= 1500 MTU

    private readonly int _port;
    private readonly Action<string, string> _log;
    private readonly ConcurrentDictionary<string, ReliableUdpStream> _streams = new(StringComparer.OrdinalIgnoreCase);

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _recvTask;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public int BoundPort { get; private set; }
    public bool BroadcastEnabled { get; private set; }
    public string? LastError { get; private set; }

    public event Action<IPEndPoint, ReliableUdpStream>? IncomingSession;

    public ReliableUdpTransport(int port, Action<string, string> log)
    {
        _port = port;
        _log = log;
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();

        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            UdpDiscoveryService.DisableUdpConnReset(udp.Client);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
            _udp = udp;
            BoundPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            BroadcastEnabled = udp.EnableBroadcast;
            IsListening = true;
            LastError = null;
            _log("RUDP", $"Reliable UDP transport bound on port {BoundPort}");
            _log("NET", $"RUDP Unicast socket: port={BoundPort}, Bind=OK, EnableBroadcast={BroadcastEnabled}");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _log("RUDP", $"Failed to bind UDP {_port}, using ephemeral port: {ex.Message}");
            var fallback = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            UdpDiscoveryService.DisableUdpConnReset(fallback.Client);
            _udp = fallback;
            BoundPort = ((IPEndPoint)fallback.Client.LocalEndPoint!).Port;
            BroadcastEnabled = fallback.EnableBroadcast;
            IsListening = true;
            _log("NET", $"RUDP Unicast socket: preferred={_port}, Bind=FALLBACK({BoundPort}: {ex.Message}), EnableBroadcast={BroadcastEnabled}");
        }

        _recvTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        foreach (var kv in _streams)
            kv.Value.Dispose();
        _streams.Clear();

        try { _udp?.Close(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _udp = null;
        IsListening = false;
    }

    public async Task SendPunchAsync(IPEndPoint remoteEndPoint)
    {
        var pkt = BuildPacket(RudpPacketType.Punch, (uint)Environment.TickCount, 0, 0, 0, ReadOnlySpan<byte>.Empty);
        await SendRawAsync(remoteEndPoint, pkt).ConfigureAwait(false);
    }

    public bool HasLiveInboundStream(IPEndPoint remoteEndPoint) =>
        _streams.TryGetValue(EndPointKey(remoteEndPoint), out var existing) &&
        !existing.IsClosed &&
        existing.HasRemoteEpoch;

    public async Task<ReliableUdpStream> ConnectAsync(IPEndPoint remoteEndPoint, CancellationToken ct)
    {
        string key = EndPointKey(remoteEndPoint);
        if (_streams.TryRemove(key, out var existing))
            existing.CloseWithoutRemoteFin();

        var stream = new ReliableUdpStream(this, remoteEndPoint, _log);
        _streams[key] = stream;

        try
        {
            await stream.ConnectHandshakeAsync(ct).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            _streams.TryRemove(key, out _);
            stream.Dispose();
            throw;
        }
    }

    internal async Task SendRawAsync(IPEndPoint remoteEndPoint, byte[] datagram)
    {
        var udp = _udp;
        if (udp is null) return;
        try
        {
            await udp.SendAsync(datagram, datagram.Length, remoteEndPoint).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _log("RUDP", $"Send to {remoteEndPoint} error: {ex.Message}");
        }
    }

    internal void UnregisterStream(IPEndPoint ep, ReliableUdpStream stream)
    {
        string key = EndPointKey(ep);
        if (_streams.TryGetValue(key, out var current) && ReferenceEquals(current, stream))
            _streams.TryRemove(key, out _);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var udp = _udp;
            if (udp is null) break;

            try
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (!TryParsePacket(result.Buffer, out var type, out uint epoch, out uint seq, out uint ack, out uint sackMask, out var payload))
                    continue;

                string key = EndPointKey(result.RemoteEndPoint);
                if (type == RudpPacketType.Punch)
                {
                    if (_streams.TryGetValue(key, out var activeStream))
                        activeStream.TouchActivity();
                    continue;
                }

                if (!_streams.TryGetValue(key, out var stream) || stream.IsClosed)
                {
                    if (type is RudpPacketType.Syn or RudpPacketType.SynAck)
                    {
                        stream = new ReliableUdpStream(this, result.RemoteEndPoint, _log);
                        _streams[key] = stream;
                        stream.ProcessPacket(type, epoch, seq, ack, sackMask, payload);
                        IncomingSession?.Invoke(result.RemoteEndPoint, stream);
                    }
                    continue;
                }

                if (type == RudpPacketType.Syn && stream.HasRemoteEpoch && !stream.MatchesIncomingSynEpoch(epoch))
                {
                    _log("RUDP", $"Peer {result.RemoteEndPoint} started new RUDP epoch {epoch}; replacing stale stream.");
                    _streams.TryRemove(key, out _);
                    stream.CloseWithoutRemoteFin();
                    stream = new ReliableUdpStream(this, result.RemoteEndPoint, _log);
                    _streams[key] = stream;
                    stream.ProcessPacket(type, epoch, seq, ack, sackMask, payload);
                    IncomingSession?.Invoke(result.RemoteEndPoint, stream);
                    continue;
                }

                stream.ProcessPacket(type, epoch, seq, ack, sackMask, payload);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    _log("RUDP", $"Receive loop warning: {ex.Message}");
                try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    internal static byte[] BuildPacket(
        RudpPacketType type,
        uint epoch,
        uint seqNo,
        uint ackNo,
        uint sackMask,
        ReadOnlySpan<byte> payload)
    {
        var buf = new byte[HeaderSize + payload.Length];
        buf[0] = (byte)'R';
        buf[1] = (byte)'U';
        buf[2] = (byte)type;
        buf[3] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), epoch);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8, 4), seqNo);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(12, 4), ackNo);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(16, 4), sackMask);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(20, 2), (ushort)payload.Length);
        payload.CopyTo(buf.AsSpan(HeaderSize));

        uint crc = Crc32Helper.Compute(buf.AsSpan(0, 22), payload);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(22, 4), crc);
        return buf;
    }

    internal static bool TryParsePacket(
        byte[] buffer,
        out RudpPacketType type,
        out uint epoch,
        out uint seqNo,
        out uint ackNo,
        out uint sackMask,
        out byte[] payload)
    {
        type = default;
        epoch = seqNo = ackNo = sackMask = 0;
        payload = [];

        if (buffer.Length < HeaderSize)
            return false;
        if (buffer[0] != (byte)'R' || buffer[1] != (byte)'U')
            return false;

        type = (RudpPacketType)buffer[2];
        epoch = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4, 4));
        seqNo = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(8, 4));
        ackNo = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(12, 4));
        sackMask = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(16, 4));
        ushort len = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(20, 2));
        uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(22, 4));

        if (len > MaxPayloadBytes || buffer.Length != HeaderSize + len)
            return false;

        var payloadSpan = buffer.AsSpan(HeaderSize, len);
        if (Crc32Helper.Compute(buffer.AsSpan(0, 22), payloadSpan) != expectedCrc)
            return false;

        payload = len == 0 ? [] : payloadSpan.ToArray();
        return true;
    }

    private static string EndPointKey(IPEndPoint ep) => $"{ep.Address}:{ep.Port}";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _cts?.Dispose();
    }
}

public sealed class ReliableUdpStream : Stream
{
    private const int MinCwnd = 4;
    private const int InitialCwnd = 16;
    private const int MaxCwnd = 128;
    private const int MaxReceiveBuffer = 256;
    private const int MaxRetries = 25;

    private sealed class InFlightPacket
    {
        public required uint SeqNo { get; init; }
        public required byte[] Datagram { get; init; }
        public required DateTime FirstSentUtc { get; init; }
        public DateTime LastSentUtc { get; set; }
        public int RetryCount { get; set; }
        public int GapHits { get; set; }
    }

    private readonly ReliableUdpTransport _transport;
    private readonly IPEndPoint _remoteEndPoint;
    private readonly Action<string, string> _log;
    private readonly uint _localEpoch = (uint)Random.Shared.Next(1, int.MaxValue);

    private readonly ConcurrentDictionary<uint, InFlightPacket> _txInFlight = new();
    private readonly SemaphoreSlim _windowWaitSignal = new(0);
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private readonly object _rxLock = new();
    private readonly object _ccLock = new();
    private readonly Dictionary<uint, byte[]> _rxOutOfOrder = new();
    private readonly Channel<byte[]> _rxChannel = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<bool> _handshakeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _maintenanceTask;

    private uint _remoteEpoch;
    private bool _hasRemoteEpoch;
    private uint _nextTxSeq;
    private uint _rxNextExpected;
    private byte[]? _currentReadChunk;
    private int _currentReadOffset;

    // Smart RFC 6298 RTT/RTO + AIMD Congestion Window
    private readonly UdpStreamPerfCounters _perf = new();
    private double _srttMs = 40;
    private double _rttVarMs = 20;
    private bool _hasRttSample;
    private int _cwnd = InitialCwnd;
    private int _cleanAckAcc;
    private DateTime _lastCongestionShrinkUtc = DateTime.MinValue;
    private DateTime _lastAckSentUtc = DateTime.MinValue;
    private int _unackedRxCount;
    private DateTime _lastInboundUtc = DateTime.UtcNow;
    private DateTime _lastOutboundUtc = DateTime.UtcNow;

    public bool IsConnected { get; private set; }
    public bool IsClosed { get; private set; }
    public int RttMs => (int)Math.Round(_srttMs);
    public int CurrentRtoMs => Math.Clamp((int)Math.Round(_srttMs + 4.0 * _rttVarMs), 40, 1500);
    public int Cwnd => Volatile.Read(ref _cwnd);
    public long PacketsSent => _perf.TotalTxPackets;
    public long PacketsRetransmitted => _perf.TotalRetransmits;

    public UdpStreamPerfSnapshot GetPerfSnapshotAndResetInterval() =>
        _perf.TakeIntervalSnapshot(
            RttMs,
            (int)Math.Round(_rttVarMs),
            CurrentRtoMs,
            Cwnd,
            MaxCwnd,
            _txInFlight.Count);

    public ReliableUdpStream(ReliableUdpTransport transport, IPEndPoint remoteEndPoint, Action<string, string> log)
    {
        _transport = transport;
        _remoteEndPoint = remoteEndPoint;
        _log = log;
        _maintenanceTask = Task.Run(() => MaintenanceLoopAsync(_cts.Token));
    }

    internal bool HasRemoteEpoch => _hasRemoteEpoch;
    internal bool MatchesIncomingSynEpoch(uint epoch) => !_hasRemoteEpoch || _remoteEpoch == epoch;

    internal void TouchActivity() => _lastInboundUtc = DateTime.UtcNow;

    internal async Task ConnectHandshakeAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(4);

        while (DateTime.UtcNow < deadline && !linked.IsCancellationRequested && !IsConnected)
        {
            var syn = ReliableUdpTransport.BuildPacket(RudpPacketType.Syn, _localEpoch, 0, 0, 0, ReadOnlySpan<byte>.Empty);
            await _transport.SendRawAsync(_remoteEndPoint, syn).ConfigureAwait(false);
            _lastOutboundUtc = DateTime.UtcNow;

            var delayTask = Task.Delay(120, linked.Token);
            var completed = await Task.WhenAny(_handshakeTcs.Task, delayTask).ConfigureAwait(false);
            if (completed == _handshakeTcs.Task)
                break;
        }

        if (!IsConnected)
        {
            _log("NET", $"RUDP Unicast -> {_remoteEndPoint}: FAILED (handshake timeout)");
            throw new TimeoutException($"Reliable UDP handshake timed out for {_remoteEndPoint}");
        }

        _log("NET", $"RUDP Unicast -> {_remoteEndPoint}: OK (RTT={RttMs}ms)");
    }

    internal void ProcessPacket(RudpPacketType type, uint epoch, uint seq, uint ack, uint sackMask, byte[] payload)
    {
        if (IsClosed) return;
        _lastInboundUtc = DateTime.UtcNow;
        _perf.RecordRxPacket(ReliableUdpTransport.HeaderSize + payload.Length);

        switch (type)
        {
            case RudpPacketType.Syn:
                if (!_hasRemoteEpoch || _remoteEpoch != epoch)
                {
                    _remoteEpoch = epoch;
                    _hasRemoteEpoch = true;
                }
                IsConnected = true;
                _handshakeTcs.TrySetResult(true);
                _ = SendAckPacketAsync(RudpPacketType.SynAck);
                break;

            case RudpPacketType.SynAck:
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

            case RudpPacketType.Ack:
                if (_hasRemoteEpoch && epoch != _remoteEpoch)
                    return;
                HandleAck(ack, sackMask);
                break;

            case RudpPacketType.Data:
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

            case RudpPacketType.Fin:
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
            if (diff is >= 1 and <= 32)
            {
                if ((sackMask & (1u << (int)(diff - 1))) != 0)
                    toRemove.Add(seq);
            }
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
                    double rtt = Math.Clamp((now - pkt.FirstSentUtc).TotalMilliseconds, 1.0, 2000.0);
                    UpdateRttSample(rtt);
                }
            }
        }

        // Fast Retransmit: if packets AFTER seq were SACKed, increment gapHits and immediately retransmit missing seq
        if (sackMask != 0 && _txInFlight.TryGetValue(ackNo, out var missingPkt))
        {
            missingPkt.GapHits++;
            if (missingPkt.GapHits >= 3 && (now - missingPkt.LastSentUtc).TotalMilliseconds >= 10)
            {
                missingPkt.GapHits = 0;
                missingPkt.RetryCount++;
                missingPkt.LastSentUtc = now;
                _perf.RecordFastRetransmit(missingPkt.Datagram.Length);
                ShrinkCwndOnLoss(now);
                _ = _transport.SendRawAsync(_remoteEndPoint, missingPkt.Datagram);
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
        lock (_ccLock)
        {
            _cleanAckAcc += ackedCount;
            if (_cleanAckAcc >= _cwnd)
            {
                _cleanAckAcc = 0;
                if (_cwnd < MaxCwnd)
                    _cwnd++;
            }
        }
    }

    private void ShrinkCwndOnLoss(DateTime now)
    {
        lock (_ccLock)
        {
            if ((now - _lastCongestionShrinkUtc).TotalMilliseconds < Math.Max(_srttMs, 40))
                return;
            _lastCongestionShrinkUtc = now;
            _cwnd = Math.Max(MinCwnd, _cwnd / 2);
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
            if (needImmediateAck || _unackedRxCount >= 4)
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
            var ackPkt = ReliableUdpTransport.BuildPacket(
                RudpPacketType.Ack, _localEpoch, 0, ackToSend, sackToSend, ReadOnlySpan<byte>.Empty);
            _ = _transport.SendRawAsync(_remoteEndPoint, ackPkt);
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

    private Task SendAckPacketAsync(RudpPacketType type)
    {
        uint ack;
        uint sack;
        lock (_rxLock)
        {
            ack = _rxNextExpected;
            sack = ComputeSackMaskLocked();
        }

        _lastOutboundUtc = DateTime.UtcNow;
        var pkt = ReliableUdpTransport.BuildPacket(type, _localEpoch, 0, ack, sack, ReadOnlySpan<byte>.Empty);
        return _transport.SendRawAsync(_remoteEndPoint, pkt);
    }

    private async Task MaintenanceLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !IsClosed)
        {
            try
            {
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            var now = DateTime.UtcNow;

            // Delayed-ACK flush so tail packets of any burst are ACKed promptly (<15ms)
            bool flushDelayedAck = false;
            uint delayedAckNo = 0;
            uint delayedSack = 0;
            lock (_rxLock)
            {
                if (_unackedRxCount > 0 && (now - _lastAckSentUtc).TotalMilliseconds >= 10)
                {
                    flushDelayedAck = true;
                    _unackedRxCount = 0;
                    delayedAckNo = _rxNextExpected;
                    delayedSack = ComputeSackMaskLocked();
                }
            }
            if (flushDelayedAck)
            {
                _lastAckSentUtc = now;
                _lastOutboundUtc = now;
                var ackPkt = ReliableUdpTransport.BuildPacket(
                    RudpPacketType.Ack, _localEpoch, 0, delayedAckNo, delayedSack, ReadOnlySpan<byte>.Empty);
                await _transport.SendRawAsync(_remoteEndPoint, ackPkt).ConfigureAwait(false);
            }

            // Keep-Alive dead-link detection (15s silence)
            if (IsConnected && (now - _lastInboundUtc).TotalSeconds >= 15)
            {
                _log("RUDP", $"Keep-alive timeout (no packet for 15s) to {_remoteEndPoint}");
                CloseStream(graceful: false);
                return;
            }

            int baseRto = CurrentRtoMs;
            foreach (var kv in _txInFlight)
            {
                var pkt = kv.Value;
                int rtoMs = (int)Math.Min(baseRto * Math.Pow(1.5, Math.Min(pkt.RetryCount, 5)), 1500);
                if ((now - pkt.LastSentUtc).TotalMilliseconds >= rtoMs)
                {
                    if (pkt.RetryCount >= MaxRetries)
                    {
                        _log("RUDP", $"Link timeout to {_remoteEndPoint} at seq {pkt.SeqNo}");
                        CloseStream(graceful: false);
                        return;
                    }

                    pkt.RetryCount++;
                    pkt.LastSentUtc = now;
                    _perf.RecordRtoRetransmit(pkt.Datagram.Length);
                    ShrinkCwndOnLoss(now);
                    await _transport.SendRawAsync(_remoteEndPoint, pkt.Datagram).ConfigureAwait(false);
                }
            }

            // Stateful firewall pinhole keepalive every 3.5s
            if (IsConnected && (now - _lastOutboundUtc).TotalSeconds >= 3.5)
            {
                _lastOutboundUtc = now;
                await _transport.SendPunchAsync(_remoteEndPoint).ConfigureAwait(false);
            }
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (IsClosed)
            throw new IOException("Reliable UDP stream is closed.");

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                if (IsClosed)
                    throw new IOException("Reliable UDP stream closed during write.");

                while (_txInFlight.Count >= Cwnd && !IsClosed)
                {
                    long waitStart = Environment.TickCount64;
                    await _windowWaitSignal.WaitAsync(50, cancellationToken).ConfigureAwait(false);
                    _perf.RecordWinWaitMs(Environment.TickCount64 - waitStart);
                }

                if (IsClosed)
                    throw new IOException("Reliable UDP stream closed during write.");

                int chunkLen = Math.Min(ReliableUdpTransport.MaxPayloadBytes, buffer.Length - offset);
                uint seq = _nextTxSeq++;
                uint ack;
                uint sack;
                lock (_rxLock)
                {
                    ack = _rxNextExpected;
                    sack = ComputeSackMaskLocked();
                }

                var datagram = ReliableUdpTransport.BuildPacket(
                    RudpPacketType.Data,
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
                await _transport.SendRawAsync(_remoteEndPoint, datagram).ConfigureAwait(false);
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
            _rxChannel.Writer.TryComplete(new IOException("Reliable UDP connection lost."));

        _handshakeTcs.TrySetResult(false);
        _windowWaitSignal.Release(16);
        _cts.Cancel();
        _transport.UnregisterStream(_remoteEndPoint, this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsClosed)
        {
            try
            {
                var fin = ReliableUdpTransport.BuildPacket(RudpPacketType.Fin, _localEpoch, 0, 0, 0, ReadOnlySpan<byte>.Empty);
                _ = _transport.SendRawAsync(_remoteEndPoint, fin);
                _ = _transport.SendRawAsync(_remoteEndPoint, fin);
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
