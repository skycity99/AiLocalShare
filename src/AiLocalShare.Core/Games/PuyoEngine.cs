namespace AiLocalShare.Core.Games;

public enum PuyoColor : byte
{
    Empty = 0,
    Red = 1,
    Green = 2,
    Blue = 3,
    Yellow = 4,
    Purple = 5,
    Garbage = 6
}

public enum PuyoPhase : byte
{
    Falling = 0,
    SplitSettling = 1,
    ResolvingMatch = 2,
    Cascading = 3,
    DroppingGarbage = 4
}

public sealed record PuyoConfig(
    int Width = 6,
    int Height = 12,
    int ColorCount = 4,
    int StartLevel = 1,
    int Seed = 0,
    GameGarbageMode GarbageMode = GameGarbageMode.Colored)
{
    public int NormalizedColors => Math.Clamp(ColorCount, 4, 5);
}

public sealed record PuyoPairState(
    PuyoColor PivotColor,
    PuyoColor SubColor,
    int PivotX,
    int PivotY,
    int Rotation, // 0=sub above, 1=sub right, 2=sub below, 3=sub left
    int GhostPivotY,
    int GhostSubY,
    double FallProgress = 0);

public sealed record PuyoNextPair(PuyoColor PivotColor, PuyoColor SubColor);

public sealed record PuyoClearEvent(
    int ChainNumber,
    int ClearedCount,
    int GarbageCleared,
    int AttackSent,
    int OffsetAmount,
    (int X, int Y, byte ColorId)[] VisibleClearedCells);

public sealed record PuyoLockEvent((int X, int Y, byte ColorId)[] VisibleCells);

public sealed record PuyoSnapshot(
    int Width,
    int Height,
    byte[] VisibleCells,
    PuyoPairState? Active,
    PuyoNextPair[] NextQueue,
    PuyoPhase Phase,
    bool[]? FlashingVisibleMask,
    int Score,
    int ChainsCleared,
    int MaxChain,
    int CurrentChain,
    int Level,
    int PendingGarbage,
    bool IsGameOver,
    bool IsPaused,
    double GravityIntervalMs = 680.0,
    long SnapshotTimestamp = 0,
    bool[]? FallingVisibleMask = null,
    double CascadeProgress = 0,
    double CascadeStepIntervalMs = PuyoEngine.CascadeStepMs);

/// <summary>
/// Deterministic Puyo-style falling-pair color-match engine with full state machine:
/// Falling -> SplitSettling -> ResolvingMatch (anticipation flash) -> Cascading -> DroppingGarbage.
/// Supports 4 or 5 colors, wall-kicks, 4-connected orthogonal clears, adjacent nuisance clearing,
/// exponential chain multipliers, and garbage offsetting.
/// </summary>
public sealed class PuyoEngine
{
    public const int BufferRows = 2;
    public const int PopDelayMs = 240;
    public const int CascadeStepMs = 68;
    public const double SoftDropIntervalMs = 42.0;
    public const int GarbageDropMs = 260;

    private static readonly int[] ChainPower = [0, 0, 8, 16, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448, 480, 512];
    private static readonly int[] ColorBonus = [0, 0, 3, 6, 12, 24];
    private static readonly int[] GroupBonus = [0, 0, 0, 0, 0, 2, 3, 4, 5, 6, 7, 10];
    private static readonly (int Dx, int Dy)[] Dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private byte[] _grid;
    private bool[] _flashing;
    private bool[] _falling;
    private readonly Queue<PuyoNextPair> _nextQueue = new();
    private int _rngState;
    private double _gravityMs;
    private bool _softDropActive;
    private double? _softDropIntervalOverrideMs;
    private double _phaseTimerMs;
    private int _garbageRemainder;
    private int _lastQuickTurnTick;

    public int Width { get; }
    public int Height { get; }
    public int TotalHeight => Height + BufferRows;
    public int ColorCount { get; }
    public int StartLevel { get; }
    public int Seed { get; }
    public GameGarbageMode GarbageMode { get; }

