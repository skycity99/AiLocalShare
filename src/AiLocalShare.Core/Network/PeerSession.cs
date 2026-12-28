using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using AiLocalShare.Core.Crypto;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Network;

public sealed class PeerSession : IDisposable
{
    private sealed record QueuedOutboundFrame(FrameType Type, byte[] Payload, bool Encrypt, int Priority);

    private readonly Stream _stream;
    private readonly IDisposable _underlyingTransport;
    private readonly AppSettings _settings;
    private readonly DeviceIdentity? _localIdentity;
    private readonly Action<string, string> _log;
    private readonly SessionCrypto _crypto = new();
    private readonly CancellationTokenSource _cts = new();

    // Priority channels: high priority (chat, control, ping) vs normal (file chunks + file done)
    private readonly Channel<QueuedOutboundFrame> _highPriorityOut = Channel.CreateUnbounded<QueuedOutboundFrame>();
    private readonly Channel<QueuedOutboundFrame> _normalPriorityOut = Channel.CreateBounded<QueuedOutboundFrame>(
        new BoundedChannelOptions(12) { FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim _outSignal = new(0);

    private Task? _sendLoopTask;
    private Task? _recvLoopTask;
    private Task? _heartbeatTask;
    private long _lastPingSentMs;
    private DateTime _lastInboundUtc = DateTime.UtcNow;
    private HelloPayload? _pendingInboundHelloAck;
    private long _encryptedFramesSent;
    private long _encryptedFramesReceived;
    private volatile bool _isAlive = true;
    private bool _disposed;

    public long EncryptedFramesSent => Interlocked.Read(ref _encryptedFramesSent);
    public long EncryptedFramesReceived => Interlocked.Read(ref _encryptedFramesReceived);

    public string RemoteDeviceId { get; private set; } = string.Empty;
    public string RemoteDisplayName { get; private set; } = string.Empty;
    public string RemoteMachineName { get; private set; } = string.Empty;
    public string RemoteIpAddress { get; set; } = string.Empty;
    public int RemoteMediaUdpPort { get; private set; }
    public int RemoteMediaTcpPort { get; private set; }
    public TransportMode Mode { get; }
    public bool IsEncrypted { get; private set; }
    public bool ForceEncryption => Mode == TransportMode.UdpBroadcast;
    public string CipherName => IsEncrypted ? "ECDH-P256 + AES-256-GCM" : "Plaintext";
    public string? SafetyCode => _crypto.SafetyCode;
    public string? RemoteIdentityFingerprint { get; private set; }
    public string? RemoteIdentityPublicKeySpkiBase64 { get; private set; }
    public bool IsIdentityAuthenticated { get; private set; }
    public string? BroadcastRouteLabel => _underlyingTransport is BroadcastUdpStream br ? br.RouteLabel : null;
    public bool IsAlive => _isAlive
        && (_underlyingTransport is not ReliableUdpStream rudp || !rudp.IsClosed)
        && (_underlyingTransport is not BroadcastUdpStream br || !br.IsClosed);
    public DateTime CreatedUtc { get; } = DateTime.UtcNow;
    public int RttMs { get; private set; } = -1;
    public DateTime LastHeartbeatUtc => _lastInboundUtc;

    public MediaPacketCrypto? CreateMediaCrypto() => IsEncrypted ? _crypto.CreateMediaCrypto() : null;

    public (int Cwnd, int RtoMs, long Sent, long Retransmitted) RudpStats =>
        _underlyingTransport switch
        {
            ReliableUdpStream rudp => (rudp.Cwnd, rudp.CurrentRtoMs, rudp.PacketsSent, rudp.PacketsRetransmitted),
            BroadcastUdpStream br => (br.Cwnd, br.CurrentRtoMs, br.PacketsSent, br.PacketsRetransmitted),
            _ => (0, 0, 0, 0)
        };

    public UdpStreamPerfSnapshot? TakeUdpPerfSnapshot() =>
        _underlyingTransport switch
        {
            ReliableUdpStream rudp => rudp.GetPerfSnapshotAndResetInterval(),
            BroadcastUdpStream br => br.GetPerfSnapshotAndResetInterval(),
            _ => null
        };

    public event Func<PeerSession, FrameType, byte[], Task>? FrameReceived;
    public event Action<PeerSession>? StatsUpdated;
    public event Action<PeerSession, string?>? Disconnected;

    public PeerSession(
        Stream stream,
        IDisposable underlyingTransport,
        TransportMode mode,
        AppSettings settings,
        Action<string, string> log,
        DeviceIdentity? localIdentity = null)
    {
        _stream = stream;
        _underlyingTransport = underlyingTransport;
        Mode = mode;
        _settings = settings;
        _log = log;
        _localIdentity = localIdentity;
    }

    private HelloPayload CreateLocalHello(string sessionSalt)
    {
        string? idPub = _localIdentity?.PublicKeySpkiBase64;
        string? idSig = _localIdentity is not null
            ? Convert.ToBase64String(_localIdentity.SignEphemeralKey(_settings.DeviceId, _crypto.LocalPublicKeySpki))
            : null;

        return new HelloPayload
        {
            DeviceId = _settings.DeviceId,
            DisplayName = _settings.DisplayName,
            MachineName = Environment.MachineName,
            TcpPort = _settings.TcpListenPort,
            UdpTransportPort = _settings.UdpTransportPort,
            MediaUdpPort = _settings.MediaUdpPort,
            MediaTcpPort = _settings.MediaTcpPort,
            SupportsEncryption = true,
            EnableEncryption = _settings.EnableEncryption || ForceEncryption,
            SessionSalt = sessionSalt,
            PublicKeySpkiBase64 = Convert.ToBase64String(_crypto.LocalPublicKeySpki),
            IdentityPublicKeySpkiBase64 = idPub,
            EphemeralKeySignatureBase64 = idSig
        };
    }

    private void ApplyRemoteHelloAndDeriveKeys(HelloPayload remoteHello, string salt)
    {
        RemoteDeviceId = remoteHello.DeviceId;
        RemoteDisplayName = remoteHello.DisplayName;
        RemoteMachineName = remoteHello.MachineName;
        RemoteMediaUdpPort = remoteHello.MediaUdpPort > 0 ? remoteHello.MediaUdpPort : _settings.MediaUdpPort;
        RemoteMediaTcpPort = remoteHello.MediaTcpPort > 0 ? remoteHello.MediaTcpPort : _settings.MediaTcpPort;

        bool remoteCanEncrypt = remoteHello.SupportsEncryption && !string.IsNullOrWhiteSpace(remoteHello.PublicKeySpkiBase64);
        if (ForceEncryption && !remoteCanEncrypt)
        {
            _log("SEC", $"KeyExchange=FAILED (broadcast requires public key), Peer={remoteHello.DisplayName}, Mode={Mode}");
            throw new CryptographicException($"Broadcast/Multicast transport requires AES-256-GCM encryption, but peer {remoteHello.DisplayName} did not provide a public key.");
        }

        byte[]? remotePub = remoteCanEncrypt ? Convert.FromBase64String(remoteHello.PublicKeySpkiBase64!) : null;
        byte[]? remoteIdPub = null;
        IsIdentityAuthenticated = false;
        RemoteIdentityFingerprint = null;
        RemoteIdentityPublicKeySpkiBase64 = null;

        if (!string.IsNullOrWhiteSpace(remoteHello.IdentityPublicKeySpkiBase64))
        {
            if (remotePub is null || string.IsNullOrWhiteSpace(remoteHello.EphemeralKeySignatureBase64))
            {
                _log("SEC", $"KeyExchange=FAILED (missing ephemeral key signature), Peer={remoteHello.DisplayName}, Mode={Mode}");
                throw new CryptographicException($"Peer {remoteHello.DisplayName} sent an identity key without a valid ephemeral key signature.");
            }

            remoteIdPub = Convert.FromBase64String(remoteHello.IdentityPublicKeySpkiBase64);
            byte[] sigBytes = Convert.FromBase64String(remoteHello.EphemeralKeySignatureBase64);
            if (!DeviceIdentity.VerifyEphemeralKey(remoteIdPub, remoteHello.DeviceId, remotePub, sigBytes))
            {
                _log("SEC", $"KeyExchange=FAILED (invalid ECDSA signature — possible spoofing/MITM), Peer={remoteHello.DisplayName}, Mode={Mode}");
                throw new CryptographicException($"Identity key signature verification FAILED for {remoteHello.DisplayName} — possible spoofing or MITM.");
            }

            RemoteIdentityPublicKeySpkiBase64 = remoteHello.IdentityPublicKeySpkiBase64;
            RemoteIdentityFingerprint = DeviceIdentity.ComputeFingerprint(remoteIdPub);
            IsIdentityAuthenticated = true;
        }

        bool useEncryption = (ForceEncryption || _settings.EnableEncryption || remoteHello.EnableEncryption) && remoteCanEncrypt;

        if (ForceEncryption && (!_settings.EnableEncryption || !remoteHello.EnableEncryption))
        {
            _log("SEC", $"Enforcing mandatory AES-256-GCM encryption on Broadcast/Multicast session with {remoteHello.DisplayName}.");
        }
        else if (_settings.EnableEncryption && !remoteHello.EnableEncryption)
        {
            _log("SEC", $"Peer {remoteHello.DisplayName} requested plaintext while local encryption is ON; upgrading session to AES-256-GCM.");
        }

        if (useEncryption && remotePub is not null)
        {
            _crypto.DeriveSessionKeys(
                remotePub,
                _settings.DeviceId,
                remoteHello.DeviceId,
                salt,
                _localIdentity?.PublicKeySpki,
                remoteIdPub);
            IsEncrypted = true;
            string authLabel = IsIdentityAuthenticated
                ? $"OK(FP={DeviceIdentity.FormatShortFingerprint(RemoteIdentityFingerprint)})"
                : "NO(legacy-peer)";
            _log("SEC", $"KeyExchange=OK ({CipherName}), IdAuth={authLabel}, SAS={SafetyCode}, Peer={RemoteDisplayName}, Mode={Mode}");
        }
        else
        {
            IsEncrypted = false;
            _log("SEC", $"KeyExchange=SKIPPED (Plaintext), Peer={RemoteDisplayName}, Mode={Mode}");
        }
    }

    /// <summary>
    /// Reads inbound HELLO and derives keys without sending HelloAck yet,
    /// allowing the caller to run blocked/preference/tie-break checks before accepting.
    /// </summary>
    public async Task<HelloPayload> ReadInboundHelloAsync(CancellationToken ct)
    {
        var helloFrame = await FrameCodec.ReadFrameAsync(_stream, ct).ConfigureAwait(false)
            ?? throw new EndOfStreamException("Peer closed connection before HELLO.");
        if (helloFrame.Type != FrameType.Hello)
            throw new InvalidDataException($"Expected HELLO, got {helloFrame.Type}");
        var remoteHello = FrameCodec.DeserializeJson<HelloPayload>(helloFrame.Payload)
            ?? throw new InvalidDataException("Invalid HELLO payload.");

        string salt = string.IsNullOrWhiteSpace(remoteHello.SessionSalt)
            ? Guid.NewGuid().ToString("N")
            : remoteHello.SessionSalt;

        _pendingInboundHelloAck = CreateLocalHello(salt);
        ApplyRemoteHelloAndDeriveKeys(remoteHello, salt);
        return remoteHello;
    }

    public async Task CompleteInboundHandshakeAsync(CancellationToken ct)
    {
        var ack = _pendingInboundHelloAck ?? CreateLocalHello(Guid.NewGuid().ToString("N"));
        _pendingInboundHelloAck = null;
        await SendRawFrameDirectAsync(FrameType.HelloAck, FrameFlags.HighPriority, FrameCodec.SerializeJson(ack), ct).ConfigureAwait(false);
        StartLoops();
    }

    public async Task<HelloPayload> PerformHandshakeAsync(bool isInitiator, CancellationToken ct)
    {
        if (!isInitiator)
        {
            var remote = await ReadInboundHelloAsync(ct).ConfigureAwait(false);
            await CompleteInboundHandshakeAsync(ct).ConfigureAwait(false);
            return remote;
        }

        string localSalt = Guid.NewGuid().ToString("N");
        var localHello = CreateLocalHello(localSalt);

        await SendRawFrameDirectAsync(FrameType.Hello, FrameFlags.HighPriority, FrameCodec.SerializeJson(localHello), ct).ConfigureAwait(false);
        var ackFrame = await FrameCodec.ReadFrameAsync(_stream, ct).ConfigureAwait(false)
            ?? throw new EndOfStreamException("Peer closed connection during HELLO handshake.");
        if (ackFrame.Type != FrameType.HelloAck && ackFrame.Type != FrameType.Hello)
            throw new InvalidDataException($"Unexpected handshake frame {ackFrame.Type}");
        var remoteHello = FrameCodec.DeserializeJson<HelloPayload>(ackFrame.Payload)
            ?? throw new InvalidDataException("Invalid HELLO payload.");

        // If both peers sent HELLO simultaneously (e.g. concurrent RUDP), pick smaller DeviceId's salt deterministically
        string salt = ackFrame.Type == FrameType.Hello
            ? (string.CompareOrdinal(_settings.DeviceId, remoteHello.DeviceId) <= 0
                ? localSalt
                : (string.IsNullOrWhiteSpace(remoteHello.SessionSalt) ? localSalt : remoteHello.SessionSalt))
            : (string.IsNullOrWhiteSpace(remoteHello.SessionSalt) ? localSalt : remoteHello.SessionSalt);

        ApplyRemoteHelloAndDeriveKeys(remoteHello, salt);
        StartLoops();
        return remoteHello;
    }

    private void StartLoops()
    {
        _sendLoopTask = Task.Run(() => SendLoopAsync(_cts.Token));
        _recvLoopTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(_cts.Token));
    }

    public ValueTask SendControlAsync<T>(FrameType type, T payload, CancellationToken ct = default)
    {
        byte[] json = FrameCodec.SerializeJson(payload);
        return EnqueueHighPriorityAsync(type, json, ct);
    }

    public ValueTask SendHighPriorityBytesAsync(FrameType type, byte[] payload, CancellationToken ct = default) =>
        EnqueueHighPriorityAsync(type, payload, ct);

    public async ValueTask SendFileChunkAsync(byte[] chunkPayload, CancellationToken ct = default)
    {
        await _normalPriorityOut.Writer.WriteAsync(new QueuedOutboundFrame(FrameType.FileChunk, chunkPayload, IsEncrypted, 1), ct).ConfigureAwait(false);
        _outSignal.Release();
    }

    /// <summary>
    /// Enqueues a file-stream-ordered control frame (such as FileDone) behind any pending FileChunks.
    /// </summary>
    public async ValueTask SendFileOrderedControlAsync<T>(FrameType type, T payload, CancellationToken ct = default)
    {
        byte[] json = FrameCodec.SerializeJson(payload);
        await _normalPriorityOut.Writer.WriteAsync(new QueuedOutboundFrame(type, json, IsEncrypted, 1), ct).ConfigureAwait(false);
        _outSignal.Release();
    }

    private ValueTask EnqueueHighPriorityAsync(FrameType type, byte[] payload, CancellationToken ct)
    {
        _highPriorityOut.Writer.TryWrite(new QueuedOutboundFrame(type, payload, IsEncrypted, 0));
        _outSignal.Release();
        return ValueTask.CompletedTask;
    }

    private async Task SendRawFrameDirectAsync(FrameType type, FrameFlags flags, byte[] payload, CancellationToken ct)
    {
        byte[] frame = FrameCodec.SerializeFrame(type, flags, payload);
        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Always drain high priority first so chat never stalls behind file chunks
                if (_highPriorityOut.Reader.TryRead(out var hi))
                {
                    await WriteQueuedFrameAsync(hi, ct).ConfigureAwait(false);
                    continue;
                }

                if (_normalPriorityOut.Reader.TryRead(out var norm))
                {
                    await WriteQueuedFrameAsync(norm, ct).ConfigureAwait(false);
                    continue;
                }

                await _outSignal.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            CloseWithReason($"Send error: {ex.Message}");
        }
    }

