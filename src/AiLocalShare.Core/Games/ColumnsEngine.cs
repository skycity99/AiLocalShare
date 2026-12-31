namespace AiLocalShare.Core.Games;

public enum ColumnsGem : byte
{
    Empty = 0,
    Ruby = 1,      // Red Hexagon
    Sapphire = 2,  // Blue Diamond
    Emerald = 3,   // Green Square
    Topaz = 4,     // Yellow Triangle
    Amethyst = 5,  // Purple Star
    Aqua = 6,      // Cyan Droplet
    Stone = 7,     // Bottom-rising petrified stone (breaks when adjacent clears!)
    Magic = 8      // Rare rainbow prism gem (clears all gems of landed color)
}

public enum ColumnsPhase : byte
{
    Falling = 0,
    ResolvingMatch = 1,
    Cascading = 2,
    ApplyingGarbage = 3
}

public enum ColumnsPieceShapeMode : byte
{
    ClassicBar3 = 0, // Classic vertical 3-gem bar
    Square2x2 = 1,   // 2x2 square gem block (cycle rotates colors CW/CCW)
    Mixed = 2        // Mix of 3-bar, 2x2 square, and 3-gem L-triomino
}

public enum ColumnsPieceKind : byte
{
    Bar3 = 0,
    Square2x2 = 1,
    LShape3 = 2,
    MagicBar = 3
}

public sealed record ColumnsBoardPreset(string Id, int Width, int Height, string LabelKey);

public sealed record ColumnsConfig(
    int Width = 6,
    int Height = 13,
    int ColorCount = 6,
    int StartLevel = 1,
    int Seed = 0,
    bool EnableMagicGem = true,
    ColumnsPieceShapeMode PieceShapeMode = ColumnsPieceShapeMode.ClassicBar3,
    GameGarbageMode GarbageMode = GameGarbageMode.Colored)
{
    public int NormalizedColors => Math.Clamp(ColorCount, 5, 6);
    public int NormalizedWidth => Math.Clamp(Width, 6, 14);
    public int NormalizedHeight => Math.Clamp(Height, 8, 16);

    public static readonly ColumnsBoardPreset[] Presets =
    [
        new("6x13", 6, 13, "Games.ColsPresetClassic"),
        new("8x12", 8, 12, "Games.ColsPresetMedium"),
        new("10x10", 10, 10, "Games.ColsPresetSquareS"),
        new("12x12", 12, 12, "Games.ColsPresetSquareL"),
        new("12x10", 12, 10, "Games.ColsPresetWide")
    ];
}

public readonly record struct ColumnsPieceCell(int Dx, int Dy, ColumnsGem Gem);

public sealed record ColumnsPieceState(
    ColumnsPieceKind Kind,
    ColumnsPieceCell[] Cells,
    int X,
    int BottomY,
    int GhostBottomY,
    double FallProgress = 0);

public sealed record ColumnsNextPiece(ColumnsPieceKind Kind, ColumnsGem[] Gems);

public sealed record ColumnsMatchLine(int X1, int Y1, int X2, int Y2, byte ColorId);

public sealed record ColumnsClearEvent(
    int ChainNumber,
    int ClearedCount,
    int StonesBroken,
    int AttackRowsSent,
    bool WasMagicGem,
    (int X, int Y) MagicOrigin,
    ColumnsMatchLine[] MatchLines,
    (int X, int Y, byte ColorId)[] VisibleClearedCells);

public sealed record ColumnsSnapshot(
    int Width,
    int Height,
    byte[] VisibleCells,
    ColumnsPieceState? Active,
    ColumnsNextPiece[] NextQueue,
    ColumnsPhase Phase,
    bool[]? FlashingVisibleMask,
    int Score,
    int GemsCleared,
    int MaxChain,
    int CurrentChain,
    int Level,
    int PendingGarbageRows,
    bool IsGameOver,
    bool IsPaused,
    double GravityIntervalMs = 690.0,
    long SnapshotTimestamp = 0,
    bool[]? FallingVisibleMask = null,
    double CascadeProgress = 0,
    double CascadeStepIntervalMs = ColumnsEngine.CascadeStepMs);

/// <summary>
/// Deterministic Columns engine supporting variable board sizes/shapes (6x13, 8x12, 10x10 Square,
/// 12x12 Square, 12x10 Wide) and falling piece shapes (Classic 3-gem Bar, 2x2 Square Block,
/// or Mixed with 3-gem L-shape). Uses cycle-order color swapping, 4-axis >=3 match detection,
/// optional Magic Gem full-board clear, cascade chains, and bottom-rising petrified stone rows.
/// </summary>
public sealed class ColumnsEngine
{
    public const int BufferRows = 3;
    public const int MatchFlashMs = 260;
    public const int CascadeStepMs = 64;
    public const double SoftDropIntervalMs = 42.0;
    public const int GarbageRiseMs = 240;

