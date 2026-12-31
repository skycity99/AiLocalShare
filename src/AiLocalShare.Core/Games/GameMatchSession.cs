using System.Collections.Concurrent;
using AiLocalShare.Core.Network;

namespace AiLocalShare.Core.Games;

/// <summary>
/// Headless, UI-free multiplayer session coordinator running over a real <see cref="LanMessengerEngine"/>
/// and <see cref="GameRoomCoordinator"/> using <see cref="GameMultiplayerPolicy"/>.
/// Supports both 1v1 (Gomoku / 2048) and 2-4P Host-Relayed rooms (Tetris / Puyo / Columns / Snake)
/// for deterministic end-to-end protocol verification across all 6 games.
/// </summary>
public sealed class GameMatchSession : IDisposable
{
    private readonly LanMessengerEngine _engine;
    public GameRoomCoordinator Room { get; } = new();
    public GameKind ActiveKind { get; private set; }
    public string MatchId { get; private set; } = string.Empty;
    public string RoomId { get; private set; } = string.Empty;
    public string? HostPeerId { get; private set; }
    public bool IsHost { get; private set; }
    public bool IsMultiPeerRoom { get; private set; }
    public GameGarbageMode ActiveGarbageMode { get; private set; } = GameGarbageMode.Colored;
    public bool IsEnded { get; private set; }
    public bool? LocalWon { get; private set; }
    public int LocalRank { get; private set; }
    public bool IsSpectatingKo { get; private set; }

    public ConcurrentQueue<GameAttackPayload> ReceivedAttacks { get; } = new();
    public ConcurrentQueue<GameEventPayload> ReceivedEvents { get; } = new();
    public ConcurrentQueue<GameStateSyncPayload> ReceivedSyncs { get; } = new();
    public ConcurrentDictionary<int, byte[]> ReconstructedBoards { get; } = new();

    private uint _localSeq;
    private bool _forceFullSync = true;
    private int[] _globalToLocal = [0, 1, 2, 3];
    private bool _disposed;

    public GameMatchSession(LanMessengerEngine engine)
    {
        _engine = engine;
        _engine.GameInviteReceived += OnInvite;
        _engine.GameAccepted += OnAccepted;
        _engine.GameStarted += OnStarted;
        _engine.GameStateSyncReceived += OnStateSync;
        _engine.GameAttackReceived += OnAttack;
        _engine.GameEventReceived += OnEvent;
        _engine.GameLeaveReceived += OnLeave;
    }

    public async Task CreateMatchAsHostAsync(
        GameKind kind,
        IReadOnlyList<(string DeviceId, string Name)> peers,
        GameGarbageMode garbageMode = GameGarbageMode.Colored,
        GameAttackTargetMode targetMode = GameAttackTargetMode.All,
        bool addAiIfSpace = false)
    {
        ActiveKind = kind;
        ActiveGarbageMode = GameMultiplayerPolicy.ResolveGarbageMode(garbageMode);
        IsHost = true;
        IsEnded = false;
        LocalWon = null;
        LocalRank = 0;
        IsSpectatingKo = false;
        _localSeq = 0;
        _forceFullSync = true;

        bool multi = GameMultiplayerPolicy.SupportsMultiPeerRoom(kind);
        IsMultiPeerRoom = multi;
        MatchId = Guid.NewGuid().ToString("N");
        RoomId = multi ? Guid.NewGuid().ToString("N") : string.Empty;

        var targetPeers = multi ? peers.Take(3).ToList() : peers.Take(1).ToList();
        HostPeerId = targetPeers.Count > 0 ? targetPeers[0].DeviceId : null;

        if (multi)
        {
            Room.EnableAttacks = true;
            Room.AttackTargetMode = targetMode;
            Room.GarbageMode = ActiveGarbageMode;
            Room.ResetAsHost(RoomId, MatchId, _engine.Settings.DeviceId, _engine.Settings.DisplayName);
            for (int i = 0; i < targetPeers.Count; i++)
                Room.SetSlot(i + 1, targetPeers[i].DeviceId, targetPeers[i].Name, isAi: false, 0, "Invited");
            if (addAiIfSpace && targetPeers.Count < 3)
                Room.SetSlot(targetPeers.Count + 1, null, "AI-Fill", isAi: true, 2, "Ready");
            _globalToLocal = Room.BuildGlobalToLocalMap(_engine.Settings.DeviceId);
        }

        var slotsSnap = multi ? Room.GetSlotsSnapshot().ToList() : null;
        for (int i = 0; i < targetPeers.Count; i++)
        {
            await _engine.SendGameInviteAsync(targetPeers[i].DeviceId, new GameInvitePayload
            {
                MatchId = MatchId,
                RoomId = multi ? RoomId : null,
                HostDeviceId = _engine.Settings.DeviceId,
                GlobalSlot = i + 1,
                GameKind = kind.ToProtocolName(),
                EnableAttacks = true,
                AttackTargetMode = (int)targetMode,
                GarbageMode = (int)ActiveGarbageMode,
                Slots = slotsSnap
            }).ConfigureAwait(false);
        }
    }