    private async Task WriteQueuedFrameAsync(QueuedOutboundFrame item, CancellationToken ct)
    {
        FrameFlags flags = item.Priority == 0 ? FrameFlags.HighPriority : FrameFlags.None;
        byte[] body = item.Payload;

        if (item.Encrypt && _crypto.IsEstablished)
        {
            flags |= FrameFlags.Encrypted;
            Span<byte> aad = stackalloc byte[1];
            aad[0] = (byte)item.Type;
            body = _crypto.Encrypt(item.Payload, aad);
            if (Interlocked.Increment(ref _encryptedFramesSent) == 1)
                _log("SEC", $"KeyUsage TX=ACTIVE (AES-256-GCM, firstFrame={item.Type}, encBytes={body.Length}), Peer={RemoteDisplayName}");
        }

        byte[] serialized = FrameCodec.SerializeFrame(item.Type, flags, body);
        await _stream.WriteAsync(serialized, ct).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await FrameCodec.ReadFrameAsync(_stream, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    CloseWithReason("Remote closed connection.");
                    break;
                }

                _lastInboundUtc = DateTime.UtcNow;

                byte[] payload = frame.Payload;
                if ((frame.Flags & FrameFlags.Encrypted) != 0)
                {
                    if (!_crypto.IsEstablished)
                    {
                        _log("SEC", $"KeyUsage RX=FAILED (encrypted frame {frame.Type} before key derivation), Peer={RemoteDisplayName}");
                        throw new CryptographicException("Received encrypted frame before key derivation.");
                    }
                    byte[] aad = [(byte)frame.Type];
                    try
                    {
                        payload = _crypto.Decrypt(payload, aad);
                    }
                    catch (Exception ex)
                    {
                        _log("SEC", $"KeyUsage RX=DECRYPT_FAILED (frame={frame.Type}, err={ex.Message}), Peer={RemoteDisplayName}");
                        throw;
                    }
                    if (Interlocked.Increment(ref _encryptedFramesReceived) == 1)
                        _log("SEC", $"KeyUsage RX=ACTIVE (AES-256-GCM, firstFrame={frame.Type}, decBytes={payload.Length}), Peer={RemoteDisplayName}");
                }
                else if (IsEncrypted && frame.Type is not (FrameType.Ping or FrameType.Pong))
                {
                    _log("SEC", $"KeyUsage RX=REJECTED_PLAINTEXT (frame={frame.Type} on encrypted session), Peer={RemoteDisplayName}");
                    throw new CryptographicException($"Rejected unencrypted frame {frame.Type} on encrypted session.");
                }

                if (frame.Type == FrameType.Ping)
                {
                    await EnqueueHighPriorityAsync(FrameType.Pong, payload, ct).ConfigureAwait(false);
                    continue;
                }

                if (frame.Type == FrameType.Pong)
                {
                    if (payload.Length == 8)
                    {
                        long sentMs = BinaryPrimitives.ReadInt64BigEndian(payload);
                        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        RttMs = (int)Math.Max(0, nowMs - sentMs);
                        StatsUpdated?.Invoke(this);
                    }
                    continue;
                }

                if (FrameReceived is not null)
                    await FrameReceived.Invoke(this, frame.Type, payload).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            CloseWithReason($"Receive error: {ex.Message}");
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        _lastInboundUtc = DateTime.UtcNow;
        while (!ct.IsCancellationRequested && IsAlive)
        {
            try
            {
                // Send immediate initial Ping on first iteration, then every 5s
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _lastPingSentMs = nowMs;
                var buf = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(buf, _lastPingSentMs);
                await EnqueueHighPriorityAsync(FrameType.Ping, buf, ct).ConfigureAwait(false);

                await Task.Delay(5000, ct).ConfigureAwait(false);

                if ((DateTime.UtcNow - _lastInboundUtc).TotalSeconds >= 15)
                {
                    _log("PING", $"Keep-alive timeout for {RemoteDisplayName} (no Pong for 15s)");
                    CloseWithReason("Keep-alive timeout (no Pong response)");
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }
        }
    }

    private void CloseWithReason(string? reason)
    {
        if (!_isAlive) return;
        _isAlive = false;
        _cts.Cancel();
        try
        {
            if (_underlyingTransport is TcpClient tcp && tcp.Connected)
                tcp.Client.Shutdown(SocketShutdown.Both);
        }
        catch { }
        try { _stream.Dispose(); } catch { }
        try { _underlyingTransport.Dispose(); } catch { }
        Disconnected?.Invoke(this, reason);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseWithReason(null);
        _cts.Dispose();
        _outSignal.Dispose();
        _crypto.Dispose();
    }
}