    private static readonly (int Dx, int Dy)[] MatchAxes = [(1, 0), (0, 1), (1, 1), (1, -1)];
    private static readonly (int Dx, int Dy)[] Ortho = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private byte[] _grid;
    private bool[] _flashing;
    private bool[] _falling;
    private readonly Queue<ColumnsNextPiece> _nextQueue = new();
    private int _rngState;
    private double _gravityMs;
    private bool _softDropActive;
    private double? _softDropIntervalOverrideMs;
    private double _phaseTimerMs;
    private int _piecesSinceMagic;
    private bool _pendingMagicTrigger;
    private (int X, int Y) _pendingMagicOrigin;
    private byte _pendingMagicTargetColor;

    public int Width { get; }
    public int Height { get; }
    public int TotalHeight => Height + BufferRows;
    public int ColorCount { get; }
    public int StartLevel { get; }
    public int Seed { get; }
    public bool EnableMagicGem { get; }
    public ColumnsPieceShapeMode PieceShapeMode { get; }
    public GameGarbageMode GarbageMode { get; }

    public ColumnsPhase Phase { get; private set; } = ColumnsPhase.Falling;
    public ColumnsPieceKind ActiveKind { get; private set; } = ColumnsPieceKind.Bar3;
    public int ActiveRotation { get; private set; }
    public ColumnsGem[] ActiveGems { get; private set; } = new ColumnsGem[4];
    public int ActiveGemCount { get; private set; } = 3;
    public int ActiveX { get; private set; }
    public int ActiveBottomY { get; private set; }
    public bool HasActivePiece { get; private set; }

    public int Score { get; private set; }
    public int GemsCleared { get; private set; }
    public int MaxChain { get; private set; }
    public int CurrentChain { get; private set; }
    public int Level { get; private set; }
    public int PendingGarbageRows { get; private set; }
    public bool IsGameOver { get; private set; }
    public bool IsPaused { get; set; }
    public bool IsRunning { get; private set; }

    public event Action<int>? PieceCycled;
    public event Action<int, int>? PieceLocked;
    public event Action<ColumnsClearEvent>? MatchAnticipation;
    public event Action<ColumnsClearEvent>? MatchCleared;
    public event Action<int, byte>? AttackGenerated;
    public event Action<int>? GarbageRowsRisen;
    public event Action? GameOverTriggered;

    public ColumnsEngine(ColumnsConfig? config = null)
    {
        var cfg = config ?? new ColumnsConfig();
        Width = cfg.NormalizedWidth;
        Height = cfg.NormalizedHeight;
        ColorCount = cfg.NormalizedColors;
        StartLevel = Math.Clamp(cfg.StartLevel, 1, 12);
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        EnableMagicGem = cfg.EnableMagicGem;
        PieceShapeMode = cfg.PieceShapeMode;
        GarbageMode = cfg.GarbageMode;
        _grid = new byte[Width * TotalHeight];
        _flashing = new bool[Width * TotalHeight];
        _falling = new bool[Width * TotalHeight];
        Reset(Seed, StartLevel);
    }

    public void Reset(int? seed = null, int? startLevel = null)
    {
        int s = seed ?? Seed;
        _rngState = s == 0 ? 0x6C078965 : s;
        Array.Clear(_grid);
        Array.Clear(_flashing);
        Array.Clear(_falling);
        _nextQueue.Clear();
        Score = 0;
        GemsCleared = 0;
        MaxChain = 0;
        CurrentChain = 0;
        Level = Math.Clamp(startLevel ?? StartLevel, 1, 12);
        PendingGarbageRows = 0;
        _piecesSinceMagic = 0;
        _pendingMagicTrigger = false;
        _gravityMs = 0;
        _softDropActive = false;
        _softDropIntervalOverrideMs = null;
        _phaseTimerMs = 0;
        Phase = ColumnsPhase.Falling;
        IsGameOver = false;
        IsPaused = false;
        IsRunning = true;
        EnsureNextQueue();
        SpawnNextPiece();
    }

    public void Stop() => IsRunning = false;
    public byte[] CloneRawGrid() => (byte[])_grid.Clone();
    public ColumnsNextPiece[] GetNextQueue() => _nextQueue.Take(3).ToArray();
    public bool SoftDropActive => _softDropActive;
    public bool IsGrounded
    {
        get
        {
            if (Phase != ColumnsPhase.Falling || !HasActivePiece) return true;
            return !CanPlace(ActiveKind, ActiveX, ActiveBottomY + 1, ActiveRotation);
        }
    }

    public double GetGravityIntervalMs() => Math.Max(75, 690 * Math.Pow(0.86, Level - 1));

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