    public async Task StartRoomMatchAsHostAsync()
    {
        if (!IsHost) return;
        IsEnded = false;
        LocalWon = null;
        LocalRank = 0;
        IsSpectatingKo = false;
        _localSeq = 0;
        _forceFullSync = true;

        var payload = new GameStartPayload
        {
            MatchId = MatchId,
            RoomId = IsMultiPeerRoom ? RoomId : null,
            HostDeviceId = _engine.Settings.DeviceId,
            GameKind = ActiveKind.ToProtocolName(),
            StartUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 50,
            EnableAttacks = Room.EnableAttacks,
            AttackTargetMode = (int)Room.AttackTargetMode,
            GarbageMode = (int)ActiveGarbageMode,
            Slots = IsMultiPeerRoom ? Room.GetSlotsSnapshot().ToList() : null
        };

        if (IsMultiPeerRoom)
        {
            foreach (var s in Room.GetSlotsSnapshot())
                if (s.GlobalSlot > 0 && !s.IsAi && s.State == "Ready" && !string.IsNullOrEmpty(s.DeviceId))
                    await _engine.SendGameStartAsync(s.DeviceId, payload).ConfigureAwait(false);
        }
        else if (HostPeerId is not null)
        {
            await _engine.SendGameStartAsync(HostPeerId, payload).ConfigureAwait(false);
        }
    }

    public async Task RematchAsHostAsync()
    {
        if (!IsHost || !IsMultiPeerRoom) return;
        MatchId = Guid.NewGuid().ToString("N");
        Room.ResetRanksForRematch(MatchId);
        await StartRoomMatchAsHostAsync().ConfigureAwait(false);
    }

    public void SendLocalBoard(byte[] cells, int width, int height, bool forceFull = false, int score = 100)
    {
        bool boardChanged = _forceFullSync || forceFull;
        _forceFullSync = false;
        int mySlot = IsMultiPeerRoom ? Math.Max(0, Room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)) : 0;
        var payload = new GameStateSyncPayload
        {
            MatchId = MatchId,
            Seq = ++_localSeq,
            SlotIndex = (byte)mySlot,
            BoardChanged = boardChanged,
            Width = width,
            Height = height,
            CellsBase64 = boardChanged ? Convert.ToBase64String(cells) : null,
            Score = score
        };

