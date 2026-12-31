using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;

namespace AiLocalShare.App.ViewModels;

public sealed class GameRoomSlotItem : ObservableObject
{
    public int GlobalSlot { get; init; }
    public string SlotLabel => GlobalSlot == 0 ? "P1 (YOU)" : $"P{GlobalSlot + 1}";
    public string BorderHex => GlobalSlot switch
    {
        0 => "#00E0FF",
        1 => "#FF3E9C",
        2 => "#3AFF80",
        _ => "#FFC82A"
    };

    private string _displayName = string.Empty;
    public string DisplayName { get => _displayName; set => SetProperty(ref _displayName, value); }

    private string _stateText = string.Empty;
    public string StateText { get => _stateText; set => SetProperty(ref _stateText, value); }

    private bool _isAi;
    public bool IsAi { get => _isAi; set => SetProperty(ref _isAi, value); }

    private bool _isOccupied;
    public bool IsOccupied { get => _isOccupied; set => SetProperty(ref _isOccupied, value); }

    private bool _canHostEdit;
    public bool CanHostEdit { get => _canHostEdit; set => SetProperty(ref _canHostEdit, value); }
}

public sealed partial class GamesViewModel
{
    private readonly GameRoomCoordinator _room = new();
    private bool _isMultiPeerRoom;
    private bool _isRoomHost;
    private string? _activeRoomId;
    private uint _localSyncSeq;
    private readonly uint[] _aiSyncSeqs = new uint[MaxOpponentSlots];
    private double _aiSyncAccumMs;
    private int _lastSentBoardHash;
    private readonly int[] _lastAiBoardHashes = new int[MaxOpponentSlots];
    private bool _forceFullBoardSync = true;
    private int[] _globalToLocalMap = [0, 1, 2, 3];
    private readonly string[] _roomOppTitles = [string.Empty, string.Empty, string.Empty];
    private readonly int[] _roomGlobalSlotsByAiIdx = [-1, -1, -1];

    public ObservableCollection<GameRoomSlotItem> RoomSlots { get; } =
    [
        new() { GlobalSlot = 0 },
        new() { GlobalSlot = 1 },
        new() { GlobalSlot = 2 },
        new() { GlobalSlot = 3 }
    ];

    public bool IsRoomHost => _isRoomHost;
    public bool IsMultiPeerRoom => _isMultiPeerRoom;
    public bool IsRoomWaitingOverlay => SessionState == GameSessionState.WaitingInviteResponse && _isMultiPeerRoom;
    public bool IsLegacyWaitingOverlay => SessionState == GameSessionState.WaitingInviteResponse && !_isMultiPeerRoom;
    public bool CanStartRoomMatch => _isRoomHost && _isMultiPeerRoom && _room.ReadyParticipantCount() >= 2;
    public string RoomSummaryText => _isMultiPeerRoom ? $"{_room.ReadyParticipantCount()}/4" : string.Empty;
    public string RoomRulesSummary
    {
        get
        {
            if (!_isMultiPeerRoom) return string.Empty;
            string atk = _activeGarbageAttacksEnabled ? "ATK ON" : "ATK OFF";
            string extra = _activeGameKind switch
            {
                GameKind.Tetris => $"{_activeBoardWidth}×20 · Lv.{_activeStartLevel} · {atk}",
                GameKind.Puyo => $"6×12 · {_activePuyoColors}C · Lv.{_activeStartLevel} · {atk} ({_activeGarbageMode})",
                GameKind.Columns => $"{_activeColumnsWidth}×{_activeColumnsHeight} · {_activeColumnsColors}C · Lv.{_activeStartLevel} · {atk} ({_activeGarbageMode})",
                GameKind.Snake => $"{_activeSnakeWidth}×{_activeSnakeHeight} · {(_activeSnakeMode == SnakeMovementMode.FreeAngle360 ? "360°" : "4-Way")} · {SelectedSnakeSpeedLabel} · {(_activeSnakeWrap ? "Wrap" : "Wall")}",
                _ => $"Lv.{_activeStartLevel}"
            };
            return extra;
        }
    }

    private CancellationTokenSource? _inviteTimeoutCts;

    private void NotifyRoomVisibility()
    {
        OnPropertyChanged(nameof(IsRoomHost));
        OnPropertyChanged(nameof(IsMultiPeerRoom));
        OnPropertyChanged(nameof(IsRoomWaitingOverlay));
        OnPropertyChanged(nameof(IsLegacyWaitingOverlay));
        OnPropertyChanged(nameof(CanStartRoomMatch));
        OnPropertyChanged(nameof(RoomSummaryText));
        OnPropertyChanged(nameof(RoomRulesSummary));
    }