    public static ColumnsPieceCell[] BuildShapeCells(ColumnsPieceKind kind, ColumnsGem[] gems, int rotation = 0)
    {
        int r = ((rotation % 4) + 4) % 4;
        return kind switch
        {
            ColumnsPieceKind.Square2x2 =>
            [
                new(0, -1, gems[0]),
                new(1, -1, gems[1]),
                new(1,  0, gems[2]),
                new(0,  0, gems[3])
            ],
            ColumnsPieceKind.LShape3 => r switch
            {
                0 => [new(0, -1, gems[0]), new(0,  0, gems[1]), new(1,  0, gems[2])],
                1 => [new(0, -1, gems[0]), new(1, -1, gems[1]), new(0,  0, gems[2])],
                2 => [new(0, -1, gems[0]), new(1, -1, gems[1]), new(1,  0, gems[2])],
                _ => [new(1, -1, gems[0]), new(1,  0, gems[1]), new(0,  0, gems[2])]
            },
            ColumnsPieceKind.Bar3 when r % 2 == 1 =>
            [
                new(0, 0, gems[0]),
                new(1, 0, gems[1]),
                new(2, 0, gems[2])
            ],
            _ =>
            [
                new(0, -2, gems[0]),
                new(0, -1, gems[1]),
                new(0,  0, gems[2])
            ]
        };
    }

    public static int GetShapeWidth(ColumnsPieceKind kind, int rotation = 0)
    {
        if (kind == ColumnsPieceKind.Bar3)
            return ((rotation % 2) + 2) % 2 == 1 ? 3 : 1;
        return kind is ColumnsPieceKind.Square2x2 or ColumnsPieceKind.LShape3 ? 2 : 1;
    }

    public ColumnsPieceCell[] GetActiveCells()
    {
        var arr = new ColumnsGem[Math.Max(4, ActiveGemCount)];
        Array.Copy(ActiveGems, arr, ActiveGemCount);
        return BuildShapeCells(ActiveKind, arr, ActiveRotation);
    }

    public void ReceiveGarbageRows(int rows)
    {
        if (rows <= 0 || IsGameOver) return;
        PendingGarbageRows = Math.Min(6, PendingGarbageRows + rows);
    }

    public void Tick(double deltaMs)
    {
        if (!IsRunning || IsPaused || IsGameOver) return;
        double dt = Math.Clamp(deltaMs, 0, 100);

        switch (Phase)
        {
            case ColumnsPhase.Falling:
                _gravityMs += dt;
                double interval = GetEffectiveGravityIntervalMs();
                while (_gravityMs >= interval && Phase == ColumnsPhase.Falling)
                {
                    _gravityMs -= interval;
                    if (!TryMove(0, 1, isSoftDrop: _softDropActive))
                    {
                        LockActivePiece();
                        break;
                    }
                }
                break;

            case ColumnsPhase.ResolvingMatch:
                _phaseTimerMs += dt;
                if (_phaseTimerMs >= MatchFlashMs)
                {
                    _phaseTimerMs = 0;
                    ExecuteClearAndCascade();
                }
                break;

            case ColumnsPhase.Cascading:
                _phaseTimerMs += dt;
                if (_phaseTimerMs >= CascadeStepMs)
                {
                    _phaseTimerMs = 0;
                    if (!StepGravityOneRow())
                        ScanMatchesOrFinishTurn();
                }
                break;

            case ColumnsPhase.ApplyingGarbage:
                _phaseTimerMs += dt;
                if (_phaseTimerMs >= GarbageRiseMs)
                {
                    _phaseTimerMs = 0;
                    SpawnNextPiece();
                }
                break;
        }
    }