        if (IsMultiPeerRoom && IsHost)
        {
            foreach (var s in Room.GetSlotsSnapshot())
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    _engine.SendGameStateSync(s.DeviceId, payload);
        }
        else if (HostPeerId is not null)
        {
            _engine.SendGameStateSync(HostPeerId, payload);
        }
    }

    public void SendLocalAttack(int lines, string? attackId = null)
    {
        string id = attackId ?? Guid.NewGuid().ToString("N");
        if (IsMultiPeerRoom && IsHost)
        {
            RouteHostAttack(0, lines, id);
            return;
        }
        if (HostPeerId is null) return;
        int mySlot = IsMultiPeerRoom ? Math.Max(0, Room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)) : 0;
        _engine.SendGameAttack(HostPeerId, new GameAttackPayload
        {
            MatchId = MatchId,
            AttackId = id,
            FromSlot = (byte)mySlot,
            Lines = lines
        });
    }

    public void SendLocalEvent(string eventType, int value = 0, string? jsonData = null)
    {
        int mySlot = IsMultiPeerRoom ? Math.Max(0, Room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)) : 0;
        var ev = new GameEventPayload { MatchId = MatchId, SlotIndex = (byte)mySlot, EventType = eventType, Value = value, JsonData = jsonData };
        if (IsMultiPeerRoom && IsHost)
        {
            if (eventType == "Skill") { RouteHostSkill(0, (GameSkillKind)value, 4.0); return; }
            BroadcastEventToOthers(null, ev);
        }
        else if (HostPeerId is not null)
        {
            _engine.SendGameEvent(HostPeerId, ev);
        }
    }

    public void ReportLocalEliminated()
    {
        if (IsMultiPeerRoom && IsHost)
        {
            EliminateSlotOnHost(0, "KO");
            return;
        }
        SendLocalEvent("GameOver");
    }

    public void Report2048Reached()
    {
        IsEnded = true;
        LocalWon = true;
        LocalRank = 1;
        SendLocalEvent("Reached2048");
    }

    private void OnInvite(string peerId, GameInvitePayload invite)
    {
        ActiveKind = GameKindHelper.Parse(invite.GameKind);
        MatchId = invite.MatchId;
        HostPeerId = peerId;
        IsHost = false;
        ActiveGarbageMode = GameMultiplayerPolicy.ResolveGarbageMode((GameGarbageMode)invite.GarbageMode);
        IsMultiPeerRoom = invite.Slots is { Count: > 0 } && !string.IsNullOrEmpty(invite.RoomId);
        if (IsMultiPeerRoom)
        {
            RoomId = invite.RoomId!;
            Room.EnableAttacks = invite.EnableAttacks;
            Room.AttackTargetMode = (GameAttackTargetMode)invite.AttackTargetMode;
            Room.GarbageMode = ActiveGarbageMode;
            Room.LoadFromPayload(RoomId, MatchId, invite.HostDeviceId ?? peerId, isHost: false, invite.Slots!);
            _globalToLocal = Room.BuildGlobalToLocalMap(_engine.Settings.DeviceId);
        }
        _ = _engine.SendGameAcceptAsync(peerId, new GameAcceptPayload
        {
            MatchId = invite.MatchId,
            RoomId = invite.RoomId,
            GlobalSlot = invite.GlobalSlot,
            GameKind = invite.GameKind
        });
    }

    private void OnAccepted(string peerId, GameAcceptPayload accept)
    {
        if (!IsHost || !string.Equals(MatchId, accept.MatchId, StringComparison.Ordinal)) return;
        if (IsMultiPeerRoom)
            Room.TryUpdateSlotStateByDevice(peerId, "Ready", out _);
    }

    private void OnStarted(string peerId, GameStartPayload start)
    {
        if (!string.Equals(HostPeerId, peerId, StringComparison.OrdinalIgnoreCase)) return;
        ActiveKind = GameKindHelper.Parse(start.GameKind);
        MatchId = start.MatchId;
        ActiveGarbageMode = GameMultiplayerPolicy.ResolveGarbageMode((GameGarbageMode)start.GarbageMode);
        IsEnded = false;
        LocalWon = null;
        LocalRank = 0;
        IsSpectatingKo = false;
        _localSeq = 0;
        _forceFullSync = true;
        if (start.Slots is { Count: > 0 } && !string.IsNullOrEmpty(start.RoomId))
        {
            IsMultiPeerRoom = true;
            RoomId = start.RoomId;
            Room.EnableAttacks = start.EnableAttacks;
            Room.AttackTargetMode = (GameAttackTargetMode)start.AttackTargetMode;
            Room.GarbageMode = ActiveGarbageMode;
            Room.LoadFromPayload(RoomId, MatchId, start.HostDeviceId ?? peerId, isHost: false, start.Slots);
            _globalToLocal = Room.BuildGlobalToLocalMap(_engine.Settings.DeviceId);
        }
    }

    private void OnStateSync(string peerId, GameStateSyncPayload sync)
    {
        if (!string.Equals(MatchId, sync.MatchId, StringComparison.Ordinal)) return;
        if (IsMultiPeerRoom && IsHost)
        {
            foreach (var s in Room.GetSlotsSnapshot())
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId)
                    && !string.Equals(s.DeviceId, peerId, StringComparison.OrdinalIgnoreCase)
                    && s.State is "Ready" or "KO")
                    _engine.SendGameStateSync(s.DeviceId, sync);
        }
        ReceivedSyncs.Enqueue(sync);
        if (Room.TryApplyStateSync(sync, out var cells, out _) && cells is not null)
            ReconstructedBoards[sync.SlotIndex] = (byte[])cells.Clone();
    }

    private void OnAttack(string peerId, GameAttackPayload attack)
    {
        if (!string.Equals(MatchId, attack.MatchId, StringComparison.Ordinal)) return;
        if (IsMultiPeerRoom && IsHost)
        {
            int fromGlobal = Room.FindGlobalSlotByDevice(peerId);
            if (fromGlobal > 0) RouteHostAttack(fromGlobal, attack.Lines, attack.AttackId ?? Guid.NewGuid().ToString("N"));
            return;
        }
        if (IsMultiPeerRoom && !Room.TryRecordAttackId(attack.AttackId)) return;
        ReceivedAttacks.Enqueue(attack);
    }

    private void OnEvent(string peerId, GameEventPayload ev)
    {
        if (!string.Equals(MatchId, ev.MatchId, StringComparison.Ordinal)) return;
        ReceivedEvents.Enqueue(ev);

        if (IsMultiPeerRoom && IsHost && ev.EventType == "GameOver")
        {
            int gSlot = Room.FindGlobalSlotByDevice(peerId);
            if (gSlot > 0) EliminateSlotOnHost(gSlot, "KO");
            return;
        }

        int myGlobal = IsMultiPeerRoom ? Math.Max(0, Room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)) : 0;
        int localSlot = IsMultiPeerRoom ? _globalToLocal[Math.Clamp((int)ev.SlotIndex, 0, 3)] : 1;
        var decision = GameMultiplayerPolicy.EvaluateIncomingEvent(ActiveKind, ev, IsMultiPeerRoom, IsHost, myGlobal, localSlot);

        if (decision.ShouldRouteSkillFromHost)
        {
            int fromGlobal = Room.FindGlobalSlotByDevice(peerId);
            if (fromGlobal > 0) RouteHostSkill(fromGlobal, (GameSkillKind)ev.Value, ev.DurationSec > 0 ? ev.DurationSec : 4.0);
            return;
        }
        if (decision.ShouldRelayToOthers)
            BroadcastEventToOthers(peerId, ev);

        switch (decision.EndAction)
        {
            case MatchEndAction.LocalKoSpectate:
                LocalRank = decision.Rank;
                IsSpectatingKo = true;
                break;
            case MatchEndAction.LocalWin:
                IsEnded = true;
                LocalWon = true;
                LocalRank = 1;
                break;
            case MatchEndAction.LocalLose:
                IsEnded = true;
                LocalWon = false;
                if (LocalRank == 0) LocalRank = decision.Rank;
                break;
        }
    }

    private void OnLeave(string peerId, GameLeavePayload leave)
    {
        if (IsMultiPeerRoom && IsHost)
        {
            int gSlot = Room.FindGlobalSlotByDevice(peerId);
            if (gSlot > 0) EliminateSlotOnHost(gSlot, "Left");
            return;
        }
        if (!IsMultiPeerRoom && string.Equals(HostPeerId, peerId, StringComparison.OrdinalIgnoreCase))
        {
            IsEnded = true;
            LocalWon = true;
        }
    }

    private void RouteHostAttack(int fromGlobal, int lines, string attackId)
    {
        if (!Room.TryRecordAttackId(attackId)) return;
        var targets = Room.ResolveAuthoritativeAttackTargets(fromGlobal);
        var slots = Room.GetSlotsSnapshot();
        foreach (int tgt in targets)
        {
            var payload = new GameAttackPayload
            {
                MatchId = MatchId,
                AttackId = attackId + ":" + tgt,
                FromSlot = (byte)fromGlobal,
                TargetSlot = (byte)tgt,
                Lines = lines
            };
            if (tgt == 0) ReceivedAttacks.Enqueue(payload);
            foreach (var s in slots)
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    _engine.SendGameAttack(s.DeviceId, payload);
        }
    }

    private void RouteHostSkill(int fromGlobal, GameSkillKind skill, double durationSec)
    {
        var targets = Room.ResolveAuthoritativeAttackTargets(fromGlobal);
        var slots = Room.GetSlotsSnapshot();
        foreach (int tgt in targets)
        {
            var ev = new GameEventPayload { MatchId = MatchId, SlotIndex = (byte)tgt, EventType = "Skill", Value = (int)skill, DurationSec = durationSec };
            if (tgt == 0) ReceivedEvents.Enqueue(ev);
            foreach (var s in slots)
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    _engine.SendGameEvent(s.DeviceId, ev);
        }
    }

    private void BroadcastEventToOthers(string? excludePeerId, GameEventPayload ev)
    {
        foreach (var s in Room.GetSlotsSnapshot())
            if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId)
                && (excludePeerId is null || !string.Equals(s.DeviceId, excludePeerId, StringComparison.OrdinalIgnoreCase))
                && s.State is "Ready" or "KO")
                _engine.SendGameEvent(s.DeviceId, ev);
    }

    private void EliminateSlotOnHost(int globalSlot, string state)
    {
        bool matchOver = Room.MarkEliminated(globalSlot, state, out int rank, out int winnerGlobal);
        if (globalSlot == 0) { LocalRank = rank; IsSpectatingKo = true; }
        BroadcastEventToOthers(null, new GameEventPayload { MatchId = MatchId, SlotIndex = (byte)globalSlot, EventType = "KO", Rank = rank });
        if (matchOver)
        {
            if (winnerGlobal >= 0)
                BroadcastEventToOthers(null, new GameEventPayload { MatchId = MatchId, SlotIndex = (byte)winnerGlobal, EventType = "WIN", Rank = 1 });
            IsEnded = true;
            LocalWon = winnerGlobal == 0;
            if (LocalWon == true) LocalRank = 1;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.GameInviteReceived -= OnInvite;
        _engine.GameAccepted -= OnAccepted;
        _engine.GameStarted -= OnStarted;
        _engine.GameStateSyncReceived -= OnStateSync;
        _engine.GameAttackReceived -= OnAttack;
        _engine.GameEventReceived -= OnEvent;
        _engine.GameLeaveReceived -= OnLeave;
    }
}
