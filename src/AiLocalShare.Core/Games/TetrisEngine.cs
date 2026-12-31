namespace AiLocalShare.Core.Games;

/// <summary>
/// Pure deterministic Tetris engine supporting 10 / 16 / 20 column boards,
/// classic 4-cell tetrominoes, dynamic drought-boost RNG (with hard pity) or 7-bag,
/// SRS wall kicks, T-Spin / Back-to-Back / Counter bonuses, special bomb/laser/purify cells,
/// optional cascade gravity and 10-cell partial clears on wide boards,
/// Zone freeze/bank burst, tactical energy skills, and one-time Smart Shift shuffle with move mapping.
/// </summary>
public sealed class TetrisEngine
{
    public const int BufferRows = 4;
    public const int LockDelayMs = 500;
    public const double SoftDropIntervalMs = 38.0;
    public const int MaxLockResets = 15;
    public const int NextPreviewCount = 5;
    public const int HardDroughtPity = 10;
    public const double ZoneDurationSec = 6.5;

    private static readonly (int X, int Y)[][][] PieceShapes = BuildPieceShapes();
    private static readonly (int X, int Y)[][] JlstzKicks = BuildJlstzKicks();
    private static readonly (int X, int Y)[][] IKicks = BuildIKicks();

    private byte[] _grid;
    private byte[] _specialGrid;
    private int[] _pieceGroupGrid;
    private int _nextPieceGroupId = 1;
    private int _rngState;
    private int _specialRngState;
    private readonly List<TetrominoKind> _bag = new(7);
    private readonly int[] _drought = new int[8];
    private readonly Queue<TetrominoKind> _nextQueue = new();
    private readonly Queue<(int Lines, int[] Holes)> _garbageQueue = new();

    private double _gravityTimerMs;
    private bool _softDropActive;
    private double? _softDropIntervalOverrideMs;
    private double _lockTimerMs;
    private int _lockResets;
    private bool _isGrounded;
    private bool _holdUsedThisTurn;
    private bool _lastActionWasRotate;
    private bool _isBackToBack;
    private int _lastAttackSeed;

    public int Width { get; }
    public int Height { get; }
    public int TotalHeight => Height + BufferRows;
    public int StartLevel { get; }
    public int Seed { get; }
    public PieceRngMode RngMode { get; }
    public bool EnableSkillsAndZone { get; }
    public bool EnableSpecialBlocks { get; }
    public bool EnableCascadeGravity { get; }
    public bool EnablePartialClear { get; }
    public int MaxShiftCharges { get; }

    public TetrominoKind ActiveKind { get; private set; }
    public int ActiveRotation { get; private set; }
    public int ActiveX { get; private set; }
    public int ActiveY { get; private set; }
    public SpecialCellKind ActiveSpecialKind { get; private set; }
    public int ActiveSpecialCellIndex { get; private set; } = -1;
    public TetrominoKind HoldKind { get; private set; }

    public int Score { get; private set; }
    public int Lines { get; private set; }
    public int Level { get; private set; }
    public int Combo { get; private set; } = -1;
    public int TotalAttackSent { get; private set; }
    public int PendingGarbage { get; private set; }
    public bool IsGameOver { get; private set; }
    public bool IsPaused { get; set; }
    public bool IsRunning { get; private set; }

    // New gameplay states
    public int Energy { get; private set; }
    public int ShiftsRemaining { get; private set; }
    public bool ShiftAvailable => ShiftsRemaining > 0;
    public bool IsZoneActive { get; private set; }
    public double ZoneTimeRemainingSec { get; private set; }
    public int ZoneBankedLines { get; private set; }
    public bool IsBackToBack => _isBackToBack;
    public bool HoldUsedThisTurn => _holdUsedThisTurn;
    public bool CanHoldNow => !_holdUsedThisTurn && HoldLockedSec <= 0;
    public double SpeedSpikeSec { get; private set; }
    public double BlindNextSec { get; private set; }
    public double HoldLockedSec { get; private set; }
    public int LastChainCount { get; private set; }

    public event Action<TetrisClearedLineEvent>? LinesCleared;
    public event Action<TetrisLockEvent>? PieceLocked;
    public event Action<int, byte>? AttackGenerated;
    public event Action<GameSkillKind, double>? SkillAttackTriggered;
    public event Action<TetrisShiftEvent>? ShiftTriggered;
    public event Action<bool, int>? ZoneStateChanged; // (isActive, bankedLinesAtEnd)
    public event Action<int>? GarbageApplied;
    public event Action<int>? GarbageQueued;
    public event Action<int>? LevelChanged;
    public event Action? BoardChanged;
    public event Action? GameOverTriggered;

    public TetrisEngine(TetrisConfig? config = null)
    {
        var cfg = config ?? new TetrisConfig();
        Width = TetrisConfig.NormalizeWidth(cfg.Width);
        Height = Math.Clamp(cfg.Height, 16, 26);
        StartLevel = Math.Clamp(cfg.StartLevel, 1, 15);
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        RngMode = cfg.RngMode;
        EnableSkillsAndZone = cfg.EnableSkillsAndZone;
        EnableSpecialBlocks = cfg.EnableSpecialBlocks;
        EnableCascadeGravity = cfg.EnableCascadeGravity;
        EnablePartialClear = cfg.EnablePartialClear;
        MaxShiftCharges = Math.Clamp(cfg.MaxShiftCharges, 0, 99);

        _grid = new byte[Width * TotalHeight];
        _specialGrid = new byte[Width * TotalHeight];
        _pieceGroupGrid = new int[Width * TotalHeight];
        Reset(Seed, StartLevel);
    }

    public void Reset(int? seed = null, int? startLevel = null)
    {
        int newSeed = seed ?? Seed;
        _rngState = newSeed == 0 ? 0x5F3759DF : newSeed;
        _specialRngState = _rngState ^ 0x7F4A7C15;
        _lastAttackSeed = _rngState ^ 0x2C1B3C6D;
        Array.Clear(_grid);
        Array.Clear(_specialGrid);
        Array.Clear(_pieceGroupGrid);
        _nextPieceGroupId = 1;
        Array.Clear(_drought);
        _bag.Clear();
        _nextQueue.Clear();
        _garbageQueue.Clear();

        Score = 0;
        Lines = 0;
        Level = Math.Clamp(startLevel ?? StartLevel, 1, 15);
        Combo = -1;
        TotalAttackSent = 0;
        PendingGarbage = 0;
        Energy = 0;
        ShiftsRemaining = MaxShiftCharges;
        IsZoneActive = false;
        ZoneTimeRemainingSec = 0;
        ZoneBankedLines = 0;
        _isBackToBack = false;
        _lastActionWasRotate = false;
        SpeedSpikeSec = 0;
        BlindNextSec = 0;
        HoldLockedSec = 0;
        LastChainCount = 0;

        HoldKind = TetrominoKind.None;
        ActiveSpecialKind = SpecialCellKind.None;
        ActiveSpecialCellIndex = -1;
        _holdUsedThisTurn = false;
        _gravityTimerMs = 0;
        _softDropActive = false;
        _softDropIntervalOverrideMs = null;
        _lockTimerMs = 0;
        _lockResets = 0;
        _isGrounded = false;
        IsGameOver = false;
        IsPaused = false;
        IsRunning = true;

        EnsureNextQueue();
        SpawnNextPiece();
    }

    public void Stop() => IsRunning = false;

    public byte GetCell(int x, int y)
    {
        if (x < 0 || x >= Width || y < 0 || y >= TotalHeight)
            return 0;
        return _grid[y * Width + x];
    }

    public byte GetVisibleCell(int x, int visibleY) => GetCell(x, visibleY + BufferRows);