    public PuyoPhase Phase { get; private set; } = PuyoPhase.Falling;
    public PuyoColor ActivePivotColor { get; private set; }
    public PuyoColor ActiveSubColor { get; private set; }
    public int PivotX { get; private set; }
    public int PivotY { get; private set; }
    public int Rotation { get; private set; }

    public int Score { get; private set; }
    public int ChainsCleared { get; private set; }
    public int MaxChain { get; private set; }
    public int CurrentChain { get; private set; }
    public int Level { get; private set; }
    public int PendingGarbage { get; private set; }
    public bool IsGameOver { get; private set; }
    public bool IsPaused { get; set; }
    public bool IsRunning { get; private set; }

    public event Action<PuyoLockEvent>? PairLocked;
    public event Action<PuyoClearEvent>? MatchAnticipation;
    public event Action<PuyoClearEvent>? ChainPopped;
    public event Action<int, byte>? AttackGenerated;
    public event Action<int>? GarbageOffset;
    public event Action<int>? GarbageDropped;
    public event Action? GameOverTriggered;

    public PuyoEngine(PuyoConfig? config = null)
    {
        var cfg = config ?? new PuyoConfig();
        Width = Math.Clamp(cfg.Width, 6, 10);
        Height = Math.Clamp(cfg.Height, 10, 16);
        ColorCount = cfg.NormalizedColors;
        StartLevel = Math.Clamp(cfg.StartLevel, 1, 12);
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        GarbageMode = cfg.GarbageMode;
        _grid = new byte[Width * TotalHeight];
        _flashing = new bool[Width * TotalHeight];
        _falling = new bool[Width * TotalHeight];
        Reset(Seed, StartLevel);
    }

    public void Reset(int? seed = null, int? startLevel = null)
    {
        int s = seed ?? Seed;
        _rngState = s == 0 ? 0x2F6E2B1 : s;
        Array.Clear(_grid);
        Array.Clear(_flashing);
        Array.Clear(_falling);
        _nextQueue.Clear();
        Score = 0;
        ChainsCleared = 0;
        MaxChain = 0;
        CurrentChain = 0;
        Level = Math.Clamp(startLevel ?? StartLevel, 1, 12);
        PendingGarbage = 0;
        _garbageRemainder = 0;
        _gravityMs = 0;
        _softDropActive = false;
        _softDropIntervalOverrideMs = null;
        _phaseTimerMs = 0;
        _lastQuickTurnTick = -999;
        Phase = PuyoPhase.Falling;
        IsGameOver = false;
        IsPaused = false;
        IsRunning = true;
        EnsureNextQueue();
        SpawnNextPair();
    }

    public void Stop() => IsRunning = false;

    public PuyoNextPair[] GetNextQueue() => _nextQueue.Take(3).ToArray();
    public byte[] CloneRawGrid() => (byte[])_grid.Clone();

    public static (int Dx, int Dy) GetSubOffset(int rotation) => (((rotation % 4) + 4) % 4) switch
    {
        0 => (0, -1),
        1 => (1, 0),
        2 => (0, 1),
        _ => (-1, 0)
    };

    public bool SoftDropActive => _softDropActive;
    public bool IsGrounded
    {
        get
        {
            if (Phase != PuyoPhase.Falling || ActivePivotColor == PuyoColor.Empty) return true;
            return !CanPlacePair(PivotX, PivotY + 1, Rotation);
        }
    }

    public double GetGravityIntervalMs() => Math.Max(75, 680 * Math.Pow(0.86, Level - 1));

    public double GetEffectiveGravityIntervalMs()
    {
        double baseMs = GetGravityIntervalMs();
        if (!_softDropActive) return baseMs;
        double softMs = _softDropIntervalOverrideMs ?? SoftDropIntervalMs;
        return Math.Min(baseMs, softMs);
    }