    private void StartInviteTimeoutWatchdog(string matchId)
    {
        CancelInviteTimeoutWatchdog();
        var cts = new CancellationTokenSource();
        _inviteTimeoutCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(45_000, cts.Token).ConfigureAwait(false);
                _ = _dispatcher.BeginInvoke(() =>
                {
                    if (_disposed || cts.IsCancellationRequested) return;
                    if (SessionState == GameSessionState.WaitingInviteResponse && string.Equals(_activeMatchId, matchId, StringComparison.Ordinal))
                    {
                        if (_isMultiPeerRoom && _isRoomHost)
                        {
                            // Mark still-invited peers as Declined/Timeout so host can start or fill AI
                            bool changed = false;
                            foreach (var s in _room.GetSlotsSnapshot())
                            {
                                if (s.GlobalSlot > 0 && !s.IsAi && s.State == "Invited")
                                {
                                    _room.SetSlot(s.GlobalSlot, s.DeviceId, s.DisplayName, isAi: false, 0, "Declined");
                                    changed = true;
                                }
                            }
                            if (changed)
                            {
                                RefreshRoomSlotsUi();
                                UpdateRoomStatusText();
                                BroadcastRoomUpdate();
                            }
                        }
                        else if (!_isMultiPeerRoom)
                        {
                            StatusMessage = LocalizationService.Instance["Games.InviteDeclined"] + " (Timeout)";
                            SessionState = GameSessionState.Lobby;
                            _isPvp = false;
                            _activeMatchId = null;
                            _activeOpponentId = null;
                        }
                    }
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelInviteTimeoutWatchdog()
    {
        try { _inviteTimeoutCts?.Cancel(); _inviteTimeoutCts?.Dispose(); } catch { }
        _inviteTimeoutCts = null;
    }

    public ICommand FillRoomSlotAiCommand { get; private set; } = null!;
    public ICommand ClearRoomSlotCommand { get; private set; } = null!;
    public ICommand StartRoomMatchCommand { get; private set; } = null!;

    private void InitRoomCommands()
    {
        FillRoomSlotAiCommand = new RelayCommand(p =>
        {
            if (!_isRoomHost || SessionState != GameSessionState.WaitingInviteResponse) return;
            if (p is int slot && slot is >= 1 and <= 3)
            {
                _room.SetSlot(slot, null, $"AI-{slot} ({GetAiLabel(SelectedAiDifficulty)})", isAi: true, (int)SelectedAiDifficulty, "Ready");
                RefreshRoomSlotsUi();
                UpdateRoomStatusText();
                BroadcastRoomUpdate();
            }
        });
        ClearRoomSlotCommand = new RelayCommand(p =>
        {
            if (!_isRoomHost || SessionState != GameSessionState.WaitingInviteResponse) return;
            if (p is int slot && slot is >= 1 and <= 3)
            {
                var snap = _room.GetSlotsSnapshot()[slot];
                if (!snap.IsAi && !string.IsNullOrEmpty(snap.DeviceId) && _activeMatchId is not null)
                    _engine.SendGameLeave(snap.DeviceId, new GameLeavePayload { MatchId = _activeMatchId, RoomId = _activeRoomId, SlotIndex = (byte)slot, Reason = "Removed" });
                _room.SetSlot(slot, null, string.Empty, isAi: false, 0, "Empty");
                RefreshRoomSlotsUi();
                UpdateRoomStatusText();
                BroadcastRoomUpdate();
            }
        });
        StartRoomMatchCommand = new RelayCommand(_ => StartMultiPeerRoomMatch());
    }

    public async Task InviteSelectedPeersAsync(PeerViewModel? fallbackSingle)
    {
        var checkedPeers = OnlinePeers.Where(p => p.IsSelectedForGame && p.IsOnline).ToList();
        if (checkedPeers.Count > 3)
        {
            for (int i = 3; i < checkedPeers.Count; i++) checkedPeers[i].IsSelectedForGame = false;
            checkedPeers = checkedPeers.Take(3).ToList();
        }
        if (checkedPeers.Count == 0 && fallbackSingle is { IsOnline: true })
            checkedPeers.Add(fallbackSingle);

        if (checkedPeers.Count == 0)
        {
            await InvitePeerAsync(fallbackSingle);
            return;
        }

        // Gomoku and 2048 are strictly 1v1; never open a 4-slot room for them even if multiple peers are checked.
        if (!GameMultiplayerPolicy.SupportsMultiPeerRoom(SelectedGameKind))
        {
            for (int i = 1; i < checkedPeers.Count; i++) checkedPeers[i].IsSelectedForGame = false;
            await InvitePeerAsync(checkedPeers[0]);
            return;
        }

        string roomId = Guid.NewGuid().ToString("N");
        string matchId = Guid.NewGuid().ToString("N");
        int seed = Random.Shared.Next(1, int.MaxValue);
        _activeRoomId = roomId;
        _activeMatchId = matchId;
        _activeOpponentId = checkedPeers[0].DeviceId;
        _activeOpponentName = string.Join(", ", checkedPeers.Select(p => p.EffectiveName));
        _activeGameKind = SelectedGameKind;
        _activeBoardWidth = GetActiveStatsWidth();
        _activeStartLevel = SelectedStartLevel;
        _activeSeed = seed;
        _activeRngMode = SelectedRngMode;
        _activeSkillsEnabled = EnableSkillsAndZone;
        _activeSpecialsEnabled = EnableSpecialBlocks;
        _activeCascadeEnabled = EnableCascadeGravity;
        _activePartialClearEnabled = EnablePartialClear && SelectedWidth >= 16;
        _activeMaxShiftCharges = SelectedShiftCharges;
        _activeGarbageAttacksEnabled = EnableGarbageAttacks;
        _activeGarbageMode = SelectedGarbageMode;
        if (SelectedGameKind == GameKind.Snake)
        {
            var sp = GetSelectedSnakePreset();
            _activeSnakeWidth = sp.Width;
            _activeSnakeHeight = sp.Height;
            _activeSnakeWrap = SnakeWrapWalls;
            _activeSnakeMode = SelectedSnakeMovementMode;
        }
        _isPvp = true;
        _isMultiPeerRoom = true;
        _isRoomHost = true;
        _isAiEnabledInMatch = false;
        _localSyncSeq = 0;
        _aiSyncAccumMs = 0;
        Array.Clear(_aiSyncSeqs);
        Array.Clear(_lastAiBoardHashes);
        _forceFullBoardSync = true;
        IsBrudpWarning = checkedPeers.Any(p => p.TransportMode == TransportMode.UdpBroadcast);

        _room.EnableAttacks = EnableGarbageAttacks;
        _room.AttackTargetMode = SelectedAttackTargetMode;
        _room.GarbageMode = SelectedGarbageMode;
        _room.ResetAsHost(roomId, matchId, _engine.Settings.DeviceId, _engine.Settings.DisplayName);

        for (int i = 0; i < checkedPeers.Count && i < 3; i++)
            _room.SetSlot(i + 1, checkedPeers[i].DeviceId, checkedPeers[i].EffectiveName, isAi: false, 0, "Invited");

        RefreshRoomSlotsUi();
        SessionState = GameSessionState.WaitingInviteResponse;
        NotifyRoomVisibility();
        UpdateRoomStatusText();
        StartInviteTimeoutWatchdog(matchId);

        var slotsSnap = _room.GetSlotsSnapshot().ToList();
        for (int i = 0; i < checkedPeers.Count && i < 3; i++)
        {
            var peer = checkedPeers[i];
            try
            {
                await _engine.SendGameInviteAsync(peer.DeviceId, new GameInvitePayload
                {
                    MatchId = matchId,
                    RoomId = roomId,
                    HostDeviceId = _engine.Settings.DeviceId,
                    GlobalSlot = i + 1,
                    GameKind = SelectedGameKind.ToProtocolName(),
                    BoardWidth = _activeBoardWidth,
                    BoardHeight = GetActiveBoardHeight(),
                    StartLevel = _activeStartLevel,
                    Seed = seed,
                    RngMode = (int)_activeRngMode,
                    EnableSkillsAndZone = _activeSkillsEnabled,
                    EnableSpecialBlocks = _activeSpecialsEnabled,
                    EnableCascadeGravity = _activeCascadeEnabled,
                    EnablePartialClear = _activePartialClearEnabled,
                    MaxShiftCharges = _activeMaxShiftCharges,
                    EnableAttacks = _activeGarbageAttacksEnabled,
                    AttackTargetMode = (int)SelectedAttackTargetMode,
                    GarbageMode = (int)_activeGarbageMode,
                    Slots = slotsSnap,
                    ExtraJson = BuildCurrentExtraJson(forRecipient: true)
                });
            }
            catch
            {
                _room.SetSlot(i + 1, peer.DeviceId, peer.EffectiveName, isAi: false, 0, "Declined");
            }
        }
        RefreshRoomSlotsUi();
        BroadcastRoomUpdate();
    }

    private void ApplyRoomMetadataToLocalSlots()
    {
        _globalToLocalMap = _room.BuildGlobalToLocalMap(_engine.Settings.DeviceId);
        Array.Clear(_roomOppTitles);
        Array.Fill(_roomGlobalSlotsByAiIdx, -1);
        var snap = _room.GetSlotsSnapshot();
        for (int g = 0; g < 4; g++)
        {
            int local = _globalToLocalMap[g];
            if (local is >= 1 and <= 3)
            {
                _roomOppTitles[local - 1] = string.IsNullOrEmpty(snap[g].DisplayName) ? $"P{g + 1}" : snap[g].DisplayName;
                if (snap[g].Rank > 0)
                {
                    _oppRanks[local - 1] = snap[g].Rank;
                    _puyoOppRanks[local - 1] = snap[g].Rank;
                    _columnsOppRanks[local - 1] = snap[g].Rank;
                }
            }
        }
        OnPropertyChanged(nameof(ActiveTetrisParticipantCount));
        OnPropertyChanged(nameof(ActivePuyoParticipantCount));
        OnPropertyChanged(nameof(ActiveColumnsParticipantCount));
    }

    private void StartMultiPeerRoomMatch()
    {
        if (!_isRoomHost || !_isMultiPeerRoom || _activeMatchId is null) return;
        CancelInviteTimeoutWatchdog();
        var slotsSnap = _room.GetSlotsSnapshot();
        var readyHumans = slotsSnap.Where(s => !s.IsAi && s.State == "Ready" && s.GlobalSlot > 0 && !string.IsNullOrEmpty(s.DeviceId)).ToList();
        if (_room.ReadyParticipantCount() < 2) return;

        long startUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2600;
        int bh = GetActiveBoardHeight();
        var startPayload = new GameStartPayload
        {
            MatchId = _activeMatchId,
            RoomId = _activeRoomId,
            HostDeviceId = _engine.Settings.DeviceId,
            GameKind = _activeGameKind.ToProtocolName(),
            BoardWidth = _activeBoardWidth,
            BoardHeight = bh,
            StartLevel = _activeStartLevel,
            Seed = _activeSeed,
            StartUnixMs = startUnix,
            RngMode = (int)_activeRngMode,
            EnableSkillsAndZone = _activeSkillsEnabled,
            EnableSpecialBlocks = _activeSpecialsEnabled,
            EnableCascadeGravity = _activeCascadeEnabled,
            EnablePartialClear = _activePartialClearEnabled,
            MaxShiftCharges = _activeMaxShiftCharges,
            EnableAttacks = _activeGarbageAttacksEnabled,
            AttackTargetMode = (int)SelectedAttackTargetMode,
            GarbageMode = (int)_activeGarbageMode,
            Slots = slotsSnap.ToList(),
            ExtraJson = BuildCurrentExtraJson(forRecipient: true)
        };

        foreach (var h in readyHumans)
            _ = _engine.SendGameStartAsync(h.DeviceId!, startPayload);

        // Configure host-side AI fill count cleanly so BeginMatch / BeginNewGameMatch leaves AI slots active when present.
        var aiSlots = slotsSnap.Where(s => s.IsAi && s.State == "Ready" && s.GlobalSlot > 0).ToList();
        _isAiEnabledInMatch = false;
        _activeOpponentCount = Math.Max(0, _room.GetActiveParticipants().Count - 1);
        ApplyRoomMetadataToLocalSlots();
        Array.Clear(_aiSyncSeqs);
        Array.Clear(_lastAiBoardHashes);
        _localSyncSeq = 0;
        _forceFullBoardSync = true;

        if (_activeGameKind == GameKind.Tetris)
            BeginMatch(_activeBoardWidth, 20, _activeStartLevel, _activeSeed, startUnix);
        else
            BeginNewGameMatch(_activeGameKind, _activeBoardWidth, _activeStartLevel, _activeSeed, startUnix, BuildCurrentExtraJson(forRecipient: false));

        if (aiSlots.Count > 0 && _activeGameKind != GameKind.Snake)
            SpawnHostRoomAiEngines(aiSlots);
        else if (_activeGameKind == GameKind.Snake && _cachedSnakeSnap is not null)
            SendSnakeStateSnapshot(_cachedSnakeSnap);
    }

    private void SpawnHostRoomAiEngines(List<GameRoomSlot> aiSlots)
    {
        lock (_stateLock)
        {
            for (int i = 0; i < aiSlots.Count && i < MaxOpponentSlots; i++)
            {
                var slot = aiSlots[i];
                int gSlot = slot.GlobalSlot;
                int localIdx = Math.Clamp(_globalToLocalMap[gSlot] - 1, 0, MaxOpponentSlots - 1);
                var diff = (TetrisAiDifficulty)Math.Clamp(slot.AiDifficulty, 0, 3);
                _roomGlobalSlotsByAiIdx[localIdx] = gSlot;

                if (_activeGameKind == GameKind.Tetris)
                {
                    var cfg = new TetrisConfig(
                        _activeBoardWidth, 20, _activeStartLevel, _activeSeed ^ (0x51A7 + gSlot * 0x1337),
                        _activeRngMode, _activeSkillsEnabled, _activeSpecialsEnabled,
                        _activeCascadeEnabled, _activePartialClearEnabled, _activeMaxShiftCharges);
                    var eng = new TetrisEngine(cfg);
                    int visualSlot = localIdx + 1;
                    eng.LinesCleared += ev => { if (localIdx == 0) LineClearVisual?.Invoke(false, ev, _activeBoardWidth, 20); SlotLineClearVisual?.Invoke(visualSlot, ev, _activeBoardWidth, 20); };
                    eng.PieceLocked += ev => { if (localIdx == 0) LockVisual?.Invoke(false, ev); SlotLockVisual?.Invoke(visualSlot, ev); };
                    eng.AttackGenerated += (lines, cid) =>
                    {
                        if (SessionState == GameSessionState.Playing && lines > 0)
                            RouteMultiRoomAttackFromHost(gSlot, lines, cid, Guid.NewGuid().ToString("N"));
                    };
                    eng.GameOverTriggered += () => _dispatcher.BeginInvoke(() => HandleRoomSlotEliminated(gSlot, "KO"));
                    var aiP = new TetrisAiPlayer(eng, diff, replanStaggerMs: 15 + i * 30);
                    aiP.Reset();
                    _aiEngines[localIdx] = eng;
                    _aiPlayers[localIdx] = aiP;
                    _cachedOppSnaps[localIdx] = eng.CreateSnapshot();
                }
                else if (_activeGameKind == GameKind.Puyo)
                {
                    var cfg = new PuyoConfig(6, 12, _activePuyoColors, _activeStartLevel, _activeSeed ^ (0x41B7 + gSlot * 0x1735), _activeGarbageMode);
                    var eng = new PuyoEngine(cfg);
                    int visualSlot = localIdx + 1;
                    eng.PairLocked += _ => { if (localIdx == 0) PuyoLockVisual?.Invoke(false); PuyoSlotLockVisual?.Invoke(visualSlot); };
                    eng.ChainPopped += ev => { if (localIdx == 0) PuyoChainPopVisual?.Invoke(false, ev, 6, 12); PuyoSlotChainPopVisual?.Invoke(visualSlot, ev, 6, 12); };
                    eng.AttackGenerated += (atk, cid) =>
                    {
                        if (SessionState == GameSessionState.Playing && atk > 0)
                            RouteMultiRoomAttackFromHost(gSlot, atk, cid, Guid.NewGuid().ToString("N"));
                    };
                    eng.GameOverTriggered += () => _dispatcher.BeginInvoke(() => HandleRoomSlotEliminated(gSlot, "KO"));
                    var aiP = new PuyoAiPlayer(eng, diff, _activeSeed ^ (0x17 + gSlot * 0x9E37), initialStaggerMs: i * 85);
                    aiP.Reset();
                    _puyoAiEngines[localIdx] = eng;
                    _puyoAiPlayers[localIdx] = aiP;
                    _cachedPuyoOpps[localIdx] = eng.CreateSnapshot();
                }
                else if (_activeGameKind == GameKind.Columns)
                {
                    var cfg = new ColumnsConfig(_activeColumnsWidth, _activeColumnsHeight, _activeColumnsColors, _activeStartLevel, _activeSeed ^ (0x62C9 + gSlot * 0x1B93), _activeMagicGem, _activeColumnsShapeMode, _activeGarbageMode);
                    var eng = new ColumnsEngine(cfg);
                    int visualSlot = localIdx + 1;
                    eng.MatchCleared += ev => { if (localIdx == 0) ColumnsClearVisual?.Invoke(false, ev, _activeColumnsWidth, _activeColumnsHeight); ColumnsSlotClearVisual?.Invoke(visualSlot, ev, _activeColumnsWidth, _activeColumnsHeight); };
                    eng.GarbageRowsRisen += rows => { if (localIdx == 0) ColumnsStoneRiseVisual?.Invoke(false, rows); ColumnsSlotStoneRiseVisual?.Invoke(visualSlot, rows); };
                    eng.AttackGenerated += (rows, cid) =>
                    {
                        if (SessionState == GameSessionState.Playing && rows > 0)
                            RouteMultiRoomAttackFromHost(gSlot, rows, cid, Guid.NewGuid().ToString("N"));
                    };
                    eng.GameOverTriggered += () => _dispatcher.BeginInvoke(() => HandleRoomSlotEliminated(gSlot, "KO"));
                    var aiP = new ColumnsAiPlayer(eng, diff, _activeSeed ^ (0x29 + gSlot * 0x9E37), initialStaggerMs: i * 85);
                    aiP.Reset();
                    _columnsAiEngines[localIdx] = eng;
                    _columnsAiPlayers[localIdx] = aiP;
                    _cachedColumnsOpps[localIdx] = eng.CreateSnapshot();
                }
            }
        }
        // Immediately push initial full snapshots for host + AI slots so clients show all 4 real boards during countdown.
        if (_activeGameKind == GameKind.Tetris && _cachedLocalSnap is not null)
            SendTetrisDeltaOrFullSync(_cachedLocalSnap);
        else if (_activeGameKind == GameKind.Puyo && _cachedPuyoLeft is not null)
            SendPuyoSnapshot(_cachedPuyoLeft);
        else if (_activeGameKind == GameKind.Columns && _cachedColumnsLeft is not null)
            SendColumnsSnapshot(_cachedColumnsLeft);

        for (int i = 0; i < MaxOpponentSlots; i++)
        {
            int gSlot = _roomGlobalSlotsByAiIdx[i];
            if (gSlot <= 0) continue;
            if (_activeGameKind == GameKind.Tetris && _cachedOppSnaps[i] is { } ts)
                SendTetrisSnapshotForSlot(ts, (byte)gSlot, isAi: true, aiIdx: i);
            else if (_activeGameKind == GameKind.Puyo && _cachedPuyoOpps[i] is { } ps)
                SendPuyoSnapshotForSlot(ps, (byte)gSlot, isAi: true, aiIdx: i);
            else if (_activeGameKind == GameKind.Columns && _cachedColumnsOpps[i] is { } cs)
                SendColumnsSnapshotForSlot(cs, (byte)gSlot, isAi: true, aiIdx: i);
        }
        StageConfigChanged?.Invoke();
    }

    private void TickHostRoomAiAndBroadcast(double deltaMs)
    {
        if (!_isMultiPeerRoom || !_isRoomHost || SessionState != GameSessionState.Playing || IsPaused || _activeGameKind == GameKind.Snake) return;
        _aiSyncAccumMs += deltaMs;
        bool shouldBroadcast = _aiSyncAccumMs >= (IsBrudpWarning ? 220 : 95);
        if (shouldBroadcast) _aiSyncAccumMs = 0;

        for (int i = 0; i < MaxOpponentSlots; i++)
        {
            int gSlot = _roomGlobalSlotsByAiIdx[i];
            if (gSlot <= 0) continue;

            if (_activeGameKind == GameKind.Tetris && _aiEngines[i] is { } te && _aiPlayers[i] is { } tp)
            {
                if (!te.IsGameOver) tp.Tick(deltaMs);
                var snap = te.CreateSnapshot();
                _cachedOppSnaps[i] = snap;
                if (shouldBroadcast) SendTetrisSnapshotForSlot(snap, (byte)gSlot, isAi: true, aiIdx: i);
            }
            else if (_activeGameKind == GameKind.Puyo && _puyoAiEngines[i] is { } pe && _puyoAiPlayers[i] is { } pp)
            {
                if (!pe.IsGameOver) pp.Tick(deltaMs);
                var snap = pe.CreateSnapshot();
                _cachedPuyoOpps[i] = snap;
                if (shouldBroadcast) SendPuyoSnapshotForSlot(snap, (byte)gSlot, isAi: true, aiIdx: i);
            }
            else if (_activeGameKind == GameKind.Columns && _columnsAiEngines[i] is { } ce && _columnsAiPlayers[i] is { } cp)
            {
                if (!ce.IsGameOver) cp.Tick(deltaMs);
                var snap = ce.CreateSnapshot();
                _cachedColumnsOpps[i] = snap;
                if (shouldBroadcast) SendColumnsSnapshotForSlot(snap, (byte)gSlot, isAi: true, aiIdx: i);
            }
        }
    }

    private void RouteMultiRoomAttackFromHost(int fromGlobalSlot, int lines, byte colorId, string attackId)
    {
        if (!_activeGarbageAttacksEnabled || lines <= 0 || _activeMatchId is null) return;
        if (!_room.TryRecordAttackId(attackId)) return;

        var targets = _room.ResolveAuthoritativeAttackTargets(fromGlobalSlot);
        var slotsSnap = _room.GetSlotsSnapshot();
        int fromLocal = _globalToLocalMap[Math.Clamp(fromGlobalSlot, 0, 3)];

        foreach (int tgtGlobal in targets)
        {
            int tgtLocal = _globalToLocalMap[Math.Clamp(tgtGlobal, 0, 3)];
            if (fromLocal >= 0 && tgtLocal >= 0)
            {
                if (_activeGameKind == GameKind.Tetris) SlotAttackBeamVisual?.Invoke(fromLocal, tgtLocal, lines, colorId);
                else if (_activeGameKind == GameKind.Puyo) PuyoSlotAttackBeamVisual?.Invoke(fromLocal, tgtLocal, lines, PuyoAccentColor(colorId));
                else if (_activeGameKind == GameKind.Columns) ColumnsSlotAttackBeamVisual?.Invoke(fromLocal, tgtLocal, lines, ColumnsAccentColor(colorId));
            }

            if (tgtGlobal == 0)
            {
                ApplyIncomingAttackLocally(lines);
            }
            else if (slotsSnap[tgtGlobal].IsAi)
            {
                int localIdx = Math.Clamp(_globalToLocalMap[tgtGlobal] - 1, 0, MaxOpponentSlots - 1);
                if (_activeGameKind == GameKind.Tetris) _aiEngines[localIdx]?.ReceiveGarbage(lines);
                else if (_activeGameKind == GameKind.Puyo) _puyoAiEngines[localIdx]?.ReceiveGarbage(lines);
                else if (_activeGameKind == GameKind.Columns) _columnsAiEngines[localIdx]?.ReceiveGarbageRows(lines);
            }

            // Always broadcast authoritative attack to ALL connected human clients (even when target is Host or AI)
            // so every screen renders matching attack beams; only the target client applies garbage!
            var atkPayload = new GameAttackPayload
            {
                MatchId = _activeMatchId,
                AttackId = attackId + ":" + tgtGlobal,
                FromSlot = (byte)fromGlobalSlot,
                TargetSlot = (byte)tgtGlobal,
                Lines = lines,
                AccentColorId = colorId
            };
            foreach (var s in slotsSnap)
            {
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    _engine.SendGameAttack(s.DeviceId, atkPayload);
            }
        }
    }

    private void RouteMultiRoomSkillFromHost(int fromGlobalSlot, GameSkillKind skill, double durationSec)
    {
        if (!_activeGarbageAttacksEnabled || _activeMatchId is null) return;
        var targets = _room.ResolveAuthoritativeAttackTargets(fromGlobalSlot);
        var slotsSnap = _room.GetSlotsSnapshot();
        string banner = skill switch
        {
            GameSkillKind.SpeedSpike => "×3 SPEED!",
            GameSkillKind.BlindNext => "BLIND!",
            GameSkillKind.LockHold => "HOLD LOCKED!",
            _ => "SKILL!"
        };
        var color = System.Windows.Media.Color.FromRgb(255, 70, 100);

        foreach (int tgtGlobal in targets)
        {
            int tgtLocal = _globalToLocalMap[Math.Clamp(tgtGlobal, 0, 3)];
            if (tgtLocal >= 0) SlotBannerVisual?.Invoke(tgtLocal, banner, color);

            if (tgtGlobal == 0)
            {
                _localEngine?.ApplyDebuff(skill, durationSec);
            }
            else if (slotsSnap[tgtGlobal].IsAi)
            {
                int localIdx = Math.Clamp(_globalToLocalMap[tgtGlobal] - 1, 0, MaxOpponentSlots - 1);
                _aiEngines[localIdx]?.ApplyDebuff(skill, durationSec);
            }

            var ev = new GameEventPayload
            {
                MatchId = _activeMatchId,
                SlotIndex = (byte)tgtGlobal,
                EventType = "Skill",
                Value = (int)skill,
                DurationSec = durationSec
            };
            foreach (var s in slotsSnap)
            {
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    _engine.SendGameEvent(s.DeviceId, ev);
            }
        }
    }

    private void BroadcastRoomEventToOthers(string? excludePeerId, GameEventPayload ev)
    {
        if (!_isMultiPeerRoom || !_isRoomHost) return;
        foreach (var s in _room.GetSlotsSnapshot())
        {
            if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId)
                && (excludePeerId is null || !string.Equals(s.DeviceId, excludePeerId, StringComparison.OrdinalIgnoreCase))
                && s.State is "Ready" or "KO")
            {
                _engine.SendGameEvent(s.DeviceId, ev);
            }
        }
    }

    private void ApplyIncomingAttackLocally(int lines)
    {
        if (_activeGameKind == GameKind.Puyo) _puyoEngine?.ReceiveGarbage(lines);
        else if (_activeGameKind == GameKind.Columns) _columnsEngine?.ReceiveGarbageRows(lines);
        else if (_activeGameKind == GameKind.Game2048) _g2048Engine?.ReceiveIceAttack(lines);
        else _localEngine?.ReceiveGarbage(lines);
    }

    private void HandleRoomSlotEliminated(int globalSlot, string state)
    {
        if (!_isMultiPeerRoom || !_isRoomHost) return;
        if (_activeGameKind == GameKind.Snake && _snakeEngine is not null && globalSlot is >= 0 and < 4)
        {
            int snakeId = _snakeIdByGlobalSlot[globalSlot];
            if (snakeId > 0)
            {
                _snakeEngine.EliminateSnake(snakeId, state);
                SendSnakeStateSnapshot(_snakeEngine.CreateSnapshot());
            }
        }

        bool matchOver = _room.MarkEliminated(globalSlot, state, out int rank, out int winnerGlobal);
        int local = _globalToLocalMap[Math.Clamp(globalSlot, 0, 3)];
        if (local == 0) _localRank = rank;
        else if (local is >= 1 and <= 3)
        {
            _oppRanks[local - 1] = rank;
            _puyoOppRanks[local - 1] = rank;
            _columnsOppRanks[local - 1] = rank;
        }
        if (local >= 0) BoardKoShatterVisual?.Invoke(local);
        BroadcastRoomEvent(globalSlot, "KO", rank);
        RefreshRoomSlotsUi();
        StageConfigChanged?.Invoke();

        if (matchOver)
        {
            if (winnerGlobal >= 0) BroadcastRoomEvent(winnerGlobal, "WIN", 1);
            bool localWon = winnerGlobal == 0;
            if (localWon) _localRank = 1;
            FinishMatchLocalResult(localWon);
        }
    }

    private void BroadcastRoomUpdate()
    {
        if (!_isRoomHost || !_isMultiPeerRoom || _activeMatchId is null) return;
        var update = new GameRoomUpdatePayload
        {
            RoomId = _activeRoomId ?? string.Empty,
            MatchId = _activeMatchId,
            GameKind = _activeGameKind.ToProtocolName(),
            HostDeviceId = _engine.Settings.DeviceId,
            BoardWidth = _activeBoardWidth,
            BoardHeight = GetActiveBoardHeight(),
            StartLevel = _activeStartLevel,
            EnableAttacks = _activeGarbageAttacksEnabled,
            AttackTargetMode = (int)SelectedAttackTargetMode,
            GarbageMode = (int)_activeGarbageMode,
            Slots = _room.GetSlotsSnapshot().ToList()
        };
        foreach (var s in update.Slots)
        {
            if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Invited" or "Ready")
                _engine.SendGameRoomUpdate(s.DeviceId, update);
        }
    }

    private void OnGameRoomUpdateReceived(string peerId, GameRoomUpdatePayload update)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (!string.IsNullOrEmpty(_activeRoomId) && !string.Equals(_activeRoomId, update.RoomId, StringComparison.Ordinal))
                return;
            _activeRoomId = update.RoomId;
            _activeMatchId = update.MatchId;
            _activeOpponentId = peerId;
            _isMultiPeerRoom = true;
            _isRoomHost = false;
            _activeGarbageAttacksEnabled = update.EnableAttacks;
            _activeGarbageMode = (GameGarbageMode)update.GarbageMode;
            _room.EnableAttacks = update.EnableAttacks;
            _room.AttackTargetMode = (GameAttackTargetMode)update.AttackTargetMode;
            _room.GarbageMode = _activeGarbageMode;
            _room.LoadFromPayload(update.RoomId, update.MatchId, update.HostDeviceId, isHost: false, update.Slots);
            ApplyRoomMetadataToLocalSlots();
            RefreshRoomSlotsUi();
            NotifyRoomVisibility();
            if (SessionState == GameSessionState.WaitingInviteResponse)
                UpdateRoomStatusText();
        });
    }

    private void OnPeerUpdatedForRoom(PeerInfo peer)
    {
        if (!_isPvp || _activeMatchId is null) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp) return;

            // Refresh live RTT indicator for active peer(s)
            if (SessionState is GameSessionState.Playing or GameSessionState.Countdown)
                OnPropertyChanged(nameof(ActiveMatchRttText));

            if (peer.IsOnline) return;

            if (_isMultiPeerRoom)
            {
                if (_isRoomHost)
                {
                    int gSlot = _room.FindGlobalSlotByDevice(peer.DeviceId);
                    if (gSlot <= 0) return;

                    if (SessionState == GameSessionState.WaitingInviteResponse)
                    {
                        _room.SetSlot(gSlot, peer.DeviceId, peer.EffectiveName, isAi: false, 0, "Declined");
                        RefreshRoomSlotsUi();
                        UpdateRoomStatusText();
                        BroadcastRoomUpdate();
                    }
                    else if (SessionState is GameSessionState.Playing or GameSessionState.Countdown)
                    {
                        HandleRoomSlotEliminated(gSlot, "Left");
                    }
                }
                else if (string.Equals(_activeOpponentId, peer.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    // Host disconnected
                    StatusMessage = LocalizationService.Instance["Games.OpponentLeft"];
                    LeaveCurrentMatch(notifyRemote: false);
                }
                return;
            }

            // 1v1 PvP disconnect detection
            if (!string.Equals(_activeOpponentId, peer.DeviceId, StringComparison.OrdinalIgnoreCase)) return;
            StatusMessage = LocalizationService.Instance["Games.OpponentLeft"];
            if (SessionState is GameSessionState.Playing or GameSessionState.Countdown)
            {
                StopAllActiveEngines();
                if (_activeGameKind == GameKind.Tetris)
                    FinishMatch(localWon: true);
                else
                    FinishMultiGameMatch(localWon: true);
            }
            else if (SessionState == GameSessionState.WaitingInviteResponse)
            {
                CancelInviteTimeoutWatchdog();
                SessionState = GameSessionState.Lobby;
                _isPvp = false;
                _activeMatchId = null;
                _activeOpponentId = null;
            }
        });
    }

    private void BroadcastRoomEvent(int slotIndex, string eventType, int rank)
    {
        if (!_isRoomHost || !_isMultiPeerRoom || _activeMatchId is null) return;
        var ev = new GameEventPayload
        {
            MatchId = _activeMatchId,
            SlotIndex = (byte)slotIndex,
            EventType = eventType,
            Rank = rank
        };
        foreach (var s in _room.GetSlotsSnapshot())
        {
            if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                _engine.SendGameEvent(s.DeviceId, ev);
        }
    }

    private bool HandleRoomAccept(string peerId, GameAcceptPayload accept)
    {
        if (!_isMultiPeerRoom || !_isRoomHost || !string.Equals(_activeMatchId, accept.MatchId, StringComparison.Ordinal))
            return false;

        bool updated = _room.TryUpdateSlotStateByDevice(peerId, "Ready", out _);
        if (!updated && accept.GlobalSlot is >= 1 and <= 3)
        {
            var cur = _room.GetSlotsSnapshot()[accept.GlobalSlot];
            string name = _host.Peers.FirstOrDefault(p => string.Equals(p.DeviceId, peerId, StringComparison.OrdinalIgnoreCase))?.EffectiveName ?? cur.DisplayName;
            _room.SetSlot(accept.GlobalSlot, peerId, name, isAi: false, 0, "Ready");
            updated = true;
        }
        if (updated)
        {
            RefreshRoomSlotsUi();
            UpdateRoomStatusText();
            BroadcastRoomUpdate();
        }
        return true;
    }

    private bool HandleRoomReject(string peerId, GameRejectPayload reject)
    {
        if (!_isMultiPeerRoom || !_isRoomHost || !string.Equals(_activeMatchId, reject.MatchId, StringComparison.Ordinal))
            return false;
        bool updated = _room.TryUpdateSlotStateByDevice(peerId, "Declined", out _);
        if (!updated && reject.GlobalSlot is >= 1 and <= 3)
        {
            var cur = _room.GetSlotsSnapshot()[reject.GlobalSlot];
            _room.SetSlot(reject.GlobalSlot, cur.DeviceId, cur.DisplayName, isAi: false, 0, "Declined");
            updated = true;
        }
        if (updated)
        {
            RefreshRoomSlotsUi();
            UpdateRoomStatusText();
            BroadcastRoomUpdate();
        }
        return true;
    }

    private void UpdateRoomStatusText()
    {
        if (!_isMultiPeerRoom) return;
        int ready = _room.ReadyParticipantCount();
        if (_isRoomHost)
        {
            StatusMessage = ready >= 2
                ? $"已就緒 {ready}/4 — 可直接按「開始多人對戰」或點「補 AI」加入電腦"
                : $"已就緒 {ready}/4 — 等待玩家接受，或點「補 AI」加入電腦";
        }
        else
        {
            StatusMessage = $"已加入房間 ({ready}/4) — 等待房主開始對戰…";
        }
    }

    private void RelaySyncFromHostToOthers(string senderPeerId, GameStateSyncPayload sync)
    {
        if (!_isMultiPeerRoom || !_isRoomHost) return;
        foreach (var s in _room.GetSlotsSnapshot())
        {
            if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId)
                && !string.Equals(s.DeviceId, senderPeerId, StringComparison.OrdinalIgnoreCase)
                && s.State is "Ready" or "KO")
            {
                _engine.SendGameStateSync(s.DeviceId, sync);
            }
        }
    }

    private void RefreshRoomSlotsUi()
    {
        var snap = _room.GetSlotsSnapshot();
        for (int i = 0; i < 4; i++)
        {
            var src = snap[i];
            var dst = RoomSlots[i];
            dst.IsAi = src.IsAi;
            dst.IsOccupied = src.State != "Empty";
            dst.DisplayName = src.State == "Empty"
                ? LocalizationService.Instance["Games.RoomSlotEmpty"]
                : (string.IsNullOrEmpty(src.DisplayName) ? $"P{i + 1}" : src.DisplayName);
            dst.StateText = src.State switch
            {
                "Ready" => LocalizationService.Instance["Games.RoomSlotReady"],
                "Invited" => LocalizationService.Instance["Games.RoomSlotInvited"],
                "Declined" => LocalizationService.Instance["Games.RoomSlotDeclined"],
                "KO" => src.Rank > 0 ? $"KO #{src.Rank}" : "KO",
                "Left" => src.Rank > 0 ? $"LEFT #{src.Rank}" : "LEFT",
                _ => LocalizationService.Instance["Games.RoomSlotEmpty"]
            };
            dst.CanHostEdit = _isRoomHost && i > 0 && SessionState == GameSessionState.WaitingInviteResponse;
        }
        NotifyRoomVisibility();
    }

    private void ResetMultiPeerRoom()
    {
        CancelInviteTimeoutWatchdog();
        _isMultiPeerRoom = false;
        _isRoomHost = false;
        _activeRoomId = null;
        _localSyncSeq = 0;
        _aiSyncAccumMs = 0;
        Array.Clear(_aiSyncSeqs);
        _lastSentBoardHash = 0;
        Array.Clear(_lastAiBoardHashes);
        _forceFullBoardSync = true;
        _globalToLocalMap = [0, 1, 2, 3];
        Array.Clear(_roomOppTitles);
        Array.Fill(_roomGlobalSlotsByAiIdx, -1);
        NotifyRoomVisibility();
        OnPropertyChanged(nameof(ActiveTetrisParticipantCount));
        OnPropertyChanged(nameof(ActivePuyoParticipantCount));
        OnPropertyChanged(nameof(ActiveColumnsParticipantCount));
    }

    private static int ComputeBoardHash(byte[] cells, byte[]? special = null)
    {
        unchecked
        {
            int h = 17;
            for (int i = 0; i < cells.Length; i++) h = h * 31 + cells[i];
            if (special is not null)
                for (int i = 0; i < special.Length; i++) h = h * 31 + special[i];
            return h;
        }
    }

    private void SendTetrisDeltaOrFullSync(TetrisSnapshot snap)
        => SendTetrisSnapshotForSlot(snap, (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)), isAi: false, aiIdx: 0);

    private void SendTetrisSnapshotForSlot(TetrisSnapshot snap, byte globalSlot, bool isAi, int aiIdx)
    {
        if (_activeMatchId is null) return;
        int hash = ComputeBoardHash(snap.VisibleCells, snap.SpecialCells);
        bool boardChanged = isAi
            ? (hash != _lastAiBoardHashes[aiIdx] || _aiSyncSeqs[aiIdx] == 0)
            : (_forceFullBoardSync || hash != _lastSentBoardHash);
        if (isAi) _lastAiBoardHashes[aiIdx] = hash;
        else { _lastSentBoardHash = hash; _forceFullBoardSync = false; }
        uint seq = isAi ? ++_aiSyncSeqs[aiIdx] : ++_localSyncSeq;

        var payload = new GameStateSyncPayload
        {
            MatchId = _activeMatchId,
            Seq = seq,
            SlotIndex = _isMultiPeerRoom ? globalSlot : (byte)0,
            BoardChanged = boardChanged,
            FallProgress = (float)(snap.Active?.FallProgress ?? 0),
            GravityIntervalMs = (float)snap.GravityIntervalMs,
            Width = snap.Width,
            Height = snap.Height,
            CellsBase64 = boardChanged ? Convert.ToBase64String(snap.VisibleCells) : null,
            SpecialCellsBase64 = boardChanged && snap.SpecialCells is not null ? Convert.ToBase64String(snap.SpecialCells) : null,
            ActiveKind = (int)(snap.Active?.Kind ?? TetrominoKind.None),
            ActiveRotation = snap.Active?.Rotation ?? 0,
            ActiveX = snap.Active?.X ?? 0,
            ActiveY = snap.Active?.Y ?? 0,
            GhostY = snap.Active?.GhostY ?? 0,
            ActiveSpecialKind = (int)(snap.Active?.SpecialKind ?? SpecialCellKind.None),
            ActiveSpecialCellIndex = snap.Active?.SpecialCellIndex ?? -1,
            HoldKind = (int)snap.HoldKind,
            Score = snap.Score,
            Lines = snap.Lines,
            Level = snap.Level,
            Combo = snap.Combo,
            PendingGarbage = snap.PendingGarbage,
            Energy = snap.Energy,
            ShiftAvailable = snap.ShiftAvailable,
            ShiftsRemaining = snap.ShiftsRemaining,
            IsZoneActive = snap.IsZoneActive,
            ZoneTimeRemainingSec = snap.ZoneTimeRemainingSec,
            ZoneBankedLines = snap.ZoneBankedLines,
            IsBackToBack = snap.IsBackToBack,
            SpeedSpikeSec = snap.SpeedSpikeSec,
            BlindNextSec = snap.BlindNextSec,
            HoldLockedSec = snap.HoldLockedSec,
            IsGameOver = snap.IsGameOver
        };
        BroadcastStateSyncPayload(payload);
    }

    private void SendPuyoSnapshotForSlot(PuyoSnapshot s, byte globalSlot, bool isAi, int aiIdx)
    {
        if (_activeMatchId is null) return;
        int hash = ComputeBoardHash(s.VisibleCells);
        bool boardChanged = isAi
            ? (hash != _lastAiBoardHashes[aiIdx] || _aiSyncSeqs[aiIdx] == 0)
            : (_forceFullBoardSync || hash != _lastSentBoardHash);
        if (isAi) _lastAiBoardHashes[aiIdx] = hash;
        else { _lastSentBoardHash = hash; _forceFullBoardSync = false; }
        uint seq = isAi ? ++_aiSyncSeqs[aiIdx] : ++_localSyncSeq;

        var dto = new PuyoStateDto(
            s.Width, s.Height, string.Empty,
            (int)(s.Active?.PivotColor ?? PuyoColor.Empty), (int)(s.Active?.SubColor ?? PuyoColor.Empty),
            s.Active?.PivotX ?? 0, s.Active?.PivotY ?? 0, s.Active?.Rotation ?? 0,
            s.Active?.GhostPivotY ?? 0, s.Active?.GhostSubY ?? 0,
            (int)s.Phase,
            s.FlashingVisibleMask is null ? null : Convert.ToBase64String(s.FlashingVisibleMask.Select(b => (byte)(b ? 1 : 0)).ToArray()),
            s.Score, s.ChainsCleared, s.MaxChain, s.CurrentChain, s.Level, s.PendingGarbage, s.IsGameOver);

        BroadcastStateSyncPayload(new GameStateSyncPayload
        {
            MatchId = _activeMatchId,
            Seq = seq,
            SlotIndex = _isMultiPeerRoom ? globalSlot : (byte)0,
            BoardChanged = boardChanged,
            FallProgress = (float)(s.Active?.FallProgress ?? 0),
            GravityIntervalMs = (float)s.GravityIntervalMs,
            Width = s.Width,
            Height = s.Height,
            CellsBase64 = boardChanged ? Convert.ToBase64String(s.VisibleCells) : null,
            Score = s.Score,
            Lines = s.ChainsCleared,
            Level = s.Level,
            IsGameOver = s.IsGameOver,
            ExtraJson = JsonSerializer.Serialize(dto)
        });
    }

    private void SendColumnsSnapshotForSlot(ColumnsSnapshot s, byte globalSlot, bool isAi, int aiIdx)
    {
        if (_activeMatchId is null) return;
        int hash = ComputeBoardHash(s.VisibleCells);
        bool boardChanged = isAi
            ? (hash != _lastAiBoardHashes[aiIdx] || _aiSyncSeqs[aiIdx] == 0)
            : (_forceFullBoardSync || hash != _lastSentBoardHash);
        if (isAi) _lastAiBoardHashes[aiIdx] = hash;
        else { _lastSentBoardHash = hash; _forceFullBoardSync = false; }
        uint seq = isAi ? ++_aiSyncSeqs[aiIdx] : ++_localSyncSeq;

        var dto = new ColumnsStateDto(
            s.Width, s.Height, string.Empty,
            (int)(s.Active?.Kind ?? ColumnsPieceKind.Bar3),
            s.Active?.Cells.Select(c => new ColumnsPieceCellDto(c.Dx, c.Dy, (int)c.Gem)).ToArray(),
            s.Active?.X ?? 0, s.Active?.BottomY ?? 0, s.Active?.GhostBottomY ?? 0,
            (int)s.Phase,
            s.FlashingVisibleMask is null ? null : Convert.ToBase64String(s.FlashingVisibleMask.Select(b => (byte)(b ? 1 : 0)).ToArray()),
            s.Score, s.GemsCleared, s.MaxChain, s.CurrentChain, s.Level, s.PendingGarbageRows, s.IsGameOver);

        BroadcastStateSyncPayload(new GameStateSyncPayload
        {
            MatchId = _activeMatchId,
            Seq = seq,
            SlotIndex = _isMultiPeerRoom ? globalSlot : (byte)0,
            BoardChanged = boardChanged,
            FallProgress = (float)(s.Active?.FallProgress ?? 0),
            GravityIntervalMs = (float)s.GravityIntervalMs,
            Width = s.Width,
            Height = s.Height,
            CellsBase64 = boardChanged ? Convert.ToBase64String(s.VisibleCells) : null,
            Score = s.Score,
            Lines = s.GemsCleared,
            Level = s.Level,
            IsGameOver = s.IsGameOver,
            ExtraJson = JsonSerializer.Serialize(dto)
        });
    }

    private void BroadcastStateSyncPayload(GameStateSyncPayload payload)
    {
        if (_isMultiPeerRoom && _isRoomHost)
        {
            foreach (var s in _room.GetSlotsSnapshot())
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    _engine.SendGameStateSync(s.DeviceId, payload);
        }
        else if (_activeOpponentId is not null)
        {
            _engine.SendGameStateSync(_activeOpponentId, payload);
        }
    }

    private void StopAllActiveEngines()
    {
        _localEngine?.Stop();
        for (int i = 0; i < _aiEngines.Length; i++) _aiEngines[i]?.Stop();
        _puyoEngine?.Stop();
        for (int i = 0; i < _puyoAiEngines.Length; i++) _puyoAiEngines[i]?.Stop();
        _columnsEngine?.Stop();
        for (int i = 0; i < _columnsAiEngines.Length; i++) _columnsAiEngines[i]?.Stop();
        _snakeEngine?.Stop();
    }

    private void FinishMatchLocalResult(bool won)
    {
        if (SessionState == GameSessionState.Ended) return;
        _tickTimer.Stop();
        StopAllActiveEngines();
        SessionState = GameSessionState.Ended;
        LeftStatusOverlay = won
            ? (_localRank > 0 ? LocalizationService.Instance.Format("Games.WinRankBadge", 1) : LocalizationService.Instance["Games.YouWin"])
            : (_localRank > 0 ? LocalizationService.Instance.Format("Games.KoRankBadge", _localRank) : LocalizationService.Instance["Games.YouLose"]);
        StatusMessage = won
            ? LocalizationService.Instance["Games.VictoryBanner"]
            : LocalizationService.Instance["Games.DefeatBanner"];
        if (won) VictoryCelebrationVisual?.Invoke();
        else BoardKoShatterVisual?.Invoke(0);

        if (!_matchRecorded)
        {
            _matchRecorded = true;
            string mode = _usedLocalAutoPlay ? "AutoPvp" : "Pvp";
            int widthKey = _activeGameKind switch
            {
                GameKind.Gomoku => _activeGomokuSize,
                GameKind.Columns => _activeColumnsWidth,
                GameKind.Snake => _activeSnakeWidth,
                GameKind.Game2048 => _active2048Size,
                GameKind.Reversi => _activeReversiSize,
                GameKind.DarkChess => DarkChessEngine.Cols,
                GameKind.PinballBreakout => (int)(_cachedPinballSnap?.Map ?? SelectedPinballMap) + 1,
                GameKind.Puyo => 6,
                _ => _activeBoardWidth
            };
            try
            {
                _engine.RecordGameScore(_activeGameKind.ToProtocolName(), widthKey, mode, CurrentScore, CurrentLines, CurrentLevel, won, _activeOpponentName);
                RefreshStats();
            }
            catch { }
        }

        OnPropertyChanged(nameof(CanPause));
        UpdateRematchButtonLabel();
        StageConfigChanged?.Invoke();
    }
}