    public SpecialCellKind GetVisibleSpecial(int x, int visibleY)
    {
        int y = visibleY + BufferRows;
        if (x < 0 || x >= Width || y < 0 || y >= TotalHeight) return SpecialCellKind.None;
        return (SpecialCellKind)_specialGrid[y * Width + x];
    }

    public IReadOnlyCollection<TetrominoKind> GetNextQueue() => _nextQueue.Take(NextPreviewCount).ToArray();

    public static (int X, int Y)[] GetPieceCells(TetrominoKind kind, int rotation)
    {
        int k = (int)kind;
        if (k < 1 || k > 7) return [];
        int r = ((rotation % 4) + 4) % 4;
        return PieceShapes[k][r];
    }

    public int ComputeGhostY()
    {
        if (ActiveKind == TetrominoKind.None) return ActiveY;
        int gy = ActiveY;
        while (CanPlace(ActiveKind, ActiveRotation, ActiveX, gy + 1))
            gy++;
        return gy;
    }

    public bool SoftDropActive => _softDropActive;
    public bool IsGrounded => !CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1);

    public double GetGravityIntervalMs()
    {
        double baseMs = Math.Max(48, 820 * Math.Pow(0.84, Level - 1));
        if (SpeedSpikeSec > 0)
            baseMs = Math.Max(28, baseMs / 3.0);
        return baseMs;
    }

    public double GetEffectiveGravityIntervalMs()
    {
        double baseMs = GetGravityIntervalMs();
        if (!_softDropActive) return baseMs;
        double softMs = _softDropIntervalOverrideMs ?? SoftDropIntervalMs;
        return Math.Min(baseMs, softMs);
    }

    public void SetSoftDrop(bool active, double? customIntervalMs = null)
    {
        double? nextOverride = active && customIntervalMs.HasValue ? Math.Max(12.0, customIntervalMs.Value) : null;
        if (_softDropActive == active && _softDropIntervalOverrideMs == nextOverride) return;
        double oldInterval = GetEffectiveGravityIntervalMs();
        _softDropActive = active;
        _softDropIntervalOverrideMs = nextOverride;
        double newInterval = GetEffectiveGravityIntervalMs();
        if (oldInterval > 0)
            _gravityTimerMs = Math.Clamp((_gravityTimerMs / oldInterval) * newInterval, 0, Math.Max(0, newInterval - 0.01));
    }

    public void Tick(double deltaMs)
    {
        if (!IsRunning || IsPaused || IsGameOver || ActiveKind == TetrominoKind.None)
            return;

        double clamped = Math.Clamp(deltaMs, 0, 120);
        double dtSec = clamped / 1000.0;

        if (SpeedSpikeSec > 0) SpeedSpikeSec = Math.Max(0, SpeedSpikeSec - dtSec);
        if (BlindNextSec > 0) BlindNextSec = Math.Max(0, BlindNextSec - dtSec);
        if (HoldLockedSec > 0) HoldLockedSec = Math.Max(0, HoldLockedSec - dtSec);

        // During Zone, gravity stops completely and timer counts down!
        if (IsZoneActive)
        {
            ZoneTimeRemainingSec -= dtSec;
            if (ZoneTimeRemainingSec <= 0)
                EndZoneAndDetonate();
            return;
        }

        double gravityMs = GetEffectiveGravityIntervalMs();
        _gravityTimerMs += clamped;
        while (_gravityTimerMs >= gravityMs)
        {
            _gravityTimerMs -= gravityMs;
            if (CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1))
            {
                ActiveY++;
                _isGrounded = false;
                _lockTimerMs = 0;
                _lastActionWasRotate = false;
                if (_softDropActive) Score += 1;
            }
            else
            {
                _isGrounded = true;
                break;
            }
        }

        if (!CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1))
        {
            _isGrounded = true;
            _lockTimerMs += clamped;
            if (_lockTimerMs >= LockDelayMs)
                LockActivePiece(wasHardDrop: false);
        }
        else
        {
            _isGrounded = false;
            _lockTimerMs = 0;
        }
    }

    public bool TryMove(int dx, int dy, bool isSoftDrop = false)
    {
        if (!IsRunning || IsPaused || IsGameOver || ActiveKind == TetrominoKind.None)
            return false;

        if (!CanPlace(ActiveKind, ActiveRotation, ActiveX + dx, ActiveY + dy))
            return false;

        ActiveX += dx;
        ActiveY += dy;
        _lastActionWasRotate = false;

        if (dy > 0)
        {
            _gravityTimerMs = 0;
            if (isSoftDrop) Score += 1;
        }

        if (_isGrounded && dx != 0 && _lockResets < MaxLockResets)
        {
            _lockTimerMs = 0;
            _lockResets++;
        }

        _isGrounded = !CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1);
        return true;
    }

    public bool TryRotate(int direction)
    {
        if (!IsRunning || IsPaused || IsGameOver || ActiveKind == TetrominoKind.None)
            return false;

        if (ActiveKind == TetrominoKind.O)
            return true;

        int fromRot = ActiveRotation;
        int toRot = ((ActiveRotation + direction) % 4 + 4) % 4;

        var kicks = GetKickOffsets(ActiveKind, fromRot, toRot);
        foreach (var (kx, ky) in kicks)
        {
            if (CanPlace(ActiveKind, toRot, ActiveX + kx, ActiveY - ky))
            {
                ActiveRotation = toRot;
                ActiveX += kx;
                ActiveY -= ky;
                _lastActionWasRotate = true;
                if (_isGrounded && _lockResets < MaxLockResets)
                {
                    _lockTimerMs = 0;
                    _lockResets++;
                }
                _isGrounded = !CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1);
                return true;
            }
        }
        return false;
    }

    public int HardDrop()
    {
        if (!IsRunning || IsPaused || IsGameOver || ActiveKind == TetrominoKind.None)
            return 0;

        int dropped = 0;
        while (CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1))
        {
            ActiveY++;
            dropped++;
        }

        if (dropped > 0)
            _lastActionWasRotate = false;

        Score += dropped * 2;
        LockActivePiece(wasHardDrop: true);
        return dropped;
    }

    public bool TryHold()
    {
        if (!IsRunning || IsPaused || IsGameOver || _holdUsedThisTurn || HoldLockedSec > 0 || ActiveKind == TetrominoKind.None)
            return false;

        var current = ActiveKind;
        _holdUsedThisTurn = true;
        ActiveSpecialKind = SpecialCellKind.None;
        ActiveSpecialCellIndex = -1;
        if (HoldKind == TetrominoKind.None)
        {
            HoldKind = current;
            SpawnNextPiece();
        }
        else
        {
            var swapped = HoldKind;
            HoldKind = current;
            SpawnSpecificPiece(swapped, allowSpecial: false);
        }
        BoardChanged?.Invoke();
        return true;
    }

    // ==================== ZONE & TACTICAL SKILLS ====================

    public bool TryActivateOrReleaseZone()
    {
        if (!EnableSkillsAndZone || !IsRunning || IsPaused || IsGameOver)
            return false;

        if (IsZoneActive)
        {
            EndZoneAndDetonate();
            return true;
        }

        if (Energy < 100)
            return false;

        Energy = 0;
        IsZoneActive = true;
        ZoneTimeRemainingSec = ZoneDurationSec;
        ZoneBankedLines = 0;
        _gravityTimerMs = 0;
        _softDropActive = false;
        _softDropIntervalOverrideMs = null;
        _lockTimerMs = 0;
        ZoneStateChanged?.Invoke(true, 0);
        return true;
    }

    private void EndZoneAndDetonate()
    {
        int banked = ZoneBankedLines;
        IsZoneActive = false;
        ZoneTimeRemainingSec = 0;
        ZoneBankedLines = 0;

        if (banked > 0)
        {
            // Remove banked glowing rows from bottom!
            int removeCount = Math.Min(banked, Height);
            var clearedRows = new int[removeCount];
            var rowColors = new byte[removeCount][];
            for (int i = 0; i < removeCount; i++)
            {
                int y = TotalHeight - 1 - i;
                clearedRows[i] = y - BufferRows;
                var cols = new byte[Width];
                Array.Copy(_grid, y * Width, cols, 0, Width);
                rowColors[i] = cols;
            }

            // Shift upper board down
            Array.Copy(_grid, 0, _grid, removeCount * Width, (TotalHeight - removeCount) * Width);
            Array.Copy(_specialGrid, 0, _specialGrid, removeCount * Width, (TotalHeight - removeCount) * Width);
            Array.Copy(_pieceGroupGrid, 0, _pieceGroupGrid, removeCount * Width, (TotalHeight - removeCount) * Width);
            Array.Clear(_grid, 0, removeCount * Width);
            Array.Clear(_specialGrid, 0, removeCount * Width);
            Array.Clear(_pieceGroupGrid, 0, removeCount * Width);

            int bonusAtk = banked + Math.Max(2, banked / 2);
            int remaining = CancelPendingGarbage(bonusAtk);
            Score += banked * 450 * Level;

            LinesCleared?.Invoke(new TetrisClearedLineEvent(
                clearedRows,
                rowColors,
                Math.Max(0, Combo),
                Math.Min(4, banked),
                remaining,
                IsBackToBack: true,
                SpecialLabel: $"ZONE ×{banked}!"));

            if (remaining > 0)
            {
                TotalAttackSent += remaining;
                AttackGenerated?.Invoke(remaining, (byte)TetrominoKind.O);
            }
        }

        ZoneStateChanged?.Invoke(false, banked);
        BoardChanged?.Invoke();
    }

    public bool TryUseSkill(GameSkillKind skill)
    {
        if (!EnableSkillsAndZone || !IsRunning || IsPaused || IsGameOver)
            return false;

        int cost = skill switch
        {
            GameSkillKind.ClearBottom => 50,
            GameSkillKind.SpeedSpike => 40,
            GameSkillKind.BlindNext => 35,
            GameSkillKind.LockHold => 35,
            _ => 999
        };
        if (Energy < cost) return false;

        if (skill == GameSkillKind.ClearBottom)
        {
            Energy -= cost;
            int removed = RemoveBottomRows(2, triggerEffects: true, label: "LASER CLEAR!");
            return removed > 0;
        }

        Energy -= cost;
        double duration = skill switch
        {
            GameSkillKind.SpeedSpike => 4.0,
            GameSkillKind.BlindNext => 3.5,
            GameSkillKind.LockHold => 6.0,
            _ => 0
        };
        SkillAttackTriggered?.Invoke(skill, duration);
        return true;
    }

    public void ApplyDebuff(GameSkillKind skill, double durationSec)
    {
        if (IsGameOver || durationSec <= 0) return;
        switch (skill)
        {
            case GameSkillKind.SpeedSpike:
                SpeedSpikeSec = Math.Max(SpeedSpikeSec, durationSec);
                break;
            case GameSkillKind.BlindNext:
                BlindNextSec = Math.Max(BlindNextSec, durationSec);
                break;
            case GameSkillKind.LockHold:
                HoldLockedSec = Math.Max(HoldLockedSec, durationSec);
                break;
        }
    }

    // ==================== ONE-TIME SMART SHIFT SHUFFLE ====================

    /// <summary>
    /// One-time-per-match Rigid-Shape Optimal Shift:
    /// Tracks every intact landed tetromino (preserving its exact combined shape — never shattering it into loose cells!),
    /// floats each whole piece dramatically OUTSIDE the board frame into the surrounding neon space,
    /// and packs the intact rigid pieces optimally (trying all 4 rigid rotations per piece) to minimize height/holes/bumpiness!
    /// </summary>
    public TetrisShiftEvent? TryShiftBoard()
    {
        if (!IsRunning || IsPaused || IsGameOver || !ShiftAvailable)
            return null;

        // 1. Collect intact piece groups from the visible board
        var groupsById = new Dictionary<int, List<(int FromX, int FromY, byte ColorId, SpecialCellKind Special)>>();
        int fallbackFragId = -1;
        int totalCells = 0;

        for (int y = BufferRows; y < TotalHeight; y++)
        {
            int start = y * Width;
            for (int x = 0; x < Width; x++)
            {
                byte cid = _grid[start + x];
                if (cid == 0) continue;
                totalCells++;

                int gid = _pieceGroupGrid[start + x];
                if (gid <= 0)
                    gid = fallbackFragId--; // Individual loose garbage cell keeps its own 1-cell intact unit

                if (!groupsById.TryGetValue(gid, out var list))
                {
                    list = [];
                    groupsById[gid] = list;
                }
                list.Add((x, y - BufferRows, cid, (SpecialCellKind)_specialGrid[start + x]));
            }
        }

        if (totalCells < 4 || groupsById.Count == 0)
            return null;

        ShiftsRemaining = Math.Max(0, ShiftsRemaining - 1);

        // 2. Order rigid groups: largest intact pieces first (4-cell tetrominoes anchor cleanly),
        //    then smaller fragments (3, 2, 1-cell) neatly fill gaps!
        var orderedGroups = groupsById.Values
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => g.Max(c => c.FromY))
            .ThenBy(g => g.Min(c => c.FromX))
            .ToList();

        // 3. Rigid-shape optimal packing onto a fresh virtual board (visible height 0..Height-1)
        var newGrid = new byte[Width * TotalHeight];
        var newSpecial = new byte[Width * TotalHeight];
        var newGroup = new int[Width * TotalHeight];
        var allMoves = new List<ShiftBlockMove>(totalCells);
        var touchedRowCounts = new int[Height];

        int nextAssignedGid = 1;
        int groupDenom = Math.Max(1, orderedGroups.Count - 1);

        // Pre-assign dramatic OUTSIDE-FRAME floating positions (Left wing, Upper sky, Right wing)
        for (int gi = 0; gi < orderedGroups.Count; gi++)
        {
            var srcCells = orderedGroups[gi];
            int minFx = srcCells.Min(c => c.FromX);
            int minFy = srcCells.Min(c => c.FromY);

            // Normalize shape relative to (0,0) while preserving exact rigid geometry
            var baseRel = srcCells
                .Select(c => (Rx: c.FromX - minFx, Ry: c.FromY - minFy, c.FromX, c.FromY, c.ColorId, c.Special))
                .ToList();

            // Search all 4 rigid rotations × all horizontal positions X on newGrid
            double bestScore = double.NegativeInfinity;
            int bestRot = 0;
            int bestX = 0;
            int bestY = Height - 1;
            List<(int X, int Y, int FromX, int FromY, byte ColorId, SpecialCellKind Special)>? bestPlacement = null;

            for (int rot = 0; rot < 4; rot++)
            {
                var rotRel = RotateRigidGroup(baseRel, rot);
                int maxRx = rotRel.Max(c => c.Rx);
                int maxRy = rotRel.Max(c => c.Ry);
                int maxX = Math.Max(0, Width - 1 - maxRx);

                for (int x = 0; x <= maxX; x++)
                {
                    int y = 0;
                    if (!CanPlaceRigidGroup(newGrid, rotRel, x, y + BufferRows))
                        continue;

                    while (CanPlaceRigidGroup(newGrid, rotRel, x, y + 1 + BufferRows))
                        y++;

                    // Fast heuristic evaluation (prefers low height, zero holes, flat skyline, completed lines!)
                    double score = EvaluateRigidPlacement(newGrid, rotRel, x, y + BufferRows);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestRot = rot;
                        bestX = x;
                        bestY = y;
                        bestPlacement = rotRel.Select(c => (x + c.Rx, y + c.Ry, c.FromX, c.FromY, c.ColorId, c.Special)).ToList();
                    }
                }
            }

            // Guaranteed fallback so 100% of cells are ALWAYS placed even in extreme full boards
            if (bestPlacement is null)
            {
                bestPlacement = new List<(int X, int Y, int FromX, int FromY, byte ColorId, SpecialCellKind Special)>(srcCells.Count);
                foreach (var sc in srcCells)
                {
                    bool placedCell = false;
                    for (int fy = Height - 1; fy >= 0 && !placedCell; fy--)
                    {
                        for (int fx = 0; fx < Width; fx++)
                        {
                            if (newGrid[(fy + BufferRows) * Width + fx] == 0)
                            {
                                bestPlacement.Add((fx, fy, sc.FromX, sc.FromY, sc.ColorId, sc.Special));
                                placedCell = true;
                                break;
                            }
                        }
                    }
                }
            }

            int assignedGid = nextAssignedGid++;
            foreach (var p in bestPlacement)
            {
                int idx = (p.Y + BufferRows) * Width + p.X;
                newGrid[idx] = p.ColorId;
                newSpecial[idx] = (byte)p.Special;
                newGroup[idx] = assignedGid;
                if (p.Y >= 0 && p.Y < Height) touchedRowCounts[p.Y]++;
            }

            // Dramatic OUTSIDE-FRAME float coordinates (in normalized canvas space around the board!):
            // Cycle across Left Wing -> Upper Sky -> Right Wing so pieces soar visibly OUTSIDE the neon frame!
            int zone = gi % 3;
            double jitterA = NextRngDouble();
            double jitterB = NextRngDouble();
            double floatXNorm, floatYNorm;
            if (zone == 0)
            {
                // Left Wing outside frame
                floatXNorm = -(0.62 + jitterA * 0.30);
                floatYNorm = -0.35 + jitterB * 0.72;
            }
            else if (zone == 1)
            {
                // High Sky above frame
                floatXNorm = -0.42 + jitterA * 0.84;
                floatYNorm = -(0.62 + jitterB * 0.24);
            }
            else
            {
                // Right Wing outside frame
                floatXNorm = 0.62 + jitterA * 0.30;
                floatYNorm = -0.35 + jitterB * 0.72;
            }

            double delayNorm = gi / (double)groupDenom;
            double arcOffset = (zone == 0 ? -1.0 : zone == 2 ? 1.0 : (gi % 2 == 0 ? -0.6 : 0.6)) * (1.2 + jitterA * 1.4);
            double targetRotDeg = bestRot * 90.0;

            foreach (var p in bestPlacement)
            {
                allMoves.Add(new ShiftBlockMove(
                    p.FromX, p.FromY, p.X, p.Y,
                    p.ColorId, p.Special, delayNorm, arcOffset,
                    assignedGid, floatXNorm, floatYNorm, targetRotDeg));
            }
        }

        // 4. Commit optimized rigid board
        Array.Copy(newGrid, _grid, _grid.Length);
        Array.Copy(newSpecial, _specialGrid, _specialGrid.Length);
        Array.Copy(newGroup, _pieceGroupGrid, _pieceGroupGrid.Length);

        var opportunityRows = new List<int>();
        for (int y = 0; y < Height; y++)
            if (touchedRowCounts[y] >= Width - 2)
                opportunityRows.Add(y);

        if (!CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY))
        {
            ActiveY = Math.Max(0, BufferRows - 2);
            _lockTimerMs = 0;
            _isGrounded = false;
        }

        var evt = new TetrisShiftEvent(allMoves.ToArray(), opportunityRows.ToArray());
        ShiftTriggered?.Invoke(evt);
        BoardChanged?.Invoke();
        return evt;
    }

    private static List<(int Rx, int Ry, int FromX, int FromY, byte ColorId, SpecialCellKind Special)> RotateRigidGroup(
        List<(int Rx, int Ry, int FromX, int FromY, byte ColorId, SpecialCellKind Special)> baseRel, int rot)
    {
        var rotated = baseRel.Select(c =>
        {
            (int nx, int ny) = (rot % 4) switch
            {
                1 => (-c.Ry, c.Rx),
                2 => (-c.Rx, -c.Ry),
                3 => (c.Ry, -c.Rx),
                _ => (c.Rx, c.Ry)
            };
            return (nx, ny, c.FromX, c.FromY, c.ColorId, c.Special);
        }).ToList();

        int minX = rotated.Min(c => c.nx);
        int minY = rotated.Min(c => c.ny);
        return rotated.Select(c => (c.nx - minX, c.ny - minY, c.FromX, c.FromY, c.ColorId, c.Special)).ToList();
    }

    private bool CanPlaceRigidGroup(
        byte[] grid,
        List<(int Rx, int Ry, int FromX, int FromY, byte ColorId, SpecialCellKind Special)> rel,
        int baseX,
        int baseY)
    {
        for (int i = 0; i < rel.Count; i++)
        {
            int px = baseX + rel[i].Rx;
            int py = baseY + rel[i].Ry;
            if (px < 0 || px >= Width || py >= TotalHeight) return false;
            if (py >= 0 && grid[py * Width + px] != 0) return false;
        }
        return true;
    }

    private double EvaluateRigidPlacement(
        byte[] grid,
        List<(int Rx, int Ry, int FromX, int FromY, byte ColorId, SpecialCellKind Special)> rel,
        int baseX,
        int baseY)
    {
        // Stamp temporarily
        for (int i = 0; i < rel.Count; i++)
            grid[(baseY + rel[i].Ry) * Width + (baseX + rel[i].Rx)] = 1;

        int holes = 0;
        int aggH = 0;
        int bump = 0;
        int prevH = -1;
        int completeRows = 0;

        for (int y = BufferRows; y < TotalHeight; y++)
        {
            int start = y * Width;
            int filled = 0;
            for (int x = 0; x < Width; x++) if (grid[start + x] != 0) filled++;
            if (filled == Width) completeRows++;
        }

        for (int x = 0; x < Width; x++)
        {
            bool seen = false;
            int h = 0;
            for (int y = BufferRows; y < TotalHeight; y++)
            {
                if (grid[y * Width + x] != 0)
                {
                    if (!seen) { seen = true; h = TotalHeight - y; }
                }
                else if (seen)
                {
                    holes++;
                }
            }
            aggH += h;
            if (prevH >= 0) bump += Math.Abs(h - prevH);
            prevH = h;
        }

        // Unstamp
        for (int i = 0; i < rel.Count; i++)
            grid[(baseY + rel[i].Ry) * Width + (baseX + rel[i].Rx)] = 0;

        // Strongly reward zero holes, low height, flat top, and high near-clear packing!
        return completeRows * 0.6 - aggH * 0.45 - holes * 3.2 - bump * 0.35 - (baseY - BufferRows == 0 ? 40 : 0);
    }

    /// <summary>
    /// Enqueues incoming garbage rows from opponent/AI. Applied on next piece lock (or cancelled by line clears).
    /// </summary>
    public void ReceiveGarbage(int lines)
    {
        if (lines <= 0 || IsGameOver) return;

        int holesPerRow = Width <= 10 ? 1 : 2;
        int[] holes = PickHoleColumns(holesPerRow);
        _garbageQueue.Enqueue((lines, holes));
        PendingGarbage += lines;
        GarbageQueued?.Invoke(lines);
    }

    public byte[] CloneRawGrid() => (byte[])_grid.Clone();

    public bool CanPlace(TetrominoKind kind, int rotation, int x, int y)
    {
        var cells = GetPieceCells(kind, rotation);
        for (int i = 0; i < cells.Length; i++)
        {
            int px = x + cells[i].X;
            int py = y + cells[i].Y;
            if (px < 0 || px >= Width || py >= TotalHeight)
                return false;
            if (py >= 0 && _grid[py * Width + px] != 0)
                return false;
        }
        return true;
    }

    private void LockActivePiece(bool wasHardDrop)
    {
        var lockedKind = ActiveKind;
        var cells = GetPieceCells(lockedKind, ActiveRotation);
        var visibleLocked = new List<(int X, int Y)>(4);
        int pieceGroupId = _nextPieceGroupId++;

        for (int i = 0; i < cells.Length; i++)
        {
            int px = ActiveX + cells[i].X;
            int py = ActiveY + cells[i].Y;
            if (px >= 0 && px < Width && py >= 0 && py < TotalHeight)
            {
                int idx = py * Width + px;
                _grid[idx] = (byte)lockedKind;
                _pieceGroupGrid[idx] = pieceGroupId;
                if (i == ActiveSpecialCellIndex && ActiveSpecialKind != SpecialCellKind.None)
                    _specialGrid[idx] = (byte)ActiveSpecialKind;

                if (py >= BufferRows)
                    visibleLocked.Add((px, py - BufferRows));
            }
        }

        bool isTSpin = CheckTSpin(lockedKind);
        bool isHighDanger = GetMaxVisibleStackHeight() >= Height - 4;
        ActiveSpecialKind = SpecialCellKind.None;
        ActiveSpecialCellIndex = -1;

        PieceLocked?.Invoke(new TetrisLockEvent(lockedKind, visibleLocked.ToArray(), wasHardDrop));

        int totalCleared = 0;
        int chain = 0;
        string? lastSpecialLabel = null;
        int purifyRowsQueued = 0;
        var clearedVisibleRows = new List<int>();
        var clearedRowColors = new List<byte[]>();

        // 1. Check clears (supports both full row and optional 10-cell partial clear on wide boards + Cascade loop!)
        while (true)
        {
            var clearCells = FindCellsToClear(out var fullRowsFound, out var partialRowsFound);
            if (clearCells.Count == 0)
                break;

            chain++;

            // Collect triggered special cells BEFORE removing
            var triggeredSpecials = new List<(int X, int Y, SpecialCellKind Kind)>();
            foreach (var (cx, cy) in clearCells)
            {
                var sk = (SpecialCellKind)_specialGrid[cy * Width + cx];
                if (sk != SpecialCellKind.None)
                    triggeredSpecials.Add((cx, cy, sk));
            }

            // Expand clearCells by Bomb3x3 / CrossLaser / PurifyCore
            var finalSet = new HashSet<(int X, int Y)>(clearCells);
            foreach (var (sx, sy, sk) in triggeredSpecials)
            {
                if (sk == SpecialCellKind.Bomb3x3)
                {
                    lastSpecialLabel = "BOMB 3×3!";
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = sx + dx, ny = sy + dy;
                            if (nx >= 0 && nx < Width && ny >= BufferRows && ny < TotalHeight)
                                finalSet.Add((nx, ny));
                        }
                }
                else if (sk == SpecialCellKind.CrossLaser)
                {
                    lastSpecialLabel = "CROSS LASER!";
                    for (int x = 0; x < Width; x++) finalSet.Add((x, sy));
                    for (int y = BufferRows; y < TotalHeight; y++) finalSet.Add((sx, y));
                }
                else if (sk == SpecialCellKind.PurifyCore)
                {
                    lastSpecialLabel = "PURIFY!";
                    purifyRowsQueued += 2;
                    Energy = Math.Min(100, Energy + 15);
                }
            }

            // Capture visual snapshot rows & colors for shatter particles
            var touchedRows = fullRowsFound.Concat(partialRowsFound).Distinct().OrderBy(r => r).ToList();
            if (touchedRows.Count == 0)
                touchedRows = finalSet.Select(c => c.Y).Distinct().OrderBy(r => r).ToList();

            foreach (int y in touchedRows)
            {
                if (y >= BufferRows)
                {
                    clearedVisibleRows.Add(y - BufferRows);
                    var cols = new byte[Width];
                    Array.Copy(_grid, y * Width, cols, 0, Width);
                    clearedRowColors.Add(cols);
                }
            }

            // Remove cells
            foreach (var (cx, cy) in finalSet)
            {
                int idx = cy * Width + cx;
                _grid[idx] = 0;
                _specialGrid[idx] = 0;
                _pieceGroupGrid[idx] = 0;
            }

            int stepClearedRows = Math.Max(fullRowsFound.Count, partialRowsFound.Count);
            if (stepClearedRows == 0) stepClearedRows = 1;
            totalCleared += stepClearedRows;

            // Zone banking mode: compress removed full rows to the bottom as locked golden lines (detonated at end!)
            if (IsZoneActive && fullRowsFound.Count > 0)
            {
                CollapseFullRows(fullRowsFound);
                int pushBank = Math.Min(fullRowsFound.Count, Height - ZoneBankedLines);
                if (pushBank > 0)
                {
                    PushZoneBankedRows(pushBank);
                    ZoneBankedLines += pushBank;
                }
                break; // No cascade inside Zone banking
            }

            if (EnableCascadeGravity)
            {
                ApplyColumnCascadeGravity();
                if (chain >= 6) break;
            }
            else
            {
                if (fullRowsFound.Count > 0)
                    CollapseFullRows(fullRowsFound);
                break;
            }
        }

        LastChainCount = chain;

        if (purifyRowsQueued > 0)
            RemoveBottomRows(purifyRowsQueued, triggerEffects: false, label: null);

        if (totalCleared > 0)
        {
            Combo++;
            Lines += totalCleared;

            bool isB2bEligible = totalCleared >= 4 || isTSpin;
            bool b2bTriggered = isB2bEligible && _isBackToBack;
            if (isB2bEligible) _isBackToBack = true;
            else if (totalCleared > 0) _isBackToBack = false;

            int basePoints = totalCleared switch
            {
                1 => 100,
                2 => 300,
                3 => 500,
                4 => 800,
                _ => totalCleared * 250
            };
            if (isTSpin) basePoints += 400;
            if (b2bTriggered) basePoints = (int)(basePoints * 1.5);
            Score += basePoints * Level + Math.Max(0, Combo) * 50 * Level + Math.Max(0, chain - 1) * 150 * Level;

            int newLevel = Math.Max(StartLevel, 1 + Lines / 10);
            if (newLevel != Level)
            {
                Level = newLevel;
                LevelChanged?.Invoke(Level);
            }

            // Charge energy (faster with wide boards, combos, and specials!)
            if (EnableSkillsAndZone && !IsZoneActive)
            {
                int energyGain = totalCleared * 13 + Math.Max(0, Combo) * 6 + (isTSpin ? 16 : 0) + (lastSpecialLabel is not null ? 10 : 0);
                Energy = Math.Min(100, Energy + energyGain);
            }

            // Attack calculation: 1:1 base + combo + T-Spin/B2B + chain + Counter 1.5x
            int attack = totalCleared + (Combo > 0 ? Math.Min(Combo, 4) : 0);
            if (isTSpin) attack += 2;
            if (b2bTriggered) attack += 2;
            if (chain > 1) attack += chain - 1;
            if (isHighDanger && !IsZoneActive) attack = (int)Math.Ceiling(attack * 1.5);

            int remainingAttack = IsZoneActive ? 0 : CancelPendingGarbage(attack);
            int cancelledAmount = attack - remainingAttack;
            if (EnableSkillsAndZone && cancelledAmount > 0 && !IsZoneActive)
                Energy = Math.Min(100, Energy + cancelledAmount * 6);

            bool isPerfectClear = IsGridEmpty();
            if (isPerfectClear) Score += 1800 * Level;

            string? label = isPerfectClear ? "PERFECT CLEAR!"
                : lastSpecialLabel
                ?? (isTSpin && b2bTriggered ? "B2B T-SPIN!"
                : isTSpin ? "T-SPIN!"
                : b2bTriggered ? "B2B TETRIS!"
                : isHighDanger ? "COUNTER ×1.5!"
                : chain >= 2 ? $"CHAIN ×{chain}!"
                : null);

            LinesCleared?.Invoke(new TetrisClearedLineEvent(
                clearedVisibleRows.Distinct().ToArray(),
                clearedRowColors.ToArray(),
                Combo,
                totalCleared,
                remainingAttack,
                isTSpin,
                b2bTriggered,
                isHighDanger && !IsZoneActive,
                chain,
                label));

            if (remainingAttack > 0)
            {
                TotalAttackSent += remainingAttack;
                AttackGenerated?.Invoke(remainingAttack, (byte)lockedKind);
            }
        }
        else
        {
            Combo = -1;
            if (!IsZoneActive && PendingGarbage > 0)
                ApplyPendingGarbage(maxRows: 8);
        }

        _holdUsedThisTurn = false;
        _lastActionWasRotate = false;
        _lockTimerMs = 0;
        _lockResets = 0;
        _gravityTimerMs = 0;
        _isGrounded = false;

        if (!IsGameOver)
            SpawnNextPiece();
        BoardChanged?.Invoke();
    }

    private List<(int X, int Y)> FindCellsToClear(out List<int> fullRows, out List<int> partialRows)
    {
        fullRows = new List<int>();
        partialRows = new List<int>();
        var result = new List<(int X, int Y)>();

        int minRow = 0;
        int maxRow = IsZoneActive ? TotalHeight - ZoneBankedLines : TotalHeight;

        for (int y = minRow; y < maxRow; y++)
        {
            int start = y * Width;
            int filled = 0;
            for (int x = 0; x < Width; x++)
                if (_grid[start + x] != 0) filled++;

            if (filled == Width)
            {
                fullRows.Add(y);
                for (int x = 0; x < Width; x++)
                    result.Add((x, y));
            }
            else if (EnablePartialClear && Width >= 16 && y >= BufferRows && !IsZoneActive)
            {
                // Wide-board partial clear: contiguous run of >= 10 filled cells clears that segment!
                int runStart = -1;
                for (int x = 0; x <= Width; x++)
                {
                    bool occ = x < Width && _grid[start + x] != 0;
                    if (occ && runStart < 0) runStart = x;
                    else if (!occ && runStart >= 0)
                    {
                        if (x - runStart >= 10)
                        {
                            if (!partialRows.Contains(y)) partialRows.Add(y);
                            for (int rx = runStart; rx < x; rx++)
                                result.Add((rx, y));
                        }
                        runStart = -1;
                    }
                }
            }
        }
        return result;
    }

    private void CollapseFullRows(List<int> fullRows)
    {
        var fullSet = fullRows.ToHashSet();
        int writeY = TotalHeight - 1 - (IsZoneActive ? ZoneBankedLines : 0);
        int topRead = writeY;
        for (int readY = topRead; readY >= 0; readY--)
        {
            if (fullSet.Contains(readY)) continue;
            if (writeY != readY)
            {
                Array.Copy(_grid, readY * Width, _grid, writeY * Width, Width);
                Array.Copy(_specialGrid, readY * Width, _specialGrid, writeY * Width, Width);
                Array.Copy(_pieceGroupGrid, readY * Width, _pieceGroupGrid, writeY * Width, Width);
            }
            writeY--;
        }
        for (int y = writeY; y >= 0; y--)
        {
            Array.Clear(_grid, y * Width, Width);
            Array.Clear(_specialGrid, y * Width, Width);
            Array.Clear(_pieceGroupGrid, y * Width, Width);
        }
    }

    private void ApplyColumnCascadeGravity()
    {
        for (int x = 0; x < Width; x++)
        {
            int writeY = TotalHeight - 1;
            for (int readY = TotalHeight - 1; readY >= 0; readY--)
            {
                byte cid = _grid[readY * Width + x];
                if (cid == 0) continue;
                byte sp = _specialGrid[readY * Width + x];
                if (writeY != readY)
                {
                    _grid[writeY * Width + x] = cid;
                    _specialGrid[writeY * Width + x] = sp;
                    _pieceGroupGrid[writeY * Width + x] = _pieceGroupGrid[readY * Width + x];
                    _grid[readY * Width + x] = 0;
                    _specialGrid[readY * Width + x] = 0;
                    _pieceGroupGrid[readY * Width + x] = 0;
                }
                writeY--;
            }
        }
    }

    private void PushZoneBankedRows(int count)
    {
        int moveRows = TotalHeight - count;
        if (moveRows > 0)
        {
            Array.Copy(_grid, count * Width, _grid, 0, moveRows * Width);
            Array.Copy(_specialGrid, count * Width, _specialGrid, 0, moveRows * Width);
            Array.Copy(_pieceGroupGrid, count * Width, _pieceGroupGrid, 0, moveRows * Width);
        }
        for (int y = TotalHeight - count; y < TotalHeight; y++)
        {
            int start = y * Width;
            for (int x = 0; x < Width; x++)
            {
                _grid[start + x] = (byte)TetrominoKind.O; // Golden Zone banked layer
                _specialGrid[start + x] = 0;
                _pieceGroupGrid[start + x] = 0;
            }
        }
    }

    private int RemoveBottomRows(int count, bool triggerEffects, string? label)
    {
        int removeCount = Math.Min(count, Height);
        var clearedRows = new int[removeCount];
        var rowColors = new byte[removeCount][];
        for (int i = 0; i < removeCount; i++)
        {
            int y = TotalHeight - 1 - i;
            clearedRows[i] = y - BufferRows;
            var cols = new byte[Width];
            Array.Copy(_grid, y * Width, cols, 0, Width);
            rowColors[i] = cols;
        }

        Array.Copy(_grid, 0, _grid, removeCount * Width, (TotalHeight - removeCount) * Width);
        Array.Copy(_specialGrid, 0, _specialGrid, removeCount * Width, (TotalHeight - removeCount) * Width);
        Array.Copy(_pieceGroupGrid, 0, _pieceGroupGrid, removeCount * Width, (TotalHeight - removeCount) * Width);
        Array.Clear(_grid, 0, removeCount * Width);
        Array.Clear(_specialGrid, 0, removeCount * Width);
        Array.Clear(_pieceGroupGrid, 0, removeCount * Width);

        if (triggerEffects)
        {
            bool pc = IsGridEmpty();
            if (pc) Score += 1800 * Level;
            LinesCleared?.Invoke(new TetrisClearedLineEvent(
                clearedRows, rowColors, Math.Max(0, Combo), removeCount, 0, SpecialLabel: pc ? "PERFECT CLEAR!" : label));
            BoardChanged?.Invoke();
        }
        return removeCount;
    }

    public bool IsGridEmpty()
    {
        for (int i = 0; i < _grid.Length; i++)
            if (_grid[i] != 0) return false;
        return true;
    }

    private bool CheckTSpin(TetrominoKind kind)
    {
        if (kind != TetrominoKind.T || !_lastActionWasRotate)
            return false;

        // Standard 3-corner T-Spin check around T pivot (ActiveX + 1, ActiveY + 1)
        int cx = ActiveX + 1;
        int cy = ActiveY + 1;
        int occupied = 0;
        (int X, int Y)[] corners = [(cx - 1, cy - 1), (cx + 1, cy - 1), (cx - 1, cy + 1), (cx + 1, cy + 1)];
        foreach (var (x, y) in corners)
        {
            if (x < 0 || x >= Width || y >= TotalHeight) occupied++;
            else if (y >= 0 && _grid[y * Width + x] != 0) occupied++;
        }
        return occupied >= 3;
    }

    private int GetMaxVisibleStackHeight()
    {
        for (int y = BufferRows; y < TotalHeight; y++)
        {
            int start = y * Width;
            for (int x = 0; x < Width; x++)
                if (_grid[start + x] != 0) return TotalHeight - y;
        }
        return 0;
    }

    private int CancelPendingGarbage(int attack)
    {
        int left = attack;
        while (left > 0 && _garbageQueue.Count > 0)
        {
            var (count, holes) = _garbageQueue.Dequeue();
            if (count <= left)
            {
                left -= count;
                PendingGarbage -= count;
            }
            else
            {
                int rem = count - left;
                PendingGarbage -= left;
                left = 0;
                var rest = _garbageQueue.ToArray();
                _garbageQueue.Clear();
                _garbageQueue.Enqueue((rem, holes));
                foreach (var item in rest) _garbageQueue.Enqueue(item);
            }
        }
        return left;
    }

    private void ApplyPendingGarbage(int maxRows)
    {
        int pushedTotal = 0;
        while (pushedTotal < maxRows && _garbageQueue.Count > 0)
        {
            var (count, holes) = _garbageQueue.Dequeue();
            int pushNow = Math.Min(count, maxRows - pushedTotal);
            int remain = count - pushNow;
            if (remain > 0)
            {
                var rest = _garbageQueue.ToArray();
                _garbageQueue.Clear();
                _garbageQueue.Enqueue((remain, holes));
                foreach (var item in rest) _garbageQueue.Enqueue(item);
            }

            if (!PushGarbageRows(pushNow, holes))
            {
                PendingGarbage = Math.Max(0, PendingGarbage - pushNow);
                pushedTotal += pushNow;
                TriggerGameOver();
                break;
            }

            PendingGarbage = Math.Max(0, PendingGarbage - pushNow);
            pushedTotal += pushNow;
        }

        if (pushedTotal > 0)
        {
            GarbageApplied?.Invoke(pushedTotal);
            BoardChanged?.Invoke();
        }
    }

    private bool PushGarbageRows(int count, int[] holes)
    {
        bool overflow = false;
        for (int y = 0; y < count && !overflow; y++)
        {
            int start = y * Width;
            for (int x = 0; x < Width; x++)
            {
                if (_grid[start + x] != 0)
                {
                    overflow = true;
                    break;
                }
            }
        }

        int moveRows = TotalHeight - count;
        if (moveRows > 0)
        {
            Array.Copy(_grid, count * Width, _grid, 0, moveRows * Width);
            Array.Copy(_specialGrid, count * Width, _specialGrid, 0, moveRows * Width);
            Array.Copy(_pieceGroupGrid, count * Width, _pieceGroupGrid, 0, moveRows * Width);
        }

        for (int y = TotalHeight - count; y < TotalHeight; y++)
        {
            int start = y * Width;
            for (int x = 0; x < Width; x++)
            {
                _grid[start + x] = (byte)TetrominoKind.Garbage;
                _specialGrid[start + x] = 0;
                _pieceGroupGrid[start + x] = 0;
            }
            foreach (int h in holes)
            {
                if (h >= 0 && h < Width)
                    _grid[start + h] = 0;
            }
        }
        return !overflow;
    }

    private int[] PickHoleColumns(int count)
    {
        var holes = new int[count];
        int first = NextAttackRandom(Width);
        holes[0] = first;
        if (count >= 2)
        {
            int offset = 2 + NextAttackRandom(Math.Max(1, Width - 3));
            holes[1] = (first + offset) % Width;
        }
        return holes;
    }

    private void SpawnNextPiece()
    {
        EnsureNextQueue();
        var next = _nextQueue.Dequeue();
        EnsureNextQueue();
        SpawnSpecificPiece(next, allowSpecial: EnableSpecialBlocks);
    }

    private void SpawnSpecificPiece(TetrominoKind kind, bool allowSpecial)
    {
        ActiveKind = kind;
        ActiveRotation = 0;
        ActiveX = (Width - 4) / 2;
        ActiveY = BufferRows - 2;
        _isGrounded = !CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1);
        _lockTimerMs = 0;
        _lockResets = 0;
        _gravityTimerMs = 0;
        _lastActionWasRotate = false;

        // Randomly imbue ~16% of pieces on wide boards (~12% on classic) with a glowing Special Core!
        ActiveSpecialKind = SpecialCellKind.None;
        ActiveSpecialCellIndex = -1;
        if (allowSpecial)
        {
            int roll = NextSpecialRandom(100);
            int chance = Width >= 16 ? 18 : 12;
            if (roll < chance)
            {
                ActiveSpecialKind = (NextSpecialRandom(3)) switch
                {
                    0 => SpecialCellKind.Bomb3x3,
                    1 => SpecialCellKind.CrossLaser,
                    _ => SpecialCellKind.PurifyCore
                };
                ActiveSpecialCellIndex = NextSpecialRandom(4);
            }
        }

        if (!CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY))
        {
            if (CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY - 1))
                ActiveY--;
            else
                TriggerGameOver();
        }
    }

    private void TriggerGameOver()
    {
        if (IsGameOver) return;
        IsGameOver = true;
        IsRunning = false;
        GameOverTriggered?.Invoke();
    }

    private void EnsureNextQueue()
    {
        while (_nextQueue.Count < NextPreviewCount + 2)
        {
            if (RngMode == PieceRngMode.DynamicDroughtBoost)
            {
                var picked = PickNextPieceDynamic();
                _nextQueue.Enqueue(picked);
                continue;
            }

            if (_bag.Count == 0)
            {
                _bag.AddRange([
                    TetrominoKind.I, TetrominoKind.O, TetrominoKind.T,
                    TetrominoKind.S, TetrominoKind.Z, TetrominoKind.J, TetrominoKind.L
                ]);
                for (int i = _bag.Count - 1; i > 0; i--)
                {
                    int j = NextRng(i + 1);
                    (_bag[i], _bag[j]) = (_bag[j], _bag[i]);
                }
            }

            _nextQueue.Enqueue(_bag[^1]);
            _bag.RemoveAt(_bag.Count - 1);
        }
    }

    private TetrominoKind PickNextPieceDynamic()
    {
        // Hard pity: guarantee no piece goes absent for more than HardDroughtPity pieces!
        int pityPick = -1;
        int longestDrought = -1;
        for (int k = 1; k <= 7; k++)
        {
            if (_drought[k] >= HardDroughtPity && _drought[k] > longestDrought)
            {
                longestDrought = _drought[k];
                pityPick = k;
            }
        }

        int chosen;
        if (pityPick > 0)
        {
            chosen = pityPick;
        }
        else
        {
            Span<double> weights = stackalloc double[8];
            double totalWeight = 0;
            for (int k = 1; k <= 7; k++)
            {
                int d = _drought[k];
                double w = d == 0 ? 0.15 : (d <= 2 ? 1.0 : 1.0 + (d - 2) * 0.70);
                weights[k] = w;
                totalWeight += w;
            }

            double pick = NextRngDouble() * totalWeight;
            double acc = 0;
            chosen = 7;
            for (int k = 1; k <= 7; k++)
            {
                acc += weights[k];
                if (pick <= acc) { chosen = k; break; }
            }
        }

        for (int k = 1; k <= 7; k++)
            _drought[k] = (k == chosen) ? 0 : _drought[k] + 1;

        return (TetrominoKind)chosen;
    }

    private int NextRng(int maxExclusive)
    {
        uint x = (uint)_rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = (int)(x == 0 ? 0x6D2B79F5u : x);
        return (int)(x % (uint)maxExclusive);
    }

    private double NextRngDouble()
    {
        uint x = (uint)_rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = (int)(x == 0 ? 0x6D2B79F5u : x);
        return (x & 0xFFFFFFu) / (double)0x1000000u;
    }

    private int NextSpecialRandom(int maxExclusive)
    {
        uint x = (uint)_specialRngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _specialRngState = (int)(x == 0 ? 0x85EBCA6Bu : x);
        return (int)(x % (uint)maxExclusive);
    }

    private int NextAttackRandom(int maxExclusive)
    {
        uint x = (uint)_lastAttackSeed;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _lastAttackSeed = (int)(x == 0 ? 0x9E3779B9u : x);
        return (int)(x % (uint)maxExclusive);
    }

    public TetrisSnapshot CreateSnapshot()
    {
        var visible = new byte[Width * Height];
        var specials = new byte[Width * Height];
        Array.Copy(_grid, BufferRows * Width, visible, 0, visible.Length);
        Array.Copy(_specialGrid, BufferRows * Width, specials, 0, specials.Length);

        double gravityMs = GetEffectiveGravityIntervalMs();
        bool hasActive = ActiveKind != TetrominoKind.None && !IsGameOver;
        bool grounded = !hasActive || !CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1);
        double fallProgress = (grounded || IsZoneActive || IsPaused)
            ? 0.0
            : Math.Clamp(_gravityTimerMs / Math.Max(1.0, gravityMs), 0.0, 1.0);
        long ts = (grounded || IsZoneActive || IsPaused)
            ? 0
            : System.Diagnostics.Stopwatch.GetTimestamp();

        ActivePieceState? active = !hasActive
            ? null
            : new ActivePieceState(
                ActiveKind,
                ActiveRotation,
                ActiveX,
                ActiveY - BufferRows,
                ComputeGhostY() - BufferRows,
                ActiveSpecialKind,
                ActiveSpecialCellIndex,
                fallProgress);

        return new TetrisSnapshot(
            Width,
            Height,
            visible,
            active,
            HoldKind,
            _nextQueue.Take(NextPreviewCount).ToArray(),
            Score,
            Lines,
            Level,
            Math.Max(0, Combo),
            PendingGarbage,
            IsGameOver,
            IsPaused,
            specials,
            Energy,
            ShiftAvailable,
            IsZoneActive,
            ZoneTimeRemainingSec,
            ZoneBankedLines,
            _isBackToBack,
            SpeedSpikeSec,
            BlindNextSec,
            HoldLockedSec,
            LastChainCount,
            ShiftsRemaining,
            gravityMs,
            ts);
    }

    /// <summary>
    /// Computes continuous sub-row vertical offset in [0, 1] for smooth Tetris falling
    /// without altering deterministic grid collision, ghost placement, or lock delay.
    /// </summary>
    public static double ComputeActiveFallOffset(TetrisSnapshot snap, long nowTimestamp)
    {
        var a = snap.Active;
        if (a is null || a.Y >= a.GhostY || snap.IsPaused || snap.IsGameOver || snap.IsZoneActive)
            return 0.0;
        double t = Math.Clamp(a.FallProgress, 0.0, 1.0);
        if (snap.SnapshotTimestamp > 0)
        {
            double elapsedMs = Math.Max(0.0, (nowTimestamp - snap.SnapshotTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            t = Math.Clamp(t + elapsedMs / Math.Max(1.0, snap.GravityIntervalMs), 0.0, 1.0);
        }
        return Math.Min(t, a.GhostY - a.Y);
    }

    private static (int X, int Y)[] GetKickOffsets(TetrominoKind kind, int fromRot, int toRot)
    {
        int index = (fromRot, toRot) switch
        {
            (0, 1) => 0,
            (1, 0) => 1,
            (1, 2) => 2,
            (2, 1) => 3,
            (2, 3) => 4,
            (3, 2) => 5,
            (3, 0) => 6,
            (0, 3) => 7,
            _ => 0
        };
        return kind == TetrominoKind.I ? IKicks[index] : JlstzKicks[index];
    }

    private static (int X, int Y)[][][] BuildPieceShapes()
    {
        var shapes = new (int X, int Y)[8][][];
        shapes[0] = [];
        shapes[(int)TetrominoKind.I] =
        [
            [(0, 1), (1, 1), (2, 1), (3, 1)],
            [(2, 0), (2, 1), (2, 2), (2, 3)],
            [(0, 2), (1, 2), (2, 2), (3, 2)],
            [(1, 0), (1, 1), (1, 2), (1, 3)]
        ];
        shapes[(int)TetrominoKind.O] =
        [
            [(1, 0), (2, 0), (1, 1), (2, 1)],
            [(1, 0), (2, 0), (1, 1), (2, 1)],
            [(1, 0), (2, 0), (1, 1), (2, 1)],
            [(1, 0), (2, 0), (1, 1), (2, 1)]
        ];
        shapes[(int)TetrominoKind.T] =
        [
            [(1, 0), (0, 1), (1, 1), (2, 1)],
            [(1, 0), (1, 1), (2, 1), (1, 2)],
            [(0, 1), (1, 1), (2, 1), (1, 2)],
            [(1, 0), (0, 1), (1, 1), (1, 2)]
        ];
        shapes[(int)TetrominoKind.S] =
        [
            [(1, 0), (2, 0), (0, 1), (1, 1)],
            [(1, 0), (1, 1), (2, 1), (2, 2)],
            [(1, 1), (2, 1), (0, 2), (1, 2)],
            [(0, 0), (0, 1), (1, 1), (1, 2)]
        ];
        shapes[(int)TetrominoKind.Z] =
        [
            [(0, 0), (1, 0), (1, 1), (2, 1)],
            [(2, 0), (1, 1), (2, 1), (1, 2)],
            [(0, 1), (1, 1), (1, 2), (2, 2)],
            [(1, 0), (0, 1), (1, 1), (0, 2)]
        ];
        shapes[(int)TetrominoKind.J] =
        [
            [(0, 0), (0, 1), (1, 1), (2, 1)],
            [(1, 0), (2, 0), (1, 1), (1, 2)],
            [(0, 1), (1, 1), (2, 1), (2, 2)],
            [(1, 0), (1, 1), (0, 2), (1, 2)]
        ];
        shapes[(int)TetrominoKind.L] =
        [
            [(2, 0), (0, 1), (1, 1), (2, 1)],
            [(1, 0), (1, 1), (1, 2), (2, 2)],
            [(0, 1), (1, 1), (2, 1), (0, 2)],
            [(0, 0), (1, 0), (1, 1), (1, 2)]
        ];
        return shapes;
    }

    private static (int X, int Y)[][] BuildJlstzKicks() =>
    [
        [(0, 0), (-1, 0), (-1, 1), (0, -2), (-1, -2)],
        [(0, 0), (1, 0), (1, -1), (0, 2), (1, 2)],
        [(0, 0), (1, 0), (1, -1), (0, 2), (1, 2)],
        [(0, 0), (-1, 0), (-1, 1), (0, -2), (-1, -2)],
        [(0, 0), (1, 0), (1, 1), (0, -2), (1, -2)],
        [(0, 0), (-1, 0), (-1, -1), (0, 2), (-1, 2)],
        [(0, 0), (-1, 0), (-1, -1), (0, 2), (-1, 2)],
        [(0, 0), (1, 0), (1, 1), (0, -2), (1, -2)]
    ];

    private static (int X, int Y)[][] BuildIKicks() =>
    [
        [(0, 0), (-2, 0), (1, 0), (-2, -1), (1, 2)],
        [(0, 0), (2, 0), (-1, 0), (2, 1), (-1, -2)],
        [(0, 0), (-1, 0), (2, 0), (-1, 2), (2, -1)],
        [(0, 0), (1, 0), (-2, 0), (1, -2), (-2, 1)],
        [(0, 0), (2, 0), (-1, 0), (2, 1), (-1, -2)],
        [(0, 0), (-2, 0), (1, 0), (-2, -1), (1, 2)],
        [(0, 0), (1, 0), (-2, 0), (1, -2), (-2, 1)],
        [(0, 0), (-1, 0), (2, 0), (-1, 2), (2, -1)]
    ];
}