    public void SetSoftDrop(bool active, double? customIntervalMs = null)
    {
        double? nextOverride = active && customIntervalMs.HasValue ? Math.Max(14.0, customIntervalMs.Value) : null;
        if (_softDropActive == active && _softDropIntervalOverrideMs == nextOverride) return;
        double oldInterval = GetEffectiveGravityIntervalMs();
        _softDropActive = active;
        _softDropIntervalOverrideMs = nextOverride;
        double newInterval = GetEffectiveGravityIntervalMs();
        if (oldInterval > 0)
            _gravityMs = Math.Clamp((_gravityMs / oldInterval) * newInterval, 0, Math.Max(0, newInterval - 0.01));
    }

    public void ReceiveGarbage(int count)
    {
        if (count <= 0 || IsGameOver) return;
        PendingGarbage += count;
    }

    public void Tick(double deltaMs)
    {
        if (!IsRunning || IsPaused || IsGameOver) return;
        double dt = Math.Clamp(deltaMs, 0, 100);

        switch (Phase)
        {
            case PuyoPhase.Falling:
                _gravityMs += dt;
                double interval = GetEffectiveGravityIntervalMs();
                while (_gravityMs >= interval && Phase == PuyoPhase.Falling)
                {
                    _gravityMs -= interval;
                    if (!TryMove(0, 1, isSoftDrop: _softDropActive))
                    {
                        LockActivePair();
                        break;
                    }
                }
                break;

            case PuyoPhase.SplitSettling:
            case PuyoPhase.Cascading:
                _phaseTimerMs += dt;
                if (_phaseTimerMs >= CascadeStepMs)
                {
                    _phaseTimerMs = 0;
                    if (!StepGravityOneRow())
                        BeginMatchScanOrNextTurn();
                }
                break;

            case PuyoPhase.ResolvingMatch:
                _phaseTimerMs += dt;
                if (_phaseTimerMs >= PopDelayMs)
                {
                    _phaseTimerMs = 0;
                    ExecutePopAndEnterCascade();
                }
                break;

            case PuyoPhase.DroppingGarbage:
                _phaseTimerMs += dt;
                if (_phaseTimerMs >= GarbageDropMs)
                {
                    _phaseTimerMs = 0;
                    SpawnNextPair();
                }
                break;
        }
    }

