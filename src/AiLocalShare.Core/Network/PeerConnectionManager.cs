using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Network;

public sealed class PeerConnectionManager : IDisposable
{
    private readonly AppSettings _settings;
    private readonly UdpDiscoveryService _discovery;
    private readonly ReliableUdpTransport _rudp;
    private readonly Action<string, string> _log;

    private readonly ConcurrentDictionary<string, PeerSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _connectLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PeerSession>> _pendingReverseTcp = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PeerInfo> _knownPeers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _blockedPeerIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sessionLock = new();

    private TcpListener? _tcpListener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Task? _tcpReprobeTask;
    private bool _disposed;

    public bool IsTcpListening { get; private set; }
    public int BoundTcpPort { get; private set; }
    public string? LastTcpListenError { get; private set; }

    public event Action<PeerSession>? SessionEstablished;
    public event Action<PeerSession>? SessionStatsUpdated;
    public event Action<string, TransportMode, string?>? SessionClosed;
    public event Func<PeerSession, FrameType, byte[], Task>? FrameReceived;

    public PeerConnectionManager(
        AppSettings settings,
        UdpDiscoveryService discovery,
        ReliableUdpTransport rudp,
        Action<string, string> log)
    {
        _settings = settings;
        _discovery = discovery;
        _rudp = rudp;
        _log = log;

        _discovery.ReverseTcpRequested += OnReverseTcpRequested;
        _discovery.UdpPunchRequested += OnUdpPunchRequested;
        _rudp.IncomingSession += OnIncomingRudpSession;
    }

    public void RegisterOrUpdatePeer(PeerInfo peer)
    {
        _knownPeers[peer.DeviceId] = peer;
    }

    public PeerSession? GetActiveSession(string deviceId)
    {
        if (_sessions.TryGetValue(deviceId, out var session) && session.IsAlive)
            return session;
        return null;
    }

    public void SetPeerManuallyDisconnected(string deviceId, bool disconnected)
    {
        if (disconnected)
            _blockedPeerIds[deviceId] = 1;
        else
            _blockedPeerIds.TryRemove(deviceId, out _);
    }

    public async Task DisconnectPeerAsync(string deviceId)
    {
        _blockedPeerIds[deviceId] = 1;
        _discovery.ClearPendingConnectSignals(deviceId);

        if (_knownPeers.TryGetValue(deviceId, out var known) && !string.IsNullOrWhiteSpace(known.IpAddress))
        {
            _ = _discovery.SendDisconnectNoticeAsync(deviceId, known.IpAddress, _settings.DiscoveryPort);
        }

        PeerSession? session;
        lock (_sessionLock)
        {
            if (!_sessions.TryRemove(deviceId, out session))
                session = null;
            else
                DetachSessionEvents(session);
        }

        if (session is not null)
        {
            _log("CONN", $"Manually disconnecting session with {session.RemoteDisplayName}");
            try
            {
                using var sendTimeout = new CancellationTokenSource(250);
                await session.SendControlAsync(FrameType.DisconnectNotice, new { reason = "user" }, sendTimeout.Token).ConfigureAwait(false);
                await Task.Delay(50).ConfigureAwait(false);
            }
            catch { }
            session.Dispose();
            SessionClosed?.Invoke(deviceId, session.Mode, "Manually disconnected");
        }
    }

    public void CloseSessionByRemoteNotice(PeerSession session, string reason)
    {
        bool removed = false;
        lock (_sessionLock)
        {
            if (_sessions.TryGetValue(session.RemoteDeviceId, out var current) && ReferenceEquals(current, session))
            {
                _sessions.TryRemove(session.RemoteDeviceId, out _);
                DetachSessionEvents(session);
                removed = true;
            }
        }

        if (removed)
        {
            _log("CONN", $"Closing session with {session.RemoteDisplayName}: {reason}");
            session.Dispose();
            SessionClosed?.Invoke(session.RemoteDeviceId, session.Mode, reason);
        }
    }