    public bool TryMove(int dx, int dy, bool isSoftDrop = false)
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != ColumnsPhase.Falling || !HasActivePiece) return false;
        int nx = ActiveX + dx;
        int ny = ActiveBottomY + dy;
        if (!CanPlace(ActiveKind, nx, ny, ActiveRotation)) return false;
        ActiveX = nx;
        ActiveBottomY = ny;
        if (isSoftDrop && dy > 0) Score += 1;
        return true;
    }

    /// <summary>Spatially rotates the active shape around its center gem (Bar3 V<->H, LShape3 4-way, Square2x2 CW/CCW) with wall-kick.</summary>
    public bool TryRotate(int direction = 1)
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != ColumnsPhase.Falling || !HasActivePiece) return false;
        if (ActiveKind == ColumnsPieceKind.MagicBar) return false;
        if (ActiveKind == ColumnsPieceKind.Square2x2)
            return TryCycle(direction);

        int newRot = ((ActiveRotation + direction) % 4 + 4) % 4;
        if (ActiveKind == ColumnsPieceKind.Bar3)
        {
            newRot %= 2;
            // Pivot around the MIDDLE gem so it stays at the exact same grid cell!
            // Vertical (x, y-2),(x, y-1),(x, y) -> Horizontal (x-1, y-1),(x, y-1),(x+1, y-1)
            // Horizontal (x, y),(x+1, y),(x+2, y) -> Vertical (x+1, y-1),(x+1, y),(x+1, y+1)
            int baseNx = newRot == 1 ? ActiveX - 1 : ActiveX + 1;
            int baseNy = newRot == 1 ? ActiveBottomY - 1 : ActiveBottomY + 1;
            (int Kx, int Ky)[] kicks = newRot == 1
                ? [(0, 0), (-1, 0), (1, 0), (-2, 0), (2, 0)]
                : [(0, 0), (0, -1), (0, -2), (-1, 0), (1, 0)];

            foreach (var (kx, ky) in kicks)
            {
                if (CanPlace(ActiveKind, baseNx + kx, baseNy + ky, newRot))
                {
                    ActiveX = baseNx + kx;
                    ActiveBottomY = baseNy + ky;
                    ActiveRotation = newRot;
                    PieceCycled?.Invoke(direction >= 0 ? 1 : -1);
                    return true;
                }
            }
            return false;
        }

        // LShape3: rotate smoothly around its 2x2 bounding center with wall-kick
        int[] lKicks = [0, -1, 1];
        foreach (int kx in lKicks)
        {
            if (CanPlace(ActiveKind, ActiveX + kx, ActiveBottomY, newRot))
            {
                ActiveX += kx;
                ActiveRotation = newRot;
                PieceCycled?.Invoke(direction >= 0 ? 1 : -1);
                return true;
            }
        }
        return false;
    }

    /// <summary>Cycles the gems inside the active bar / square / L-shape.</summary>
    public bool TryCycle(int direction = 1)
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != ColumnsPhase.Falling || !HasActivePiece) return false;
        if (ActiveKind == ColumnsPieceKind.MagicBar) return false;

        int n = ActiveGemCount;
        if (direction >= 0)
        {
            var last = ActiveGems[n - 1];
            for (int i = n - 1; i > 0; i--) ActiveGems[i] = ActiveGems[i - 1];
            ActiveGems[0] = last;
        }
        else
        {
            var first = ActiveGems[0];
            for (int i = 0; i < n - 1; i++) ActiveGems[i] = ActiveGems[i + 1];
            ActiveGems[n - 1] = first;
        }
        PieceCycled?.Invoke(direction >= 0 ? 1 : -1);
        return true;
    }

    public void HardDrop()
    {
        if (!IsRunning || IsPaused || IsGameOver || Phase != ColumnsPhase.Falling || !HasActivePiece) return;
        int dropped = 0;
        while (CanPlace(ActiveKind, ActiveX, ActiveBottomY + 1, ActiveRotation))
        {
            ActiveBottomY++;
            dropped++;
        }
        Score += dropped;
        LockActivePiece();
    }

    private void LockActivePiece()
    {
        bool isMagic = ActiveKind == ColumnsPieceKind.MagicBar;
        var cells = GetActiveCells();

        // Settle each column independently (so L-shape or 2x2 over uneven columns drops cleanly!)
        int maxVisY = 0;
        foreach (var c in cells.OrderByDescending(c => c.Dy))
        {
            int gx = ActiveX + c.Dx;
            int gy = ActiveBottomY + c.Dy;
            while (gy + 1 < TotalHeight && _grid[(gy + 1) * Width + gx] == 0)
                gy++;
            if (gy >= 0 && gy < TotalHeight && gx >= 0 && gx < Width)
            {
                _grid[gy * Width + gx] = (byte)c.Gem;
                maxVisY = Math.Max(maxVisY, gy - BufferRows);
            }
        }

        if (isMagic)
        {
            int landedBot = -1;
            for (int y = 0; y < TotalHeight; y++)
                if (_grid[y * Width + ActiveX] == (byte)ColumnsGem.Magic) landedBot = y;
            byte targetColor = 0;
            if (landedBot >= 0 && landedBot + 1 < TotalHeight)
            {
                byte b = _grid[(landedBot + 1) * Width + ActiveX];
                if (b >= 1 && b <= ColorCount) targetColor = b;
            }
            if (targetColor == 0) targetColor = (byte)(1 + NextRng(ColorCount));
            _pendingMagicTrigger = true;
            _pendingMagicOrigin = (ActiveX, Math.Max(0, (landedBot >= 0 ? landedBot : ActiveBottomY) - BufferRows));
            _pendingMagicTargetColor = targetColor;
        }

        HasActivePiece = false;
        CurrentChain = 0;
        PieceLocked?.Invoke(ActiveX, maxVisY);
        ScanMatchesOrFinishTurn();
    }

    private void ScanMatchesOrFinishTurn()
    {
        if (_pendingMagicTrigger)
        {
            Array.Clear(_flashing);
            var vis = new List<(int X, int Y, byte ColorId)>();
            for (int y = BufferRows; y < TotalHeight; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    byte c = _grid[y * Width + x];
                    if (c == _pendingMagicTargetColor || c == (byte)ColumnsGem.Magic)
                    {
                        _flashing[y * Width + x] = true;
                        vis.Add((x, y - BufferRows, c));
                    }
                }
            }
            CurrentChain++;
            Phase = ColumnsPhase.ResolvingMatch;
            _phaseTimerMs = 0;
            MatchAnticipation?.Invoke(new ColumnsClearEvent(CurrentChain, vis.Count, 0, 0, true, _pendingMagicOrigin, [], vis.ToArray()));
            return;
        }

        var (matched, lines, stones) = FindMatches(_grid, Width, Height, BufferRows);
        if (matched.Count > 0)
        {
            Array.Clear(_flashing);
            var vis = new List<(int X, int Y, byte ColorId)>(matched.Count + stones.Count);
            foreach (var (gx, gy) in matched)
            {
                _flashing[gy * Width + gx] = true;
                if (gy >= BufferRows) vis.Add((gx, gy - BufferRows, _grid[gy * Width + gx]));
            }
            foreach (var (sx, sy) in stones)
            {
                _flashing[sy * Width + sx] = true;
                if (sy >= BufferRows) vis.Add((sx, sy - BufferRows, (byte)ColumnsGem.Stone));
            }
            CurrentChain++;
            Phase = ColumnsPhase.ResolvingMatch;
            _phaseTimerMs = 0;
            MatchAnticipation?.Invoke(new ColumnsClearEvent(CurrentChain, matched.Count, stones.Count, 0, false, (0, 0), lines.ToArray(), vis.ToArray()));
            return;
        }

        if (PendingGarbageRows > 0)
        {
            int rise = PendingGarbageRows;
            PendingGarbageRows = 0;
            if (!PushStoneRowsFromBottom(rise))
            {
                IsGameOver = true;
                IsRunning = false;
                GameOverTriggered?.Invoke();
                return;
            }
            GarbageRowsRisen?.Invoke(rise);
            Phase = ColumnsPhase.ApplyingGarbage;
            _phaseTimerMs = 0;
            return;
        }

        SpawnNextPiece();
    }

    private void ExecuteClearAndCascade()
    {
        bool wasMagic = _pendingMagicTrigger;
        var magicOrigin = _pendingMagicOrigin;
        var visCells = new List<(int X, int Y, byte ColorId)>();
        ColumnsMatchLine[] matchLines = [];
        int clearedCount = 0;
        int stonesBroken = 0;
        byte accent = (byte)ColumnsGem.Sapphire;

        if (wasMagic)
        {
            _pendingMagicTrigger = false;
            accent = _pendingMagicTargetColor;
            for (int y = BufferRows; y < TotalHeight; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    byte c = _grid[y * Width + x];
                    if (c == _pendingMagicTargetColor || c == (byte)ColumnsGem.Magic)
                    {
                        visCells.Add((x, y - BufferRows, c));
                        _grid[y * Width + x] = 0;
                        clearedCount++;
                    }
                }
            }
        }
        else
        {
            var (matched, lines, stones) = FindMatches(_grid, Width, Height, BufferRows);
            matchLines = lines.ToArray();
            foreach (var (gx, gy) in matched)
            {
                byte c = _grid[gy * Width + gx];
                if (c >= 1 && c <= 6) accent = c;
                if (gy >= BufferRows) visCells.Add((gx, gy - BufferRows, c));
                _grid[gy * Width + gx] = 0;
                clearedCount++;
            }
            foreach (var (sx, sy) in stones)
            {
                if (sy >= BufferRows) visCells.Add((sx, sy - BufferRows, (byte)ColumnsGem.Stone));
                _grid[sy * Width + sx] = 0;
                stonesBroken++;
            }
        }

        Array.Clear(_flashing);

        int mult = CurrentChain * CurrentChain;
        Score += clearedCount * 30 * mult + stonesBroken * 45 + (wasMagic ? 300 : 0);
        GemsCleared += clearedCount;
        if (CurrentChain > MaxChain) MaxChain = CurrentChain;
        Level = Math.Clamp(StartLevel + GemsCleared / 30, StartLevel, 12);

        int atkRows = 0;
        if (wasMagic && clearedCount >= 4) atkRows = 1;
        else if (CurrentChain >= 2) atkRows = Math.Min(3, CurrentChain - 1);
        else if (clearedCount >= 5) atkRows = 1;

        if (atkRows > 0)
            AttackGenerated?.Invoke(atkRows, accent);

        MatchCleared?.Invoke(new ColumnsClearEvent(CurrentChain, clearedCount, stonesBroken, atkRows, wasMagic, magicOrigin, matchLines, visCells.ToArray()));
        Phase = ColumnsPhase.Cascading;
        _phaseTimerMs = 0;
    }

    private bool PushStoneRowsFromBottom(int rows)
    {
        for (int r = 0; r < rows; r++)
        {
            for (int x = 0; x < Width; x++)
                if (_grid[BufferRows * Width + x] != 0) return false;
            Array.Copy(_grid, Width, _grid, 0, Width * (TotalHeight - 1));
            int bottomY = TotalHeight - 1;
            int bottomStart = bottomY * Width;
            for (int x = 0; x < Width; x++)
                _grid[bottomStart + x] = GarbageMode == GameGarbageMode.Classic
                    ? (byte)ColumnsGem.Stone
                    : PickSafeGarbageGemColor(x, bottomY);
        }
        return true;
    }

    private byte PickSafeGarbageGemColor(int x, int y)
    {
        int start = NextRng(ColorCount);
        for (int i = 0; i < ColorCount; i++)
        {
            byte c = (byte)(1 + (start + i) % ColorCount);
            if (!CreatesBottomRowMatch(x, y, c))
                return c;
        }
        return (byte)(1 + start);
    }

    private bool CreatesBottomRowMatch(int x, int y, byte c)
    {
        bool Same(int gx, int gy) =>
            gx >= 0 && gx < Width && gy >= BufferRows && gy < TotalHeight && _grid[gy * Width + gx] == c;

        // Horizontal left, Vertical up, Diagonal up-left, Diagonal up-right
        if (Same(x - 1, y) && Same(x - 2, y)) return true;
        if (Same(x, y - 1) && Same(x, y - 2)) return true;
        if (Same(x - 1, y - 1) && Same(x - 2, y - 2)) return true;
        if (Same(x + 1, y - 1) && Same(x + 2, y - 2)) return true;
        return false;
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

    private void SpawnNextPiece()
    {
        EnsureNextQueue();
        var next = _nextQueue.Dequeue();
        EnsureNextQueue();

        int spawnX = Math.Clamp((Width - GetShapeWidth(next.Kind)) / 2, 0, Width - 1);
        if (!CanPlace(next.Kind, spawnX, BufferRows))
        {
            IsGameOver = true;
            IsRunning = false;
            GameOverTriggered?.Invoke();
            return;
        }

        ActiveKind = next.Kind;
        ActiveRotation = 0;
        ActiveGemCount = next.Gems.Length;
        for (int i = 0; i < 4; i++)
            ActiveGems[i] = i < next.Gems.Length ? next.Gems[i] : ColumnsGem.Empty;
        ActiveX = spawnX;
        ActiveBottomY = BufferRows;
        HasActivePiece = true;
        _gravityMs = 0;
        Phase = ColumnsPhase.Falling;
    }

    private void EnsureNextQueue()
    {
        while (_nextQueue.Count < 4)
        {
            _piecesSinceMagic++;
            if (EnableMagicGem && _piecesSinceMagic >= 16 && NextRng(100) < 30)
            {
                _piecesSinceMagic = 0;
                _nextQueue.Enqueue(new ColumnsNextPiece(ColumnsPieceKind.MagicBar, [ColumnsGem.Magic, ColumnsGem.Magic, ColumnsGem.Magic]));
                continue;
            }

            var kind = PieceShapeMode switch
            {
                ColumnsPieceShapeMode.Square2x2 => ColumnsPieceKind.Square2x2,
                ColumnsPieceShapeMode.Mixed => NextRng(3) switch
                {
                    0 => ColumnsPieceKind.Bar3,
                    1 => ColumnsPieceKind.Square2x2,
                    _ => ColumnsPieceKind.LShape3
                },
                _ => ColumnsPieceKind.Bar3
            };

            int cnt = kind == ColumnsPieceKind.Square2x2 ? 4 : 3;
            var gems = new ColumnsGem[cnt];
            for (int i = 0; i < cnt; i++)
                gems[i] = (ColumnsGem)(1 + NextRng(ColorCount));
            _nextQueue.Enqueue(new ColumnsNextPiece(kind, gems));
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

    public bool CanPlace(ColumnsPieceKind kind, int x, int bottomY, int rotation = 0)
    {
        int sw = GetShapeWidth(kind, rotation);
        if (x < 0 || x + sw > Width || bottomY >= TotalHeight) return false;
        var shape = BuildShapeCells(kind, [ColumnsGem.Ruby, ColumnsGem.Ruby, ColumnsGem.Ruby, ColumnsGem.Ruby], rotation);
        foreach (var c in shape)
        {
            int gx = x + c.Dx;
            int gy = bottomY + c.Dy;
            if (gx < 0 || gx >= Width || gy >= TotalHeight) return false;
            if (gy >= 0 && _grid[gy * Width + gx] != 0) return false;
        }
        return true;
    }

    public int ComputeGhostBottomY()
    {
        int gy = ActiveBottomY;
        while (CanPlace(ActiveKind, ActiveX, gy + 1, ActiveRotation)) gy++;
        return gy;
    }

    public ColumnsPieceCell[] ComputeLandingCells(ColumnsPieceKind kind, int x, ColumnsGem[] gems, int rotation = 0)
    {
        var shape = BuildShapeCells(kind, gems, rotation);
        var result = new ColumnsPieceCell[shape.Length];
        var colTop = new Dictionary<int, int>();
        for (int dx = 0; dx < GetShapeWidth(kind, rotation); dx++)
        {
            int gx = x + dx;
            int y = TotalHeight - 1;
            while (y >= 0 && _grid[y * Width + gx] != 0) y--;
            colTop[dx] = y;
        }

        foreach (var grp in shape.GroupBy(c => c.Dx))
        {
            int topY = colTop[grp.Key];
            foreach (var c in grp.OrderByDescending(c => c.Dy))
            {
                int idx = Array.IndexOf(shape, c);
                result[idx] = new ColumnsPieceCell(c.Dx, topY - BufferRows, c.Gem);
                topY--;
            }
        }
        return result;
    }

    public ColumnsSnapshot CreateSnapshot()
    {
        var vis = new byte[Width * Height];
        var flash = new bool[Width * Height];
        bool isCascading = Phase == ColumnsPhase.Cascading;
        bool[]? fallVis = isCascading ? new bool[Width * Height] : null;
        for (int y = 0; y < Height; y++)
        {
            Array.Copy(_grid, (y + BufferRows) * Width, vis, y * Width, Width);
            Array.Copy(_flashing, (y + BufferRows) * Width, flash, y * Width, Width);
            if (fallVis is not null)
                Array.Copy(_falling, (y + BufferRows) * Width, fallVis, y * Width, Width);
        }

        double gravityMs = GetEffectiveGravityIntervalMs();
        ColumnsPieceState? active = null;
        bool grounded = true;
        if (Phase == ColumnsPhase.Falling && HasActivePiece && !IsGameOver)
        {
            int gby = ComputeGhostBottomY();
            grounded = gby <= ActiveBottomY;
            double fallProgress = (grounded || IsPaused)
                ? 0.0
                : Math.Clamp(_gravityMs / Math.Max(1.0, gravityMs), 0.0, 1.0);
            active = new ColumnsPieceState(
                ActiveKind, GetActiveCells(),
                ActiveX, ActiveBottomY - BufferRows, gby - BufferRows,
                fallProgress);
        }

        double cascadeProg = isCascading ? Math.Clamp(_phaseTimerMs / Math.Max(1.0, CascadeStepMs), 0.0, 1.0) : 0.0;
        bool animateTs = ((active is not null && !grounded) || isCascading) && !IsPaused && !IsGameOver;
        long ts = animateTs ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        return new ColumnsSnapshot(
            Width, Height, vis, active, GetNextQueue(), Phase,
            Phase == ColumnsPhase.ResolvingMatch ? flash : null,
            Score, GemsCleared, MaxChain, CurrentChain, Level, PendingGarbageRows, IsGameOver, IsPaused,
            gravityMs, ts, fallVis, cascadeProg, CascadeStepMs);
    }

    /// <summary>Computes continuous sub-row cascade progress in [0, 1] for smooth Columns chain drops.</summary>
    public static double ComputeCascadeProgress(ColumnsSnapshot snap, long nowTimestamp)
    {
        if (snap.FallingVisibleMask is null || snap.Phase != ColumnsPhase.Cascading || snap.IsPaused || snap.IsGameOver)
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
    /// Computes continuous sub-row vertical offset in [0, 1] for smooth Columns falling
    /// without altering deterministic grid collision or match resolution.
    /// </summary>
    public static double ComputeActiveFallOffset(ColumnsSnapshot snap, long nowTimestamp)
    {
        var act = snap.Active;
        if (act is null || snap.Phase != ColumnsPhase.Falling || snap.IsPaused || snap.IsGameOver)
            return 0.0;
        int maxFall = act.GhostBottomY - act.BottomY;
        if (maxFall <= 0) return 0.0;
        double t = Math.Clamp(act.FallProgress, 0.0, 1.0);
        if (snap.SnapshotTimestamp > 0)
        {
            double elapsedMs = Math.Max(0.0, (nowTimestamp - snap.SnapshotTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            t = Math.Clamp(t + elapsedMs / Math.Max(1.0, snap.GravityIntervalMs), 0.0, 1.0);
        }
        return Math.Min(t, maxFall);
    }

    public static (HashSet<(int X, int Y)> Matched, List<ColumnsMatchLine> Lines, HashSet<(int X, int Y)> Stones)
        FindMatches(byte[] grid, int width, int height, int bufferRows)
    {
        int totalH = height + bufferRows;
        var matched = new HashSet<(int X, int Y)>();
        var lines = new List<ColumnsMatchLine>(8);

        for (int y = bufferRows; y < totalH; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte c = grid[y * width + x];
                if (c == 0 || c == (byte)ColumnsGem.Stone || c == (byte)ColumnsGem.Magic) continue;

                foreach (var (dx, dy) in MatchAxes)
                {
                    int px = x - dx, py = y - dy;
                    if (px >= 0 && px < width && py >= bufferRows && py < totalH && grid[py * width + px] == c)
                        continue;

                    int len = 0;
                    int cx = x, cy = y;
                    while (cx >= 0 && cx < width && cy >= bufferRows && cy < totalH && grid[cy * width + cx] == c)
                    {
                        len++;
                        cx += dx;
                        cy += dy;
                    }

                    if (len >= 3)
                    {
                        for (int i = 0; i < len; i++)
                            matched.Add((x + dx * i, y + dy * i));
                        lines.Add(new ColumnsMatchLine(
                            x, y - bufferRows,
                            x + dx * (len - 1), y + dy * (len - 1) - bufferRows,
                            c));
                    }
                }
            }
        }

        var stones = new HashSet<(int X, int Y)>();
        foreach (var (mx, my) in matched)
        {
            foreach (var (dx, dy) in Ortho)
            {
                int nx = mx + dx, ny = my + dy;
                if (nx >= 0 && nx < width && ny >= bufferRows && ny < totalH && grid[ny * width + nx] == (byte)ColumnsGem.Stone)
                    stones.Add((nx, ny));
            }
        }

        return (matched, lines, stones);
    }

    public static void SimulateApplyShapeAndCascade(byte[] grid, int width, int height, int bufferRows,
        ColumnsPieceKind kind, int x, ColumnsGem[] gems,
        out int maxChain, out int totalCleared, out int stonesBroken, int rotation = 0)
        => SimulateApplyShapeAndCascadeEx(grid, width, height, bufferRows, kind, x, gems,
            out maxChain, out totalCleared, out stonesBroken, out _, rotation);

    public static void SimulateApplyShapeAndCascadeEx(byte[] grid, int width, int height, int bufferRows,
        ColumnsPieceKind kind, int x, ColumnsGem[] gems,
        out int maxChain, out int totalCleared, out int stonesBroken, out int totalMatchLines, int rotation = 0)
    {
        int totalH = height + bufferRows;
        maxChain = 0;
        totalCleared = 0;
        stonesBroken = 0;
        totalMatchLines = 0;

        var cells = BuildShapeCells(kind, gems, rotation);
        foreach (var c in cells.OrderByDescending(c => c.Dy))
        {
            int gx = x + c.Dx;
            if (gx < 0 || gx >= width) continue;
            for (int y = totalH - 1; y >= 0; y--)
            {
                if (grid[y * width + gx] == 0) { grid[y * width + gx] = (byte)c.Gem; break; }
            }
        }

        if (kind == ColumnsPieceKind.MagicBar)
        {
            int landedBotY = -1;
            for (int y = 0; y < totalH; y++)
                if (grid[y * width + x] == (byte)ColumnsGem.Magic) landedBotY = y;
            byte target = (landedBotY >= 0 && landedBotY + 1 < totalH) ? grid[(landedBotY + 1) * width + x] : (byte)0;
            if (target >= 1 && target <= 6)
            {
                for (int y = bufferRows; y < totalH; y++)
                    for (int gx = 0; gx < width; gx++)
                        if (grid[y * width + gx] == target || grid[y * width + gx] == (byte)ColumnsGem.Magic)
                        { grid[y * width + gx] = 0; totalCleared++; }
                maxChain = 1;
                totalMatchLines = Math.Max(1, totalCleared / 3);
                Collapse(grid, width, totalH);
            }
        }

        for (int iter = 0; iter < 16; iter++)
        {
            var (matched, lines, stones) = FindMatches(grid, width, height, bufferRows);
            if (matched.Count == 0) break;
            maxChain++;
            totalCleared += matched.Count;
            stonesBroken += stones.Count;
            totalMatchLines += lines.Count;
            foreach (var (mx, my) in matched) grid[my * width + mx] = 0;
            foreach (var (sx, sy) in stones) grid[sy * width + sx] = 0;
            Collapse(grid, width, totalH);
        }
    }

    public static void SimulateApplyAndCascade(byte[] grid, int width, int height, int bufferRows,
        int x, ColumnsGem top, ColumnsGem mid, ColumnsGem bot,
        out int maxChain, out int totalCleared, out int stonesBroken)
        => SimulateApplyShapeAndCascade(grid, width, height, bufferRows, ColumnsPieceKind.Bar3, x, [top, mid, bot],
            out maxChain, out totalCleared, out stonesBroken);

    private static void Collapse(byte[] grid, int width, int totalH)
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
