using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using AiLocalShare.Core.Crypto;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Network;

public enum MediaStreamKind : byte
{
    Video = 1,
    Audio = 2
}

public sealed record ReceivedMediaFrame(
    string CallId,
    MediaStreamKind StreamKind,
    byte CodecByte,
    bool IsKeyframe,
    uint Sequence,
    uint TimestampMs,
    byte[] Payload);

public sealed class MediaTransportStats
{
    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }
    public long FramesSent { get; set; }
    public long FramesReceived { get; set; }
    public long VideoFramesSent { get; set; }
    public long VideoFramesReceived { get; set; }
    public long AudioFramesSent { get; set; }
    public long AudioFramesReceived { get; set; }
    public long VideoFramesLost { get; set; }
    public long FramesDroppedOrLost { get; set; }
    public double PacketLossPercent { get; set; }
    public double JitterMs { get; set; }
}

/// <summary>
/// Dedicated low-latency encrypted UDP &amp; TCP transport for real-time audio/video calls,
/// isolated from control/file streams so media traffic never blocks chat or file transfers.
/// </summary>
public sealed class MediaTransportService : IDisposable
{
    private const int UdpHeaderSize = 26;
    private const int UdpMaxChunkBytes = 1160; // 26 + 1160 = 1186 <= 1500 MTU
    private const int TcpFrameHeaderSize = 21;
    private const int MaxMediaFrameBytes = 8 * 1024 * 1024;

    private sealed class ActiveCallEndpoint : IDisposable
    {
        public required string CallId { get; init; }
        public required uint CallTag { get; init; }
        public required IPEndPoint RemoteUdpEndPoint { get; set; }
        public required IPEndPoint RemoteTcpEndPoint { get; set; }
        public MediaPacketCrypto? Crypto { get; set; }
        public MediaTransportProtocol Protocol { get; set; }

        public uint VideoTxSeq;
        public uint AudioTxSeq;

        // Jitter & Loss tracking (per stream)
        public uint LastVideoRxSeq;
        public bool HasVideoRxSeq;
        public uint LastAudioRxSeq;
        public bool HasAudioRxSeq;
        public long VideoFramesOk;
        public long VideoFramesLost;
        public long AudioFramesOk;
        public long AudioFramesLost;
        public long LastArrivalMs;
        public uint LastTransitDiff;
        public double JitterMs;
        public long LastKeyframeReqTicks;

        // Stats
        public long BytesSent;
        public long BytesReceived;
        public long FramesSent;
        public long FramesReceived;
        public long VideoTxFrames;
        public long AudioTxFrames;
        public long ReassemblyDrops;
        public long DecryptFailures;

        // Interval snapshot baselines for low-overhead 3s perf sampling
        public long LastPerfTicks = Environment.TickCount64;
        public long LastPerfBytesSent;
        public long LastPerfBytesReceived;
        public long LastPerfFramesSent;
        public long LastPerfFramesReceived;
        public long LastPerfVideoOk;
        public long LastPerfVideoLost;
        public long LastPerfAudioOk;
        public long LastPerfAudioLost;
        public long LastPerfReassemblyDrops;
        public long LastPerfDecryptFailures;

        public bool LoggedFirstRxVideo;
        public bool LoggedFirstRxAudio;

        // UDP Reassembly: key = (StreamKind << 32) | FrameSeq
        public readonly ConcurrentDictionary<ulong, UdpReassemblyBuffer> Reassembly = new();

