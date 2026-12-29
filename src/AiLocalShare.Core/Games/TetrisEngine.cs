namespace AiLocalShare.Core.Games;

/// <summary>
/// Pure deterministic Tetris engine supporting 10 / 16 / 20 column boards,
/// classic 4-cell tetrominoes, 7-bag RNG, SRS wall kicks, hold, ghost preview,
/// lock delay, combo tracking, and classic bottom garbage rise with cancel/counter.
/// Thread-safe via external locking or single-owner tick loop.
/// </summary>
public sealed class TetrisEngine
{
    public const int BufferRows = 4;
    public const int LockDelayMs = 500;
    public const int MaxLockResets = 15;
    public const int NextPreviewCount = 5;

    private static readonly (int X, int Y)[][][] PieceShapes = BuildPieceShapes();
    private static readonly (int X, int Y)[][] JlstzKicks = BuildJlstzKicks();
    private static readonly (int X, int Y)[][] IKicks = BuildIKicks();

    private byte[] _grid; // row-major: y * Width + x, total height = TotalHeight
    private int _rngState;
    private readonly List<TetrominoKind> _bag = new(7);
    private readonly Queue<TetrominoKind> _nextQueue = new();
    private readonly Queue<(int Lines, int[] Holes)> _garbageQueue = new();

    private double _gravityTimerMs;
    private double _lockTimerMs;
    private int _lockResets;
    private bool _isGrounded;
    private bool _holdUsedThisTurn;
    private int _lastAttackSeed;

    public int Width { get; }
    public int Height { get; }
    public int TotalHeight => Height + BufferRows;
    public int StartLevel { get; }
    public int Seed { get; }

    public TetrominoKind ActiveKind { get; private set; }
    public int ActiveRotation { get; private set; }
    public int ActiveX { get; private set; }
    public int ActiveY { get; private set; }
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

    public event Action<TetrisClearedLineEvent>? LinesCleared;
    public event Action<TetrisLockEvent>? PieceLocked;
    public event Action<int, byte>? AttackGenerated; // (lines, accentColorId)
    public event Action<int>? GarbageApplied;
    public event Action<int>? GarbageQueued;
    public event Action<int>? LevelChanged;
    public event Action? GameOverTriggered;

    public TetrisEngine(TetrisConfig? config = null)
    {
        var cfg = config ?? new TetrisConfig();
        Width = TetrisConfig.NormalizeWidth(cfg.Width);
        Height = Math.Clamp(cfg.Height, 16, 26);
        StartLevel = Math.Clamp(cfg.StartLevel, 1, 15);
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        _grid = new byte[Width * TotalHeight];
        Reset(Seed, StartLevel);
    }