    public bool TryMove(int dx, int dy, bool isSoftDrop = false)
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != PuyoPhase.Falling) return false;
        int nx = PivotX + dx;
        int ny = PivotY + dy;
        if (!CanPlacePair(nx, ny, Rotation))
            return false;

        PivotX = nx;
        PivotY = ny;
        if (isSoftDrop && dy > 0) Score += 1;
        return true;
    }

    public bool TryRotate(int dir)
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != PuyoPhase.Falling) return false;
        int newRot = ((Rotation + dir) % 4 + 4) % 4;

        // Direct rotation
        if (CanPlacePair(PivotX, PivotY, newRot))
        {
            Rotation = newRot;
            return true;
        }

        // Standard wall-kicks
        var (sdx, sdy) = GetSubOffset(newRot);
        int oppX = -sdx;
        if (sdx != 0 && CanPlacePair(PivotX + oppX, PivotY, newRot))
        {
            PivotX += oppX;
            Rotation = newRot;
            return true;
        }
        if (sdy > 0 && CanPlacePair(PivotX, PivotY - 1, newRot))
        {
            PivotY -= 1;
            Rotation = newRot;
            return true;
        }

        // Sandwiched quick-turn 180°
        int nowTick = Environment.TickCount;
        if (Math.Abs(nowTick - _lastQuickTurnTick) < 350)
        {
            int flipRot = (Rotation + 2) % 4;
            if (CanPlacePair(PivotX, PivotY, flipRot))
            {
                Rotation = flipRot;
                _lastQuickTurnTick = -999;
                return true;
            }
            if (CanPlacePair(PivotX, PivotY - 1, flipRot))
            {
                PivotY -= 1;
                Rotation = flipRot;
                _lastQuickTurnTick = -999;
                return true;
            }
        }
        _lastQuickTurnTick = nowTick;
        return false;
    }

    public void HardDrop()
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != PuyoPhase.Falling) return;
        int dropped = 0;
        while (CanPlacePair(PivotX, PivotY + 1, Rotation))
        {
            PivotY++;
            dropped++;
        }
        Score += dropped;
        LockActivePair();
    }

    private void LockActivePair()
    {
        var (sdx, sdy) = GetSubOffset(Rotation);
        int sx = PivotX + sdx;
        int sy = PivotY + sdy;

        var lockedVis = new List<(int X, int Y, byte ColorId)>(2);
        if (InBounds(PivotX, PivotY))
        {
            _grid[PivotY * Width + PivotX] = (byte)ActivePivotColor;
            if (PivotY >= BufferRows) lockedVis.Add((PivotX, PivotY - BufferRows, (byte)ActivePivotColor));
        }
        if (InBounds(sx, sy))
        {
            _grid[sy * Width + sx] = (byte)ActiveSubColor;
            if (sy >= BufferRows) lockedVis.Add((sx, sy - BufferRows, (byte)ActiveSubColor));
        }

        ActivePivotColor = PuyoColor.Empty;
        ActiveSubColor = PuyoColor.Empty;
        CurrentChain = 0;
        PairLocked?.Invoke(new PuyoLockEvent(lockedVis.ToArray()));

        if (HasFloatingCell())
        {
            Phase = PuyoPhase.SplitSettling;
            _phaseTimerMs = 0;
        }
        else
        {
            BeginMatchScanOrNextTurn();
        }
    }

    private void BeginMatchScanOrNextTurn()
    {
        var (groups, clearedColors, garbageCells) = FindMatches(_grid, Width, Height, BufferRows);
        if (groups.Count > 0)
        {
            Array.Clear(_flashing);
            var visCells = new List<(int X, int Y, byte ColorId)>(32);
            foreach (var g in groups)
            {
                foreach (var (gx, gy) in g)
                {
                    _flashing[gy * Width + gx] = true;
                    if (gy >= BufferRows) visCells.Add((gx, gy - BufferRows, _grid[gy * Width + gx]));
                }
            }
            foreach (var (gx, gy) in garbageCells)
            {
                _flashing[gy * Width + gx] = true;
                if (gy >= BufferRows) visCells.Add((gx, gy - BufferRows, (byte)PuyoColor.Garbage));
            }

            CurrentChain++;
            Phase = PuyoPhase.ResolvingMatch;
            _phaseTimerMs = 0;
            MatchAnticipation?.Invoke(new PuyoClearEvent(CurrentChain, groups.Sum(g => g.Count), garbageCells.Count, 0, 0, visCells.ToArray()));
            return;
        }

        // Turn settled cleanly -> apply up to 30 pending garbage orbs from top
        if (PendingGarbage > 0)
        {
            int toDrop = Math.Min(30, PendingGarbage);
            PendingGarbage -= toDrop;
            DropGarbageOrbs(toDrop);
            GarbageDropped?.Invoke(toDrop);
            Phase = PuyoPhase.DroppingGarbage;
            _phaseTimerMs = 0;
            return;
        }

        SpawnNextPair();
    }

    private void ExecutePopAndEnterCascade()
    {
        var (groups, colorSet, garbageCells) = FindMatches(_grid, Width, Height, BufferRows);
        if (groups.Count == 0)
        {
            Array.Clear(_flashing);
            SpawnNextPair();
            return;
        }

        int totalCleared = 0;
        int groupBonusSum = 0;
        var visCells = new List<(int X, int Y, byte ColorId)>(32);
        byte accent = (byte)PuyoColor.Blue;

        foreach (var g in groups)
        {
            totalCleared += g.Count;
            groupBonusSum += GroupBonus[Math.Min(g.Count, GroupBonus.Length - 1)];
            foreach (var (gx, gy) in g)
            {
                byte c = _grid[gy * Width + gx];
                if (c >= 1 && c <= 5) accent = c;
                if (gy >= BufferRows) visCells.Add((gx, gy - BufferRows, c));
                _grid[gy * Width + gx] = 0;
            }
        }

        foreach (var (gx, gy) in garbageCells)
        {
            if (gy >= BufferRows) visCells.Add((gx, gy - BufferRows, (byte)PuyoColor.Garbage));
            _grid[gy * Width + gx] = 0;
        }

        Array.Clear(_flashing);

        int cp = ChainPower[Math.Min(CurrentChain, ChainPower.Length - 1)];
        int cb = ColorBonus[Math.Min(colorSet.Count, ColorBonus.Length - 1)];
        int mult = Math.Max(1, cp + cb + groupBonusSum);
        int gain = totalCleared * 10 * mult;
        Score += gain;
        ChainsCleared++;
        if (CurrentChain > MaxChain) MaxChain = CurrentChain;
        Level = Math.Clamp(StartLevel + ChainsCleared / 10, StartLevel, 12);

        // Compute nuisance orbs sent with classic remainder accumulator
        int rawGarbage = (gain + _garbageRemainder) / 70;
        _garbageRemainder = (gain + _garbageRemainder) % 70;

        int offset = 0;
        int attack = 0;
        if (rawGarbage > 0)
        {
            if (PendingGarbage > 0)
            {
                offset = Math.Min(PendingGarbage, rawGarbage);
                PendingGarbage -= offset;
                GarbageOffset?.Invoke(offset);
            }
            attack = rawGarbage - offset;
            if (attack > 0)
                AttackGenerated?.Invoke(attack, accent);
        }

        ChainPopped?.Invoke(new PuyoClearEvent(CurrentChain, totalCleared, garbageCells.Count, attack, offset, visCells.ToArray()));

        Phase = PuyoPhase.Cascading;
        _phaseTimerMs = 0;
    }

    private void DropGarbageOrbs(int count)
    {
        int fullRows = count / Width;
        int rem = count % Width;

        for (int r = 0; r < fullRows; r++)
        {
            for (int x = 0; x < Width; x++)
                DropSingleCellFromTop(x, PickGarbageColor(x));
        }

        if (rem > 0)
        {
            var cols = Enumerable.Range(0, Width).ToList();
            for (int i = cols.Count - 1; i > 0; i--)
            {
                int j = NextRng(i + 1);
                (cols[i], cols[j]) = (cols[j], cols[i]);
            }
            for (int i = 0; i < rem; i++)
                DropSingleCellFromTop(cols[i], PickGarbageColor(cols[i]));
        }
    }

    private byte PickGarbageColor(int x)
    {
        if (GarbageMode == GameGarbageMode.Classic)
            return (byte)PuyoColor.Garbage;

        int landY = TotalHeight - 1;
        while (landY >= 0 && _grid[landY * Width + x] != 0) landY--;
        if (landY < 0)
            return (byte)(1 + NextRng(ColorCount));

        for (int attempt = 0; attempt < 8; attempt++)
        {
            byte c = (byte)(1 + NextRng(ColorCount));
            if (!WouldFormImmediateMatch(x, landY, c))
                return c;
        }
        return (byte)(1 + NextRng(ColorCount));
    }

    private bool WouldFormImmediateMatch(int startX, int startY, byte color)
    {
        int count = 1;
        var visited = new bool[_grid.Length];
        visited[startY * Width + startX] = true;
        var stack = new Stack<(int X, int Y)>();
        stack.Push((startX, startY));
        while (stack.Count > 0)
        {
            var (cx, cy) = stack.Pop();
            foreach (var (dx, dy) in Dirs)
            {
                int nx = cx + dx;
                int ny = cy + dy;
                if (nx < 0 || nx >= Width || ny < BufferRows || ny >= TotalHeight) continue;
                int idx = ny * Width + nx;
                if (visited[idx] || _grid[idx] != color) continue;
                visited[idx] = true;
                count++;
                if (count >= 4) return true;
                stack.Push((nx, ny));
            }
        }
        return false;
    }

    private void DropSingleCellFromTop(int x, byte color)
    {
        for (int y = TotalHeight - 1; y >= 0; y--)
        {
            if (_grid[y * Width + x] == 0)
            {
                _grid[y * Width + x] = color;
                return;
            }
        }
    }

    private bool StepGravityOneRow()
    {
        Array.Clear(_falling);
        bool moved = false;
        for (int x = 0; x < Width; x++)
        {
            for (int y = TotalHeight - 2; y >= 0; y--)
            {
                int idx = y * Width + x;
                int below = (y + 1) * Width + x;
                if (_grid[idx] != 0 && _grid[below] == 0)
                {
                    _grid[below] = _grid[idx];
                    _grid[idx] = 0;
                    _falling[below] = true;
                    moved = true;
                }
            }
        }
        return moved;
    }

    private bool HasFloatingCell()
    {
        for (int x = 0; x < Width; x++)
        {
            bool seenEmpty = false;
            for (int y = TotalHeight - 1; y >= 0; y--)
            {
                if (_grid[y * Width + x] == 0) seenEmpty = true;
                else if (seenEmpty) return true;
            }
        }
        return false;
    }

    private void SpawnNextPair()
    {
        // Classic death cell: column 2, top visible row
        int deathX = Math.Min(2, Width - 1);
        if (_grid[BufferRows * Width + deathX] != 0)
        {
            IsGameOver = true;
            IsRunning = false;
            GameOverTriggered?.Invoke();
            return;
        }

        EnsureNextQueue();
        var next = _nextQueue.Dequeue();
        EnsureNextQueue();

        ActivePivotColor = next.PivotColor;
        ActiveSubColor = next.SubColor;
        PivotX = deathX;
        PivotY = BufferRows;
        Rotation = 0;
        _gravityMs = 0;
        Phase = PuyoPhase.Falling;
    }

    private void EnsureNextQueue()
    {
        while (_nextQueue.Count < 4)
        {
            var a = (PuyoColor)(1 + NextRng(ColorCount));
            var b = (PuyoColor)(1 + NextRng(ColorCount));
            _nextQueue.Enqueue(new PuyoNextPair(a, b));
        }
    }

    private int NextRng(int maxExclusive)
    {
        uint x = (uint)_rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = (int)x;
        return (int)(x % (uint)maxExclusive);
    }

    private bool InBounds(int x, int y) => x >= 0 && x < Width && y >= 0 && y < TotalHeight;

    public bool CanPlacePair(int px, int py, int rot)
    {
        var (sdx, sdy) = GetSubOffset(rot);
        int sx = px + sdx, sy = py + sdy;
        if (!InBounds(px, py) || _grid[py * Width + px] != 0) return false;
        if (!InBounds(sx, sy) || _grid[sy * Width + sx] != 0) return false;
        return true;
    }

    public (int PivotGhostY, int SubGhostY) ComputeGhostYs()
    {
        if (ActivePivotColor == PuyoColor.Empty) return (PivotY, PivotY);
        var (sdx, sdy) = GetSubOffset(Rotation);
        int sx = PivotX + sdx;
        if (sdx == 0)
        {
            int py = PivotY;
            while (CanPlacePair(PivotX, py + 1, Rotation)) py++;
            return (py, py + sdy);
        }
        else
        {
            int py = PivotY;
            while (py + 1 < TotalHeight && _grid[(py + 1) * Width + PivotX] == 0) py++;
            int sy = PivotY;
            while (sy + 1 < TotalHeight && _grid[(sy + 1) * Width + sx] == 0) sy++;
            return (py, sy);
        }
    }

    public PuyoSnapshot CreateSnapshot()
    {
        var vis = new byte[Width * Height];
        var flash = new bool[Width * Height];
        bool isCascading = Phase is PuyoPhase.SplitSettling or PuyoPhase.Cascading;
        bool[]? fallVis = isCascading ? new bool[Width * Height] : null;
        for (int y = 0; y < Height; y++)
        {
            Array.Copy(_grid, (y + BufferRows) * Width, vis, y * Width, Width);
            Array.Copy(_flashing, (y + BufferRows) * Width, flash, y * Width, Width);
            if (fallVis is not null)
                Array.Copy(_falling, (y + BufferRows) * Width, fallVis, y * Width, Width);
        }

        double gravityMs = GetEffectiveGravityIntervalMs();
        PuyoPairState? active = null;
        bool grounded = true;
        if (Phase == PuyoPhase.Falling && ActivePivotColor != PuyoColor.Empty && !IsGameOver)
        {
            var (gpy, gsy) = ComputeGhostYs();
            var (_, sdy) = GetSubOffset(Rotation);
            int maxFall = Math.Min(gpy - PivotY, gsy - (PivotY + sdy));
            grounded = maxFall <= 0;
            double fallProgress = (grounded || IsPaused)
                ? 0.0
                : Math.Clamp(_gravityMs / Math.Max(1.0, gravityMs), 0.0, 1.0);
            active = new PuyoPairState(ActivePivotColor, ActiveSubColor, PivotX, PivotY - BufferRows, Rotation, gpy - BufferRows, gsy - BufferRows, fallProgress);
        }

        double cascadeProg = isCascading ? Math.Clamp(_phaseTimerMs / Math.Max(1.0, CascadeStepMs), 0.0, 1.0) : 0.0;
        bool animateTs = ((active is not null && !grounded) || isCascading) && !IsPaused && !IsGameOver;
        long ts = animateTs ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        return new PuyoSnapshot(
            Width, Height, vis, active, GetNextQueue(), Phase,
            Phase == PuyoPhase.ResolvingMatch ? flash : null,
            Score, ChainsCleared, MaxChain, CurrentChain, Level, PendingGarbage, IsGameOver, IsPaused,
            gravityMs, ts, fallVis, cascadeProg, CascadeStepMs);
    }

    /// <summary>Computes continuous sub-row cascade progress in [0, 1] for smooth Puyo chain drops.</summary>
    public static double ComputeCascadeProgress(PuyoSnapshot snap, long nowTimestamp)
    {
        if (snap.FallingVisibleMask is null || snap.Phase is not (PuyoPhase.SplitSettling or PuyoPhase.Cascading) || snap.IsPaused || snap.IsGameOver)
            return 1.0;
        double t = Math.Clamp(snap.CascadeProgress, 0.0, 1.0);
        if (snap.SnapshotTimestamp > 0)
        {
            double elapsedMs = Math.Max(0.0, (nowTimestamp - snap.SnapshotTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            t = Math.Clamp(t + elapsedMs / Math.Max(1.0, snap.CascadeStepIntervalMs), 0.0, 1.0);
        }
        return t;
    }

    /// <summary>
    /// Computes continuous sub-row vertical offset in [0, 1] for smooth Puyo falling
    /// without altering deterministic grid collision or chain resolution.
    /// </summary>
    public static double ComputeActiveFallOffset(PuyoSnapshot snap, long nowTimestamp)
    {
        var p = snap.Active;
        if (p is null || snap.Phase != PuyoPhase.Falling || snap.IsPaused || snap.IsGameOver)
            return 0.0;
        var (_, sdy) = GetSubOffset(p.Rotation);
        int maxFall = Math.Min(p.GhostPivotY - p.PivotY, p.GhostSubY - (p.PivotY + sdy));
        if (maxFall <= 0) return 0.0;
        double t = Math.Clamp(p.FallProgress, 0.0, 1.0);
        if (snap.SnapshotTimestamp > 0)
        {
            double elapsedMs = Math.Max(0.0, (nowTimestamp - snap.SnapshotTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            t = Math.Clamp(t + elapsedMs / Math.Max(1.0, snap.GravityIntervalMs), 0.0, 1.0);
        }
        return Math.Min(t, maxFall);
    }

    public static (List<List<(int X, int Y)>> Groups, HashSet<byte> Colors, List<(int X, int Y)> GarbageCells)
        FindMatches(byte[] grid, int width, int height, int bufferRows)
    {
        int totalH = height + bufferRows;
        var visited = new bool[width * totalH];
        var groups = new List<List<(int X, int Y)>>();
        var colorSet = new HashSet<byte>();
        var garbageSet = new HashSet<(int X, int Y)>();

        for (int y = bufferRows; y < totalH; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = y * width + x;
                byte c = grid[idx];
                if (c == 0 || c == (byte)PuyoColor.Garbage || visited[idx]) continue;

                var comp = new List<(int X, int Y)>(8);
                var q = new Queue<(int X, int Y)>();
                visited[idx] = true;
                q.Enqueue((x, y));

                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    comp.Add(cur);
                    foreach (var (dx, dy) in Dirs)
                    {
                        int nx = cur.X + dx, ny = cur.Y + dy;
                        if (nx < 0 || nx >= width || ny < bufferRows || ny >= totalH) continue;
                        int nIdx = ny * width + nx;
                        if (!visited[nIdx] && grid[nIdx] == c)
                        {
                            visited[nIdx] = true;
                            q.Enqueue((nx, ny));
                        }
                    }
                }

                if (comp.Count >= 4)
                {
                    groups.Add(comp);
                    colorSet.Add(c);
                    foreach (var (gx, gy) in comp)
                    {
                        foreach (var (dx, dy) in Dirs)
                        {
                            int nx = gx + dx, ny = gy + dy;
                            if (nx < 0 || nx >= width || ny < bufferRows || ny >= totalH) continue;
                            if (grid[ny * width + nx] == (byte)PuyoColor.Garbage)
                                garbageSet.Add((nx, ny));
                        }
                    }
                }
            }
        }

        return (groups, colorSet, garbageSet.ToList());
    }

    public static void SimulateApplyAndCascade(byte[] grid, int width, int height, int bufferRows,
        int pivotX, int rot, byte pivotColor, byte subColor,
        out int maxChain, out int totalPopped, out int garbagePopped)
    {
        int totalH = height + bufferRows;
        var (sdx, sdy) = GetSubOffset(rot);
        int sx = pivotX + sdx;

        // Drop lower piece first if vertical
        if (sdx == 0 && sdy > 0)
        {
            DropIntoColumn(grid, width, totalH, sx, subColor);
            DropIntoColumn(grid, width, totalH, pivotX, pivotColor);
        }
        else
        {
            DropIntoColumn(grid, width, totalH, pivotX, pivotColor);
            DropIntoColumn(grid, width, totalH, sx, subColor);
        }

        maxChain = 0;
        totalPopped = 0;
        garbagePopped = 0;

        for (int iter = 0; iter < 20; iter++)
        {
            var (groups, _, garbs) = FindMatches(grid, width, height, bufferRows);
            if (groups.Count == 0) break;
            maxChain++;
            foreach (var g in groups)
            {
                totalPopped += g.Count;
                foreach (var (gx, gy) in g) grid[gy * width + gx] = 0;
            }
            garbagePopped += garbs.Count;
            foreach (var (gx, gy) in garbs) grid[gy * width + gx] = 0;

            CollapseGrid(grid, width, totalH);
        }
    }

    private static void DropIntoColumn(byte[] grid, int width, int totalH, int x, byte color)
    {
        if (x < 0 || x >= width) return;
        for (int y = totalH - 1; y >= 0; y--)
        {
            if (grid[y * width + x] == 0)
            {
                grid[y * width + x] = color;
                return;
            }
        }
    }

    private static void CollapseGrid(byte[] grid, int width, int totalH)
    {
        for (int x = 0; x < width; x++)
        {
            int writeY = totalH - 1;
            for (int y = totalH - 1; y >= 0; y--)
            {
                byte c = grid[y * width + x];
                if (c != 0)
                {
                    grid[y * width + x] = 0;
                    grid[writeY * width + x] = c;
                    writeY--;
                }
            }
        }
    }
}
