using AiLocalShare.Core.Network;

namespace AiLocalShare.Core.Games;

/// <summary>
/// Thread-safe Host-Relayed Star coordinator for 2-4 player LAN matches (Tetris / Puyo / Columns).
/// Handles:
/// - Fixed 4-slot roster (Human / AI / Empty) and local-first visual slot mapping.
/// - Monotonic sequence guard and BoardChanged=false delta reconstruction (~85% smaller sync packets).
/// - AttackId deduplication and authoritative attack target routing (All / RandomAlive / TopScore).
/// - Authoritative KO / disconnect ranking (#4 -> #3 -> #2 -> #1).
/// </summary>
public sealed class GameRoomCoordinator
{
    public const int MaxRoomSlots = 4;
    private const int MaxDedupIds = 256;

    private readonly object _lock = new();
    private readonly GameRoomSlot[] _slots = new GameRoomSlot[MaxRoomSlots];
    private GameRoomSlot[] _cachedSlotsSnapshot = new GameRoomSlot[MaxRoomSlots];
    private readonly uint[] _lastSeq = new uint[MaxRoomSlots];
    private readonly byte[]?[] _lastCells = new byte[MaxRoomSlots][];
    private readonly byte[]?[] _lastSpecialCells = new byte[MaxRoomSlots][];
    private readonly int[] _lastScores = new int[MaxRoomSlots];
    private readonly HashSet<string> _seenAttackIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _attackIdOrder = new();
    private readonly Random _rng;

    public string RoomId { get; private set; } = string.Empty;
    public string MatchId { get; private set; } = string.Empty;
    public string HostDeviceId { get; private set; } = string.Empty;
    public bool IsHost { get; private set; }
    public bool EnableAttacks { get; set; } = true;
    public GameAttackTargetMode AttackTargetMode { get; set; } = GameAttackTargetMode.All;
    public GameGarbageMode GarbageMode { get; set; } = GameGarbageMode.Colored;

    public GameRoomCoordinator(int? rngSeed = null)
    {
        _rng = rngSeed.HasValue ? new Random(rngSeed.Value) : new Random();
        for (int i = 0; i < MaxRoomSlots; i++)
            _slots[i] = new GameRoomSlot { GlobalSlot = i, State = "Empty" };
        RebuildSlotsCacheNoLock();
    }

    private void RebuildSlotsCacheNoLock()
    {
        var copy = new GameRoomSlot[MaxRoomSlots];
        for (int i = 0; i < MaxRoomSlots; i++)
            copy[i] = CloneSlot(_slots[i]);
        _cachedSlotsSnapshot = copy;
    }

    public void ResetAsHost(string roomId, string matchId, string hostDeviceId, string hostName)
    {
        lock (_lock)
        {
            ClearState();
            RoomId = roomId;
            MatchId = matchId;
            HostDeviceId = hostDeviceId;
            IsHost = true;
            _slots[0] = new GameRoomSlot
            {
                GlobalSlot = 0,
                DeviceId = hostDeviceId,
                DisplayName = hostName,
                IsAi = false,
                State = "Ready"
            };
            RebuildSlotsCacheNoLock();
        }
    }

    public void LoadFromPayload(string roomId, string matchId, string hostDeviceId, bool isHost, IEnumerable<GameRoomSlot> slots)
    {
        lock (_lock)
        {
            ClearState();
            RoomId = roomId;
            MatchId = matchId;
            HostDeviceId = hostDeviceId;
            IsHost = isHost;
            foreach (var s in slots)
            {
                if (s.GlobalSlot is < 0 or >= MaxRoomSlots) continue;
                _slots[s.GlobalSlot] = CloneSlot(s);
            }
            RebuildSlotsCacheNoLock();
        }
    }

    private void ClearState()
    {
        for (int i = 0; i < MaxRoomSlots; i++)
        {
            _slots[i] = new GameRoomSlot { GlobalSlot = i, State = "Empty" };
            _lastSeq[i] = 0;
            _lastCells[i] = null;
            _lastSpecialCells[i] = null;
            _lastScores[i] = 0;
        }
        _seenAttackIds.Clear();
        _attackIdOrder.Clear();
        RebuildSlotsCacheNoLock();
    }

    public void SetSlot(int globalSlot, string? deviceId, string displayName, bool isAi, int aiDifficulty, string state)
    {
        lock (_lock)
        {
            if (globalSlot is < 0 or >= MaxRoomSlots) return;
            _slots[globalSlot] = new GameRoomSlot
            {
                GlobalSlot = globalSlot,
                DeviceId = deviceId,
                DisplayName = displayName,
                IsAi = isAi,
                AiDifficulty = aiDifficulty,
                State = state,
                Rank = 0
            };
            RebuildSlotsCacheNoLock();
        }
    }