        // Dedicated Media TCP stream state
        public readonly object TcpLock = new();
        public TcpClient? TcpClient;
        public NetworkStream? TcpStream;
        public CancellationTokenSource? TcpCts;
        public readonly Channel<byte[]> TcpAudioOut = Channel.CreateUnbounded<byte[]>();
        public readonly Channel<byte[]> TcpVideoOut = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest });
        public readonly SemaphoreSlim TcpOutSignal = new(0);
        public bool Disposed;

        public void AttachTcp(TcpClient client, NetworkStream stream, Action<string, string> log, Action<ActiveCallEndpoint, byte[]> onFrame)
        {
            lock (TcpLock)
            {
                if (Disposed) { client.Dispose(); return; }
                CloseTcpLocked();
                TcpClient = client;
                TcpStream = stream;
                TcpCts = new CancellationTokenSource();
                var ct = TcpCts.Token;
                _ = Task.Run(() => TcpSendLoopAsync(stream, ct, log));
                _ = Task.Run(() => TcpRecvLoopAsync(stream, ct, log, onFrame));
            }
        }

        public void CloseTcp()
        {
            lock (TcpLock) CloseTcpLocked();
        }

        private void CloseTcpLocked()
        {
            try { TcpCts?.Cancel(); } catch { }
            try { TcpCts?.Dispose(); } catch { }
            TcpCts = null;
            try { TcpStream?.Dispose(); } catch { }
            TcpStream = null;
            try { TcpClient?.Dispose(); } catch { }
            TcpClient = null;
        }

        private async Task TcpSendLoopAsync(NetworkStream stream, CancellationToken ct, Action<string, string> log)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await TcpOutSignal.WaitAsync(ct).ConfigureAwait(false);
                    byte[]? pkt = null;
                    if (!TcpAudioOut.Reader.TryRead(out pkt))
                        TcpVideoOut.Reader.TryRead(out pkt);
                    if (pkt is null) continue;

                    await stream.WriteAsync(pkt, ct).ConfigureAwait(false);
                    Interlocked.Add(ref BytesSent, pkt.Length);
                    Interlocked.Increment(ref FramesSent);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                log("MEDIA-TCP", $"Send loop ended: {ex.Message}");
            }
        }

        private async Task TcpRecvLoopAsync(NetworkStream stream, CancellationToken ct, Action<string, string> log, Action<ActiveCallEndpoint, byte[]> onFrame)
        {
            var header = new byte[TcpFrameHeaderSize];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
                        break;

                    if (header[0] != (byte)'A' || header[1] != (byte)'M')
                        throw new InvalidDataException("Invalid media TCP frame magic.");

                    int len = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(17, 4));
                    if (len < 0 || len > MaxMediaFrameBytes)
                        throw new InvalidDataException($"Invalid media TCP frame length: {len}");

                    var full = new byte[TcpFrameHeaderSize + len];
                    Buffer.BlockCopy(header, 0, full, 0, TcpFrameHeaderSize);
                    if (len > 0 && !await ReadExactAsync(stream, full.AsMemory(TcpFrameHeaderSize, len), ct).ConfigureAwait(false))
                        break;

                    Interlocked.Add(ref BytesReceived, full.Length);
                    onFrame(this, full);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                log("MEDIA-TCP", $"Receive loop ended: {ex.Message}");
            }
        }

        private static async Task<bool> ReadExactAsync(Stream s, Memory<byte> dest, CancellationToken ct)
        {
            int offset = 0;
            while (offset < dest.Length)
            {
                int n = await s.ReadAsync(dest[offset..], ct).ConfigureAwait(false);
                if (n == 0) return false;
                offset += n;
            }
            return true;
        }

        public void Dispose()
        {
            Disposed = true;
            CloseTcp();
            Crypto?.Dispose();
            Crypto = null;
        }
    }

    private sealed class UdpReassemblyBuffer
    {
        public readonly uint CallTag;
        public readonly MediaStreamKind StreamKind;
        public readonly byte CodecByte;
        public readonly byte Flags;
        public readonly uint FrameSeq;
        public readonly uint TimestampMs;
        public readonly int TotalLength;
        public readonly ushort FragCount;
        public readonly byte[]?[] Fragments;
        public int ReceivedCount;
        public readonly long CreatedTicks = Environment.TickCount64;

        public UdpReassemblyBuffer(
            uint callTag, MediaStreamKind kind, byte codec, byte flags,
            uint seq, uint ts, int totalLength, ushort fragCount)
        {
            CallTag = callTag;
            StreamKind = kind;
            CodecByte = codec;
            Flags = flags;
            FrameSeq = seq;
            TimestampMs = ts;
            TotalLength = totalLength;
            FragCount = fragCount;
            Fragments = new byte[fragCount][];
        }
    }

    private readonly int _udpPort;
    private readonly int _tcpPort;
    private readonly Action<string, string> _log;
    private readonly ConcurrentDictionary<uint, ActiveCallEndpoint> _callsByTag = new();
    private readonly ConcurrentDictionary<string, uint> _tagByCallId = new(StringComparer.OrdinalIgnoreCase);

    private UdpClient? _udp;
    private readonly object _udpSendLock = new();
    private TcpListener? _tcpListener;
    private CancellationTokenSource? _cts;
    private Task? _udpRecvTask;
    private Task? _tcpAcceptTask;
    private Task? _cleanupTask;
    private bool _disposed;

    public int BoundUdpPort { get; private set; }
    public int BoundTcpPort { get; private set; }

    public event Action<ReceivedMediaFrame>? FrameReceived;
    public event Action<string>? KeyframeRequested; // callId

    public MediaTransportService(int udpPort, int tcpPort, Action<string, string> log)
    {
        _udpPort = udpPort;
        _tcpPort = tcpPort;
        _log = log;
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();

        // Bind Media UDP
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.ReceiveBufferSize = 4 * 1024 * 1024;
            udp.Client.SendBufferSize = 4 * 1024 * 1024;
            UdpDiscoveryService.DisableUdpConnReset(udp.Client);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _udpPort));
            _udp = udp;
            BoundUdpPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        }
        catch (Exception ex)
        {
            _log("MEDIA", $"Failed to bind Media UDP {_udpPort}, falling back to ephemeral port: {ex.Message}");
            var fallback = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            UdpDiscoveryService.DisableUdpConnReset(fallback.Client);
            _udp = fallback;
            BoundUdpPort = ((IPEndPoint)fallback.Client.LocalEndPoint!).Port;
        }

        // Bind Media TCP
        try
        {
            var listener = new TcpListener(IPAddress.Any, _tcpPort);
            listener.Start(8);
            _tcpListener = listener;
            BoundTcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        catch (Exception ex)
        {
            _log("MEDIA", $"Failed to bind Media TCP {_tcpPort}, falling back to ephemeral port: {ex.Message}");
            var fallback = new TcpListener(IPAddress.Any, 0);
            fallback.Start(8);
            _tcpListener = fallback;
            BoundTcpPort = ((IPEndPoint)fallback.LocalEndpoint).Port;
        }

        _log("MEDIA", $"MediaTransport ready: UDP={BoundUdpPort}, TCP={BoundTcpPort}");

        _udpRecvTask = Task.Run(() => UdpReceiveLoopAsync(_cts.Token));
        _tcpAcceptTask = Task.Run(() => TcpAcceptLoopAsync(_cts.Token));
        _cleanupTask = Task.Run(() => ReassemblyCleanupLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        foreach (var kv in _callsByTag)
            kv.Value.Dispose();
        _callsByTag.Clear();
        _tagByCallId.Clear();

        try { _udp?.Close(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _udp = null;

        try { _tcpListener?.Stop(); } catch { }
        _tcpListener = null;
    }

    public void RegisterCall(
        string callId,
        IPAddress remoteIp,
        int remoteMediaUdpPort,
        int remoteMediaTcpPort,
        MediaTransportProtocol protocol,
        MediaPacketCrypto? mediaCrypto,
        bool connectTcpOutbound)
    {
        uint tag = ComputeCallTag(callId);
        UnregisterCall(callId);

        var ep = new ActiveCallEndpoint
        {
            CallId = callId,
            CallTag = tag,
            RemoteUdpEndPoint = new IPEndPoint(remoteIp, remoteMediaUdpPort),
            RemoteTcpEndPoint = new IPEndPoint(remoteIp, remoteMediaTcpPort),
            Protocol = protocol,
            Crypto = mediaCrypto
        };

        _tagByCallId[callId] = tag;
        _callsByTag[tag] = ep;

        if (protocol == MediaTransportProtocol.Tcp && connectTcpOutbound)
            _ = ConnectTcpForCallAsync(ep);
    }

    public void UpdateCallProtocol(string callId, MediaTransportProtocol protocol, bool connectTcpOutbound)
    {
        if (!_tagByCallId.TryGetValue(callId, out uint tag) || !_callsByTag.TryGetValue(tag, out var ep))
            return;

        ep.Protocol = protocol;
        if (protocol == MediaTransportProtocol.Tcp)
        {
            if (connectTcpOutbound && ep.TcpClient is null)
                _ = ConnectTcpForCallAsync(ep);
        }
        else
        {
            ep.CloseTcp();
        }
    }

    public void UnregisterCall(string callId)
    {
        if (_tagByCallId.TryRemove(callId, out uint tag) && _callsByTag.TryRemove(tag, out var ep))
            ep.Dispose();
    }

    public List<MediaCallPerfSnapshot> TakePerfSnapshotsAndResetInterval()
    {
        var result = new List<MediaCallPerfSnapshot>();
        long now = Environment.TickCount64;

        foreach (var ep in _callsByTag.Values)
        {
            if (ep.Disposed) continue;
            long prevTicks = Interlocked.Exchange(ref ep.LastPerfTicks, now);
            double winSec = Math.Max((now - prevTicks) / 1000.0, 0.001);

            long bs = Interlocked.Read(ref ep.BytesSent);
            long br = Interlocked.Read(ref ep.BytesReceived);
            long fs = Interlocked.Read(ref ep.FramesSent);
            long fr = Interlocked.Read(ref ep.FramesReceived);
            long vOk = Interlocked.Read(ref ep.VideoFramesOk);
            long vLost = Interlocked.Read(ref ep.VideoFramesLost);
            long aOk = Interlocked.Read(ref ep.AudioFramesOk);
            long aLost = Interlocked.Read(ref ep.AudioFramesLost);
            long rd = Interlocked.Read(ref ep.ReassemblyDrops);
            long df = Interlocked.Read(ref ep.DecryptFailures);

            long dBs = Math.Max(0, bs - Interlocked.Exchange(ref ep.LastPerfBytesSent, bs));
            long dBr = Math.Max(0, br - Interlocked.Exchange(ref ep.LastPerfBytesReceived, br));
            long dFs = Math.Max(0, fs - Interlocked.Exchange(ref ep.LastPerfFramesSent, fs));
            long dFr = Math.Max(0, fr - Interlocked.Exchange(ref ep.LastPerfFramesReceived, fr));
            long dVOk = Math.Max(0, vOk - Interlocked.Exchange(ref ep.LastPerfVideoOk, vOk));
            long dVLost = Math.Max(0, vLost - Interlocked.Exchange(ref ep.LastPerfVideoLost, vLost));
            long dAOk = Math.Max(0, aOk - Interlocked.Exchange(ref ep.LastPerfAudioOk, aOk));
            long dALost = Math.Max(0, aLost - Interlocked.Exchange(ref ep.LastPerfAudioLost, aLost));
            long dRd = Math.Max(0, rd - Interlocked.Exchange(ref ep.LastPerfReassemblyDrops, rd));
            long dDf = Math.Max(0, df - Interlocked.Exchange(ref ep.LastPerfDecryptFailures, df));

            long dOk = dVOk + dAOk;
            long dLost = dVLost + dALost;
            double lossPct = (dOk + dLost) > 0 ? Math.Round(dLost * 100.0 / (dOk + dLost), 2) : 0.0;
            bool hasTraffic = dBs > 0 || dBr > 0 || dFs > 0 || dFr > 0 || dRd > 0 || dDf > 0;

            result.Add(new MediaCallPerfSnapshot(
                CallId: ep.CallId,
                Protocol: ep.Protocol.ToString(),
                WindowSeconds: winSec,
                TxKBps: Math.Round(dBs / 1024.0 / winSec, 1),
                RxKBps: Math.Round(dBr / 1024.0 / winSec, 1),
                TxPps: Math.Round(dFs / winSec, 1),
                RxPps: Math.Round(dFr / winSec, 1),
                DeltaVideoOk: dVOk,
                DeltaVideoLost: dVLost,
                DeltaAudioOk: dAOk,
                DeltaAudioLost: dALost,
                LossPercent: lossPct,
                JitterMs: Math.Round(ep.JitterMs, 1),
                DeltaReassemblyDrops: dRd,
                DeltaDecryptFailures: dDf,
                HasTraffic: hasTraffic));
        }

        return result;
    }

    public MediaTransportStats GetStats(string callId)
    {
        if (!_tagByCallId.TryGetValue(callId, out uint tag) || !_callsByTag.TryGetValue(tag, out var ep))
            return new MediaTransportStats();

        long ok = Interlocked.Read(ref ep.VideoFramesOk) + Interlocked.Read(ref ep.AudioFramesOk);
        long vLost = Interlocked.Read(ref ep.VideoFramesLost);
        long lost = vLost + Interlocked.Read(ref ep.AudioFramesLost);
        double lossPct = (ok + lost) > 0 ? lost * 100.0 / (ok + lost) : 0.0;

        return new MediaTransportStats
        {
            BytesSent = Interlocked.Read(ref ep.BytesSent),
            BytesReceived = Interlocked.Read(ref ep.BytesReceived),
            FramesSent = Interlocked.Read(ref ep.FramesSent),
            FramesReceived = Interlocked.Read(ref ep.FramesReceived),
            VideoFramesSent = Interlocked.Read(ref ep.VideoTxFrames),
            VideoFramesReceived = Interlocked.Read(ref ep.VideoFramesOk),
            AudioFramesSent = Interlocked.Read(ref ep.AudioTxFrames),
            AudioFramesReceived = Interlocked.Read(ref ep.AudioFramesOk),
            VideoFramesLost = vLost,
            FramesDroppedOrLost = lost,
            PacketLossPercent = Math.Round(lossPct, 2),
            JitterMs = Math.Round(ep.JitterMs, 1)
        };
    }

    public async ValueTask SendMediaFrameAsync(
        string callId,
        MediaStreamKind streamKind,
        byte codecByte,
        bool isKeyframe,
        uint timestampMs,
        ReadOnlyMemory<byte> payload)
    {
        if (!_tagByCallId.TryGetValue(callId, out uint tag) || !_callsByTag.TryGetValue(tag, out var ep))
            return;

        uint seq = streamKind == MediaStreamKind.Video
            ? Interlocked.Increment(ref ep.VideoTxSeq)
            : Interlocked.Increment(ref ep.AudioTxSeq);

        byte flags = isKeyframe ? (byte)1 : (byte)0;
        byte[] wirePayload;
        if (ep.Crypto is not null)
        {
            flags |= 2; // Encrypted
            wirePayload = ep.Crypto.Encrypt(payload.Span);
        }
        else
        {
            wirePayload = payload.ToArray();
        }

        if (ep.Protocol == MediaTransportProtocol.Tcp)
        {
            var pkt = new byte[TcpFrameHeaderSize + wirePayload.Length];
            pkt[0] = (byte)'A';
            pkt[1] = (byte)'M';
            BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(2, 4), ep.CallTag);
            pkt[6] = (byte)streamKind;
            pkt[7] = codecByte;
            pkt[8] = flags;
            BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(9, 4), seq);
            BinaryPrimitives.WriteUInt32BigEndian(pkt.AsSpan(13, 4), timestampMs);
            BinaryPrimitives.WriteInt32BigEndian(pkt.AsSpan(17, 4), wirePayload.Length);
            Buffer.BlockCopy(wirePayload, 0, pkt, TcpFrameHeaderSize, wirePayload.Length);

            if (streamKind == MediaStreamKind.Audio)
                ep.TcpAudioOut.Writer.TryWrite(pkt);
            else
                ep.TcpVideoOut.Writer.TryWrite(pkt);

            ep.TcpOutSignal.Release();
            Interlocked.Increment(ref ep.FramesSent);
            if (streamKind == MediaStreamKind.Video)
            {
                long vTx = Interlocked.Increment(ref ep.VideoTxFrames);
                if (vTx <= 5 || isKeyframe || vTx % 30 == 0)
                    _log("MEDIA", $"TX VIDEO #{vTx}: seq={seq}, key={isKeyframe}, bytes={payload.Length}, proto=Tcp");
            }
            else
            {
                Interlocked.Increment(ref ep.AudioTxFrames);
            }
            return;
        }

        // UDP fragmentation
        var udp = _udp;
        if (udp is null) return;

        int totalLen = wirePayload.Length;
        int fragCountInt = Math.Max(1, (totalLen + UdpMaxChunkBytes - 1) / UdpMaxChunkBytes);
        if (fragCountInt > ushort.MaxValue) return;
        ushort fragCount = (ushort)fragCountInt;

        var batch = new List<byte[]>(fragCount);
        for (ushort idx = 0; idx < fragCount; idx++)
        {
            int offset = idx * UdpMaxChunkBytes;
            int chunkLen = Math.Min(UdpMaxChunkBytes, totalLen - offset);
            var datagram = new byte[UdpHeaderSize + chunkLen];
            datagram[0] = (byte)'A';
            datagram[1] = (byte)'M';
            BinaryPrimitives.WriteUInt32BigEndian(datagram.AsSpan(2, 4), ep.CallTag);
            datagram[6] = (byte)streamKind;
            datagram[7] = codecByte;
            datagram[8] = flags;
            datagram[9] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(10, 2), idx);
            BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(12, 2), fragCount);
            BinaryPrimitives.WriteUInt32BigEndian(datagram.AsSpan(14, 4), seq);
            BinaryPrimitives.WriteUInt32BigEndian(datagram.AsSpan(18, 4), timestampMs);
            BinaryPrimitives.WriteInt32BigEndian(datagram.AsSpan(22, 4), totalLen);
            if (chunkLen > 0)
                Buffer.BlockCopy(wirePayload, offset, datagram, UdpHeaderSize, chunkLen);
            batch.Add(datagram);
        }

        // Send all fragments of a frame serialized so concurrent audio/video calls don't interleave on UdpClient,
        // yielding briefly every 14 datagrams on large keyframes to avoid overflowing Wi-Fi NIC TX queues.
        long sentBytes = 0;
        lock (_udpSendLock)
        {
            for (int i = 0; i < batch.Count; i++)
            {
                try
                {
                    var d = batch[i];
                    sentBytes += udp.Send(d, d.Length, ep.RemoteUdpEndPoint);
                    if ((i & 15) == 15)
                        Thread.Sleep(1);
                }
                catch { }
            }
        }
        Interlocked.Add(ref ep.BytesSent, sentBytes);
        Interlocked.Increment(ref ep.FramesSent);
        if (streamKind == MediaStreamKind.Video)
        {
            long vTx = Interlocked.Increment(ref ep.VideoTxFrames);
            if (vTx <= 5 || isKeyframe || vTx % 30 == 0)
                _log("MEDIA", $"TX VIDEO #{vTx}: seq={seq}, key={isKeyframe}, bytes={payload.Length}, frags={batch.Count}, proto=Udp");
        }
        else
            Interlocked.Increment(ref ep.AudioTxFrames);
        await ValueTask.CompletedTask;
    }

    private async Task ConnectTcpForCallAsync(ActiveCallEndpoint ep)
    {
        try
        {
            using var timeout = new CancellationTokenSource(4000);
            var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            client.SendBufferSize = 512 * 1024;
            client.ReceiveBufferSize = 512 * 1024;
            await client.ConnectAsync(ep.RemoteTcpEndPoint.Address, ep.RemoteTcpEndPoint.Port, timeout.Token).ConfigureAwait(false);
            var stream = client.GetStream();

            var hello = new byte[8];
            hello[0] = (byte)'A';
            hello[1] = (byte)'M';
            hello[2] = (byte)'T';
            hello[3] = (byte)'C';
            BinaryPrimitives.WriteUInt32BigEndian(hello.AsSpan(4, 4), ep.CallTag);
            await stream.WriteAsync(hello, timeout.Token).ConfigureAwait(false);

            ep.AttachTcp(client, stream, _log, OnTcpFrameReceived);
            _log("MEDIA-TCP", $"Outbound media TCP connected to {ep.RemoteTcpEndPoint}");
        }
        catch (Exception ex)
        {
            _log("MEDIA-TCP", $"Outbound media TCP connect failed: {ex.Message}");
        }
    }

    private async Task TcpAcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var listener = _tcpListener;
            if (listener is null) break;
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;
                client.SendBufferSize = 512 * 1024;
                client.ReceiveBufferSize = 512 * 1024;
                _ = Task.Run(() => HandleIncomingTcpClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                _log("MEDIA-TCP", $"Accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleIncomingTcpClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            var stream = client.GetStream();
            var hello = new byte[8];
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(3000);

            int read = 0;
            while (read < 8)
            {
                int n = await stream.ReadAsync(hello.AsMemory(read, 8 - read), timeout.Token).ConfigureAwait(false);
                if (n == 0) { client.Dispose(); return; }
                read += n;
            }

            if (hello[0] != (byte)'A' || hello[1] != (byte)'M' || hello[2] != (byte)'T' || hello[3] != (byte)'C')
            {
                client.Dispose();
                return;
            }

            uint callTag = BinaryPrimitives.ReadUInt32BigEndian(hello.AsSpan(4, 4));
            if (_callsByTag.TryGetValue(callTag, out var ep) && !ep.Disposed)
            {
                ep.AttachTcp(client, stream, _log, OnTcpFrameReceived);
                _log("MEDIA-TCP", $"Inbound media TCP bound for call {ep.CallId}");
            }
            else
            {
                client.Dispose();
            }
        }
        catch
        {
            client.Dispose();
        }
    }

    private void OnTcpFrameReceived(ActiveCallEndpoint ep, byte[] fullPacket)
    {
        var kind = (MediaStreamKind)fullPacket[6];
        byte codec = fullPacket[7];
        byte flags = fullPacket[8];
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(fullPacket.AsSpan(9, 4));
        uint ts = BinaryPrimitives.ReadUInt32BigEndian(fullPacket.AsSpan(13, 4));
        int len = BinaryPrimitives.ReadInt32BigEndian(fullPacket.AsSpan(17, 4));

        var wireSpan = fullPacket.AsSpan(TcpFrameHeaderSize, len);
        CompleteReceivedFrame(ep, kind, codec, flags, seq, ts, wireSpan);
    }

    private async Task UdpReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var udp = _udp;
            if (udp is null) break;

            try
            {
                var res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var buf = res.Buffer;
                if (buf.Length < UdpHeaderSize || buf[0] != (byte)'A' || buf[1] != (byte)'M')
                    continue;

                uint callTag = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(2, 4));
                if (!_callsByTag.TryGetValue(callTag, out var ep) || ep.Disposed)
                    continue;

                // Update peer's actual NAT/source UDP port if different
                if (!ep.RemoteUdpEndPoint.Equals(res.RemoteEndPoint))
                    ep.RemoteUdpEndPoint = res.RemoteEndPoint;

                Interlocked.Add(ref ep.BytesReceived, buf.Length);

                var kind = (MediaStreamKind)buf[6];
                byte codec = buf[7];
                byte flags = buf[8];
                ushort fragIdx = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(10, 2));
                ushort fragCount = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(12, 2));
                uint seq = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(14, 4));
                uint ts = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(18, 4));
                int totalLen = BinaryPrimitives.ReadInt32BigEndian(buf.AsSpan(22, 4));

                if (fragCount == 0 || fragIdx >= fragCount || totalLen < 0 || totalLen > MaxMediaFrameBytes)
                    continue;

                if (fragCount == 1)
                {
                    CompleteReceivedFrame(ep, kind, codec, flags, seq, ts, buf.AsSpan(UdpHeaderSize));
                    continue;
                }

                ulong key = ((ulong)(byte)kind << 32) | seq;
                var reasm = ep.Reassembly.GetOrAdd(key, _ =>
                    new UdpReassemblyBuffer(callTag, kind, codec, flags, seq, ts, totalLen, fragCount));

                if (reasm.FragCount != fragCount || reasm.TotalLength != totalLen)
                    continue;

                if (reasm.Fragments[fragIdx] is null)
                {
                    int payloadLen = buf.Length - UdpHeaderSize;
                    var chunk = new byte[payloadLen];
                    Buffer.BlockCopy(buf, UdpHeaderSize, chunk, 0, payloadLen);
                    reasm.Fragments[fragIdx] = chunk;

                    if (Interlocked.Increment(ref reasm.ReceivedCount) == reasm.FragCount)
                    {
                        ep.Reassembly.TryRemove(key, out _);
                        var assembled = new byte[reasm.TotalLength];
                        int writeOffset = 0;
                        bool valid = true;
                        for (int i = 0; i < reasm.FragCount; i++)
                        {
                            var part = reasm.Fragments[i];
                            if (part is null || writeOffset + part.Length > assembled.Length)
                            {
                                valid = false;
                                break;
                            }
                            Buffer.BlockCopy(part, 0, assembled, writeOffset, part.Length);
                            writeOffset += part.Length;
                        }
                        if (valid && writeOffset == assembled.Length)
                            CompleteReceivedFrame(ep, kind, codec, flags, seq, ts, assembled);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                _log("MEDIA-UDP", $"Receive error: {ex.Message}");
            }
        }
    }

    private void CompleteReceivedFrame(
        ActiveCallEndpoint ep,
        MediaStreamKind kind,
        byte codec,
        byte flags,
        uint seq,
        uint ts,
        ReadOnlySpan<byte> wireData)
    {
        bool isKeyframe = (flags & 1) != 0;
        bool isEncrypted = (flags & 2) != 0;

        byte[] plaintext;
        try
        {
            if (isEncrypted)
            {
                if (ep.Crypto is null) return;
                plaintext = ep.Crypto.Decrypt(wireData);
            }
            else
            {
                plaintext = wireData.ToArray();
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref ep.DecryptFailures);
            _log("MEDIA", $"Decrypt FAILED on {kind} seq={seq}, len={wireData.Length}: {ex.Message}");
            return;
        }

        // Track sequence gaps & jitter
        UpdateJitterAndLoss(ep, kind, seq, ts);
        long rxTotal = Interlocked.Increment(ref ep.FramesReceived);

        if (kind == MediaStreamKind.Video)
        {
            long vRx = Interlocked.Read(ref ep.VideoFramesOk);
            if (!ep.LoggedFirstRxVideo)
            {
                ep.LoggedFirstRxVideo = true;
                _log("MEDIA", $"First remote VIDEO frame received: seq={seq}, key={isKeyframe}, bytes={plaintext.Length}, codec={codec}");
            }
            else if (vRx <= 5 || isKeyframe || vRx % 30 == 0)
            {
                _log("MEDIA", $"RX VIDEO #{vRx}: seq={seq}, key={isKeyframe}, bytes={plaintext.Length}, codec={codec}");
            }
        }
        else if (kind == MediaStreamKind.Audio)
        {
            long aRx = Interlocked.Read(ref ep.AudioFramesOk);
            if (!ep.LoggedFirstRxAudio)
            {
                ep.LoggedFirstRxAudio = true;
                _log("MEDIA", $"First remote AUDIO frame received: seq={seq}, bytes={plaintext.Length}, codec={codec}");
            }
            else if (aRx <= 3 || aRx % 150 == 0)
            {
                _log("MEDIA", $"RX AUDIO #{aRx}: seq={seq}, bytes={plaintext.Length}, codec={codec}");
            }
        }

        FrameReceived?.Invoke(new ReceivedMediaFrame(ep.CallId, kind, codec, isKeyframe, seq, ts, plaintext));
    }

    private void UpdateJitterAndLoss(ActiveCallEndpoint ep, MediaStreamKind kind, uint seq, uint ts)
    {
        long nowMs = Environment.TickCount64;
        if (ep.LastArrivalMs > 0)
        {
            long transit = nowMs - ts;
            long diff = Math.Abs(transit - ep.LastTransitDiff);
            ep.LastTransitDiff = (uint)Math.Max(0, transit);
            ep.JitterMs += (diff - ep.JitterMs) / 16.0;
        }
        else
        {
            ep.LastTransitDiff = (uint)Math.Max(0, nowMs - ts);
        }
        ep.LastArrivalMs = nowMs;

        if (kind == MediaStreamKind.Video)
        {
            if (ep.HasVideoRxSeq && seq > ep.LastVideoRxSeq + 1)
            {
                uint missed = seq - ep.LastVideoRxSeq - 1;
                Interlocked.Add(ref ep.VideoFramesLost, missed);
                _log("MEDIA-UDP", $"RX VIDEO seq gap: expected={ep.LastVideoRxSeq + 1}, got={seq}, missed={missed}");
                TriggerKeyframeRequestThrottled(ep);
            }
            if (!ep.HasVideoRxSeq || seq > ep.LastVideoRxSeq)
            {
                ep.HasVideoRxSeq = true;
                ep.LastVideoRxSeq = seq;
            }
            Interlocked.Increment(ref ep.VideoFramesOk);
        }
        else
        {
            if (ep.HasAudioRxSeq && seq > ep.LastAudioRxSeq + 1)
                Interlocked.Add(ref ep.AudioFramesLost, seq - ep.LastAudioRxSeq - 1);
            if (!ep.HasAudioRxSeq || seq > ep.LastAudioRxSeq)
            {
                ep.HasAudioRxSeq = true;
                ep.LastAudioRxSeq = seq;
            }
            Interlocked.Increment(ref ep.AudioFramesOk);
        }
    }

    private void TriggerKeyframeRequestThrottled(ActiveCallEndpoint ep)
    {
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref ep.LastKeyframeReqTicks);
        if (now - prev >= 400 && Interlocked.CompareExchange(ref ep.LastKeyframeReqTicks, now, prev) == prev)
            KeyframeRequested?.Invoke(ep.CallId);
    }

    private async Task ReassemblyCleanupLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(80, ct).ConfigureAwait(false); }
            catch { break; }

            long now = Environment.TickCount64;
            foreach (var ep in _callsByTag.Values)
            {
                foreach (var kv in ep.Reassembly)
                {
                    if (now - kv.Value.CreatedTicks > 240)
                    {
                        if (ep.Reassembly.TryRemove(kv.Key, out var stale))
                        {
                            Interlocked.Increment(ref ep.ReassemblyDrops);
                            if (stale.StreamKind == MediaStreamKind.Video)
                            {
                                Interlocked.Increment(ref ep.VideoFramesLost);
                                _log("MEDIA-UDP", $"RX VIDEO fragment timeout drop: seq={stale.FrameSeq}, key={(stale.Flags & 1) != 0}, got={stale.ReceivedCount}/{stale.FragCount}, totalBytes={stale.TotalLength}");
                                TriggerKeyframeRequestThrottled(ep);
                            }
                            else
                            {
                                Interlocked.Increment(ref ep.AudioFramesLost);
                            }
                        }
                    }
                }
            }
        }
    }

    public static uint ComputeCallTag(string callId)
    {
        uint hash = 2166136261u;
        foreach (char c in callId)
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return hash == 0 ? 1u : hash;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