    public void CloseSessionByDeviceIdFromRemoteNotice(string deviceId, string reason)
    {
        PeerSession? session;
        lock (_sessionLock)
        {
            if (!_sessions.TryRemove(deviceId, out session))
                session = null;
            else
                DetachSessionEvents(session);
        }

        if (session is not null)
        {
            _log("CONN", $"Closing session with {session.RemoteDisplayName}: {reason}");
            session.Dispose();
            SessionClosed?.Invoke(deviceId, session.Mode, reason);
        }
    }

    public void DisconnectPeer(string deviceId) => _ = DisconnectPeerAsync(deviceId);

    public PeerSession? FindSessionByEndpoint(string ipAddress, int tcpPort, int udpPort)
    {
        foreach (var kv in _sessions)
        {
            if (!kv.Value.IsAlive) continue;
            if (_knownPeers.TryGetValue(kv.Key, out var known) &&
                string.Equals(known.IpAddress, ipAddress, StringComparison.OrdinalIgnoreCase) &&
                (known.TcpPort == tcpPort || known.UdpTransportPort == udpPort))
            {
                return kv.Value;
            }
        }
        return null;
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();

        try
        {
            var listener = new TcpListener(IPAddress.Any, _settings.TcpListenPort);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start();
            _tcpListener = listener;
            BoundTcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            IsTcpListening = true;
            LastTcpListenError = null;
            _log("TCP", $"TCP Listener active on port {BoundTcpPort}");
        }
        catch (Exception ex)
        {
            LastTcpListenError = ex.Message;
            _log("TCP", $"Preferred port {_settings.TcpListenPort} unavailable ({ex.Message}); trying ephemeral port.");
            try
            {
                var fallback = new TcpListener(IPAddress.Any, 0);
                fallback.Start();
                _tcpListener = fallback;
                BoundTcpPort = ((IPEndPoint)fallback.LocalEndpoint).Port;
                _settings.TcpListenPort = BoundTcpPort;
                IsTcpListening = true;
            }
            catch (Exception ex2)
            {
                IsTcpListening = false;
                LastTcpListenError = ex2.Message;
                _log("TCP", $"TCP Listener completely blocked: {ex2.Message}");
            }
        }

        if (_tcpListener is not null)
            _acceptTask = Task.Run(() => AcceptTcpLoopAsync(_cts.Token));

        _tcpReprobeTask = Task.Run(() => PeriodicTcpUpgradeLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _tcpListener?.Stop(); } catch { }
        _tcpListener = null;
        IsTcpListening = false;

        foreach (var kv in _sessions)
            kv.Value.Dispose();
        _sessions.Clear();
    }

    /// <summary>
    /// Ensures an active bidirectional session to <paramref name="peer"/>.
    /// Strategy:
    /// 1) Try outbound TCP connect AND simultaneously ask peer via UDP to reverse-connect via TCP.
    /// 2) Whichever TCP connection succeeds becomes the single bidirectional stream.
    /// 3) If BOTH TCP directions fail (strict firewalls on both sides), punch UDP & connect via Reliable UDP.
    /// </summary>
    private bool MatchesTransportPreference(PeerSession session) => _settings.TransportPreference switch
    {
        TransportPreference.ForceUdp => session.Mode == TransportMode.UdpReliable,
        TransportPreference.TcpOnly => session.Mode is TransportMode.TcpOutbound or TransportMode.TcpInbound,
        _ => true
    };

    private PeerSession? FindReusableSession(PeerInfo peer)
    {
        if (_sessions.TryGetValue(peer.DeviceId, out var existing) && existing.IsAlive && MatchesTransportPreference(existing))
            return existing;

        if (peer.IsManual)
        {
            var byEp = FindSessionByEndpoint(peer.IpAddress, peer.TcpPort, peer.UdpTransportPort);
            if (byEp is not null && MatchesTransportPreference(byEp))
                return byEp;
        }

        return null;
    }