    public bool TryUpdateSlotStateByDevice(string deviceId, string state, out int globalSlot)
    {
        lock (_lock)
        {
            for (int i = 0; i < MaxRoomSlots; i++)
            {
                if (!_slots[i].IsAi && string.Equals(_slots[i].DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    _slots[i].State = state;
                    globalSlot = i;
                    RebuildSlotsCacheNoLock();
                    return true;
                }
            }
            globalSlot = -1;
            return false;
        }
    }

    public int FindGlobalSlotByDevice(string deviceId)
    {
        lock (_lock)
        {
            for (int i = 0; i < MaxRoomSlots; i++)
                if (!_slots[i].IsAi && string.Equals(_slots[i].DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }
    }

    /// <summary>
    /// Returns a cached read-only snapshot array of all 4 slots (zero per-call allocation on hot sync paths).
    /// Callers must not mutate the returned objects.
    /// </summary>
    public GameRoomSlot[] GetSlotsSnapshot()
    {
        lock (_lock)
            return _cachedSlotsSnapshot;
    }

    public void ResetRanksForRematch(string? newMatchId = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(newMatchId)) MatchId = newMatchId;
            for (int i = 0; i < MaxRoomSlots; i++)
            {
                if (_slots[i].State is "KO" or "Ready" && (_slots[i].IsAi || !string.IsNullOrEmpty(_slots[i].DeviceId)))
                {
                    _slots[i].State = "Ready";
                    _slots[i].Rank = 0;
                }
                _lastSeq[i] = 0;
                _lastCells[i] = null;
                _lastSpecialCells[i] = null;
                _lastScores[i] = 0;
            }
            _seenAttackIds.Clear();
            _attackIdOrder.Clear();
            RebuildSlotsCacheNoLock();
        }
    }

    public List<GameRoomSlot> GetActiveParticipants()
    {
        lock (_lock)
            return _slots.Where(s => s.State is "Ready" or "KO" or "Left" && (s.IsAi || !string.IsNullOrEmpty(s.DeviceId)))
                         .Select(CloneSlot).ToList();
    }

    public int ReadyParticipantCount()
    {
        lock (_lock)
            return _slots.Count(s => s.State == "Ready" && (s.IsAi || !string.IsNullOrEmpty(s.DeviceId)));
    }

    /// <summary>
    /// Maps a GlobalSlot (0..3) into a Local-First visual slot where <paramref name="localDeviceId"/>
    /// is always index 0 (Cyan main board) and active opponents fill 1..3 cleanly.
    /// </summary>
    public int[] BuildGlobalToLocalMap(string localDeviceId)
    {
        lock (_lock)
        {
            var map = new int[MaxRoomSlots];
            Array.Fill(map, -1);
            int selfGlobal = FindGlobalSlotByDeviceNoLock(localDeviceId);
            if (selfGlobal < 0) selfGlobal = 0;
            map[selfGlobal] = 0;
            int nextVisual = 1;
            for (int i = 0; i < MaxRoomSlots; i++)
            {
                if (i == selfGlobal) continue;
                if (_slots[i].State is "Ready" or "KO" or "Left" && (_slots[i].IsAi || !string.IsNullOrEmpty(_slots[i].DeviceId)))
                {
                    map[i] = nextVisual++;
                }
            }
            return map;
        }
    }

    private int FindGlobalSlotByDeviceNoLock(string deviceId)
    {
        for (int i = 0; i < MaxRoomSlots; i++)
            if (!_slots[i].IsAi && string.Equals(_slots[i].DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    /// <summary>
    /// Applies an incoming <see cref="GameStateSyncPayload"/> with monotonic sequence protection
    /// and board delta reconstruction (when BoardChanged == false and CellsBase64 is omitted).
    /// Returns false if the packet is stale (out-of-order) or invalid.
    /// </summary>
    public bool TryApplyStateSync(GameStateSyncPayload sync, out byte[]? fullCells, out byte[]? fullSpecialCells)
    {
        fullCells = null;
        fullSpecialCells = null;
        lock (_lock)
        {
            int slot = sync.SlotIndex;
            if (slot is < 0 or >= MaxRoomSlots) return false;

            // Seq == 0 means legacy 1v1 packet without sequence guard
            if (sync.Seq > 0 && sync.Seq <= _lastSeq[slot])
                return false;

            byte[]? decodedCells = null;
            byte[]? decodedSpecial = null;
            if (sync.BoardChanged && !string.IsNullOrEmpty(sync.CellsBase64))
            {
                try { decodedCells = Convert.FromBase64String(sync.CellsBase64); }
                catch { return false; }
                if (!string.IsNullOrEmpty(sync.SpecialCellsBase64))
                {
                    try { decodedSpecial = Convert.FromBase64String(sync.SpecialCellsBase64); }
                    catch { decodedSpecial = null; }
                }
            }
            else if (_lastCells[slot] is null)
            {
                // Delta arrived before any keyframe: record latest score for TopScore targeting,
                // but reject WITHOUT advancing _lastSeq[slot] so the real keyframe is never blocked!
                _lastScores[slot] = sync.Score;
                return false;
            }

            if (sync.Seq > 0) _lastSeq[slot] = sync.Seq;
            _lastScores[slot] = sync.Score;
            if (decodedCells is not null)
            {
                _lastCells[slot] = decodedCells;
                _lastSpecialCells[slot] = decodedSpecial;
            }

            fullCells = _lastCells[slot];
            fullSpecialCells = _lastSpecialCells[slot];
            return fullCells is not null;
        }
    }

    /// <summary>
    /// Deduplicates attacks by AttackId so relayed or retried frames never double-apply garbage.
    /// </summary>
    public bool TryRecordAttackId(string? attackId)
    {
        if (string.IsNullOrEmpty(attackId)) return true;
        lock (_lock)
        {
            if (!_seenAttackIds.Add(attackId)) return false;
            _attackIdOrder.Enqueue(attackId);
            while (_attackIdOrder.Count > MaxDedupIds)
            {
                var old = _attackIdOrder.Dequeue();
                _seenAttackIds.Remove(old);
            }
            return true;
        }
    }

    /// <summary>
    /// Host-authoritative target selection respecting EnableAttacks and AttackTargetMode.
    /// </summary>
    public List<int> ResolveAuthoritativeAttackTargets(int fromGlobalSlot)
    {
        lock (_lock)
        {
            if (!EnableAttacks) return [];
            var alive = new List<int>(3);
            for (int i = 0; i < MaxRoomSlots; i++)
            {
                if (i == fromGlobalSlot) continue;
                if (_slots[i].State == "Ready" && (_slots[i].IsAi || !string.IsNullOrEmpty(_slots[i].DeviceId)))
                    alive.Add(i);
            }
            if (alive.Count == 0) return [];
            return AttackTargetMode switch
            {
                GameAttackTargetMode.RandomAlive => [alive[_rng.Next(alive.Count)]],
                GameAttackTargetMode.TopScore => [alive.OrderByDescending(i => _lastScores[i]).First()],
                _ => alive
            };
        }
    }

    /// <summary>
    /// Marks a slot eliminated (KO or Left) and assigns its authoritative placement rank (#4 -> #1).
    /// Returns true if only 1 (or 0) alive participant remains (match should conclude with winnerGlobalSlot).
    /// </summary>
    public bool MarkEliminated(int globalSlot, string state, out int assignedRank, out int winnerGlobalSlot)
    {
        assignedRank = 0;
        winnerGlobalSlot = -1;
        lock (_lock)
        {
            if (globalSlot is < 0 or >= MaxRoomSlots) return false;
            if (_slots[globalSlot].State is "KO" or "Left" or "Empty")
            {
                assignedRank = _slots[globalSlot].Rank;
                return false;
            }

            int aliveBefore = _slots.Count(s => s.State == "Ready" && (s.IsAi || !string.IsNullOrEmpty(s.DeviceId)));
            _slots[globalSlot].State = state;
            assignedRank = Math.Max(1, aliveBefore);
            _slots[globalSlot].Rank = assignedRank;

            var aliveNow = _slots.Where(s => s.State == "Ready" && (s.IsAi || !string.IsNullOrEmpty(s.DeviceId))).ToList();
            if (aliveNow.Count == 1)
            {
                aliveNow[0].Rank = 1;
                winnerGlobalSlot = aliveNow[0].GlobalSlot;
                RebuildSlotsCacheNoLock();
                return true;
            }
            RebuildSlotsCacheNoLock();
            return aliveNow.Count == 0;
        }
    }

    public int GetSlotRank(int globalSlot)
    {
        lock (_lock)
            return globalSlot is >= 0 and < MaxRoomSlots ? _slots[globalSlot].Rank : 0;
    }

    public string GetSlotState(int globalSlot)
    {
        lock (_lock)
            return globalSlot is >= 0 and < MaxRoomSlots ? _slots[globalSlot].State : "Empty";
    }

    public static GameRoomSlot CloneSlot(GameRoomSlot s) => new()
    {
        GlobalSlot = s.GlobalSlot,
        DeviceId = s.DeviceId,
        DisplayName = s.DisplayName,
        IsAi = s.IsAi,
        AiDifficulty = s.AiDifficulty,
        State = s.State,
        Rank = s.Rank
    };
}
