using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Network;

public sealed class UdpDiscoveryService : IDisposable
{
    public static readonly IPAddress MulticastGroup = IPAddress.Parse("239.255.45.78");

    private sealed class PeerPathStatus
    {
        public string DeviceId { get; init; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public int DiscoveryPort { get; set; }
        public DateTime LastProbeUtc { get; set; } = DateTime.MinValue;
        public string? ActiveProbeId { get; set; }
        public bool ProbeSummaryPending { get; set; }
        public HashSet<string> BroadcastRxModes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> BroadcastTxAckedModes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool UnicastRxSeen { get; set; }
        public bool UnicastTxAcked { get; set; }
        public string? LastLoggedSummary { get; set; }
    }

    private readonly AppSettings _settings;
    private readonly Action<string, string> _log;
    private readonly ConcurrentDictionary<string, (string PacketType, DateTime ExpiresUtc)> _pendingSignals =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _broadcastTxStatus =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PeerPathStatus> _peerPathStatuses =
        new(StringComparer.OrdinalIgnoreCase);
    private UdpClient? _listener;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private Task? _broadcastTask;
    private long _jsonRxCount;
    private long _jsonBadCount;
    private long _rbRxCount;
    private long _lastJsonRx;
    private long _lastJsonBad;
    private long _lastRbRx;
    private bool _disposed;

    public (long DeltaJsonRx, long DeltaJsonBad, long DeltaRbRx) TakeRxCountersSnapshot()
    {
        long jr = Interlocked.Read(ref _jsonRxCount);
        long jb = Interlocked.Read(ref _jsonBadCount);
        long rr = Interlocked.Read(ref _rbRxCount);
        return (
            Math.Max(0, jr - Interlocked.Exchange(ref _lastJsonRx, jr)),
            Math.Max(0, jb - Interlocked.Exchange(ref _lastJsonBad, jb)),
            Math.Max(0, rr - Interlocked.Exchange(ref _lastRbRx, rr)));
    }

    public bool IsListening { get; private set; }
    public bool BroadcastEnabled { get; private set; }
    public bool MulticastJoined { get; private set; }
    public string? MulticastJoinError { get; private set; }
    public string? LastBindError { get; private set; }

    public event Action<PeerInfo>? PeerDiscovered;
    public event Action<string>? PeerOfflineSignaled;
    public event Action<DiscoveryPacket, IPEndPoint>? ReverseTcpRequested;
    public event Action<DiscoveryPacket, IPEndPoint>? UdpPunchRequested;
    public event Action<byte[], IPEndPoint>? RawBroadcastPacketReceived;

    public UdpDiscoveryService(AppSettings settings, Action<string, string> log)
    {
        _settings = settings;
        _log = log;
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        _broadcastTxStatus.Clear();
        MulticastJoined = false;
        MulticastJoinError = null;
        BroadcastEnabled = false;

        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            BroadcastEnabled = udp.EnableBroadcast;
            DisableUdpConnReset(udp.Client);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _settings.DiscoveryPort));

            try
            {
                udp.JoinMulticastGroup(MulticastGroup);
                MulticastJoined = true;
            }
            catch (Exception ex)
            {
                MulticastJoined = false;
                MulticastJoinError = ex.Message;
                _log("NET", $"Multicast({MulticastGroup}) join=FAILED: {ex.Message}");
            }