    public async Task<PeerSession> EnsureConnectedAsync(PeerInfo peer, CancellationToken ct = default)
    {
        RegisterOrUpdatePeer(peer);

        if (FindReusableSession(peer) is { } fastExisting)
            return fastExisting;

        var gate = _connectLocks.GetOrAdd(peer.DeviceId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (FindReusableSession(peer) is { } lockedExisting)
                return lockedExisting;

            _log("CONN", $"Connecting to {peer.EffectiveName} ({peer.IpAddress}) [Mode={_settings.TransportPreference}]...");

            if (_settings.TransportPreference == TransportPreference.ForceUdp)
            {
                _log("CONN", $"ForceUdp enabled; connecting to {peer.EffectiveName} directly via Reliable UDP.");
                return await ConnectReliableUdpAsync(peer, ct).ConfigureAwait(false);
            }

            // 1. Prepare reverse-TCP waiter in case peer connects inbound to us
            var revTcs = new TaskCompletionSource<PeerSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingReverseTcp[peer.DeviceId] = revTcs;

            // Send UDP reverse-TCP request (unicast + broadcast/multicast + ANNOUNCE-reply fallback)
            _ = _discovery.SendReverseTcpRequestAsync(peer.DeviceId, peer.IpAddress, _settings.DiscoveryPort);

            // 2. Simultaneously try outbound TCP to peer
            using var tcpWaitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tcpWaitCts.CancelAfter(TimeSpan.FromMilliseconds(3200));
            using var connectOnlyCts = CancellationTokenSource.CreateLinkedTokenSource(tcpWaitCts.Token);
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeCts.CancelAfter(TimeSpan.FromMilliseconds(4500));

            var outboundTask = TryConnectTcpOutboundAsync(peer, connectOnlyCts.Token, handshakeCts.Token, respectBlockedPeerIds: false);
            var reverseWaitTask = WaitReverseTcpAsync(revTcs.Task, tcpWaitCts.Token);

            var winner = await Task.WhenAny(outboundTask, reverseWaitTask).ConfigureAwait(false);
            if (winner == outboundTask)
            {
                var outSession = await outboundTask.ConfigureAwait(false);
                if (outSession is not null)
                {
                    _pendingReverseTcp.TryRemove(peer.DeviceId, out _);
                    return GetActiveSession(peer.DeviceId) ?? outSession;
                }

                // Outbound failed; give reverse TCP remaining time in the 3.2s window
                var revSession = await reverseWaitTask.ConfigureAwait(false);
                if (revSession is not null)
                {
                    _pendingReverseTcp.TryRemove(peer.DeviceId, out _);
                    return GetActiveSession(peer.DeviceId) ?? revSession;
                }
            }
            else
            {
                var revSession = await reverseWaitTask.ConfigureAwait(false);
                if (revSession is not null)
                {
                    // Only cancel pre-connect; let any already-connected outbound handshake finish tie-breaker cleanly on both sides
                    connectOnlyCts.Cancel();
                    await outboundTask.ConfigureAwait(false);
                    _pendingReverseTcp.TryRemove(peer.DeviceId, out _);
                    return GetActiveSession(peer.DeviceId) ?? revSession;
                }

                var outSession = await outboundTask.ConfigureAwait(false);
                if (outSession is not null)
                {
                    _pendingReverseTcp.TryRemove(peer.DeviceId, out _);
                    return GetActiveSession(peer.DeviceId) ?? outSession;
                }
            }

            _pendingReverseTcp.TryRemove(peer.DeviceId, out _);

            var alreadyActive = GetActiveSession(peer.DeviceId)
                ?? (peer.IsManual ? FindSessionByEndpoint(peer.IpAddress, peer.TcpPort, peer.UdpTransportPort) : null);
            if (alreadyActive is not null)
                return alreadyActive;

            if (_settings.TransportPreference == TransportPreference.TcpOnly)
                throw new InvalidOperationException("TCP-only transport is configured, and both outbound and inbound TCP connections failed.");

            // 3. Both TCP directions failed! Fallback to Reliable UDP with firewall hole-punching
            _log("CONN", $"Both TCP directions blocked for {peer.EffectiveName}; falling back to Reliable UDP.");
            return await ConnectReliableUdpAsync(peer, ct).ConfigureAwait(false);
        }
        finally
        {
            _discovery.ClearPendingConnectSignals(peer.DeviceId);
            gate.Release();
        }
    }