    public void Reset(int? seed = null, int? startLevel = null)
    {
        int newSeed = seed ?? Seed;
        _rngState = newSeed == 0 ? 0x5F3759DF : newSeed;
        _lastAttackSeed = _rngState ^ 0x2C1B3C6D;
        Array.Clear(_grid);
        _bag.Clear();
        _nextQueue.Clear();
        _garbageQueue.Clear();

        Score = 0;
        Lines = 0;
        Level = Math.Clamp(startLevel ?? StartLevel, 1, 15);
        Combo = -1;
        TotalAttackSent = 0;
        PendingGarbage = 0;
        HoldKind = TetrominoKind.None;
        _holdUsedThisTurn = false;
        _gravityTimerMs = 0;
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

    public double GetGravityIntervalMs()
    {
        // Classic Marathon speed curve, capped at responsive minimum
        return Math.Max(48, 820 * Math.Pow(0.84, Level - 1));
    }

    public void Tick(double deltaMs)
    {
        if (!IsRunning || IsPaused || IsGameOver || ActiveKind == TetrominoKind.None)
            return;

        double clamped = Math.Clamp(deltaMs, 0, 120);
        double gravityMs = GetGravityIntervalMs();

        _gravityTimerMs += clamped;
        while (_gravityTimerMs >= gravityMs)
        {
            _gravityTimerMs -= gravityMs;
            if (CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1))
            {
                ActiveY++;
                _isGrounded = false;
                _lockTimerMs = 0;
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

    public bool TryRotate(int direction) // +1 CW, -1 CCW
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

        Score += dropped * 2;
        LockActivePiece(wasHardDrop: true);
        return dropped;
    }

    public bool TryHold()
    {
        if (!IsRunning || IsPaused || IsGameOver || _holdUsedThisTurn || ActiveKind == TetrominoKind.None)
            return false;

        var current = ActiveKind;
        _holdUsedThisTurn = true;
        if (HoldKind == TetrominoKind.None)
        {
            HoldKind = current;
            SpawnNextPiece();
        }
        else
        {
            var swapped = HoldKind;
            HoldKind = current;
            SpawnSpecificPiece(swapped);
        }
        return true;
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

        foreach (var (cx, cy) in cells)
        {
            int px = ActiveX + cx;
            int py = ActiveY + cy;
            if (px >= 0 && px < Width && py >= 0 && py < TotalHeight)
            {
                _grid[py * Width + px] = (byte)lockedKind;
                if (py >= BufferRows)
                    visibleLocked.Add((px, py - BufferRows));
            }
        }

        PieceLocked?.Invoke(new TetrisLockEvent(lockedKind, visibleLocked.ToArray(), wasHardDrop));

        // 1. Check full rows
        var fullRows = new List<int>();
        for (int y = 0; y < TotalHeight; y++)
        {
            bool full = true;
            int rowStart = y * Width;
            for (int x = 0; x < Width; x++)
            {
                if (_grid[rowStart + x] == 0)
                {
                    full = false;
                    break;
                }
            }
            if (full) fullRows.Add(y);
        }

        int cleared = fullRows.Count;
        if (cleared > 0)
        {
            var visibleCleared = new List<int>(cleared);
            var rowColors = new List<byte[]>(cleared);
            foreach (int y in fullRows)
            {
                if (y >= BufferRows)
                {
                    visibleCleared.Add(y - BufferRows);
                    var colors = new byte[Width];
                    Array.Copy(_grid, y * Width, colors, 0, Width);
                    rowColors.Add(colors);
                }
            }

            // Collapse rows downward
            int writeY = TotalHeight - 1;
            var fullSet = fullRows.ToHashSet();
            for (int readY = TotalHeight - 1; readY >= 0; readY--)
            {
                if (fullSet.Contains(readY)) continue;
                if (writeY != readY)
                    Array.Copy(_grid, readY * Width, _grid, writeY * Width, Width);
                writeY--;
            }
            for (int y = writeY; y >= 0; y--)
                Array.Clear(_grid, y * Width, Width);

            Combo++;
            Lines += cleared;

            int basePoints = cleared switch
            {
                1 => 100,
                2 => 300,
                3 => 500,
                4 => 800,
                _ => cleared * 250
            };
            Score += basePoints * Level + Math.Max(0, Combo) * 50 * Level;

            int newLevel = Math.Max(StartLevel, 1 + Lines / 10);
            if (newLevel != Level)
            {
                Level = newLevel;
                LevelChanged?.Invoke(Level);
            }

            // Intuitive 1:1 garbage attack (1->1, 2->2, 3->3, 4->4) + combo bonus (capped at +4)
            int attack = cleared + (Combo > 0 ? Math.Min(Combo, 4) : 0);
            int remainingAttack = CancelPendingGarbage(attack);

            LinesCleared?.Invoke(new TetrisClearedLineEvent(
                visibleCleared.ToArray(),
                rowColors.ToArray(),
                Combo,
                cleared,
                remainingAttack));

            if (remainingAttack > 0)
            {
                TotalAttackSent += remainingAttack;
                AttackGenerated?.Invoke(remainingAttack, (byte)lockedKind);
            }
        }
        else
        {
            Combo = -1;
            // Apply queued garbage rows on non-clearing lock
            if (PendingGarbage > 0)
                ApplyPendingGarbage(maxRows: 8);
        }

        _holdUsedThisTurn = false;
        _lockTimerMs = 0;
        _lockResets = 0;
        _gravityTimerMs = 0;
        _isGrounded = false;

        if (!IsGameOver)
            SpawnNextPiece();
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
                // Keep remaining rows at the front of the queue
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
            GarbageApplied?.Invoke(pushedTotal);
    }

    private bool PushGarbageRows(int count, int[] holes)
    {
        // Check if top `count` rows already contain blocks -> overflow top-out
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

        // Shift existing rows upward
        int moveRows = TotalHeight - count;
        if (moveRows > 0)
            Array.Copy(_grid, count * Width, _grid, 0, moveRows * Width);

        // Fill bottom `count` rows with garbage + aligned holes
        for (int y = TotalHeight - count; y < TotalHeight; y++)
        {
            int start = y * Width;
            for (int x = 0; x < Width; x++)
                _grid[start + x] = (byte)TetrominoKind.Garbage;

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
            // Keep second hole at least 2 columns away for balanced wide-board play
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
        SpawnSpecificPiece(next);
    }

    private void SpawnSpecificPiece(TetrominoKind kind)
    {
        ActiveKind = kind;
        ActiveRotation = 0;
        ActiveX = (Width - 4) / 2;
        ActiveY = kind == TetrominoKind.I ? BufferRows - 2 : BufferRows - 2;
        _isGrounded = !CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY + 1);
        _lockTimerMs = 0;
        _lockResets = 0;
        _gravityTimerMs = 0;

        if (!CanPlace(ActiveKind, ActiveRotation, ActiveX, ActiveY))
        {
            // Try nudging one row higher inside buffer before giving up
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

    private int NextRng(int maxExclusive)
    {
        // Deterministic xorshift32
        uint x = (uint)_rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = (int)(x == 0 ? 0x6D2B79F5u : x);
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
        Array.Copy(_grid, BufferRows * Width, visible, 0, visible.Length);

        ActivePieceState? active = ActiveKind == TetrominoKind.None || IsGameOver
            ? null
            : new ActivePieceState(
                ActiveKind,
                ActiveRotation,
                ActiveX,
                ActiveY - BufferRows,
                ComputeGhostY() - BufferRows);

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
            IsPaused);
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
        // Standard 4x4 SRS bounding boxes for I/O/T/S/Z/J/L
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
        [(0, 0), (-1, 0), (-1, 1), (0, -2), (-1, -2)], // 0->1
        [(0, 0), (1, 0), (1, -1), (0, 2), (1, 2)],     // 1->0
        [(0, 0), (1, 0), (1, -1), (0, 2), (1, 2)],     // 1->2
        [(0, 0), (-1, 0), (-1, 1), (0, -2), (-1, -2)], // 2->1
        [(0, 0), (1, 0), (1, 1), (0, -2), (1, -2)],    // 2->3
        [(0, 0), (-1, 0), (-1, -1), (0, 2), (-1, 2)],  // 3->2
        [(0, 0), (-1, 0), (-1, -1), (0, 2), (-1, 2)],  // 3->0
        [(0, 0), (1, 0), (1, 1), (0, -2), (1, -2)]     // 0->3
    ];

    private static (int X, int Y)[][] BuildIKicks() =>
    [
        [(0, 0), (-2, 0), (1, 0), (-2, -1), (1, 2)],   // 0->1
        [(0, 0), (2, 0), (-1, 0), (2, 1), (-1, -2)],   // 1->0
        [(0, 0), (-1, 0), (2, 0), (-1, 2), (2, -1)],   // 1->2
        [(0, 0), (1, 0), (-2, 0), (1, -2), (-2, 1)],   // 2->1
        [(0, 0), (2, 0), (-1, 0), (2, 1), (-1, -2)],   // 2->3
        [(0, 0), (-2, 0), (1, 0), (-2, -1), (1, 2)],   // 3->2
        [(0, 0), (1, 0), (-2, 0), (1, -2), (-2, 1)],   // 3->0
        [(0, 0), (-1, 0), (2, 0), (-1, 2), (2, -1)]    // 0->3
    ];
}
