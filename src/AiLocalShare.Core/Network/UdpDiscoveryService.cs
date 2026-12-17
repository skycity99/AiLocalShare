using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Network;

public sealed class UdpDiscoveryService : IDisposable
{
    public static readonly IPAddress MulticastGroup = IPAddress.Parse("239.255.45.78");

    private readonly AppSettings _settings;
    private readonly Action<string, string> _log;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string PacketType, DateTime ExpiresUtc)> _pendingSignals =
        new(StringComparer.OrdinalIgnoreCase);
    private UdpClient? _listener;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private Task? _broadcastTask;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public string? LastBindError { get; private set; }

    public event Action<PeerInfo>? PeerDiscovered;
    public event Action<string>? PeerOfflineSignaled;
    public event Action<DiscoveryPacket, IPEndPoint>? ReverseTcpRequested;
    public event Action<DiscoveryPacket, IPEndPoint>? UdpPunchRequested;

    public UdpDiscoveryService(AppSettings settings, Action<string, string> log)
    {
        _settings = settings;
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
            udp.EnableBroadcast = true;
            DisableUdpConnReset(udp.Client);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _settings.DiscoveryPort));

            try
            {
                udp.JoinMulticastGroup(MulticastGroup);
            }
            catch (Exception ex)
            {
                _log("DISC", $"Multicast join skipped: {ex.Message}");
            }

            _listener = udp;
            IsListening = true;
            LastBindError = null;
            _log("DISC", $"UDP Discovery listening on port {_settings.DiscoveryPort}");
        }
        catch (Exception ex)
        {
            IsListening = false;
            LastBindError = ex.Message;
            _log("DISC", $"Failed to bind UDP {_settings.DiscoveryPort}: {ex.Message}");

            // Fallback: ephemeral UDP client for outbound announcements even if port bind fails
            var fallback = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            DisableUdpConnReset(fallback.Client);
            _listener = fallback;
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

        byte[] data = JsonSerializer.SerializeToUtf8Bytes(packet);
        var targets = new HashSet<IPEndPoint>
        {
            new(IPAddress.Broadcast, _settings.DiscoveryPort),
            new(MulticastGroup, _settings.DiscoveryPort)
        };

        foreach (var nic in NetworkInterfacesHelper.GetActiveIPv4Endpoints())
            targets.Add(new IPEndPoint(nic.BroadcastAddress, _settings.DiscoveryPort));

        foreach (var ep in targets)
        {
            try
            {
                await client.SendAsync(data, data.Length, ep).ConfigureAwait(false);
            }
            catch
            {
                // Some virtual NICs reject broadcast; skip silently
            }
        }
    }

    private async Task SendUnicastAsync(DiscoveryPacket packet, string ip, int port)
    {
        var client = _listener;
        if (client is null) return;
        if (!IPAddress.TryParse(ip, out var addr)) return;

        byte[] data = JsonSerializer.SerializeToUtf8Bytes(packet);
        try
        {
            await client.SendAsync(data, data.Length, new IPEndPoint(addr, port)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("DISC", $"Unicast {packet.PacketType} to {ip}:{port} failed: {ex.Message}");
        }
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
                var packet = JsonSerializer.Deserialize<DiscoveryPacket>(result.Buffer);
                if (packet is null || packet.Magic != "AILS_DISC_V1")
                    continue;

                // Ignore packets from ourselves
                if (string.Equals(packet.DeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (localIps.Contains(result.RemoteEndPoint.Address) && packet.TcpPort == _settings.TcpListenPort)
                    continue;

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
