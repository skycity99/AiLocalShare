using System.Collections.Concurrent;
using System.Net;
using AiLocalShare.Core.Crypto;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;
using AiLocalShare.Core.Storage;
using AiLocalShare.Core.Transfers;
using AiLocalShare.Core.Whiteboard;

namespace AiLocalShare.Core;

public sealed class LanMessengerEngine : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly DeviceIdentity _identity;
    private readonly UdpDiscoveryService _discovery;
    private readonly ReliableUdpTransport _rudp;
    private readonly BroadcastUdpTransport _broadcastUdp;
    private readonly PeerConnectionManager _connManager;
    private readonly FileTransferManager _transfers;
    private readonly MediaTransportService _mediaTransport;
    private readonly SqliteDatabaseStore _db;
    private readonly AppDebugLogger _fileLogger;
    private readonly WhiteboardSyncManager _whiteboards = new();

    private readonly ConcurrentDictionary<string, PeerInfo> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<ChatMessage>> _chatCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _autoReconnectPeers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _manuallyDisconnectedPeers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<DiagnosticEvent> _diagnostics = new();
    private readonly Timer _offlineSweepTimer;
    private readonly Timer _perfLogTimer;
    private long _lastDiscPerfTicks = Environment.TickCount64;
    private bool _disposed;

    public AppSettings Settings { get; }
    public string LocalIdentityFingerprint => _identity.ShortFingerprint;
    public string DatabasePath => _db.DatabasePath;
    public AppDebugLogger FileLogger => _fileLogger;

    public bool IsUdpDiscoveryListening => _discovery.IsListening;
    public bool IsTcpListening => _connManager.IsTcpListening;
    public int BoundTcpPort => _connManager.BoundTcpPort;
    public int BoundUdpTransportPort => _rudp.BoundPort;
    public int BoundMediaUdpPort => _mediaTransport.BoundUdpPort;
    public int BoundMediaTcpPort => _mediaTransport.BoundTcpPort;
    public string? DiscoveryError => _discovery.LastBindError;
    public string? TcpListenError => _connManager.LastTcpListenError;

    public MediaTransportService MediaTransport => _mediaTransport;

    public event Action<PeerInfo>? PeerUpdated;
    public event Action<string, string>? PeerMerged; // oldManualId, realDeviceId
    public event Action<ChatMessage>? MessageReceived;
    public event Action<ChatMessage>? MessageQueued;
    public event Action<string, string>? MessageStateChanged; // peerId, messageId
    public event Action<string, string>? MessageDelivered; // peerId, messageId
    public event Action<string, string>? MessageRecalled; // peerId, messageId
    public event Action<string, string>? MessageDeletedLocally; // peerId, messageId
    public event Action<string, string>? MessageReactionUpdated; // peerId, messageId
    public event Action<string, string>? MessageEdited; // peerId, messageId
    public event Action<string, string>? MessagePinUpdated; // peerId, messageId
    public event Action<string, bool>? PeerTypingChanged;
    public event Action<FileTransferItem>? TransferAdded;
    public event Action<FileTransferItem>? TransferUpdated;
    public event Action<FileTransferItem>? IncomingApprovalRequired;
    public event Action<DiagnosticEvent>? DiagnosticLogged;
    public event Action<string, WhiteboardOpMessage>? WhiteboardOpReceived;
    public event Action<string, WhiteboardSnapshotMessage>? WhiteboardSnapshotReceived;
    public event Action<string, WhiteboardCursorPayload>? WhiteboardCursorReceived;
    public event Action<string, WhiteboardAssetPayload>? WhiteboardAssetReceived;
    public event Action<string, CallInvitePayload>? CallInviteReceived;
    public event Action<string, CallAcceptPayload>? CallAccepted;
    public event Action<string, CallRejectPayload>? CallRejected;
    public event Action<string, CallHangupPayload>? CallEnded;
    public event Action<string, CallMediaStatePayload>? CallMediaStateReceived;
    public event Action<string, CallConfigUpdatePayload>? CallConfigUpdated;
    public event Action<string, CallKeyframeReqPayload>? CallKeyframeRequested;
    public event Action<string, CallAnnotateOpPayload>? CallAnnotateOpReceived;
    public event Action<string, CallAnnotateClearPayload>? CallAnnotateClearReceived;
    public event Action<string, GameInvitePayload>? GameInviteReceived;
    public event Action<string, GameAcceptPayload>? GameAccepted;
    public event Action<string, GameRejectPayload>? GameRejected;
    public event Action<string, GameStartPayload>? GameStarted;
    public event Action<string, GameStateSyncPayload>? GameStateSyncReceived;
    public event Action<string, GameAttackPayload>? GameAttackReceived;
    public event Action<string, GameEventPayload>? GameEventReceived;
    public event Action<string, GameRematchPayload>? GameRematchReceived;
    public event Action<string, GameLeavePayload>? GameLeaveReceived;
    public event Action<string, GameRoomUpdatePayload>? GameRoomUpdateReceived;

    private sealed class StateSyncSlot
    {
        public GameStateSyncPayload? PendingKeyframe;
        public GameStateSyncPayload? LatestDelta;
        public bool Sending;
    }
    private readonly ConcurrentDictionary<string, StateSyncSlot> _gameStateSyncSlots = new(StringComparer.OrdinalIgnoreCase);

    public WhiteboardDocument GetWhiteboard(string peerDeviceId) => _whiteboards.GetOrCreateBoard(peerDeviceId);

    public LanMessengerEngine(SettingsService? settingsService = null)
    {
        _settingsService = settingsService ?? new SettingsService();
        Settings = _settingsService.Load();

        string logDir = _settingsService.IsCustomDirectory
            ? Path.Combine(_settingsService.DataDirectory, "logs")
            : Path.Combine(AppContext.BaseDirectory, "logs");
        _fileLogger = new AppDebugLogger(logDir, Settings.EnableDebugLog);
        _db = new SqliteDatabaseStore(_settingsService.DataDirectory);
        _identity = DeviceIdentity.LoadOrCreate(_settingsService.DataDirectory);
        _discovery = new UdpDiscoveryService(Settings, LogDiagnostic);
        _rudp = new ReliableUdpTransport(Settings.UdpTransportPort, LogDiagnostic);
        _broadcastUdp = new BroadcastUdpTransport(
            Settings.DeviceId,
            Settings.DiscoveryPort,
            _discovery.SendRawToAsync,
            () => Settings.BroadcastRateLimitKBps,
            LogDiagnostic,
            getTuning: () => BroadcastRudpTuning.FromSettings(Settings));
        _discovery.RawBroadcastPacketReceived += _broadcastUdp.ProcessIncomingDatagram;
        _connManager = new PeerConnectionManager(Settings, _discovery, _rudp, LogDiagnostic, _broadcastUdp, _identity);
        _transfers = new FileTransferManager(Settings, LogDiagnostic);
        _mediaTransport = new MediaTransportService(Settings.MediaUdpPort, Settings.MediaTcpPort, LogDiagnostic);

        _discovery.PeerDiscovered += OnPeerDiscovered;
        _discovery.PeerOfflineSignaled += OnPeerOfflineSignaled;
        _discovery.PeerDisconnectNotified += OnRemoteDisconnectNotified;
        _connManager.SessionEstablished += OnSessionEstablished;
        _connManager.SessionStatsUpdated += OnSessionStatsUpdated;
        _connManager.SessionClosed += OnSessionClosed;
        _connManager.FrameReceived += OnFrameReceived;
        _transfers.TransferAdded += OnTransferAdded;
        _transfers.TransferUpdated += OnTransferUpdated;
        _transfers.IncomingApprovalRequired += item => IncomingApprovalRequired?.Invoke(item);

        // Load previously known peers from SQLite (offline until discovered)
        foreach (var cached in _db.LoadCachedPeers())
        {
            ApplySavedPeerPreferences(cached);
            _peers[cached.DeviceId] = cached;
            _connManager.RegisterOrUpdatePeer(cached);
        }

        foreach (string manual in Settings.ManualPeers)
            AddOrUpdateManualPeerInternal(manual);

        _offlineSweepTimer = new Timer(_ => SweepStalePeers(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        _perfLogTimer = new Timer(_ => SampleAndLogUdpPerf(forceLog: false), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
    }

    public void Start()
    {
        _rudp.Start();
        Settings.UdpTransportPort = _rudp.BoundPort;
        _mediaTransport.Start();
        Settings.MediaUdpPort = _mediaTransport.BoundUdpPort;
        Settings.MediaTcpPort = _mediaTransport.BoundTcpPort;
        _connManager.Start();
        _discovery.Start();
        _broadcastUdp.Start();
        LogDiagnostic("SYS", $"Engine started. DeviceId={Settings.DeviceId}, Name={Settings.DisplayName}, DB={_db.DatabasePath}");
        LogNetworkCapabilitySummary("startup");
    }

    public void LogNetworkCapabilitySummary(string reason = "status")
    {
        var nics = NetworkInterfacesHelper.GetActiveIPv4Endpoints();
        string nicSummary = nics.Count == 0
            ? "none"
            : string.Join(" | ", nics.Select(n => $"{n.InterfaceName}({n.InterfaceType}) IP={n.Address} Mask={n.SubnetMask} Bcast={n.BroadcastAddress}"));

        LogDiagnostic("NET", $"[{reason}] Interfaces: {nicSummary}");
        var bt = _broadcastUdp.GetTuning();
        LogDiagnostic("NET", $"[{reason}] Broadcast: {_discovery.GetBroadcastCapabilitySummary()}, BroadcastRudp={(_broadcastUdp.IsRunning ? "OK" : "OFF")}(RateLimit={_broadcastUdp.GetClampedRateLimitKBps()}KB/s, cwnd={bt.MinCwnd}/{bt.InitialCwnd}/{bt.MaxCwnd}, rto={bt.MinRtoMs}-{bt.MaxRtoMs}ms, margin={bt.RtoMarginMs}ms)");
        LogDiagnostic("NET", $"[{reason}] Unicast: DiscoveryUdp={Settings.DiscoveryPort}({(_discovery.IsListening ? "OK" : $"ERR:{_discovery.LastBindError}")}), Tcp={BoundTcpPort}({(_connManager.IsTcpListening ? "OK" : $"ERR:{_connManager.LastTcpListenError}")}), RudpUdp={BoundUdpTransportPort}({(_rudp.IsListening ? "OK" : $"ERR:{_rudp.LastError}")}, EnableBroadcast={_rudp.BroadcastEnabled}), MediaUdp={BoundMediaUdpPort}, MediaTcp={BoundMediaTcpPort}, Preference={Settings.TransportPreference}");

        if (string.Equals(reason, "refresh", StringComparison.OrdinalIgnoreCase))
        {
            _ = _discovery.ProbeKnownPeersAsync(force: true);
            _discovery.LogPeerPathStatuses();

            var activeSessions = _connManager.GetActiveSessions();
            if (activeSessions.Count == 0)
            {
                LogDiagnostic("SEC", $"[{reason}] KeyStatus: (no active sessions, LocalFP={LocalIdentityFingerprint})");
            }
            else
            {
                foreach (var s in activeSessions)
                {
                    string trustStr = _peers.TryGetValue(s.RemoteDeviceId, out var p) ? p.TrustState.ToString() : "Unknown";
                    LogDiagnostic("SEC", $"[{reason}] Peer {s.RemoteDisplayName}: KeyExchange={(s.IsEncrypted ? "OK" : "PLAIN")}({s.CipherName}), IdAuth={(s.IsIdentityAuthenticated ? "OK" : "NO")}, SAS={s.SafetyCode ?? "n/a"}, Trust={trustStr}, KeyUsage(TX={s.EncryptedFramesSent}, RX={s.EncryptedFramesReceived})");
                }
            }

            SampleAndLogUdpPerf(forceLog: true);
        }
    }

    public void SampleAndLogUdpPerf(bool forceLog = false)
    {
        if (_disposed) return;
        if (!forceLog && !_fileLogger.IsEnabled && DiagnosticLogged is null)
            return;

        // 1. Active RUDP & Broadcast RUDP streams (every 3s ONLY when there is traffic, or immediately on refresh)
        foreach (var s in _connManager.GetActiveSessions())
        {
            if (s.Mode is not (TransportMode.UdpReliable or TransportMode.UdpBroadcast))
                continue;

            var snap = s.TakeUdpPerfSnapshot();
            if (snap is null) continue;
            var v = snap.Value;
            if (!forceLog && !v.HasTraffic)
                continue;

            if (s.Mode == TransportMode.UdpBroadcast)
            {
                LogDiagnostic("PERF",
                    $"BRUDP[{s.BroadcastRouteLabel ?? "AUTO"}] Peer={s.RemoteDisplayName} win={v.WindowSeconds:F1}s | TX={v.TxKBps:F1}KB/s({v.TxPps:F1}pps) RX={v.RxKBps:F1}KB/s({v.RxPps:F1}pps) | RTT={v.MinRttMs}/{v.AvgRttMs}/{v.MaxRttMs}ms(var={v.RttVarMs}) RTO={v.RtoMs}ms cwnd={v.Cwnd}/{v.MaxCwnd} inf={v.InFlight} | Retx={v.DeltaRetransmits}({v.RetransmitPercent:F1}%, fast={v.DeltaFastRetransmits}, rto={v.DeltaRtoRetransmits}) OOO={v.DeltaOutOfOrder} Dup={v.DeltaDuplicate} | PaceWait={v.DeltaPaceWaitMs}ms WinWait={v.DeltaWinWaitMs}ms | RateLimit={_broadcastUdp.GetClampedRateLimitKBps()}KB/s");
            }
            else
            {
                LogDiagnostic("PERF",
                    $"RUDP Peer={s.RemoteDisplayName} win={v.WindowSeconds:F1}s | TX={v.TxKBps:F1}KB/s({v.TxPps:F1}pps) RX={v.RxKBps:F1}KB/s({v.RxPps:F1}pps) | RTT={v.MinRttMs}/{v.AvgRttMs}/{v.MaxRttMs}ms(var={v.RttVarMs}) RTO={v.RtoMs}ms cwnd={v.Cwnd}/{v.MaxCwnd} inf={v.InFlight} | Retx={v.DeltaRetransmits}({v.RetransmitPercent:F1}%, fast={v.DeltaFastRetransmits}, rto={v.DeltaRtoRetransmits}) OOO={v.DeltaOutOfOrder} Dup={v.DeltaDuplicate} | WinWait={v.DeltaWinWaitMs}ms");
            }
        }

        // 2. Active Media UDP/TCP calls
        foreach (var m in _mediaTransport.TakePerfSnapshotsAndResetInterval())
        {
            if (!forceLog && !m.HasTraffic)
                continue;

            LogDiagnostic("PERF",
                $"MEDIA[{m.Protocol}] call={m.CallId[..Math.Min(8, m.CallId.Length)]} win={m.WindowSeconds:F1}s | TX={m.TxKBps:F1}KB/s({m.TxPps:F1}fps) RX={m.RxKBps:F1}KB/s({m.RxPps:F1}fps) | V={m.DeltaVideoOk}/lost={m.DeltaVideoLost} A={m.DeltaAudioOk}/lost={m.DeltaAudioLost} Loss={m.LossPercent:F1}% Jitter={m.JitterMs:F1}ms | ReasmDrop={m.DeltaReassemblyDrops} DecFail={m.DeltaDecryptFailures}");
        }

        // 3. Discovery / broadcast background noise (every 30s when active, or immediately on refresh)
        long now = Environment.TickCount64;
        if (forceLog || (now - Volatile.Read(ref _lastDiscPerfTicks)) >= 30_000)
        {
            Volatile.Write(ref _lastDiscPerfTicks, now);
            var (dJsonRx, dJsonBad, dRbRx) = _discovery.TakeRxCountersSnapshot();
            var (dEcho, dOtherDst, dBadCrc) = _broadcastUdp.TakeNoiseSnapshot();
            if (forceLog || dJsonBad > 0 || dRbRx > 0 || dBadCrc > 0)
            {
                LogDiagnostic("PERF",
                    $"DISC port={Settings.DiscoveryPort} | JSON(rx={dJsonRx}, bad={dJsonBad}) RB(rx={dRbRx}, echo={dEcho}, otherDst={dOtherDst}, badCrc={dBadCrc}) | LogDrop={_fileLogger.DroppedLines}");
            }
        }
    }

    public void Stop()
    {
        _broadcastUdp.Stop();
        _discovery.Stop();
        _connManager.Stop();
        _mediaTransport.Stop();
        _rudp.Stop();
    }

    public void SaveSettings()
    {
        _fileLogger.IsEnabled = Settings.EnableDebugLog;
        _settingsService.Save(Settings);
    }

    public async Task ApplyTransportPreferenceChangeAsync()
    {
        SaveSettings();
        var activePeerIds = _peers.Values
            .Where(p => p.TransportMode is TransportMode.TcpOutbound or TransportMode.TcpInbound or TransportMode.UdpReliable or TransportMode.UdpBroadcast)
            .Select(p => p.DeviceId)
            .ToList();

        foreach (string id in activePeerIds)
        {
            await _connManager.DisconnectPeerAsync(id).ConfigureAwait(false);
            _connManager.SetPeerManuallyDisconnected(id, false);
            if (_peers.TryGetValue(id, out var p))
                p.IsManuallyDisconnected = false;

            _ = Task.Run(async () =>
            {
                try { await ConnectPeerAsync(id).ConfigureAwait(false); } catch { }
            });
        }
    }

    public IReadOnlyCollection<PeerInfo> GetPeers() => _peers.Values.ToList();

    public IReadOnlyCollection<DiagnosticEvent> GetDiagnostics() => _diagnostics.ToArray();

    public void ClearDiagnostics()
    {
        while (_diagnostics.TryDequeue(out _)) { }
    }

    public List<FileTransferItem> GetRecentTransfers() => _db.LoadRecentTransfers();

    public void DeleteTransfer(string transferId) => _db.DeleteTransfer(transferId);

    public int ClearFinishedTransfers() => _db.DeleteFinishedTransfers();

    public List<ChatMessage> GetChatHistory(string peerDeviceId)
    {
        return _chatCache.GetOrAdd(peerDeviceId, id =>
            Settings.SaveChatHistory ? _db.LoadMessages(id) : []);
    }

    public List<ChatMessage> SearchChatMessages(string peerDeviceId, string query)
    {
        if (!Settings.SaveChatHistory)
        {
            var list = GetChatHistory(peerDeviceId);
            return list.Where(m => !m.IsRecalled && (
                                m.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
                                || (m.FileName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
        }
        return _db.SearchMessages(peerDeviceId, query);
    }

    public List<ChatMessage> SearchAllChatsFts(string keyword) => _db.SearchAllPeersFts(keyword);

    public void ClearChatHistory(string peerDeviceId)
    {
        _chatCache[peerDeviceId] = [];
        _db.ClearPeerMessages(peerDeviceId);
    }

    public bool RemoveOfflinePeer(string peerDeviceId)
    {
        if (string.IsNullOrWhiteSpace(peerDeviceId))
            return false;

        if (_connManager.GetActiveSession(peerDeviceId) is not null)
            return false;

        if (_peers.TryGetValue(peerDeviceId, out var peer) && peer.IsOnline)
            return false;

        if (_peers.TryRemove(peerDeviceId, out var removed))
        {
            _autoReconnectPeers.TryRemove(peerDeviceId, out _);
            _manuallyDisconnectedPeers.TryRemove(peerDeviceId, out _);
            _db.DeletePeer(peerDeviceId);
            LogDiagnostic("SYS", $"Removed offline cached peer {removed.EffectiveName} ({removed.DeviceId}) from peer list.");
            return true;
        }
        return false;
    }

    public Task RescanAsync() => _discovery.AnnounceNowAsync();

    public PeerInfo AddManualPeer(string ip, int tcpPort = 45679, int udpTransportPort = 45680)
    {
        string entry = $"{ip}:{tcpPort}:{udpTransportPort}";
        if (!Settings.ManualPeers.Contains(entry, StringComparer.OrdinalIgnoreCase))
        {
            Settings.ManualPeers.Add(entry);
            SaveSettings();
        }
        var peer = AddOrUpdateManualPeerInternal(entry);
        PeerUpdated?.Invoke(peer);
        return peer;
    }

    private PeerInfo AddOrUpdateManualPeerInternal(string entry)
    {
        var parts = entry.Split(':');
        string ip = parts[0].Trim();
        int tcp = parts.Length > 1 && int.TryParse(parts[1], out int p1) ? p1 : 45679;
        int udp = parts.Length > 2 && int.TryParse(parts[2], out int p2) ? p2 : 45680;
        string id = $"manual-{ip}-{tcp}";

        var peer = _peers.AddOrUpdate(id,
            _ => new PeerInfo
            {
                DeviceId = id,
                DisplayName = $"Manual ({ip})",
                MachineName = ip,
                IpAddress = ip,
                TcpPort = tcp,
                UdpTransportPort = udp,
                IsManual = true,
                IsOnline = true,
                LastSeenUtc = DateTime.UtcNow
            },
            (_, existing) =>
            {
                existing.IpAddress = ip;
                existing.TcpPort = tcp;
                existing.UdpTransportPort = udp;
                existing.IsOnline = true;
                return existing;
            });

        ApplySavedPeerPreferences(peer);
        _connManager.RegisterOrUpdatePeer(peer);
        return peer;
    }

    private void ClearManualDisconnectState(PeerInfo peer)
    {
        _manuallyDisconnectedPeers.TryRemove(peer.DeviceId, out _);
        _connManager.SetPeerManuallyDisconnected(peer.DeviceId, false);
        peer.IsManuallyDisconnected = false;

        foreach (var p in _peers.Values)
        {
            bool sameIp = !string.IsNullOrWhiteSpace(peer.IpAddress) &&
                          string.Equals(p.IpAddress, peer.IpAddress, StringComparison.OrdinalIgnoreCase);
            bool samePorts = peer.TcpPort > 0 && p.TcpPort == peer.TcpPort &&
                             peer.UdpTransportPort > 0 && p.UdpTransportPort == peer.UdpTransportPort;
            if (sameIp || samePorts)
            {
                _manuallyDisconnectedPeers.TryRemove(p.DeviceId, out _);
                _connManager.SetPeerManuallyDisconnected(p.DeviceId, false);
                p.IsManuallyDisconnected = false;
            }
        }
    }

    public async Task<PeerInfo> ConnectPeerAsync(string peerDeviceId, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");

        ClearManualDisconnectState(peer);

        _autoReconnectPeers[peerDeviceId] = 1;
        peer.TransportMode = TransportMode.Connecting;
        peer.LastError = null;
        PeerUpdated?.Invoke(peer);

        try
        {
            var session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
            var active = _connManager.GetActiveSession(session.RemoteDeviceId) ?? session;
            if (!active.IsAlive)
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
                active = _connManager.GetActiveSession(session.RemoteDeviceId)
                    ?? await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
                active = _connManager.GetActiveSession(active.RemoteDeviceId) ?? active;
                if (!active.IsAlive)
                    throw new IOException("Peer closed the session during handshake. Please retry.");
            }

            var targetPeer = ResolveAndMergePeer(peer, active);
            _manuallyDisconnectedPeers.TryRemove(targetPeer.DeviceId, out _);
            _connManager.SetPeerManuallyDisconnected(targetPeer.DeviceId, false);
            targetPeer.IsManuallyDisconnected = false;
            _autoReconnectPeers[targetPeer.DeviceId] = 1;
            SyncPeerFromSession(targetPeer, active);
            _db.UpsertPeer(targetPeer);
            PeerUpdated?.Invoke(targetPeer);
            return targetPeer;
        }
        catch (Exception ex)
        {
            peer.TransportMode = TransportMode.Disconnected;
            peer.LastError = ex.Message;
            PeerUpdated?.Invoke(peer);
            throw;
        }
    }

    public void DisconnectPeer(string peerDeviceId)
    {
        _autoReconnectPeers.TryRemove(peerDeviceId, out _);
        _manuallyDisconnectedPeers[peerDeviceId] = 1;

        if (_peers.TryGetValue(peerDeviceId, out var peer))
        {
            peer.IsManuallyDisconnected = true;
            peer.TransportMode = TransportMode.Disconnected;
            peer.IsEncrypted = false;
            peer.CipherName = "Plaintext";
            peer.RttMs = -1;
            peer.LastError = null;
            PeerUpdated?.Invoke(peer);
        }

        _connManager.DisconnectPeer(peerDeviceId);
        _transfers.FailActiveTransfersForPeer(peerDeviceId, "Manually disconnected");
    }

    public Task<ChatMessage> SendTextAsync(string peerDeviceId, string text, CancellationToken ct = default)
        => SendTextAsync(peerDeviceId, text, replyTo: null, ct);

    public async Task<ChatMessage> SendTextAsync(string peerDeviceId, string text, ChatMessage? replyTo, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");

        ClearManualDisconnectState(peer);

        string? replySenderName = null;
        string? replyPreview = null;
        DateTime? replyTs = null;
        ChatMessageKind? replyKind = null;
        if (replyTo is not null)
        {
            replySenderName = replyTo.IsOutgoing
                ? Settings.DisplayName
                : peer.EffectiveName;
            replyPreview = BuildReplyPreview(replyTo);
            replyTs = replyTo.TimestampUtc;
            replyKind = replyTo.Kind;
        }

        var msg = new ChatMessage
        {
            PeerDeviceId = peer.DeviceId,
            IsOutgoing = true,
            TimestampUtc = DateTime.UtcNow,
            Kind = ChatMessageKind.Text,
            Text = text,
            DeliveryState = MessageDeliveryState.Sending,
            ReplyToMessageId = replyTo?.Id,
            ReplyToSenderName = replySenderName,
            ReplyToPreview = replyPreview,
            ReplyToTimestampUtc = replyTs,
            ReplyToKind = replyKind
        };

        AppendMessageToHistory(peer.DeviceId, msg);
        MessageQueued?.Invoke(msg);

        try
        {
            var session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
            if (!session.IsAlive)
                session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
            var actualPeer = ResolveAndMergePeer(peer, session);
            _autoReconnectPeers[actualPeer.DeviceId] = 1;
            if (!string.Equals(msg.PeerDeviceId, actualPeer.DeviceId, StringComparison.OrdinalIgnoreCase))
                msg.PeerDeviceId = actualPeer.DeviceId;

            await session.SendControlAsync(FrameType.TextMessage, new TextMessagePayload
            {
                MessageId = msg.Id,
                Text = text,
                TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ReplyToMessageId = msg.ReplyToMessageId,
                ReplyToSenderName = msg.ReplyToSenderName,
                ReplyToPreview = msg.ReplyToPreview,
                ReplyToTimestampUnixMs = msg.ReplyToTimestampUtc.HasValue
                    ? new DateTimeOffset(msg.ReplyToTimestampUtc.Value).ToUnixTimeMilliseconds()
                    : null,
                ReplyToKind = msg.ReplyToKind?.ToString()
            }, ct).ConfigureAwait(false);

            if (msg.DeliveryState == MessageDeliveryState.Sending)
                msg.DeliveryState = MessageDeliveryState.Sent;
            PersistMessageIfEnabled(msg);
            MessageStateChanged?.Invoke(msg.PeerDeviceId, msg.Id);
        }
        catch (Exception ex)
        {
            msg.DeliveryState = MessageDeliveryState.Failed;
            msg.TransferError = ex.Message;
            PersistMessageIfEnabled(msg);
            MessageStateChanged?.Invoke(msg.PeerDeviceId, msg.Id);
            throw;
        }

        return msg;
    }

    private static string BuildReplyPreview(ChatMessage replyTo)
    {
        if (replyTo.IsRecalled) return string.Empty;
        string raw = replyTo.Kind switch
        {
            ChatMessageKind.Image => string.IsNullOrWhiteSpace(replyTo.FileName) ? "[Image]" : $"[Image] {replyTo.FileName}",
            ChatMessageKind.File => string.IsNullOrWhiteSpace(replyTo.FileName) ? "[File]" : $"[File] {replyTo.FileName}",
            ChatMessageKind.Voice => replyTo.VoiceDurationSeconds.HasValue
                ? $"[Voice] {TimeSpan.FromSeconds(replyTo.VoiceDurationSeconds.Value):m\\:ss}"
                : "[Voice]",
            _ => replyTo.Text.Replace('\r', ' ').Replace('\n', ' ').Trim()
        };
        return raw.Length > 220 ? raw[..220] + "…" : raw;
    }

    public async Task<bool> EditMessageAsync(string peerDeviceId, string messageId, string newText, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newText))
            return false;

        var history = GetChatHistory(peerDeviceId);
        ChatMessage? msg;
        lock (history)
            msg = history.FirstOrDefault(m => m.Id == messageId);

        if (msg is null || !msg.IsOutgoing || msg.Kind != ChatMessageKind.Text || msg.IsRecalled)
            return false;

        DateTime editedUtc = DateTime.UtcNow;
        long editedMs = new DateTimeOffset(editedUtc).ToUnixTimeMilliseconds();
        msg.Text = newText;
        msg.EditedUtc = editedUtc;
        PersistMessageIfEnabled(msg);
        _db.EnqueuePendingEdit(msg.Id, peerDeviceId, newText, editedUtc);
        MessageEdited?.Invoke(peerDeviceId, msg.Id);

        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is { IsAlive: true })
        {
            try
            {
                await session.SendControlAsync(FrameType.MessageEdit, new MessageEditPayload
                {
                    MessageId = msg.Id,
                    NewText = newText,
                    EditedUnixMs = editedMs
                }, ct).ConfigureAwait(false);
            }
            catch { }
        }
        return true;
    }

    public async Task<bool> SetMessagePinnedAsync(string peerDeviceId, string messageId, bool isPinned, CancellationToken ct = default)
    {
        var history = GetChatHistory(peerDeviceId);
        ChatMessage? msg;
        lock (history)
            msg = history.FirstOrDefault(m => m.Id == messageId);

        if (msg is null || msg.IsRecalled)
            return false;

        DateTime pinnedUtc = DateTime.UtcNow;
        long pinnedMs = new DateTimeOffset(pinnedUtc).ToUnixTimeMilliseconds();
        msg.IsPinned = isPinned;
        msg.PinnedUtc = pinnedUtc;
        PersistMessageIfEnabled(msg);
        _db.EnqueuePendingPin(msg.Id, peerDeviceId, isPinned, pinnedUtc);
        MessagePinUpdated?.Invoke(peerDeviceId, msg.Id);

        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is { IsAlive: true })
        {
            try
            {
                await session.SendControlAsync(FrameType.MessagePin, new MessagePinPayload
                {
                    MessageId = msg.Id,
                    IsPinned = isPinned,
                    PinnedUnixMs = pinnedMs
                }, ct).ConfigureAwait(false);
            }
            catch { }
        }
        return true;
    }

    public async Task<ChatMessage?> ResendFailedTextMessageAsync(string peerDeviceId, string messageId, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");

        var history = GetChatHistory(peerDeviceId);
        ChatMessage? msg;
        lock (history)
            msg = history.FirstOrDefault(m => m.Id == messageId);

        if (msg is null || !msg.IsOutgoing || msg.Kind != ChatMessageKind.Text || msg.IsRecalled ||
            msg.DeliveryState == MessageDeliveryState.Sending)
            return null;

        ClearManualDisconnectState(peer);

        msg.TimestampUtc = DateTime.UtcNow;
        msg.DeliveryState = MessageDeliveryState.Sending;
        msg.TransferError = null;
        PersistMessageIfEnabled(msg);
        MessageStateChanged?.Invoke(msg.PeerDeviceId, msg.Id);

        try
        {
            var session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
            if (!session.IsAlive)
                session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
            var actualPeer = ResolveAndMergePeer(peer, session);
            _autoReconnectPeers[actualPeer.DeviceId] = 1;
            if (!string.Equals(msg.PeerDeviceId, actualPeer.DeviceId, StringComparison.OrdinalIgnoreCase))
                msg.PeerDeviceId = actualPeer.DeviceId;

            await session.SendControlAsync(FrameType.TextMessage, new TextMessagePayload
            {
                MessageId = msg.Id,
                Text = msg.Text,
                TimestampUnixMs = new DateTimeOffset(msg.TimestampUtc).ToUnixTimeMilliseconds(),
                ReplyToMessageId = msg.ReplyToMessageId,
                ReplyToSenderName = msg.ReplyToSenderName,
                ReplyToPreview = msg.ReplyToPreview,
                ReplyToTimestampUnixMs = msg.ReplyToTimestampUtc.HasValue
                    ? new DateTimeOffset(msg.ReplyToTimestampUtc.Value).ToUnixTimeMilliseconds()
                    : null,
                ReplyToKind = msg.ReplyToKind?.ToString()
            }, ct).ConfigureAwait(false);

            if (msg.DeliveryState == MessageDeliveryState.Sending)
                msg.DeliveryState = MessageDeliveryState.Sent;
            PersistMessageIfEnabled(msg);
            MessageStateChanged?.Invoke(msg.PeerDeviceId, msg.Id);
            return msg;
        }
        catch (Exception ex)
        {
            msg.DeliveryState = MessageDeliveryState.Failed;
            msg.TransferError = ex.Message;
            PersistMessageIfEnabled(msg);
            MessageStateChanged?.Invoke(msg.PeerDeviceId, msg.Id);
            throw;
        }
    }

    public async Task<bool> RecallMessageAsync(string peerDeviceId, string messageId, CancellationToken ct = default)
    {
        var history = GetChatHistory(peerDeviceId);
        ChatMessage? msg;
        lock (history)
            msg = history.FirstOrDefault(m => m.Id == messageId);

        if (msg is null || !msg.IsOutgoing || msg.IsRecalled)
            return false;

        string? transferId = msg.TransferId;
        if (!string.IsNullOrWhiteSpace(transferId) &&
            msg.TransferState is TransferState.Queued or TransferState.Negotiating or TransferState.Transferring)
        {
            try { await CancelTransferAsync(transferId).ConfigureAwait(false); } catch { }
        }

        DateTime recalledUtc = DateTime.UtcNow;
        ClearMessageForRecall(msg, recalledUtc);
        _db.DeleteReactionsForMessage(msg.Id);
        _db.RemovePendingEditAndPin(msg.Id);
        PersistMessageIfEnabled(msg);

        _db.EnqueuePendingRecall(msg.Id, peerDeviceId, transferId, recalledUtc);
        MessageRecalled?.Invoke(peerDeviceId, msg.Id);

        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is { IsAlive: true })
        {
            try
            {
                await session.SendControlAsync(FrameType.MessageRecall, new MessageRecallPayload
                {
                    MessageId = msg.Id,
                    TransferId = transferId,
                    RecalledUnixMs = new DateTimeOffset(recalledUtc).ToUnixTimeMilliseconds()
                }, ct).ConfigureAwait(false);
            }
            catch { }
        }

        return true;
    }

    public bool DeleteMessageLocally(string peerDeviceId, string messageId)
    {
        var history = GetChatHistory(peerDeviceId);
        bool removed;
        lock (history)
            removed = history.RemoveAll(m => m.Id == messageId) > 0;

        _db.DeleteMessage(messageId);
        if (removed)
            MessageDeletedLocally?.Invoke(peerDeviceId, messageId);
        return removed;
    }

    private static void ClearMessageForRecall(ChatMessage msg, DateTime recalledUtc)
    {
        msg.IsRecalled = true;
        msg.RecalledUtc = recalledUtc;
        msg.IsPinned = false;
        msg.PinnedUtc = null;
        msg.EditedUtc = null;
        msg.Text = string.Empty;
        msg.FileName = null;
        msg.RelativePath = null;
        msg.RootFolderName = null;
        msg.LocalFilePath = null;
        msg.TransferState = null;
        msg.ProgressPercent = 0;
        msg.BytesPerSecond = 0;
        msg.TransferError = null;
        msg.Reactions.Clear();
    }

    public async Task<bool> SetMessageReactionAsync(string peerDeviceId, string messageId, string? emoji, CancellationToken ct = default)
    {
        var history = GetChatHistory(peerDeviceId);
        ChatMessage? msg;
        lock (history)
            msg = history.FirstOrDefault(m => m.Id == messageId);

        if (msg is null || msg.IsRecalled)
            return false;

        string normalized = string.IsNullOrWhiteSpace(emoji) ? string.Empty : emoji.Trim();
        string myId = Settings.DeviceId;
        DateTime updatedUtc = DateTime.UtcNow;
        long updatedMs = new DateTimeOffset(updatedUtc).ToUnixTimeMilliseconds();

        if (!ApplyReactionInternal(msg, myId, normalized, updatedUtc))
            return false;

        if (Settings.SaveChatHistory)
            _db.UpsertReaction(msg.Id, myId, string.IsNullOrEmpty(normalized) ? null : normalized, updatedUtc);

        _db.EnqueuePendingReaction(msg.Id, peerDeviceId, myId, string.IsNullOrEmpty(normalized) ? null : normalized, updatedUtc);
        MessageReactionUpdated?.Invoke(peerDeviceId, msg.Id);

        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is { IsAlive: true })
        {
            try
            {
                await session.SendControlAsync(FrameType.MessageReaction, new MessageReactionPayload
                {
                    MessageId = msg.Id,
                    ReactorDeviceId = myId,
                    Emoji = string.IsNullOrEmpty(normalized) ? null : normalized,
                    UpdatedUnixMs = updatedMs
                }, ct).ConfigureAwait(false);
            }
            catch { }
        }

        return true;
    }

    private static bool ApplyReactionInternal(ChatMessage msg, string reactorDeviceId, string? emoji, DateTime updatedUtc)
    {
        lock (msg.Reactions)
        {
            var existing = msg.Reactions.FirstOrDefault(r =>
                string.Equals(r.ReactorDeviceId, reactorDeviceId, StringComparison.OrdinalIgnoreCase));

            if (existing is not null && updatedUtc < existing.UpdatedUtc)
                return false; // Ignore older out-of-order update (LWW)

            if (string.IsNullOrWhiteSpace(emoji))
            {
                if (existing is null) return false;
                msg.Reactions.Remove(existing);
                return true;
            }

            if (existing is not null)
            {
                existing.Emoji = emoji;
                existing.UpdatedUtc = updatedUtc;
            }
            else
            {
                msg.Reactions.Add(new MessageReaction
                {
                    ReactorDeviceId = reactorDeviceId,
                    Emoji = emoji,
                    UpdatedUtc = updatedUtc
                });
            }
            return true;
        }
    }

    private async Task FlushPendingReactionsAsync(PeerSession session)
    {
        if (!session.IsAlive) return;
        try
        {
            var pending = _db.GetPendingReactions(session.RemoteDeviceId);
            foreach (var (messageId, reactorDeviceId, emoji, updatedUtc) in pending)
            {
                if (!session.IsAlive) break;
                await session.SendControlAsync(FrameType.MessageReaction, new MessageReactionPayload
                {
                    MessageId = messageId,
                    ReactorDeviceId = reactorDeviceId,
                    Emoji = string.IsNullOrWhiteSpace(emoji) ? null : emoji,
                    UpdatedUnixMs = new DateTimeOffset(updatedUtc).ToUnixTimeMilliseconds()
                }).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private async Task FlushPendingEditsAsync(PeerSession session)
    {
        if (!session.IsAlive) return;
        try
        {
            var pending = _db.GetPendingEdits(session.RemoteDeviceId);
            foreach (var (messageId, newText, editedUtc) in pending)
            {
                if (!session.IsAlive) break;
                await session.SendControlAsync(FrameType.MessageEdit, new MessageEditPayload
                {
                    MessageId = messageId,
                    NewText = newText,
                    EditedUnixMs = new DateTimeOffset(editedUtc).ToUnixTimeMilliseconds()
                }).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private async Task FlushPendingPinsAsync(PeerSession session)
    {
        if (!session.IsAlive) return;
        try
        {
            var pending = _db.GetPendingPins(session.RemoteDeviceId);
            foreach (var (messageId, isPinned, pinnedUtc) in pending)
            {
                if (!session.IsAlive) break;
                await session.SendControlAsync(FrameType.MessagePin, new MessagePinPayload
                {
                    MessageId = messageId,
                    IsPinned = isPinned,
                    PinnedUnixMs = new DateTimeOffset(pinnedUtc).ToUnixTimeMilliseconds()
                }).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private async Task FlushPendingRecallsAsync(PeerSession session)
    {
        if (!session.IsAlive) return;
        try
        {
            var pending = _db.GetPendingRecalls(session.RemoteDeviceId);
            foreach (var (messageId, transferId, recalledUtc) in pending)
            {
                if (!session.IsAlive) break;
                await session.SendControlAsync(FrameType.MessageRecall, new MessageRecallPayload
                {
                    MessageId = messageId,
                    TransferId = transferId,
                    RecalledUnixMs = new DateTimeOffset(recalledUtc).ToUnixTimeMilliseconds()
                }).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private void TryDeleteRecalledFileSafely(string? localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath) || Settings.KeepRecalledFilesOnDisk)
            return;

        try
        {
            string baseDir = Path.GetFullPath(Settings.DefaultSaveDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(localPath);
            if (!fullTarget.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                return;

            if (File.Exists(fullTarget))
                File.Delete(fullTarget);
            string partPath = fullTarget + ".ailspart";
            if (File.Exists(partPath))
                File.Delete(partPath);
        }
        catch (Exception ex)
        {
            LogDiagnostic("RECALL", $"Failed to delete recalled file '{localPath}': {ex.Message}");
        }
    }

    public async Task SendTypingAsync(string peerDeviceId, bool isTyping)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null) return;
        try
        {
            await session.SendControlAsync(FrameType.Typing, new TypingPayload { IsTyping = isTyping }).ConfigureAwait(false);
        }
        catch { }
    }

    public async Task<List<FileTransferItem>> SendFilesOrFoldersAsync(
        string peerDeviceId,
        IEnumerable<string> paths,
        CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");

        var entries = PathSafetyHelper.EnumerateDroppedPaths(paths);
        if (entries.Count == 0)
            return [];

        ClearManualDisconnectState(peer);

        var session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        if (!session.IsAlive)
            session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        var actualPeer = ResolveAndMergePeer(peer, session);
        _autoReconnectPeers[actualPeer.DeviceId] = 1;

        string? batchId = entries.Count > 1 ? Guid.NewGuid().ToString("N") : null;
        var items = new List<FileTransferItem>(entries.Count);

        foreach (var entry in entries)
        {
            var item = await _transfers.SendFileEntryAsync(session, entry, batchId, ct).ConfigureAwait(false);
            items.Add(item);
        }

        return items;
    }

    private PeerInfo ResolveAndMergePeer(PeerInfo sourcePeer, PeerSession session)
    {
        if (string.Equals(sourcePeer.DeviceId, session.RemoteDeviceId, StringComparison.OrdinalIgnoreCase))
            return sourcePeer;

        var targetPeer = _peers.AddOrUpdate(session.RemoteDeviceId,
            _ => new PeerInfo
            {
                DeviceId = session.RemoteDeviceId,
                DisplayName = session.RemoteDisplayName,
                MachineName = session.RemoteMachineName,
                IpAddress = sourcePeer.IpAddress,
                TcpPort = sourcePeer.TcpPort,
                UdpTransportPort = sourcePeer.UdpTransportPort,
                IsOnline = true,
                LastSeenUtc = DateTime.UtcNow
            },
            (_, existing) =>
            {
                if (string.IsNullOrWhiteSpace(existing.IpAddress))
                    existing.IpAddress = sourcePeer.IpAddress;
                if (existing.TcpPort <= 0)
                    existing.TcpPort = sourcePeer.TcpPort;
                if (existing.UdpTransportPort <= 0)
                    existing.UdpTransportPort = sourcePeer.UdpTransportPort;
                existing.IsOnline = true;
                return existing;
            });

        if (sourcePeer.IsManual)
        {
            _whiteboards.MergePeerId(sourcePeer.DeviceId, targetPeer.DeviceId);
            _peers.TryRemove(sourcePeer.DeviceId, out _);
            PeerMerged?.Invoke(sourcePeer.DeviceId, targetPeer.DeviceId);
        }

        ApplySavedPeerPreferences(targetPeer);
        _connManager.RegisterOrUpdatePeer(targetPeer);
        return targetPeer;
    }

    public async Task<FileTransferItem> SendVoiceMessageAsync(
        string peerDeviceId,
        string m4aFilePath,
        double durationSeconds,
        string waveformJson,
        CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");

        var fi = new FileInfo(m4aFilePath);
        if (!fi.Exists || fi.Length == 0)
            throw new FileNotFoundException("Voice message file not found or empty.", m4aFilePath);

        ClearManualDisconnectState(peer);
        var session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        if (!session.IsAlive)
            session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        var actualPeer = ResolveAndMergePeer(peer, session);
        _autoReconnectPeers[actualPeer.DeviceId] = 1;

        var entry = new OutgoingFileEntry(
            SourceFullPath: m4aFilePath,
            FileName: fi.Name,
            RelativePath: fi.Name,
            RootFolderName: null,
            FileSize: fi.Length,
            IsImage: false,
            IsVoiceMessage: true,
            VoiceDurationSeconds: durationSeconds,
            VoiceWaveformJson: waveformJson);

        return await _transfers.SendFileEntryAsync(session, entry, null, ct).ConfigureAwait(false);
    }

    public Task CancelTransferAsync(string transferId) => _transfers.CancelTransferAsync(transferId);

    public Task PauseTransferAsync(string transferId) => _transfers.PauseTransferAsync(transferId);

    public Task<bool> ResumeTransferAsync(string transferId, string? peerDeviceId = null)
    {
        PeerSession? session = !string.IsNullOrWhiteSpace(peerDeviceId)
            ? _connManager.GetActiveSession(peerDeviceId)
            : null;
        return _transfers.ResumeTransferAsync(transferId, session);
    }

    public Task ApproveIncomingTransferAsync(string transferId, bool accept) =>
        _transfers.ApproveIncomingAsync(transferId, accept);

    public void SetPeerAlias(string peerDeviceId, string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            Settings.DeviceAliases.Remove(peerDeviceId);
        else
            Settings.DeviceAliases[peerDeviceId] = alias.Trim();

        if (_peers.TryGetValue(peerDeviceId, out var peer))
        {
            peer.CustomAlias = alias.Trim();
            PeerUpdated?.Invoke(peer);
        }
        SaveSettings();
    }

    public void TogglePinPeer(string peerDeviceId)
    {
        if (Settings.PinnedDeviceIds.Contains(peerDeviceId))
            Settings.PinnedDeviceIds.Remove(peerDeviceId);
        else
            Settings.PinnedDeviceIds.Add(peerDeviceId);

        if (_peers.TryGetValue(peerDeviceId, out var peer))
        {
            peer.IsPinned = Settings.PinnedDeviceIds.Contains(peerDeviceId);
            PeerUpdated?.Invoke(peer);
        }
        SaveSettings();
    }

    public void MarkPeerRead(string peerDeviceId)
    {
        if (_peers.TryGetValue(peerDeviceId, out var peer) && peer.UnreadCount > 0)
        {
            peer.UnreadCount = 0;
            PeerUpdated?.Invoke(peer);
        }
    }

    private void OnPeerDiscovered(PeerInfo discovered)
    {
        var peer = _peers.AddOrUpdate(discovered.DeviceId,
            _ =>
            {
                ApplySavedPeerPreferences(discovered);
                return discovered;
            },
            (_, existing) =>
            {
                existing.DisplayName = discovered.DisplayName;
                existing.MachineName = discovered.MachineName;
                existing.IpAddress = discovered.IpAddress;
                existing.TcpPort = discovered.TcpPort;
                existing.UdpTransportPort = discovered.UdpTransportPort;
                existing.SupportsEncryption = discovered.SupportsEncryption;
                existing.PrefersEncryption = discovered.PrefersEncryption;
                existing.IsOnline = true;
                existing.LastSeenUtc = DateTime.UtcNow;
                ApplySavedPeerPreferences(existing);

                var active = _connManager.GetActiveSession(existing.DeviceId);
                if (active is not null)
                    SyncPeerFromSession(existing, active);
                return existing;
            });

        _connManager.RegisterOrUpdatePeer(peer);
        MergeMatchingManualPeer(peer);
        _db.UpsertPeer(peer);
        PeerUpdated?.Invoke(peer);

        // Auto-reconnect ONLY if not manually disconnected by the user
        if (!_manuallyDisconnectedPeers.ContainsKey(peer.DeviceId) &&
            _autoReconnectPeers.ContainsKey(peer.DeviceId) &&
            peer.TransportMode == TransportMode.Disconnected &&
            _connManager.GetActiveSession(peer.DeviceId) is null)
        {
            _ = Task.Run(async () =>
            {
                try { await ConnectPeerAsync(peer.DeviceId).ConfigureAwait(false); } catch { }
            });
        }
    }

    private void OnPeerOfflineSignaled(string deviceId)
    {
        if (_peers.TryGetValue(deviceId, out var peer))
        {
            peer.IsOnline = false;
            peer.TransportMode = TransportMode.Disconnected;
            PeerUpdated?.Invoke(peer);
        }
    }

    private void OnRemoteDisconnectNotified(string remoteDeviceId)
    {
        _autoReconnectPeers.TryRemove(remoteDeviceId, out _);
        _connManager.CloseSessionByDeviceIdFromRemoteNotice(remoteDeviceId, "Remote peer manually disconnected");
    }

    private void OnSessionEstablished(PeerSession session)
    {
        var peer = _peers.AddOrUpdate(session.RemoteDeviceId,
            _ => new PeerInfo
            {
                DeviceId = session.RemoteDeviceId,
                DisplayName = session.RemoteDisplayName,
                MachineName = session.RemoteMachineName,
                IpAddress = session.RemoteIpAddress,
                IsOnline = true,
                LastSeenUtc = DateTime.UtcNow
            },
            (_, existing) =>
            {
                if (string.IsNullOrWhiteSpace(existing.IpAddress) && !string.IsNullOrWhiteSpace(session.RemoteIpAddress))
                    existing.IpAddress = session.RemoteIpAddress;
                existing.IsOnline = true;
                existing.LastSeenUtc = DateTime.UtcNow;
                return existing;
            });

        ApplySavedPeerPreferences(peer);
        SyncPeerFromSession(peer, session);
        EvaluateAndPinPeerIdentity(peer, session);
        MergeMatchingManualPeer(peer);
        _connManager.RegisterOrUpdatePeer(peer);
        _db.UpsertPeer(peer);
        LogDiagnostic("NET", $"Session path for {peer.EffectiveName} ({peer.IpAddress}): Mode={session.Mode}{(session.BroadcastRouteLabel is not null ? $"[{session.BroadcastRouteLabel}]" : string.Empty)}, Encrypted={session.IsEncrypted} ({session.CipherName}), SAS={peer.SafetyCode ?? "n/a"}, Trust={peer.TrustState}");
        PeerUpdated?.Invoke(peer);
        _ = Task.Run(() => FlushPendingRecallsAsync(session));
        _ = Task.Run(() => FlushPendingReactionsAsync(session));
        _ = Task.Run(() => FlushPendingEditsAsync(session));
        _ = Task.Run(() => FlushPendingPinsAsync(session));
    }

    private void MergeMatchingManualPeer(PeerInfo realPeer)
    {
        if (realPeer.IsManual || string.IsNullOrWhiteSpace(realPeer.IpAddress))
            return;

        foreach (var candidate in _peers.Values.Where(p => p.IsManual &&
            string.Equals(p.IpAddress, realPeer.IpAddress, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (_peers.TryRemove(candidate.DeviceId, out _))
            {
                _whiteboards.MergePeerId(candidate.DeviceId, realPeer.DeviceId);
                _db.MigratePendingPeerId(candidate.DeviceId, realPeer.DeviceId);
                if (_chatCache.TryRemove(candidate.DeviceId, out var oldMsgs) && oldMsgs.Count > 0)
                {
                    var targetList = GetChatHistory(realPeer.DeviceId);
                    lock (targetList)
                    {
                        foreach (var m in oldMsgs)
                        {
                            m.PeerDeviceId = realPeer.DeviceId;
                            if (targetList.All(x => x.Id != m.Id))
                            {
                                targetList.Add(m);
                                PersistMessageIfEnabled(m);
                            }
                        }
                    }
                    _db.ClearPeerMessages(candidate.DeviceId);
                }
                PeerMerged?.Invoke(candidate.DeviceId, realPeer.DeviceId);
            }
        }
    }

    private void OnSessionStatsUpdated(PeerSession session)
    {
        if (_peers.TryGetValue(session.RemoteDeviceId, out var peer))
        {
            SyncPeerFromSession(peer, session);
            PeerUpdated?.Invoke(peer);
        }
    }

    private void OnSessionClosed(string deviceId, TransportMode oldMode, string? reason)
    {
        _transfers.FailActiveTransfersForPeer(deviceId, reason ?? "Peer disconnected");

        if (_peers.TryGetValue(deviceId, out var peer))
        {
            peer.TransportMode = TransportMode.Disconnected;
            peer.IsEncrypted = false;
            peer.CipherName = "Plaintext";
            peer.RttMs = -1;
            peer.LastError = reason;
            PeerUpdated?.Invoke(peer);
        }
    }

    private async Task OnFrameReceived(PeerSession session, FrameType type, byte[] payload)
    {
        try
        {
            if (_peers.TryGetValue(session.RemoteDeviceId, out var peer))
            {
                SyncPeerFromSession(peer, session);
                peer.LastSeenUtc = DateTime.UtcNow;
            }

            switch (type)
            {
                case FrameType.DisconnectNotice:
                {
                    // Remote user clicked Disconnect: stop auto-reconnecting AND immediately close B's session
                    _autoReconnectPeers.TryRemove(session.RemoteDeviceId, out _);
                    LogDiagnostic("CONN", $"Peer {session.RemoteDisplayName} disconnected; closing local session.");
                    _connManager.CloseSessionByRemoteNotice(session, "Remote peer manually disconnected");
                    break;
                }
                case FrameType.TextMessage:
                {
                    var txt = FrameCodec.DeserializeJson<TextMessagePayload>(payload);
                    if (txt is null) return;

                    var msg = new ChatMessage
                    {
                        Id = string.IsNullOrWhiteSpace(txt.MessageId) ? Guid.NewGuid().ToString("N") : txt.MessageId,
                        PeerDeviceId = session.RemoteDeviceId,
                        IsOutgoing = false,
                        TimestampUtc = DateTimeOffset.FromUnixTimeMilliseconds(txt.TimestampUnixMs).UtcDateTime,
                        Kind = ChatMessageKind.Text,
                        Text = txt.Text,
                        DeliveryState = MessageDeliveryState.Delivered,
                        ReplyToMessageId = txt.ReplyToMessageId,
                        ReplyToSenderName = txt.ReplyToSenderName,
                        ReplyToPreview = txt.ReplyToPreview,
                        ReplyToTimestampUtc = txt.ReplyToTimestampUnixMs.HasValue
                            ? DateTimeOffset.FromUnixTimeMilliseconds(txt.ReplyToTimestampUnixMs.Value).UtcDateTime
                            : null,
                        ReplyToKind = string.IsNullOrWhiteSpace(txt.ReplyToKind)
                            ? null
                            : Enum.TryParse<ChatMessageKind>(txt.ReplyToKind, out var rk) ? rk : null
                    };

                    AppendMessageToHistory(session.RemoteDeviceId, msg);
                    if (_peers.TryGetValue(session.RemoteDeviceId, out var p))
                    {
                        p.UnreadCount++;
                        PeerUpdated?.Invoke(p);
                    }
                    MessageReceived?.Invoke(msg);

                    await session.SendControlAsync(FrameType.MessageAck, new MessageAckPayload { MessageId = msg.Id }).ConfigureAwait(false);
                    break;
                }
                case FrameType.MessageAck:
                {
                    var ack = FrameCodec.DeserializeJson<MessageAckPayload>(payload);
                    if (ack is null) return;
                    var list = GetChatHistory(session.RemoteDeviceId);
                    var found = list.LastOrDefault(m => m.Id == ack.MessageId);
                    if (found is not null)
                    {
                        found.DeliveryState = MessageDeliveryState.Delivered;
                        PersistMessageIfEnabled(found);
                    }
                    MessageDelivered?.Invoke(session.RemoteDeviceId, ack.MessageId);
                    break;
                }
                case FrameType.MessageRecall:
                {
                    var recall = FrameCodec.DeserializeJson<MessageRecallPayload>(payload);
                    if (recall is null || string.IsNullOrWhiteSpace(recall.MessageId)) return;

                    var list = GetChatHistory(session.RemoteDeviceId);
                    ChatMessage? found;
                    lock (list)
                    {
                        found = list.FirstOrDefault(m =>
                            m.Id == recall.MessageId ||
                            (!string.IsNullOrWhiteSpace(recall.TransferId) && m.TransferId == recall.TransferId));
                    }

                    if (found is not null && !found.IsOutgoing)
                    {
                        if (!string.IsNullOrWhiteSpace(found.TransferId) &&
                            found.TransferState is TransferState.Queued or TransferState.Negotiating or TransferState.Transferring)
                        {
                            try { await CancelTransferAsync(found.TransferId).ConfigureAwait(false); } catch { }
                        }

                        if (found.Kind is ChatMessageKind.File or ChatMessageKind.Image)
                            TryDeleteRecalledFileSafely(found.LocalFilePath);

                        DateTime recalledUtc = recall.RecalledUnixMs > 0
                            ? DateTimeOffset.FromUnixTimeMilliseconds(recall.RecalledUnixMs).UtcDateTime
                            : DateTime.UtcNow;
                        ClearMessageForRecall(found, recalledUtc);
                        _db.DeleteReactionsForMessage(found.Id);
                        PersistMessageIfEnabled(found);
                        MessageRecalled?.Invoke(session.RemoteDeviceId, found.Id);
                    }

                    await session.SendControlAsync(FrameType.MessageRecallAck, new MessageRecallAckPayload
                    {
                        MessageId = recall.MessageId
                    }).ConfigureAwait(false);
                    break;
                }
                case FrameType.MessageRecallAck:
                {
                    var ack = FrameCodec.DeserializeJson<MessageRecallAckPayload>(payload);
                    if (ack is not null && !string.IsNullOrWhiteSpace(ack.MessageId))
                        _db.RemovePendingRecall(ack.MessageId);
                    break;
                }
                case FrameType.MessageReaction:
                {
                    var rx = FrameCodec.DeserializeJson<MessageReactionPayload>(payload);
                    if (rx is null || string.IsNullOrWhiteSpace(rx.MessageId)) return;

                    string reactorId = string.IsNullOrWhiteSpace(rx.ReactorDeviceId)
                        ? session.RemoteDeviceId
                        : rx.ReactorDeviceId;
                    long updatedMs = rx.UpdatedUnixMs > 0
                        ? rx.UpdatedUnixMs
                        : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    DateTime updatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(updatedMs).UtcDateTime;
                    string? emoji = string.IsNullOrWhiteSpace(rx.Emoji) ? null : rx.Emoji.Trim();

                    var list = GetChatHistory(session.RemoteDeviceId);
                    ChatMessage? found;
                    lock (list)
                        found = list.FirstOrDefault(m => m.Id == rx.MessageId);

                    if (found is not null && !found.IsRecalled)
                    {
                        if (ApplyReactionInternal(found, reactorId, emoji, updatedUtc))
                        {
                            if (Settings.SaveChatHistory)
                                _db.UpsertReaction(found.Id, reactorId, emoji, updatedUtc);
                            MessageReactionUpdated?.Invoke(session.RemoteDeviceId, found.Id);
                        }
                    }

                    await session.SendControlAsync(FrameType.MessageReactionAck, new MessageReactionAckPayload
                    {
                        MessageId = rx.MessageId,
                        ReactorDeviceId = reactorId,
                        UpdatedUnixMs = updatedMs
                    }).ConfigureAwait(false);
                    break;
                }
                case FrameType.MessageReactionAck:
                {
                    var ack = FrameCodec.DeserializeJson<MessageReactionAckPayload>(payload);
                    if (ack is not null && !string.IsNullOrWhiteSpace(ack.MessageId))
                    {
                        string reactorId = string.IsNullOrWhiteSpace(ack.ReactorDeviceId)
                            ? Settings.DeviceId
                            : ack.ReactorDeviceId;
                        _db.RemovePendingReaction(ack.MessageId, reactorId, ack.UpdatedUnixMs);
                    }
                    break;
                }
                case FrameType.Typing:
                {
                    var typing = FrameCodec.DeserializeJson<TypingPayload>(payload);
                    if (typing is not null)
                    {
                        if (_peers.TryGetValue(session.RemoteDeviceId, out var p))
                        {
                            p.IsTyping = typing.IsTyping;
                            PeerUpdated?.Invoke(p);
                        }
                        PeerTypingChanged?.Invoke(session.RemoteDeviceId, typing.IsTyping);
                    }
                    break;
                }
                case FrameType.MessageEdit:
                {
                    var edit = FrameCodec.DeserializeJson<MessageEditPayload>(payload);
                    if (edit is null || string.IsNullOrWhiteSpace(edit.MessageId)) return;

                    long editedMs = edit.EditedUnixMs > 0
                        ? edit.EditedUnixMs
                        : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    DateTime editedUtc = DateTimeOffset.FromUnixTimeMilliseconds(editedMs).UtcDateTime;

                    var list = GetChatHistory(session.RemoteDeviceId);
                    ChatMessage? found;
                    lock (list)
                        found = list.FirstOrDefault(m => m.Id == edit.MessageId);

                    if (found is not null && !found.IsOutgoing && !found.IsRecalled && found.Kind == ChatMessageKind.Text)
                    {
                        if (!found.EditedUtc.HasValue || editedUtc >= found.EditedUtc.Value)
                        {
                            found.Text = edit.NewText;
                            found.EditedUtc = editedUtc;
                            PersistMessageIfEnabled(found);
                            MessageEdited?.Invoke(session.RemoteDeviceId, found.Id);
                        }
                    }

                    await session.SendControlAsync(FrameType.MessageEditAck, new MessageEditAckPayload
                    {
                        MessageId = edit.MessageId,
                        EditedUnixMs = editedMs
                    }).ConfigureAwait(false);
                    break;
                }
                case FrameType.MessageEditAck:
                {
                    var ack = FrameCodec.DeserializeJson<MessageEditAckPayload>(payload);
                    if (ack is not null && !string.IsNullOrWhiteSpace(ack.MessageId))
                        _db.RemovePendingEdit(ack.MessageId, ack.EditedUnixMs);
                    break;
                }
                case FrameType.MessagePin:
                {
                    var pin = FrameCodec.DeserializeJson<MessagePinPayload>(payload);
                    if (pin is null || string.IsNullOrWhiteSpace(pin.MessageId)) return;

                    long pinnedMs = pin.PinnedUnixMs > 0
                        ? pin.PinnedUnixMs
                        : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    DateTime pinnedUtc = DateTimeOffset.FromUnixTimeMilliseconds(pinnedMs).UtcDateTime;

                    var list = GetChatHistory(session.RemoteDeviceId);
                    ChatMessage? found;
                    lock (list)
                        found = list.FirstOrDefault(m => m.Id == pin.MessageId);

                    if (found is not null && !found.IsRecalled)
                    {
                        if (!found.PinnedUtc.HasValue || pinnedUtc >= found.PinnedUtc.Value)
                        {
                            found.IsPinned = pin.IsPinned;
                            found.PinnedUtc = pinnedUtc;
                            PersistMessageIfEnabled(found);
                            MessagePinUpdated?.Invoke(session.RemoteDeviceId, found.Id);
                        }
                    }

                    await session.SendControlAsync(FrameType.MessagePinAck, new MessagePinAckPayload
                    {
                        MessageId = pin.MessageId,
                        PinnedUnixMs = pinnedMs
                    }).ConfigureAwait(false);
                    break;
                }
                case FrameType.MessagePinAck:
                {
                    var ack = FrameCodec.DeserializeJson<MessagePinAckPayload>(payload);
                    if (ack is not null && !string.IsNullOrWhiteSpace(ack.MessageId))
                        _db.RemovePendingPin(ack.MessageId, ack.PinnedUnixMs);
                    break;
                }
                case FrameType.FileOffer:
                case FrameType.FileAccept:
                case FrameType.FileReject:
                case FrameType.FileChunk:
                case FrameType.FileDone:
                case FrameType.FileDoneAck:
                case FrameType.FileCancel:
                case FrameType.FilePause:
                case FrameType.FileResume:
                    await _transfers.HandleFrameAsync(session, type, payload).ConfigureAwait(false);
                    break;
                case FrameType.WhiteboardOp:
                {
                    var op = FrameCodec.DeserializeJson<WhiteboardOpMessage>(payload);
                    if (op is null) return;
                    var board = _whiteboards.GetOrCreateBoard(session.RemoteDeviceId);
                    if (op.OpType == WhiteboardOpType.StrokePreview)
                    {
                        foreach (var el in op.Elements)
                            board.ApplyLivePreview(el);
                    }
                    else
                    {
                        board.ApplyRemoteOp(op);
                    }
                    WhiteboardOpReceived?.Invoke(session.RemoteDeviceId, op);
                    break;
                }
                case FrameType.WhiteboardAsset:
                {
                    var asset = FrameCodec.DeserializeJson<WhiteboardAssetPayload>(payload);
                    if (asset is null || string.IsNullOrWhiteSpace(asset.AssetId)) return;
                    byte[] raw = Convert.FromBase64String(asset.Base64Data);
                    var board = _whiteboards.GetOrCreateBoard(session.RemoteDeviceId);
                    board.StoreAsset(asset.AssetId, raw);
                    WhiteboardAssetReceived?.Invoke(session.RemoteDeviceId, asset);
                    break;
                }
                case FrameType.WhiteboardSyncReq:
                {
                    var board = _whiteboards.GetOrCreateBoard(session.RemoteDeviceId);
                    foreach (var (assetId, bytes) in board.SnapshotAssets())
                    {
                        await session.SendControlAsync(FrameType.WhiteboardAsset, new WhiteboardAssetPayload
                        {
                            AssetId = assetId,
                            Base64Data = Convert.ToBase64String(bytes)
                        }).ConfigureAwait(false);
                    }
                    await session.SendControlAsync(FrameType.WhiteboardSyncSnapshot, board.CreateSnapshot()).ConfigureAwait(false);
                    break;
                }
                case FrameType.WhiteboardSyncSnapshot:
                {
                    var snap = FrameCodec.DeserializeJson<WhiteboardSnapshotMessage>(payload);
                    if (snap is null) return;
                    var board = _whiteboards.GetOrCreateBoard(session.RemoteDeviceId);
                    board.ApplyRemoteOrSnapshot(snap, replaceExisting: false);
                    WhiteboardSnapshotReceived?.Invoke(session.RemoteDeviceId, snap);
                    break;
                }
                case FrameType.WhiteboardCursor:
                {
                    var cursor = FrameCodec.DeserializeJson<WhiteboardCursorPayload>(payload);
                    if (cursor is not null)
                        WhiteboardCursorReceived?.Invoke(session.RemoteDeviceId, cursor);
                    break;
                }
                case FrameType.CallInvite:
                {
                    var invite = FrameCodec.DeserializeJson<CallInvitePayload>(payload);
                    if (invite is not null)
                        CallInviteReceived?.Invoke(session.RemoteDeviceId, invite);
                    break;
                }
                case FrameType.CallAccept:
                {
                    var accept = FrameCodec.DeserializeJson<CallAcceptPayload>(payload);
                    if (accept is not null)
                        CallAccepted?.Invoke(session.RemoteDeviceId, accept);
                    break;
                }
                case FrameType.CallReject:
                {
                    var reject = FrameCodec.DeserializeJson<CallRejectPayload>(payload);
                    if (reject is not null)
                        CallRejected?.Invoke(session.RemoteDeviceId, reject);
                    break;
                }
                case FrameType.CallHangup:
                {
                    var hangup = FrameCodec.DeserializeJson<CallHangupPayload>(payload);
                    if (hangup is not null)
                        CallEnded?.Invoke(session.RemoteDeviceId, hangup);
                    break;
                }
                case FrameType.CallMediaState:
                {
                    var state = FrameCodec.DeserializeJson<CallMediaStatePayload>(payload);
                    if (state is not null)
                        CallMediaStateReceived?.Invoke(session.RemoteDeviceId, state);
                    break;
                }
                case FrameType.CallConfigUpdate:
                {
                    var cfg = FrameCodec.DeserializeJson<CallConfigUpdatePayload>(payload);
                    if (cfg is not null)
                        CallConfigUpdated?.Invoke(session.RemoteDeviceId, cfg);
                    break;
                }
                case FrameType.CallKeyframeReq:
                {
                    var req = FrameCodec.DeserializeJson<CallKeyframeReqPayload>(payload);
                    if (req is not null)
                        CallKeyframeRequested?.Invoke(session.RemoteDeviceId, req);
                    break;
                }
                case FrameType.CallAnnotateOp:
                {
                    var op = FrameCodec.DeserializeJson<CallAnnotateOpPayload>(payload);
                    if (op is not null)
                        CallAnnotateOpReceived?.Invoke(session.RemoteDeviceId, op);
                    break;
                }
                case FrameType.CallAnnotateClear:
                {
                    var clr = FrameCodec.DeserializeJson<CallAnnotateClearPayload>(payload);
                    if (clr is not null)
                        CallAnnotateClearReceived?.Invoke(session.RemoteDeviceId, clr);
                    break;
                }
                case FrameType.GameInvite:
                {
                    var invite = FrameCodec.DeserializeJson<GameInvitePayload>(payload);
                    if (invite is not null)
                        GameInviteReceived?.Invoke(session.RemoteDeviceId, invite);
                    break;
                }
                case FrameType.GameAccept:
                {
                    var accept = FrameCodec.DeserializeJson<GameAcceptPayload>(payload);
                    if (accept is not null)
                        GameAccepted?.Invoke(session.RemoteDeviceId, accept);
                    break;
                }
                case FrameType.GameReject:
                {
                    var reject = FrameCodec.DeserializeJson<GameRejectPayload>(payload);
                    if (reject is not null)
                        GameRejected?.Invoke(session.RemoteDeviceId, reject);
                    break;
                }
                case FrameType.GameStart:
                {
                    var start = FrameCodec.DeserializeJson<GameStartPayload>(payload);
                    if (start is not null)
                        GameStarted?.Invoke(session.RemoteDeviceId, start);
                    break;
                }
                case FrameType.GameStateSync:
                {
                    var sync = FrameCodec.DeserializeJson<GameStateSyncPayload>(payload);
                    if (sync is not null)
                        GameStateSyncReceived?.Invoke(session.RemoteDeviceId, sync);
                    break;
                }
                case FrameType.GameAttack:
                {
                    var atk = FrameCodec.DeserializeJson<GameAttackPayload>(payload);
                    if (atk is not null)
                        GameAttackReceived?.Invoke(session.RemoteDeviceId, atk);
                    break;
                }
                case FrameType.GameEvent:
                {
                    var ge = FrameCodec.DeserializeJson<GameEventPayload>(payload);
                    if (ge is not null)
                        GameEventReceived?.Invoke(session.RemoteDeviceId, ge);
                    break;
                }
                case FrameType.GameRematch:
                {
                    var rematch = FrameCodec.DeserializeJson<GameRematchPayload>(payload);
                    if (rematch is not null)
                        GameRematchReceived?.Invoke(session.RemoteDeviceId, rematch);
                    break;
                }
                case FrameType.GameLeave:
                {
                    var leave = FrameCodec.DeserializeJson<GameLeavePayload>(payload);
                    if (leave is not null)
                        GameLeaveReceived?.Invoke(session.RemoteDeviceId, leave);
                    break;
                }
                case FrameType.GameRoomUpdate:
                {
                    var roomUpdate = FrameCodec.DeserializeJson<GameRoomUpdatePayload>(payload);
                    if (roomUpdate is not null)
                        GameRoomUpdateReceived?.Invoke(session.RemoteDeviceId, roomUpdate);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            LogDiagnostic("FRAME", $"Frame {type} handling error: {ex.Message}");
        }
    }

    private void OnTransferAdded(FileTransferItem item)
    {
        var msg = new ChatMessage
        {
            Id = "xfer-" + item.TransferId,
            PeerDeviceId = item.PeerDeviceId,
            IsOutgoing = item.IsOutgoing,
            TimestampUtc = item.CreatedUtc,
            Kind = item.IsVoiceMessage
                ? ChatMessageKind.Voice
                : (item.IsImage ? ChatMessageKind.Image : ChatMessageKind.File),
            Text = item.IsVoiceMessage
                ? (item.VoiceDurationSeconds.HasValue ? $"[Voice] {TimeSpan.FromSeconds(item.VoiceDurationSeconds.Value):m\\:ss}" : "[Voice]")
                : (item.RootFolderName is not null ? $"[{item.RootFolderName}] {item.RelativePath}" : item.FileName),
            TransferId = item.TransferId,
            BatchId = item.BatchId,
            FileName = item.FileName,
            RelativePath = item.RelativePath,
            RootFolderName = item.RootFolderName,
            FileSize = item.TotalBytes,
            LocalFilePath = item.LocalPath,
            TransferState = item.State,
            ProgressPercent = item.TotalBytes > 0 ? item.TransferredBytes * 100.0 / item.TotalBytes : 100,
            VoiceDurationSeconds = item.VoiceDurationSeconds,
            VoiceWaveformJson = item.VoiceWaveformJson
        };

        AppendMessageToHistory(item.PeerDeviceId, msg);
        _db.UpsertTransfer(item);

        if (!item.IsOutgoing && _peers.TryGetValue(item.PeerDeviceId, out var peer))
        {
            peer.UnreadCount++;
            PeerUpdated?.Invoke(peer);
        }

        MessageReceived?.Invoke(msg);
        TransferAdded?.Invoke(item);
    }

    private void OnTransferUpdated(FileTransferItem item)
    {
        var list = GetChatHistory(item.PeerDeviceId);
        var msg = list.LastOrDefault(m => m.TransferId == item.TransferId);
        if (msg is not null)
        {
            msg.TransferState = item.State;
            msg.LocalFilePath = item.LocalPath;
            msg.ProgressPercent = item.TotalBytes > 0 ? item.TransferredBytes * 100.0 / item.TotalBytes : 100;
            msg.BytesPerSecond = item.BytesPerSecond;
            msg.TransferError = item.ErrorMessage;
            if (item.State is TransferState.Completed or TransferState.Failed or TransferState.Cancelled or TransferState.Paused)
            {
                PersistMessageIfEnabled(msg);
                _db.UpsertTransfer(item);
            }
        }
        TransferUpdated?.Invoke(item);
    }

    private void AppendMessageToHistory(string peerDeviceId, ChatMessage msg)
    {
        var list = GetChatHistory(peerDeviceId);
        lock (list)
            list.Add(msg);
        PersistMessageIfEnabled(msg);
    }

    private void PersistMessageIfEnabled(ChatMessage msg)
    {
        if (!Settings.SaveChatHistory) return;
        _db.UpsertMessage(msg);
    }

    private void EvaluateAndPinPeerIdentity(PeerInfo peer, PeerSession session)
    {
        peer.SafetyCode = session.SafetyCode;
        peer.RemoteIdentityFingerprintFull = session.RemoteIdentityFingerprint;
        peer.RemoteIdentityFingerprint = DeviceIdentity.FormatShortFingerprint(session.RemoteIdentityFingerprint);

        if (!session.IsEncrypted || string.IsNullOrWhiteSpace(session.RemoteIdentityFingerprint) ||
            string.IsNullOrWhiteSpace(session.RemoteIdentityPublicKeySpkiBase64))
        {
            peer.TrustState = IdentityTrustState.Unknown;
            return;
        }

        var existing = _db.GetTrustedIdentity(peer.DeviceId);
        if (existing is null)
        {
            if (Settings.RequireFirstTimeTrust)
            {
                peer.TrustState = IdentityTrustState.UnverifiedNew;
                peer.IsTrusted = false;
                LogDiagnostic("SEC", $"New peer identity for {peer.EffectiveName} requires SAS verification (SAS={session.SafetyCode}, FP={peer.RemoteIdentityFingerprint}).");
            }
            else
            {
                _db.UpsertTrustedIdentity(peer.DeviceId, session.RemoteIdentityFingerprint, session.RemoteIdentityPublicKeySpkiBase64, isVerified: false);
                peer.TrustState = IdentityTrustState.TrustedTofu;
                LogDiagnostic("SEC", $"TOFU pinned identity for {peer.EffectiveName} (FP={peer.RemoteIdentityFingerprint}, SAS={session.SafetyCode}).");
            }
        }
        else if (string.Equals(existing.Fingerprint, session.RemoteIdentityFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            peer.TrustState = existing.IsVerified ? IdentityTrustState.Verified : IdentityTrustState.TrustedTofu;
            peer.IsTrusted = existing.IsVerified;
        }
        else
        {
            peer.TrustState = IdentityTrustState.IdentityChanged;
            peer.IsTrusted = false;
            LogDiagnostic("SEC", $"WARNING: Identity key CHANGED for {peer.EffectiveName}! Old={DeviceIdentity.FormatShortFingerprint(existing.Fingerprint)}, New={peer.RemoteIdentityFingerprint}, SAS={session.SafetyCode}");
        }
    }

    public void TrustPeerIdentity(string peerDeviceId)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || string.IsNullOrWhiteSpace(session.RemoteIdentityFingerprint) ||
            string.IsNullOrWhiteSpace(session.RemoteIdentityPublicKeySpkiBase64))
            return;

        _db.UpsertTrustedIdentity(peerDeviceId, session.RemoteIdentityFingerprint, session.RemoteIdentityPublicKeySpkiBase64, isVerified: true);
        Settings.TrustedDeviceIds.Add(peerDeviceId);
        SaveSettings();

        if (_peers.TryGetValue(peerDeviceId, out var peer))
        {
            peer.IsTrusted = true;
            peer.TrustState = IdentityTrustState.Verified;
            LogDiagnostic("SEC", $"User verified SAS ({session.SafetyCode}) and trusted {peer.EffectiveName} (FP={peer.RemoteIdentityFingerprint}).");
            PeerUpdated?.Invoke(peer);
        }
    }

    public void ResetPeerTrust(string peerDeviceId)
    {
        _db.RemoveTrustedIdentity(peerDeviceId);
        Settings.TrustedDeviceIds.Remove(peerDeviceId);
        SaveSettings();

        if (_peers.TryGetValue(peerDeviceId, out var peer))
        {
            peer.IsTrusted = false;
            var session = _connManager.GetActiveSession(peerDeviceId);
            if (session is not null)
                peer.TrustState = string.IsNullOrWhiteSpace(session.RemoteIdentityFingerprint)
                    ? IdentityTrustState.Unknown
                    : IdentityTrustState.UnverifiedNew;
            else
                peer.TrustState = IdentityTrustState.Unknown;

            LogDiagnostic("SEC", $"Reset trusted identity for {peer.EffectiveName}.");
            PeerUpdated?.Invoke(peer);
        }
    }

    private void ApplySavedPeerPreferences(PeerInfo peer)
    {
        peer.IsPinned = Settings.PinnedDeviceIds.Contains(peer.DeviceId);
        var savedId = _db.GetTrustedIdentity(peer.DeviceId);
        peer.IsTrusted = savedId?.IsVerified ?? Settings.TrustedDeviceIds.Contains(peer.DeviceId);
        if (Settings.DeviceAliases.TryGetValue(peer.DeviceId, out string? alias))
            peer.CustomAlias = alias;
    }

    private static void SyncPeerFromSession(PeerInfo peer, PeerSession session)
    {
        if (!session.IsAlive)
            return;

        peer.TransportMode = session.Mode;
        peer.IsEncrypted = session.IsEncrypted;
        peer.CipherName = session.CipherName;
        peer.RttMs = session.RttMs;
        peer.LastHeartbeatUtc = session.LastHeartbeatUtc;
        var (cwnd, rtoMs, sent, retx) = session.RudpStats;
        peer.RudpCwnd = cwnd;
        peer.RudpRtoMs = rtoMs;
        peer.PacketsSent = sent;
        peer.PacketsRetransmitted = retx;
        peer.BroadcastPath = session.BroadcastRouteLabel;
        peer.LastError = null;
    }

    private void SweepStalePeers()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-16);
        foreach (var peer in _peers.Values)
        {
            if (peer.IsManual) continue;
            var active = _connManager.GetActiveSession(peer.DeviceId);
            if (active is not null)
            {
                peer.LastSeenUtc = DateTime.UtcNow;
                SyncPeerFromSession(peer, active);
                PeerUpdated?.Invoke(peer);
                continue;
            }

            if (peer.TransportMode is not (TransportMode.Disconnected or TransportMode.Connecting))
            {
                peer.TransportMode = TransportMode.Disconnected;
                peer.IsEncrypted = false;
                peer.CipherName = "Plaintext";
                peer.RttMs = -1;
                PeerUpdated?.Invoke(peer);
            }

            if (peer.IsOnline && peer.LastSeenUtc < cutoff)
            {
                peer.IsOnline = false;
                peer.TransportMode = TransportMode.Disconnected;
                PeerUpdated?.Invoke(peer);
            }
        }
    }

    public void SendWhiteboardPreviewNonBlocking(string peerDeviceId, WhiteboardOpMessage op)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.WhiteboardOp, op).ConfigureAwait(false); } catch { }
        });
    }

    public async Task SendWhiteboardOpAsync(string peerDeviceId, WhiteboardOpMessage op, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            return;

        ClearManualDisconnectState(peer);
        var session = _connManager.GetActiveSession(peerDeviceId)
            ?? await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        var actual = ResolveAndMergePeer(peer, session);
        _autoReconnectPeers[actual.DeviceId] = 1;
        await session.SendControlAsync(FrameType.WhiteboardOp, op, ct).ConfigureAwait(false);
    }

    public async Task SendWhiteboardAssetAsync(string peerDeviceId, WhiteboardAssetPayload asset, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            return;

        ClearManualDisconnectState(peer);
        var session = _connManager.GetActiveSession(peerDeviceId)
            ?? await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        var actual = ResolveAndMergePeer(peer, session);
        _autoReconnectPeers[actual.DeviceId] = 1;
        await session.SendControlAsync(FrameType.WhiteboardAsset, asset, ct).ConfigureAwait(false);
    }

    public async Task RequestWhiteboardSyncAsync(string peerDeviceId, CancellationToken ct = default)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try
        {
            await session.SendControlAsync(FrameType.WhiteboardSyncReq, new { req = 1 }, ct).ConfigureAwait(false);
        }
        catch { }
    }

    public async Task SendWhiteboardSnapshotAsync(string peerDeviceId, CancellationToken ct = default)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;

        var board = _whiteboards.GetOrCreateBoard(peerDeviceId);
        foreach (var (assetId, bytes) in board.SnapshotAssets())
        {
            await session.SendControlAsync(FrameType.WhiteboardAsset, new WhiteboardAssetPayload
            {
                AssetId = assetId,
                Base64Data = Convert.ToBase64String(bytes)
            }, ct).ConfigureAwait(false);
        }
        await session.SendControlAsync(FrameType.WhiteboardSyncSnapshot, board.CreateSnapshot(), ct).ConfigureAwait(false);
    }

    public void SendWhiteboardCursor(string peerDeviceId, WhiteboardCursorPayload cursor)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.WhiteboardCursor, cursor).ConfigureAwait(false); } catch { }
        });
    }

    public PeerSession? GetActivePeerSession(string peerDeviceId) => _connManager.GetActiveSession(peerDeviceId);

    public async Task<PeerSession> EnsurePeerSessionAsync(string peerDeviceId, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");

        ClearManualDisconnectState(peer);
        var session = _connManager.GetActiveSession(peerDeviceId)
            ?? await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        if (!session.IsAlive)
            session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        var actual = ResolveAndMergePeer(peer, session);
        _autoReconnectPeers[actual.DeviceId] = 1;
        return session;
    }

    public async Task SendCallInviteAsync(string peerDeviceId, CallInvitePayload invite, CancellationToken ct = default)
    {
        var session = await EnsurePeerSessionAsync(peerDeviceId, ct).ConfigureAwait(false);
        if (session.Mode == TransportMode.UdpBroadcast)
            throw new InvalidOperationException("Real-time audio/video calls are not supported over Broadcast/Multicast mode.");
        invite.MediaUdpPort = _mediaTransport.BoundUdpPort;
        invite.MediaTcpPort = _mediaTransport.BoundTcpPort;
        await session.SendControlAsync(FrameType.CallInvite, invite, ct).ConfigureAwait(false);
    }

    public async Task SendCallAcceptAsync(string peerDeviceId, CallAcceptPayload accept, CancellationToken ct = default)
    {
        var session = await EnsurePeerSessionAsync(peerDeviceId, ct).ConfigureAwait(false);
        accept.MediaUdpPort = _mediaTransport.BoundUdpPort;
        accept.MediaTcpPort = _mediaTransport.BoundTcpPort;
        await session.SendControlAsync(FrameType.CallAccept, accept, ct).ConfigureAwait(false);
    }

    public async Task SendCallRejectAsync(string peerDeviceId, CallRejectPayload reject)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { await session.SendControlAsync(FrameType.CallReject, reject).ConfigureAwait(false); } catch { }
    }

    public async Task SendCallHangupAsync(string peerDeviceId, CallHangupPayload hangup)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { await session.SendControlAsync(FrameType.CallHangup, hangup).ConfigureAwait(false); } catch { }
    }

    public void SendCallMediaState(string peerDeviceId, CallMediaStatePayload state)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.CallMediaState, state).ConfigureAwait(false); } catch { }
        });
    }

    public void SendCallConfigUpdate(string peerDeviceId, CallConfigUpdatePayload config)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.CallConfigUpdate, config).ConfigureAwait(false); } catch { }
        });
    }

    public void SendCallKeyframeReq(string peerDeviceId, string callId)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.CallKeyframeReq, new CallKeyframeReqPayload { CallId = callId }).ConfigureAwait(false); } catch { }
        });
    }

    public void SendCallAnnotateOp(string peerDeviceId, CallAnnotateOpPayload op)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.CallAnnotateOp, op).ConfigureAwait(false); } catch { }
        });
    }

    public void SendCallAnnotateClear(string peerDeviceId, string callId)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        _ = Task.Run(async () =>
        {
            try { await session.SendControlAsync(FrameType.CallAnnotateClear, new CallAnnotateClearPayload { CallId = callId }).ConfigureAwait(false); } catch { }
        });
    }

    public async Task SendGameInviteAsync(string peerDeviceId, GameInvitePayload invite, CancellationToken ct = default)
    {
        if (!_peers.TryGetValue(peerDeviceId, out var peer))
            throw new KeyNotFoundException($"Unknown peer: {peerDeviceId}");
        ClearManualDisconnectState(peer);
        var session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        await session.SendControlAsync(FrameType.GameInvite, invite, ct).ConfigureAwait(false);
    }

    public async Task SendGameAcceptAsync(string peerDeviceId, GameAcceptPayload accept, CancellationToken ct = default)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive)
        {
            if (!_peers.TryGetValue(peerDeviceId, out var peer)) return;
            session = await _connManager.EnsureConnectedAsync(peer, ct).ConfigureAwait(false);
        }
        await session.SendControlAsync(FrameType.GameAccept, accept, ct).ConfigureAwait(false);
    }

    public async Task SendGameRejectAsync(string peerDeviceId, GameRejectPayload reject)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { await session.SendControlAsync(FrameType.GameReject, reject).ConfigureAwait(false); } catch { }
    }

    public async Task SendGameStartAsync(string peerDeviceId, GameStartPayload start)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { await session.SendControlAsync(FrameType.GameStart, start).ConfigureAwait(false); } catch { }
    }

    public void SendGameStateSync(string peerDeviceId, GameStateSyncPayload sync)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;

        // Per-(peer, slot) coalescing queue preserving unsent BoardChanged=true keyframes:
        // prevents 3P/4P slots from overwriting each other and prevents delta frames from dropping keyframes.
        string key = $"{peerDeviceId}:{sync.SlotIndex}";
        var slot = _gameStateSyncSlots.GetOrAdd(key, _ => new StateSyncSlot());
        bool startPump = false;
        lock (slot)
        {
            if (sync.BoardChanged)
            {
                slot.PendingKeyframe = sync;
                slot.LatestDelta = null;
            }
            else
            {
                slot.LatestDelta = sync;
            }
            if (!slot.Sending)
            {
                slot.Sending = true;
                startPump = true;
            }
        }
        if (!startPump) return;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                GameStateSyncPayload? next;
                lock (slot)
                {
                    if (slot.PendingKeyframe is not null)
                    {
                        next = slot.PendingKeyframe;
                        slot.PendingKeyframe = null;
                    }
                    else if (slot.LatestDelta is not null)
                    {
                        next = slot.LatestDelta;
                        slot.LatestDelta = null;
                    }
                    else
                    {
                        slot.Sending = false;
                        return;
                    }
                }
                var cur = _connManager.GetActiveSession(peerDeviceId);
                if (cur is null || !cur.IsAlive)
                {
                    lock (slot) { slot.PendingKeyframe = null; slot.LatestDelta = null; slot.Sending = false; }
                    return;
                }
                try { await cur.SendControlAsync(FrameType.GameStateSync, next).ConfigureAwait(false); }
                catch { lock (slot) { slot.PendingKeyframe = null; slot.LatestDelta = null; slot.Sending = false; } return; }
            }
        });
    }

    public void SendGameRoomUpdate(string peerDeviceId, GameRoomUpdatePayload update)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { _ = session.SendControlAsync(FrameType.GameRoomUpdate, update); } catch { }
    }

    public async Task SendGameRoomUpdateAsync(string peerDeviceId, GameRoomUpdatePayload update, CancellationToken ct = default)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { await session.SendControlAsync(FrameType.GameRoomUpdate, update, ct).ConfigureAwait(false); } catch { }
    }

    public void SendGameAttack(string peerDeviceId, GameAttackPayload attack)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { _ = session.SendControlAsync(FrameType.GameAttack, attack); } catch { }
    }

    public void SendGameEvent(string peerDeviceId, GameEventPayload gameEvent)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { _ = session.SendControlAsync(FrameType.GameEvent, gameEvent); } catch { }
    }

    public void SendGameRematch(string peerDeviceId, GameRematchPayload rematch)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { _ = session.SendControlAsync(FrameType.GameRematch, rematch); } catch { }
    }

    public void SendGameLeave(string peerDeviceId, GameLeavePayload leave)
    {
        var session = _connManager.GetActiveSession(peerDeviceId);
        if (session is null || !session.IsAlive) return;
        try { _ = session.SendControlAsync(FrameType.GameLeave, leave); } catch { }
    }

    public void RecordGameScore(string gameKind, int boardWidth, string mode, int score, int lines, int level, bool won, string? opponentName = null)
        => _db.RecordGameScore(gameKind, boardWidth, mode, score, lines, level, won, opponentName);

    public GameStatsSummary GetGameStats(string gameKind, int boardWidth)
        => _db.GetGameStats(gameKind, boardWidth);

    public List<GameScoreRecord> GetRecentGameScores(string gameKind, int boardWidth, int limit = 10)
        => _db.GetRecentGameScores(gameKind, boardWidth, limit);

    public void LogMediaDiagnostic(string category, string message) => LogDiagnostic(category, message);

    private void LogDiagnostic(string category, string message)
    {
        _fileLogger.Write(category, message);
        var evt = new DiagnosticEvent { Category = category, Message = message };
        _diagnostics.Enqueue(evt);
        while (_diagnostics.Count > 300)
            _diagnostics.TryDequeue(out _);
        DiagnosticLogged?.Invoke(evt);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _offlineSweepTimer.Dispose();
        _perfLogTimer.Dispose();
        _mediaTransport.Dispose();
        _transfers.Dispose();
        _connManager.Dispose();
        _rudp.Dispose();
        _discovery.RawBroadcastPacketReceived -= _broadcastUdp.ProcessIncomingDatagram;
        _broadcastUdp.Dispose();
        _discovery.Dispose();
        _db.Dispose();
        _identity.Dispose();
        _fileLogger.Dispose();
    }
}