    private Task<PeerSession?> TryConnectTcpOutboundAsync(PeerInfo peer, CancellationToken connectCt) =>
        TryConnectTcpOutboundAsync(peer, connectCt, connectCt, respectBlockedPeerIds: true);

    private async Task<PeerSession?> TryConnectTcpOutboundAsync(PeerInfo peer, CancellationToken connectCt, CancellationToken handshakeCt, bool respectBlockedPeerIds = true)
    {
        if (peer.TcpPort <= 0 || !IPAddress.TryParse(peer.IpAddress, out var addr))
            return null;

        var tcp = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            ConfigureTcpSocket(tcp);
            await tcp.ConnectAsync(addr, peer.TcpPort, connectCt).ConfigureAwait(false);

            var session = new PeerSession(tcp.GetStream(), tcp, TransportMode.TcpOutbound, _settings, _log)
            {
                RemoteIpAddress = peer.IpAddress
            };
            await session.PerformHandshakeAsync(isInitiator: true, handshakeCt).ConfigureAwait(false);

            if (_settings.TransportPreference == TransportPreference.ForceUdp)
            {
                session.Dispose();
                return null;
            }

            if (respectBlockedPeerIds &&
                (_blockedPeerIds.ContainsKey(session.RemoteDeviceId) || _blockedPeerIds.ContainsKey(peer.DeviceId)))
            {
                session.Dispose();
                return null;
            }

            if (!respectBlockedPeerIds)
                _blockedPeerIds.TryRemove(session.RemoteDeviceId, out _);

            return RegisterSession(session);
        }
        catch (Exception ex)
        {
            tcp.Dispose();
            _log("TCP", $"Outbound TCP to {peer.IpAddress}:{peer.TcpPort} failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<PeerSession?> WaitReverseTcpAsync(Task<PeerSession> revTask, CancellationToken ct)
    {
        try
        {
            return await revTask.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task<PeerSession> ConnectReliableUdpAsync(PeerInfo peer, CancellationToken ct)
    {
        if (!IPAddress.TryParse(peer.IpAddress, out var addr) || peer.UdpTransportPort <= 0)
            throw new InvalidOperationException($"Invalid UDP endpoint for peer {peer.EffectiveName}");

        var remoteEp = new IPEndPoint(addr, peer.UdpTransportPort);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (FindReusableSession(peer) is { } existing)
                return existing;

            // Send hole-punch packets from our bound transport port + ask peer via Discovery to punch back
            await _rudp.SendPunchAsync(remoteEp).ConfigureAwait(false);
            await _discovery.SendUdpPunchRequestAsync(peer.DeviceId, peer.IpAddress, _settings.DiscoveryPort).ConfigureAwait(false);
            await Task.Delay(80, ct).ConfigureAwait(false);
            await _rudp.SendPunchAsync(remoteEp).ConfigureAwait(false);

            if (FindReusableSession(peer) is { } existingAfterPunch)
                return existingAfterPunch;

            // If peer just started an inbound RUDP handshake on this endpoint, give OnIncomingRudpSession a brief window to register it cleanly
            if (_rudp.HasLiveInboundStream(remoteEp))
            {
                for (int w = 0; w < 24 && !ct.IsCancellationRequested; w++)
                {
                    await Task.Delay(25, ct).ConfigureAwait(false);
                    if (FindReusableSession(peer) is { } inboundReady)
                        return inboundReady;
                    if (!_rudp.HasLiveInboundStream(remoteEp))
                        break;
                }
            }

            using var rudpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            rudpCts.CancelAfter(TimeSpan.FromSeconds(5));

            ReliableUdpStream? stream = null;
            PeerSession? session = null;
            try
            {
                stream = await _rudp.ConnectAsync(remoteEp, rudpCts.Token).ConfigureAwait(false);
                session = new PeerSession(stream, stream, TransportMode.UdpReliable, _settings, _log)
                {
                    RemoteIpAddress = peer.IpAddress
                };
                await session.PerformHandshakeAsync(isInitiator: true, rudpCts.Token).ConfigureAwait(false);

                return RegisterSession(session);
            }
            catch (Exception) when (!ct.IsCancellationRequested && attempt == 0)
            {
                if (session is not null) session.Dispose();
                else stream?.Dispose();

                await Task.Delay(150, ct).ConfigureAwait(false);
                if (FindReusableSession(peer) is { } existingAfterRetry)
                    return existingAfterRetry;
            }
        }

        throw new InvalidOperationException($"Reliable UDP connection to {peer.EffectiveName} failed.");
    }

    private async Task AcceptTcpLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _tcpListener is not null)
        {
            try
            {
                var client = await _tcpListener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = HandleIncomingTcpClientAsync(client, ct);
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
                    _log("TCP", $"Accept warning: {ex.Message}");
            }
        }
    }

    private async Task HandleIncomingTcpClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            ConfigureTcpSocket(client);
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hsCts.CancelAfter(TimeSpan.FromSeconds(5));

            var session = new PeerSession(client.GetStream(), client, TransportMode.TcpInbound, _settings, _log)
            {
                RemoteIpAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty
            };
            var hello = await session.ReadInboundHelloAsync(hsCts.Token).ConfigureAwait(false);

            if (_settings.TransportPreference == TransportPreference.ForceUdp)
            {
                _log("TCP", $"Rejected inbound TCP from {hello.DisplayName} (ForceUdp mode active).");
                session.Dispose();
                return;
            }

            if (_blockedPeerIds.ContainsKey(hello.DeviceId))
            {
                _log("TCP", $"Rejected inbound connect from {hello.DisplayName} (manually disconnected).");
                session.Dispose();
                return;
            }

            if (!CanAcceptInboundSession(session))
            {
                _log("TCP", $"Rejected duplicate inbound TCP from {hello.DisplayName} before HelloAck (tie-breaker).");
                session.Dispose();
                return;
            }

            await session.CompleteInboundHandshakeAsync(hsCts.Token).ConfigureAwait(false);

            var active = RegisterSession(session);
            if (!active.IsAlive)
                return;

            if (_pendingReverseTcp.TryGetValue(hello.DeviceId, out var waiter))
                waiter.TrySetResult(active);
        }
        catch (Exception ex)
        {
            client.Dispose();
            _log("TCP", $"Incoming handshake failed: {ex.Message}");
        }
    }

    private async void OnReverseTcpRequested(DiscoveryPacket packet, IPEndPoint remoteEp)
    {
        try
        {
            if (_settings.TransportPreference == TransportPreference.ForceUdp)
                return;
            if (_blockedPeerIds.ContainsKey(packet.DeviceId))
                return;
            if (_sessions.TryGetValue(packet.DeviceId, out var existing) && existing.IsAlive)
                return;

            int targetPort = packet.TargetTcpPort > 0 ? packet.TargetTcpPort : packet.TcpPort;
            var peer = new PeerInfo
            {
                DeviceId = packet.DeviceId,
                DisplayName = packet.DisplayName,
                MachineName = packet.MachineName,
                IpAddress = remoteEp.Address.ToString(),
                TcpPort = targetPort,
                UdpTransportPort = packet.UdpTransportPort,
                IsOnline = true
            };

            _log("TCP", $"Received REV_TCP_REQ from {peer.EffectiveName} ({peer.IpAddress}:{targetPort}); attempting reverse TCP connect.");
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
            await TryConnectTcpOutboundAsync(peer, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Expected if firewall also blocks outbound or peer already connected
        }
    }

    private async void OnUdpPunchRequested(DiscoveryPacket packet, IPEndPoint remoteEp)
    {
        try
        {
            int targetPort = packet.TargetUdpPort > 0 ? packet.TargetUdpPort : packet.UdpTransportPort;
            if (targetPort <= 0) return;
            var targetEp = new IPEndPoint(remoteEp.Address, targetPort);
            _log("RUDP", $"Received UDP_PUNCH_REQ from {packet.DisplayName}; punching {targetEp}");
            await _rudp.SendPunchAsync(targetEp).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async void OnIncomingRudpSession(IPEndPoint remoteEp, ReliableUdpStream stream)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var session = new PeerSession(stream, stream, TransportMode.UdpReliable, _settings, _log)
            {
                RemoteIpAddress = remoteEp.Address.ToString()
            };
            var hello = await session.ReadInboundHelloAsync(cts.Token).ConfigureAwait(false);
            if (_blockedPeerIds.ContainsKey(hello.DeviceId))
            {
                _log("RUDP", $"Rejected inbound RUDP from {hello.DisplayName} (manually disconnected).");
                session.Dispose();
                return;
            }

            if (!CanAcceptInboundSession(session))
            {
                _log("RUDP", $"Rejected duplicate inbound RUDP from {hello.DisplayName} before HelloAck.");
                session.Dispose();
                return;
            }

            await session.CompleteInboundHandshakeAsync(cts.Token).ConfigureAwait(false);
            RegisterSession(session);
        }
        catch (Exception ex)
        {
            _log("RUDP", $"Incoming RUDP handshake failed: {ex.Message}");
            stream.Dispose();
        }
    }

    private bool ShouldPreferNewSession(PeerSession existing, PeerSession newSession)
    {
        if (!existing.IsAlive)
            return true;

        // Upgrade Reliable UDP -> TCP automatically if a TCP connection succeeds
        if (existing.Mode == TransportMode.UdpReliable && newSession.Mode is TransportMode.TcpInbound or TransportMode.TcpOutbound)
            return true;

        if (newSession.Mode == TransportMode.UdpReliable && existing.Mode is TransportMode.TcpInbound or TransportMode.TcpOutbound)
            return _settings.TransportPreference == TransportPreference.ForceUdp
                || (DateTime.UtcNow - existing.LastHeartbeatUtc).TotalSeconds >= 10;

        // If existing session is >=3s old, peer reconnected/restarted -> replace with newSession
        if ((DateTime.UtcNow - existing.CreatedUtc).TotalSeconds >= 3.0)
            return true;

        // Tie-breaker ONLY for simultaneous TCP open (<3s): smaller DeviceId's outbound wins
        if (newSession.Mode is TransportMode.TcpOutbound or TransportMode.TcpInbound &&
            existing.Mode is TransportMode.TcpOutbound or TransportMode.TcpInbound &&
            newSession.Mode != existing.Mode)
        {
            bool localSmaller = string.CompareOrdinal(_settings.DeviceId, newSession.RemoteDeviceId) < 0;
            return (localSmaller && newSession.Mode == TransportMode.TcpOutbound) ||
                   (!localSmaller && newSession.Mode == TransportMode.TcpInbound);
        }

        // Same-mode RUDP reconnect on newly accepted stream: keep newer stream only if existing looks stale
        return false;
    }

    private bool CanAcceptInboundSession(PeerSession candidate)
    {
        lock (_sessionLock)
        {
            if (!_sessions.TryGetValue(candidate.RemoteDeviceId, out var existing))
                return true;
            return ShouldPreferNewSession(existing, candidate);
        }
    }

    private PeerSession RegisterSession(PeerSession newSession)
    {
        PeerSession winner;
        PeerSession? toDispose = null;

        lock (_sessionLock)
        {
            if (_sessions.TryGetValue(newSession.RemoteDeviceId, out var existing))
            {
                if (ShouldPreferNewSession(existing, newSession))
                {
                    if (existing.IsAlive && existing.Mode == TransportMode.UdpReliable &&
                        newSession.Mode is TransportMode.TcpInbound or TransportMode.TcpOutbound)
                    {
                        _log("CONN", $"Upgrading {newSession.RemoteDisplayName} from Reliable UDP to {newSession.Mode}!");
                    }
                    else if (existing.IsAlive && (DateTime.UtcNow - existing.CreatedUtc).TotalSeconds >= 3.0)
                    {
                        _log("CONN", $"Replacing previous session for {newSession.RemoteDisplayName} after reconnect.");
                    }

                    DetachSessionEvents(existing);
                    _sessions[newSession.RemoteDeviceId] = newSession;
                    winner = newSession;
                    toDispose = existing;
                }
                else
                {
                    winner = existing;
                    toDispose = newSession;
                }
            }
            else
            {
                _sessions[newSession.RemoteDeviceId] = newSession;
                winner = newSession;
            }

            if (ReferenceEquals(winner, newSession))
            {
                newSession.FrameReceived += OnSessionFrameReceived;
                newSession.StatsUpdated += OnSessionStatsUpdated;
                newSession.Disconnected += OnSessionDisconnected;
            }
        }

        toDispose?.Dispose();

        if (ReferenceEquals(winner, newSession))
        {
            _discovery.ClearPendingConnectSignals(newSession.RemoteDeviceId);
            _log("CONN", $"Session ready with {newSession.RemoteDisplayName} via {newSession.Mode} ({newSession.CipherName})");
            SessionEstablished?.Invoke(newSession);
        }

        if (winner.IsAlive)
        {
            if (_pendingReverseTcp.TryGetValue(winner.RemoteDeviceId, out var directWaiter))
                directWaiter.TrySetResult(winner);

            if (!string.IsNullOrWhiteSpace(winner.RemoteIpAddress))
            {
                foreach (var kv in _pendingReverseTcp)
                {
                    if (_knownPeers.TryGetValue(kv.Key, out var known) &&
                        known.IsManual &&
                        string.Equals(known.IpAddress, winner.RemoteIpAddress, StringComparison.OrdinalIgnoreCase))
                    {
                        kv.Value.TrySetResult(winner);
                    }
                }
            }
        }

        return winner;
    }

    private void DetachSessionEvents(PeerSession session)
    {
        session.FrameReceived -= OnSessionFrameReceived;
        session.StatsUpdated -= OnSessionStatsUpdated;
        session.Disconnected -= OnSessionDisconnected;
    }

    private static void ConfigureTcpSocket(TcpClient client)
    {
        client.NoDelay = true;
        try
        {
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
            client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);
            client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch
        {
            // Ignore on platforms/sockets that don't support extended keepalive options
        }
    }

    private void OnSessionStatsUpdated(PeerSession session) =>
        SessionStatsUpdated?.Invoke(session);

    private Task OnSessionFrameReceived(PeerSession session, FrameType type, byte[] payload) =>
        FrameReceived is not null ? FrameReceived.Invoke(session, type, payload) : Task.CompletedTask;

    private void OnSessionDisconnected(PeerSession session, string? reason)
    {
        bool removed = false;
        lock (_sessionLock)
        {
            if (_sessions.TryGetValue(session.RemoteDeviceId, out var current) && ReferenceEquals(current, session))
            {
                _sessions.TryRemove(session.RemoteDeviceId, out _);
                DetachSessionEvents(session);
                removed = true;
            }
        }

        if (removed)
            SessionClosed?.Invoke(session.RemoteDeviceId, session.Mode, reason);
    }

    private async Task PeriodicTcpUpgradeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            if (_settings.TransportPreference != TransportPreference.Auto)
                continue;

            foreach (var kv in _sessions)
            {
                if (kv.Value.Mode == TransportMode.UdpReliable && _knownPeers.TryGetValue(kv.Key, out var peer))
                {
                    try
                    {
                        using var probeCts = new CancellationTokenSource(1800);
                        await TryConnectTcpOutboundAsync(peer, probeCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _discovery.ReverseTcpRequested -= OnReverseTcpRequested;
        _discovery.UdpPunchRequested -= OnUdpPunchRequested;
        _rudp.IncomingSession -= OnIncomingRudpSession;
        Stop();
        _cts?.Dispose();
    }
}