            _listener = udp;
            IsListening = true;
            LastBindError = null;
            _log("DISC", $"UDP Discovery listening on port {_settings.DiscoveryPort}");
            _log("NET", $"UDP Discovery socket: port={_settings.DiscoveryPort}, Bind=OK, EnableBroadcast={BroadcastEnabled}, Multicast({MulticastGroup})={(MulticastJoined ? "OK" : $"FAILED ({MulticastJoinError})")}");
        }
        catch (Exception ex)
        {
            IsListening = false;
            LastBindError = ex.Message;
            _log("DISC", $"Failed to bind UDP {_settings.DiscoveryPort}: {ex.Message}");

            // Fallback: ephemeral UDP client for outbound announcements even if port bind fails
            var fallback = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            BroadcastEnabled = fallback.EnableBroadcast;
            DisableUdpConnReset(fallback.Client);
            _listener = fallback;
            _log("NET", $"UDP Discovery socket: port={_settings.DiscoveryPort}, Bind=FAILED ({ex.Message}), FallbackEphemeral=OK, EnableBroadcast={BroadcastEnabled}, Multicast=SKIPPED");
        }

        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        _broadcastTask = Task.Run(() => BroadcastLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try
        {
            if (_listener is not null && IsListening)
            {
                var bye = CreateSelfPacket("BYE");
                SendBroadcastAsync(bye).Wait(300);
            }
        }
        catch
        {
            // Ignore shutdown broadcast errors
        }

        _cts?.Cancel();
        try { _listener?.Close(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _listener = null;
        IsListening = false;
    }

    public async Task AnnounceNowAsync()
    {
        await SendBroadcastAsync(CreateSelfPacket("ANNOUNCE")).ConfigureAwait(false);
        await ProbeKnownPeersAsync(force: true).ConfigureAwait(false);
    }

    public async Task SendRawToAsync(byte[] data, IPEndPoint endpoint)
    {
        var client = _listener;
        if (client is null) return;
        try
        {
            await client.SendAsync(data, data.Length, endpoint).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _log("BRUDP", $"Raw broadcast send to {endpoint} failed: {ex.Message}");
        }
    }

    public string GetBroadcastCapabilitySummary()
    {
        string txSummary = _broadcastTxStatus.IsEmpty
            ? "pending"
            : string.Join(", ", _broadcastTxStatus.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        return $"EnableBroadcast={BroadcastEnabled}, Multicast({MulticastGroup})={(MulticastJoined ? "OK" : $"FAILED({MulticastJoinError ?? "n/a"})")}, TX=[{txSummary}]";
    }

    public async Task ProbeKnownPeersAsync(bool force = false)
    {
        var now = DateTime.UtcNow;
        var minCooldown = force ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);

        foreach (var status in _peerPathStatuses.Values)
        {
            if (string.IsNullOrWhiteSpace(status.IpAddress) || status.DiscoveryPort <= 0)
                continue;
            if ((now - status.LastProbeUtc) < minCooldown)
                continue;

            _ = SendPathProbeAsync(status, force);
        }

        await Task.CompletedTask;
    }

    public void LogPeerPathStatuses()
    {
        if (_peerPathStatuses.IsEmpty)
        {
            _log("NET", "Peer Broadcast/Unicast reachability: (no peers discovered yet)");
            return;
        }

        foreach (var status in _peerPathStatuses.Values.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            string line;
            lock (status)
            {
                line = FormatPeerPathSummaryLocked(status);
            }
            _log("NET", line);
        }
    }

    public async Task SendReverseTcpRequestAsync(string targetDeviceId, string targetIp, int targetDiscoveryPort)
    {
        if (!string.IsNullOrWhiteSpace(targetDeviceId))
            _pendingSignals[targetDeviceId] = ("REV_TCP_REQ", DateTime.UtcNow.AddSeconds(5));

        var pkt = CreateSelfPacket("REV_TCP_REQ");
        pkt.TargetDeviceId = targetDeviceId;
        pkt.TargetTcpPort = _settings.TcpListenPort;
        pkt.TargetUdpPort = _settings.UdpTransportPort;

        await SendUnicastAsync(pkt, targetIp, targetDiscoveryPort).ConfigureAwait(false);
        await SendBroadcastAsync(pkt).ConfigureAwait(false);
    }

    public async Task SendUdpPunchRequestAsync(string targetDeviceId, string targetIp, int targetDiscoveryPort)
    {
        if (!string.IsNullOrWhiteSpace(targetDeviceId))
            _pendingSignals[targetDeviceId] = ("UDP_PUNCH_REQ", DateTime.UtcNow.AddSeconds(6));

        var pkt = CreateSelfPacket("UDP_PUNCH_REQ");
        pkt.TargetDeviceId = targetDeviceId;
        pkt.TargetUdpPort = _settings.UdpTransportPort;

        await SendUnicastAsync(pkt, targetIp, targetDiscoveryPort).ConfigureAwait(false);
        await SendBroadcastAsync(pkt).ConfigureAwait(false);
    }

    public async Task SendDisconnectNoticeAsync(string targetDeviceId, string targetIp, int targetDiscoveryPort)
    {
        ClearPendingConnectSignals(targetDeviceId);
        var pkt = CreateSelfPacket("DISCONNECT_NOTICE");
        pkt.TargetDeviceId = targetDeviceId;
        await SendUnicastAsync(pkt, targetIp, targetDiscoveryPort).ConfigureAwait(false);
        await SendBroadcastAsync(pkt).ConfigureAwait(false);
    }

    public event Action<string>? PeerDisconnectNotified;

    public void ClearPendingConnectSignals(string targetDeviceId)
    {
        if (!string.IsNullOrWhiteSpace(targetDeviceId))
            _pendingSignals.TryRemove(targetDeviceId, out _);
    }

    private DiscoveryPacket CreateSelfPacket(string type) => new()
    {
        PacketType = type,
        DeviceId = _settings.DeviceId,
        DisplayName = _settings.DisplayName,
        MachineName = Environment.MachineName,
        TcpPort = _settings.TcpListenPort,
        UdpTransportPort = _settings.UdpTransportPort,
        SupportsEncryption = true,
        PrefersEncryption = _settings.EnableEncryption,
        TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    };

    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        // Fast initial burst for quick discovery
        for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
        {
            await SendBroadcastAsync(CreateSelfPacket("ANNOUNCE")).ConfigureAwait(false);
            try { await Task.Delay(700, ct).ConfigureAwait(false); } catch { return; }
        }

        while (!ct.IsCancellationRequested)
        {
            await SendBroadcastAsync(CreateSelfPacket("ANNOUNCE")).ConfigureAwait(false);
            try { await Task.Delay(3500, ct).ConfigureAwait(false); } catch { break; }
        }
    }

    private async Task SendBroadcastAsync(DiscoveryPacket packet)
    {
        var client = _listener;
        if (client is null) return;

        var targets = new Dictionary<IPEndPoint, string>
        {
            [new IPEndPoint(IPAddress.Broadcast, _settings.DiscoveryPort)] = "LIMITED_BCAST",
            [new IPEndPoint(MulticastGroup, _settings.DiscoveryPort)] = "MULTICAST"
        };

        foreach (var nic in NetworkInterfacesHelper.GetActiveIPv4Endpoints())
        {
            var ep = new IPEndPoint(nic.BroadcastAddress, _settings.DiscoveryPort);
            targets.TryAdd(ep, "DIRECTED_BCAST");
        }

        foreach (var kv in targets)
        {
            var ep = kv.Key;
            string mode = kv.Value;
            packet.DeliveryMode = mode;
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(packet);
            string statusKey = $"{mode}({ep})";
            try
            {
                await client.SendAsync(data, data.Length, ep).ConfigureAwait(false);
                RecordBroadcastTxStatus(statusKey, "OK");
            }
            catch (SocketException sex)
            {
                RecordBroadcastTxStatus(statusKey, $"FAILED({sex.SocketErrorCode}: {sex.Message})");
            }
            catch (Exception ex)
            {
                RecordBroadcastTxStatus(statusKey, $"FAILED({ex.Message})");
            }
        }
    }

    private void RecordBroadcastTxStatus(string key, string status)
    {
        if (!_broadcastTxStatus.TryGetValue(key, out var prev) || !string.Equals(prev, status, StringComparison.Ordinal))
        {
            _broadcastTxStatus[key] = status;
            _log("NET", $"Broadcast TX {key}: {status}");
        }
    }

    private async Task<bool> SendUnicastAsync(DiscoveryPacket packet, string ip, int port)
    {
        var client = _listener;
        if (client is null) return false;
        if (!IPAddress.TryParse(ip, out var addr)) return false;

        packet.DeliveryMode = "UNICAST";
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(packet);
        try
        {
            await client.SendAsync(data, data.Length, new IPEndPoint(addr, port)).ConfigureAwait(false);
            return true;
        }
        catch (SocketException sex)
        {
            _log("DISC", $"Unicast {packet.PacketType} to {ip}:{port} failed ({sex.SocketErrorCode}): {sex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            _log("DISC", $"Unicast {packet.PacketType} to {ip}:{port} failed: {ex.Message}");
            return false;
        }
    }

    private async Task SendPathProbeAsync(PeerPathStatus status, bool force)
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        if (_disposed || ct.IsCancellationRequested) return;

        string probeId = Guid.NewGuid().ToString("N")[..8];
        string ip;
        int port;
        string displayName;

        lock (status)
        {
            var now = DateTime.UtcNow;
            var minCooldown = force ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);
            if ((now - status.LastProbeUtc) < minCooldown)
                return;

            status.LastProbeUtc = now;
            status.ActiveProbeId = probeId;
            status.ProbeSummaryPending = true;
            ip = status.IpAddress;
            port = status.DiscoveryPort;
            displayName = status.DisplayName;
        }

        // Send probe via both Unicast and Broadcast so we can detect symmetric & asymmetric blocks
        var uniProbe = CreateSelfPacket("PATH_PROBE");
        uniProbe.TargetDeviceId = status.DeviceId;
        uniProbe.ProbeId = probeId;
        bool uniSent = await SendUnicastAsync(uniProbe, ip, port).ConfigureAwait(false);
        if (!uniSent)
        {
            _log("NET", $"Peer {displayName} ({ip}) Unicast{port} probe TX=FAILED");
        }

        var bcastProbe = CreateSelfPacket("PATH_PROBE");
        bcastProbe.TargetDeviceId = status.DeviceId;
        bcastProbe.ProbeId = probeId;
        await SendBroadcastAsync(bcastProbe).ConfigureAwait(false);

        try
        {
            await Task.Delay(2500, ct).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        string? summaryToLog = null;
        lock (status)
        {
            if (status.ActiveProbeId == probeId && status.ProbeSummaryPending)
            {
                status.ProbeSummaryPending = false;
                string summary = FormatPeerPathSummaryLocked(status);
                if (force || !string.Equals(status.LastLoggedSummary, summary, StringComparison.Ordinal))
                {
                    status.LastLoggedSummary = summary;
                    summaryToLog = summary;
                }
            }
        }

        if (summaryToLog is not null)
            _log("NET", summaryToLog);
    }

    private PeerPathStatus GetOrUpdatePeerPathStatus(DiscoveryPacket packet, IPEndPoint remoteEp)
    {
        var status = _peerPathStatuses.GetOrAdd(packet.DeviceId, id => new PeerPathStatus { DeviceId = id });
        string mode = string.IsNullOrWhiteSpace(packet.DeliveryMode) ? "BCAST/MCAST(unknown)" : packet.DeliveryMode;
        lock (status)
        {
            status.DisplayName = string.IsNullOrWhiteSpace(packet.DisplayName) ? status.DisplayName : packet.DisplayName;
            status.IpAddress = remoteEp.Address.ToString();
            status.DiscoveryPort = remoteEp.Port;

            if (string.Equals(mode, "UNICAST", StringComparison.OrdinalIgnoreCase))
                status.UnicastRxSeen = true;
            else if (packet.PacketType is "ANNOUNCE" or "PATH_PROBE" or "PATH_PROBE_ACK")
                status.BroadcastRxModes.Add(mode);
        }
        return status;
    }

    private string FormatPeerPathSummaryLocked(PeerPathStatus status)
    {
        string bcastRx = status.BroadcastRxModes.Count > 0
            ? string.Join("+", status.BroadcastRxModes.OrderBy(x => x, StringComparer.Ordinal))
            : "none";
        string bcastTx = status.BroadcastTxAckedModes.Count > 0
            ? string.Join("+", status.BroadcastTxAckedModes.OrderBy(x => x, StringComparer.Ordinal))
            : "NO_ACK";
        string bcastOverall = (status.BroadcastRxModes.Count > 0 && status.BroadcastTxAckedModes.Count > 0)
            ? "OK"
            : (status.BroadcastRxModes.Count > 0 ? "RX_ONLY/NO_ACK" : (status.BroadcastTxAckedModes.Count > 0 ? "TX_ONLY" : "NO_REPLY"));

        string uniTx = status.UnicastTxAcked ? "OK" : "NO_ACK";
        string uniRx = status.UnicastRxSeen ? "OK" : "none";
        string uniOverall = (status.UnicastTxAcked && status.UnicastRxSeen)
            ? "OK"
            : (status.UnicastTxAcked ? "TX_OK/RX_BLOCKED" : (status.UnicastRxSeen ? "RX_OK/TX_NO_ACK" : "NO_REPLY"));

        return $"Peer {status.DisplayName} ({status.IpAddress}:{status.DiscoveryPort}) status: Broadcast={bcastOverall} (TX=[{bcastTx}], RX=[{bcastRx}]) | Unicast{status.DiscoveryPort}={uniOverall} (TX={uniTx}, RX={uniRx})";
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        var localIps = NetworkInterfacesHelper.GetLocalIPv4Addresses();
        while (!ct.IsCancellationRequested)
        {
            var client = _listener;
            if (client is null) break;

            try
            {
                var result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length >= 2 && result.Buffer[0] == (byte)'R' && result.Buffer[1] == (byte)'B')
                {
                    Interlocked.Increment(ref _rbRxCount);
                    RawBroadcastPacketReceived?.Invoke(result.Buffer, result.RemoteEndPoint);
                    continue;
                }
                if (result.Buffer.Length == 0 || result.Buffer[0] != (byte)'{')
                {
                    Interlocked.Increment(ref _jsonBadCount);
                    continue;
                }

                Interlocked.Increment(ref _jsonRxCount);
                var packet = JsonSerializer.Deserialize<DiscoveryPacket>(result.Buffer);
                if (packet is null || packet.Magic != "AILS_DISC_V1")
                    continue;

                // Ignore packets from ourselves
                if (string.Equals(packet.DeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (localIps.Contains(result.RemoteEndPoint.Address) && packet.TcpPort == _settings.TcpListenPort)
                    continue;

                var pathStatus = GetOrUpdatePeerPathStatus(packet, result.RemoteEndPoint);

                switch (packet.PacketType)
                {
                    case "ANNOUNCE":
                        var peer = new PeerInfo
                        {
                            DeviceId = packet.DeviceId,
                            DisplayName = packet.DisplayName,
                            MachineName = packet.MachineName,
                            IpAddress = result.RemoteEndPoint.Address.ToString(),
                            TcpPort = packet.TcpPort,
                            UdpTransportPort = packet.UdpTransportPort,
                            SupportsEncryption = packet.SupportsEncryption,
                            PrefersEncryption = packet.PrefersEncryption,
                            IsOnline = true,
                            LastSeenUtc = DateTime.UtcNow
                        };
                        PeerDiscovered?.Invoke(peer);

                        // Trigger Broadcast vs Unicast reachability probe on first sight (and periodically)
                        if ((DateTime.UtcNow - pathStatus.LastProbeUtc) >= TimeSpan.FromSeconds(30))
                            _ = SendPathProbeAsync(pathStatus, force: false);

                        // If we are waiting to wake this peer, reply directly to its outbound ANNOUNCE endpoint
                        // (leverages Windows Firewall's stateful broadcast-reply window)
                        if (_pendingSignals.TryGetValue(packet.DeviceId, out var pending))
                        {
                            if (pending.ExpiresUtc > DateTime.UtcNow)
                            {
                                var reply = CreateSelfPacket(pending.PacketType);
                                reply.TargetDeviceId = packet.DeviceId;
                                reply.TargetTcpPort = _settings.TcpListenPort;
                                reply.TargetUdpPort = _settings.UdpTransportPort;
                                _ = SendUnicastAsync(reply, result.RemoteEndPoint.Address.ToString(), result.RemoteEndPoint.Port);
                            }
                            else
                            {
                                _pendingSignals.TryRemove(packet.DeviceId, out _);
                            }
                        }
                        break;

                    case "BYE":
                        _peerPathStatuses.TryRemove(packet.DeviceId, out _);
                        PeerOfflineSignaled?.Invoke(packet.DeviceId);
                        break;

                    case "REV_TCP_REQ":
                        if (!string.IsNullOrWhiteSpace(packet.TargetDeviceId) &&
                            !string.Equals(packet.TargetDeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                            break;
                        ReverseTcpRequested?.Invoke(packet, result.RemoteEndPoint);
                        break;

                    case "UDP_PUNCH_REQ":
                        if (!string.IsNullOrWhiteSpace(packet.TargetDeviceId) &&
                            !string.Equals(packet.TargetDeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                            break;
                        UdpPunchRequested?.Invoke(packet, result.RemoteEndPoint);
                        break;

                    case "DISCONNECT_NOTICE":
                        if (!string.IsNullOrWhiteSpace(packet.TargetDeviceId) &&
                            !string.Equals(packet.TargetDeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                            break;
                        PeerDisconnectNotified?.Invoke(packet.DeviceId);
                        break;

                    case "PATH_PROBE":
                        if (!string.IsNullOrWhiteSpace(packet.TargetDeviceId) &&
                            !string.Equals(packet.TargetDeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                            break;
                        // Reply via both Unicast AND Broadcast echoing ReceivedDeliveryMode
                        // so requester can diagnose symmetric & asymmetric blocks.
                        var ackUni = CreateSelfPacket("PATH_PROBE_ACK");
                        ackUni.TargetDeviceId = packet.DeviceId;
                        ackUni.ProbeId = packet.ProbeId;
                        ackUni.ReceivedDeliveryMode = packet.DeliveryMode;
                        _ = SendUnicastAsync(ackUni, result.RemoteEndPoint.Address.ToString(), result.RemoteEndPoint.Port);

                        var ackBcast = CreateSelfPacket("PATH_PROBE_ACK");
                        ackBcast.TargetDeviceId = packet.DeviceId;
                        ackBcast.ProbeId = packet.ProbeId;
                        ackBcast.ReceivedDeliveryMode = packet.DeliveryMode;
                        _ = SendBroadcastAsync(ackBcast);
                        break;

                    case "PATH_PROBE_ACK":
                        if (!string.IsNullOrWhiteSpace(packet.TargetDeviceId) &&
                            !string.Equals(packet.TargetDeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                            break;
                        string? updatedSummary = null;
                        lock (pathStatus)
                        {
                            if (!string.IsNullOrWhiteSpace(packet.ReceivedDeliveryMode))
                            {
                                if (string.Equals(packet.ReceivedDeliveryMode, "UNICAST", StringComparison.OrdinalIgnoreCase))
                                    pathStatus.UnicastTxAcked = true;
                                else
                                    pathStatus.BroadcastTxAckedModes.Add(packet.ReceivedDeliveryMode);
                            }

                            // If we already logged an earlier summary and just received new positive evidence, log the updated status
                            if (!pathStatus.ProbeSummaryPending)
                            {
                                string s = FormatPeerPathSummaryLocked(pathStatus);
                                if (!string.Equals(pathStatus.LastLoggedSummary, s, StringComparison.Ordinal))
                                {
                                    pathStatus.LastLoggedSummary = s;
                                    updatedSummary = s;
                                }
                            }
                        }
                        if (updatedSummary is not null)
                            _log("NET", updatedSummary);
                        break;
                }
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
                    _log("DISC", $"Receive warning: {ex.Message}");
                try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    internal static void DisableUdpConnReset(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            const int SioUdpConnReset = -1744830452;
            socket.IOControl((IOControlCode)SioUdpConnReset, [0, 0, 0, 0], null);
        }
        catch
        {
            // Ignore if unsupported
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _cts?.Dispose();
    }
}
