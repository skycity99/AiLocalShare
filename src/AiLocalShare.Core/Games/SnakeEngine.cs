namespace AiLocalShare.Core.Games;

public enum SnakeDir : byte
{
    Up = 0,
    Right = 1,
    Down = 2,
    Left = 3
}

public enum SnakeMovementMode : byte
{
    Grid4Way = 0,     // Classic 4-direction grid movement (default)
    FreeAngle360 = 1  // Smooth 360-degree continuous Slither-style steering (no self-collision)
}

public enum SnakeTreasureKind : byte
{
    EnergyOrb = 0,      // Standard glowing orb (+100, len+1, keeps combo)
    GoldenStar = 1,     // Timed high-value star (+500, len+2, attack burst)
    PrismGem = 2,       // Rare rainbow crystal (+1200, len+3, full-arena flash)
    Magnet = 3,         // 6s pull radius sucking nearby orbs into snake!
    TailScissors = 4,   // Cuts last 25% of tail (min 5), converts to points!
    Overdrive = 5,      // 5s speed boost + 2x score + rainbow trail!
    PhaseShield = 6,    // 5s ghost shield (phase through self/obstacles once)
    FrostClock = 7,     // 6s slows rivals (or self in solo for precision)
    BumperRam = 8,      // 8s Kinetic Ram: smash rival snakes away with physics knockback scaled by length!
    ShockBomb = 9,      // Blasts all rivals within radius 14 away & knocks off tail segments!
    TreasureRain = 10,  // Rains 14 glowing S/M/L energy orbs + 2 special treasures!
    PlasmaBeam = 11,    // Fires full-arena piercing laser slicing rival tails shorter!
    ExtraLife = 12      // Rare! Restores +1 life (up to MaxLives) or +1500 bonus!
}

public readonly record struct GridPt(int X, int Y);

public sealed record SnakeBoardPreset(string Id, int Width, int Height, string LabelKey);

public sealed record SnakeConfig(
    int Width = 80,
    int Height = 45,
    int AiSnakeCount = 3,
    bool WrapWalls = false,
    bool EnablePortals = true,
    int StartLevel = 1,
    int Seed = 0,
    bool IncludeSecondHuman = false,
    double SpeedMultiplier = 1.20,
    int HumanLives = 3,
    int HumanCount = 0,
    string[]? PlayerNames = null,
    double TreasureRateMultiplier = 0.60,
    double SpecialTreasureRateMultiplier = 1.60,
    SnakeMovementMode MovementMode = SnakeMovementMode.Grid4Way)
{
    public int NormalizedWidth => Math.Clamp(Width, 24, 120);
    public int NormalizedHeight => Math.Clamp(Height, 16, 70);
    public double NormalizedSpeed => Math.Clamp(SpeedMultiplier, 0.40, 4.00);
    public int NormalizedHumanLives => Math.Clamp(HumanLives, 1, 9);
    public double NormalizedTreasureRate => Math.Clamp(TreasureRateMultiplier, 0.20, 2.00);
    public double NormalizedSpecialTreasureRate => Math.Clamp(SpecialTreasureRateMultiplier, 0.20, 5.00);
    public int NormalizedHumanCount => HumanCount >= 2 ? Math.Clamp(HumanCount, 2, 4) : (IncludeSecondHuman ? 2 : 1);

    public static readonly SnakeBoardPreset[] Presets =
    [
        new("80x45", 80, 45, "Games.SnakePreset80x45"),
        new("100x50", 100, 50, "Games.SnakePreset100x50"),
        new("64x36", 64, 36, "Games.SnakePreset64x36"),
        new("60x60", 60, 60, "Games.SnakePreset60x60"),
        new("48x28", 48, 28, "Games.SnakePreset48x28")
    ];
}

public sealed record SnakeTreasure(int Id, int X, int Y, SnakeTreasureKind Kind, double RemainingSec, double MaxSec, float Scale = 1.0f);
public sealed record SnakePortalPair(
    GridPt A,
    GridPt B,
    int ColorTheme,
    int UsesLeft = 3,
    int MaxUses = 3,
    double RemainingSec = 22.0,
    double MaxSec = 22.0,
    GridPt? NextA = null,
    GridPt? NextB = null);

public sealed record SnakePortalMovedEvent(GridPt OldA, GridPt OldB, GridPt NewA, GridPt NewB, int ColorTheme);
public sealed record SnakeShockBombEvent(int SnakeId, int X, int Y, double RadiusCells, int HitCount, GridPt[] KnockedCells);
public sealed record SnakePlasmaBeamEvent(int SnakeId, int FromX, int FromY, int ToX, int ToY, int ColorTheme, GridPt[] SlicedCells);
public sealed record SnakeTreasureRainEvent(int SnakeId, GridPt[] SpawnedCells);

public sealed record SnakeActorSnapshot(
    int Id,
    string Name,
    int ColorTheme, // 0=Cyan, 1=Magenta, 2=Lime, 3=RoyalBlue, 4=AmberRainbow, 5=Violet
    bool IsHuman,
    bool IsAlive,
    SnakeDir Direction,
    GridPt[] Body,
    int Score,
    int Kills,
    int Combo,
    double MagnetSec,
    double OverdriveSec,
    double ShieldSec,
    double FrostSec,
    double RamSec = 0,
    double StunSec = 0,
    double VisualOffsetX = 0,
    double VisualOffsetY = 0,
    double WhipPhase = 0,
    int Lives = 1,
    int MaxLives = 1,
    double InvincibleSec = 0,
    double RespawnFreezeSec = 0,
    double MoveProgress = 0,
    GridPt[]? PrevBody = null,
    double StepMs = 98.0,
    double HeadingRad = 0,
    bool IsFreeAngle = false,
    float[]? BodyFloatXY = null,
    float[]? PrevBodyFloatXY = null,
    double FloatInterpWindowMs = 0);

public sealed record SnakeRamImpactEvent(int AttackerId, int VictimId, int X, int Y, double Power, double DirX, double DirY, int ScoreBonus, int SegmentsKnockedOff = 0, GridPt[]? KnockedCells = null);

public sealed record SnakeEatEvent(int SnakeId, int X, int Y, SnakeTreasureKind Kind, int ScoreGained, int ColorTheme);
public sealed record SnakeLifeLostEvent(int SnakeId, int RemainingLives, int MaxLives, GridPt[] ShatteredBody, int ColorTheme, string Reason);
public sealed record SnakeKillEvent(int SnakeId, GridPt[] ShatteredBody, int ColorTheme, string Reason);
public sealed record SnakePortalEvent(int SnakeId, GridPt From, GridPt To, int ColorTheme);
public sealed record SnakeCutEvent(int SnakeId, GridPt[] CutCells, int ColorTheme);

public sealed record SnakeSnapshot(
    int Width,
    int Height,
    SnakeActorSnapshot[] Snakes,
    SnakeTreasure[] Treasures,
    SnakePortalPair[] Portals,
    GridPt[] Obstacles,
    bool WrapWalls,
    bool IsGameOver,
    int WinnerSnakeId,
    double ElapsedSec,
    int PlayerScore,
    int PlayerLength,
    int AliveCount,
    long SnapshotTimestamp = 0);

/// <summary>
/// High-performance multi-snake mega-arena engine designed for large widescreen PC displays
/// (48x28 / 64x36 / 80x45 / 100x50 / 60x60). Supports up to 5 simultaneous neon snakes,
/// 9 distinct glowing treasures (including Magnet pull, Tail Scissors, Phase Shield, Prism Gem, Kinetic Ram),
/// warp portals, input queuing, combo multipliers, and domino KO drops.
/// Uses flat integer occupancy grid for O(1) collision & zero-GC ticks.
/// </summary>
public sealed class SnakeEngine
{
    public const int MaxTotalSnakes = 5;

    private sealed class SnakeActor
    {
        public int Id;
        public string Name = "";
        public int ColorTheme;
        public bool IsHuman;
        public bool IsAi;
        public bool IsAlive = true;
        public SnakeDir Dir;
        public readonly Queue<SnakeDir> InputQueue = new(3);
        public readonly List<GridPt> Body = new(64);
        public readonly List<GridPt> PrevBody = new(64);
        public int GrowPending;
        public int Score;
        public int Kills;
        public int Combo;
        public int Lives = 1;
        public int MaxLives = 1;
        public double ComboTimerSec;
        public double MoveAccumMs;
        public double MoveProgress;
        public double MagnetSec;
        public double OverdriveSec;
        public double ShieldSec;
        public double FrostSec;
        public double RamSec;
        public double StunSec;
        public double InvincibleSec;
        public double RespawnFreezeSec;
        public double VisualOffsetX;
        public double VisualOffsetY;
        public double KnockVx;
        public double KnockVy;
        public double WhipPhase;
        public double PortalCooldownSec;
        public double HeadX;
        public double HeadY;
        public double HeadingRad;
        public double TargetHeadingRad;
        public int RudderSteer; // -1 CCW, 0 none, +1 CW
        public bool HasTargetHeading;
        public int TargetLength = 6;

        // O(1) power-of-two ring buffer replacing O(N) List.Insert(0)
        private const int PathCap = 2048;
        private const int PathMask = PathCap - 1;
        private readonly (double X, double Y)[] _pathBuf = new (double X, double Y)[PathCap];
        private int _pathHead;
        public int PathCount;
        public float[]? CachedBodyFloatXY;
        public float[]? PrevBodyFloatXY;
        public double LastFreeTickMs = 16.67;

        // 360° AI anti-orbit & target commitment state
        public double AiCumulativeTurnRad;
        public double AiBreakoutSec;
        public int AiTargetTreasureId;
        public double AiTargetStaleSec;
        public int AiSkipTreasureId;
        public double AiSkipTreasureSec;

        public void ClearPath() { _pathHead = 0; PathCount = 0; }
        public void PushFrontPath(double x, double y)
        {
            _pathHead = (_pathHead - 1) & PathMask;
            _pathBuf[_pathHead] = (x, y);
            if (PathCount < PathCap) PathCount++;
        }
        public void PushBackPath(double x, double y)
        {
            if (PathCount >= PathCap) return;
            _pathBuf[(_pathHead + PathCount) & PathMask] = (x, y);
            PathCount++;
        }
        public (double X, double Y) GetPath(int index) => _pathBuf[(_pathHead + index) & PathMask];
        public void TrimPath(int maxCount) { if (PathCount > maxCount) PathCount = Math.Max(0, maxCount); }
        public void ShiftPath(double dx, double dy)
        {
            for (int i = 0; i < PathCount; i++)
            {
                int slot = (_pathHead + i) & PathMask;
                var p = _pathBuf[slot];
                _pathBuf[slot] = (p.X + dx, p.Y + dy);
            }
        }
    }

    private readonly List<SnakeActor> _snakes = new(MaxTotalSnakes);
    private readonly List<SnakeTreasure> _treasures = new(32);
    private readonly List<SnakePortalPair> _portals = new(4);
    private readonly List<GridPt> _obstacles = new(64);
    private readonly List<(double X, double Y, double HardR, double SoftR)> _aiHazardCache = new(128);
    private static readonly double[] Ai360RayOffsets =
        [0.0, 0.24, -0.24, 0.50, -0.50, 0.82, -0.82, 1.18, -1.18, 1.62, -1.62, 2.15, -2.15, 2.68, -2.68, Math.PI, -Math.PI];
    private int[] _occupancy; // 0=empty, -1=obstacle, >0 = snakeId
    private int _rngState;
    private int _nextTreasureId = 1;
    private double _elapsedSec;
    private double _specialSpawnTimer;
    private int _startLevel;

    public int Width { get; }
    public int Height { get; }
    public bool WrapWalls { get; }
    public bool EnablePortals { get; }
    public SnakeMovementMode MovementMode { get; private set; } = SnakeMovementMode.Grid4Way;
    public int Seed { get; }
    public bool IsPaused { get; set; }
    public bool IsGameOver { get; private set; }
    public bool IsRunning { get; private set; }
    public int WinnerSnakeId { get; private set; } = -1;
    private double _treasureRateMultiplier = 0.60;
    public double TreasureRateMultiplier
    {
        get => _treasureRateMultiplier;
        set => _treasureRateMultiplier = Math.Clamp(value, 0.20, 2.00);
    }
    private double _specialTreasureRateMultiplier = 1.60;
    public double SpecialTreasureRateMultiplier
    {
        get => _specialTreasureRateMultiplier;
        set => _specialTreasureRateMultiplier = Math.Clamp(value, 0.20, 5.00);
    }
    public int TargetOrbCount => Math.Max(6, (int)Math.Round(Math.Clamp((Width * Height) / 110, 14, 48) * _treasureRateMultiplier));
    // Decoupled from TreasureRateMultiplier so players can keep ordinary orbs uncluttered while cranking special combat items up!
    public int MaxSpecialTreasures => Math.Clamp((int)Math.Round((Width >= 72 ? 12 : 10) * _specialTreasureRateMultiplier), 2, 36);
    private double _speedMultiplier = 1.20;
    public double SpeedMultiplier
    {
        get => _speedMultiplier;
        set => _speedMultiplier = Math.Clamp(value, 0.40, 4.00);
    }
    private int _humanLives = 3;

    public SnakeAiPlayer? AiBrain { get; private set; }
    public TetrisAiDifficulty AiDifficulty { get; set; } = TetrisAiDifficulty.Medium;

    public event Action<SnakeEatEvent>? TreasureEaten;
    public event Action<SnakeTreasure>? TreasureExpired;
    public event Action<SnakeLifeLostEvent>? SnakeLifeLost;
    public event Action<SnakeKillEvent>? SnakeDied;
    public event Action<SnakePortalEvent>? SnakeWarped;
    public event Action<SnakePortalMovedEvent>? SnakePortalMoved;
    public event Action<SnakeShockBombEvent>? ShockBombTriggered;
    public event Action<SnakePlasmaBeamEvent>? PlasmaBeamFired;
    public event Action<SnakeTreasureRainEvent>? TreasureRainTriggered;
    public event Action<SnakeCutEvent>? TailCut;
    public event Action<SnakeRamImpactEvent>? SnakeRammed;
    public event Action? GameEnded;

    public SnakeEngine(SnakeConfig? config = null, TetrisAiDifficulty aiDiff = TetrisAiDifficulty.Medium)
    {
        var cfg = config ?? new SnakeConfig();
        Width = cfg.NormalizedWidth;
        Height = cfg.NormalizedHeight;
        WrapWalls = cfg.WrapWalls;
        EnablePortals = cfg.EnablePortals;
        _startLevel = Math.Clamp(cfg.StartLevel, 1, 10);
        _speedMultiplier = cfg.NormalizedSpeed;
        _humanLives = cfg.NormalizedHumanLives;
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        AiDifficulty = aiDiff;
        _occupancy = new int[Width * Height];
        Reset(cfg);
    }

    public void Reset(SnakeConfig? config = null)
    {
        var cfg = config ?? new SnakeConfig(Width, Height, Math.Max(0, _snakes.Count - 1), WrapWalls, EnablePortals, _startLevel, Seed);
        _rngState = cfg.Seed == 0 ? 0x51A2B3C4 : cfg.Seed;
        MovementMode = cfg.MovementMode;
        _treasureRateMultiplier = cfg.NormalizedTreasureRate;
        _specialTreasureRateMultiplier = cfg.NormalizedSpecialTreasureRate;
        _snakes.Clear();
        _treasures.Clear();
        _portals.Clear();
        _obstacles.Clear();
        Array.Clear(_occupancy);
        _elapsedSec = 0;
        _specialSpawnTimer = 2.0;
        IsPaused = false;
        IsGameOver = false;
        IsRunning = true;
        WinnerSnakeId = -1;

        int humanCount = cfg.NormalizedHumanCount;
        if (humanCount >= 2)
        {
            int rowTop = humanCount == 2 ? Height / 2 : Height / 3;
            (int Sx, int Sy, SnakeDir Dir, int Theme)[] humanSpawns =
            [
                (Width / 5, rowTop, SnakeDir.Right, 0),                        // P1 Cyan
                (Width - Width / 5, rowTop, SnakeDir.Left, 1),                 // P2 Pink
                (Width / 5, Height - Height / 3, SnakeDir.Right, 2),           // P3 Lime
                (Width - Width / 5, Height - Height / 3, SnakeDir.Left, 4)     // P4 Amber
            ];
            for (int h = 0; h < humanCount; h++)
            {
                var sp = humanSpawns[h];
                string pName = cfg.PlayerNames is not null && h < cfg.PlayerNames.Length && !string.IsNullOrWhiteSpace(cfg.PlayerNames[h])
                    ? cfg.PlayerNames[h]
                    : (h == 0 ? "YOU" : $"P{h + 1}");
                SpawnSnake(id: h + 1, name: pName, colorTheme: sp.Theme, isHuman: true, isAi: false, sp.Sx, sp.Sy, sp.Dir);
            }

            (string Name, int Theme, int Sx, int Sy, SnakeDir Dir)[] extraAiSlots =
            [
                ("AI-1", 2, Width / 2, Height / 5, SnakeDir.Down),
                ("AI-2", 4, Width / 2, Height - Height / 5, SnakeDir.Up),
                ("AI-3", 3, Width - Width / 5, Height / 2, SnakeDir.Left)
            ];
            int maxAi = Math.Max(0, MaxTotalSnakes - humanCount);
            int aiCount = Math.Clamp(cfg.AiSnakeCount, 0, maxAi);
            int nextId = humanCount + 1;
            for (int i = 0; i < aiCount && nextId <= MaxTotalSnakes; i++)
            {
                var slot = extraAiSlots[i % extraAiSlots.Length];
                SpawnSnake(nextId++, slot.Name, slot.Theme, isHuman: false, isAi: true, slot.Sx, slot.Sy, slot.Dir);
            }
        }
        else
        {
            // Spawn Player 1 (Cyan Neon)
            SpawnSnake(id: 1, name: "YOU", colorTheme: 0, isHuman: true, isAi: false,
                startX: Width / 5, startY: Height / 2, dir: SnakeDir.Right);

            int aiCount = Math.Clamp(cfg.AiSnakeCount, 0, 4);
            (string Name, int Theme, int Sx, int Sy, SnakeDir Dir)[] aiSlots =
            [
                ("AI-PINK", 1, Width - Width / 5, Height / 2, SnakeDir.Left),
                ("AI-LIME", 2, Width / 2, Height / 5, SnakeDir.Down),
                ("AI-GOLD", 4, Width / 2, Height - Height / 5, SnakeDir.Up),
                ("AI-BLUE", 3, Width - Width / 5, Height / 4, SnakeDir.Left)
            ];

            int nextId = 2;
            for (int i = 0; i < aiCount && nextId <= MaxTotalSnakes; i++)
            {
                var slot = aiSlots[i];
                SpawnSnake(nextId++, slot.Name, slot.Theme, isHuman: false, isAi: true, slot.Sx, slot.Sy, slot.Dir);
            }
        }

        if (EnablePortals && Width >= 48)
        {
            _portals.Add(CreateRandomPortalPair(0));
            if (Width >= 72)
                _portals.Add(CreateRandomPortalPair(1));
        }

        EnsureBaseTreasures();
        int initialSpecials = Math.Clamp((int)Math.Round(4 * _specialTreasureRateMultiplier), 1, 14);
        for (int i = 0; i < initialSpecials; i++) SpawnSpecialTreasure();
        AiBrain = new SnakeAiPlayer(Width, Height);
    }

    public void Stop() => IsRunning = false;

    /// <summary>
    /// Immediately eliminates a snake (e.g. when a human player leaves or disconnects in LAN multiplayer),
    /// drops its segments as energy orbs, and evaluates end-of-match conditions.
    /// </summary>
    public void EliminateSnake(int snakeId, string reason = "Left")
    {
        var s = _snakes.FirstOrDefault(x => x.Id == snakeId && x.IsAlive);
        if (s is null) return;
        s.Lives = 1;
        KillSnake(s, reason);
        CheckEndCondition();
    }

    public bool PlaceTreasure(int x, int y, SnakeTreasureKind kind, double lifetimeSec = 14)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height || _occupancy[y * Width + x] != 0)
            return false;
        _treasures.RemoveAll(t => t.X == x && t.Y == y);
        _treasures.Add(new SnakeTreasure(_nextTreasureId++, x, y, kind, lifetimeSec, kind == SnakeTreasureKind.EnergyOrb ? 0 : lifetimeSec));
        return true;
    }

    private void SpawnSnake(int id, string name, int colorTheme, bool isHuman, bool isAi, int startX, int startY, SnakeDir dir)
    {
        var s = new SnakeActor
        {
            Id = id,
            Name = name,
            ColorTheme = colorTheme,
            IsHuman = isHuman,
            IsAi = isAi,
            Dir = dir,
            Lives = isHuman ? _humanLives : 1,
            MaxLives = isHuman ? _humanLives : 1
        };
        var (dx, dy) = DirDelta(dir);
        double initAngle = Math.Atan2(dy, dx);
        s.HeadX = startX;
        s.HeadY = startY;
        s.HeadingRad = initAngle;
        s.TargetHeadingRad = initAngle;
        s.HasTargetHeading = false;
        s.RudderSteer = 0;
        s.TargetLength = 6;
        s.ClearPath();
        var initFloat = new float[6 * 2];
        for (int i = 0; i < 6; i++)
        {
            int bx = ClampOrWrapX(startX - dx * i);
            int by = ClampOrWrapY(startY - dy * i);
            double fx = startX - dx * i * 0.85;
            double fy = startY - dy * i * 0.85;
            s.Body.Add(new GridPt(bx, by));
            s.PrevBody.Add(new GridPt(bx, by));
            s.PushBackPath(fx, fy);
            initFloat[i * 2] = (float)fx;
            initFloat[i * 2 + 1] = (float)fy;
            _occupancy[by * Width + bx] = id;
        }
        s.CachedBodyFloatXY = initFloat;
        s.PrevBodyFloatXY = null;
        _snakes.Add(s);
    }

    public void SetTargetHeading(int snakeId, double headingRad)
    {
        var s = _snakes.FirstOrDefault(x => x.Id == snakeId && x.IsAlive);
        if (s is null) return;
        s.TargetHeadingRad = headingRad;
        s.HasTargetHeading = true;
        s.RudderSteer = 0;
    }

    public void SetRudderSteer(int snakeId, int steerDir)
    {
        var s = _snakes.FirstOrDefault(x => x.Id == snakeId && x.IsAlive);
        if (s is null) return;
        s.RudderSteer = Math.Sign(steerDir);
        if (s.RudderSteer != 0) s.HasTargetHeading = false;
    }

    public void QueueDirection(int snakeId, SnakeDir dir)
    {
        var s = _snakes.FirstOrDefault(x => x.Id == snakeId && x.IsAlive);
        if (s is null) return;
        var last = s.InputQueue.Count > 0 ? s.InputQueue.Last() : s.Dir;
        if (IsOpposite(last, dir) || last == dir) return;
        if (s.InputQueue.Count < 2) s.InputQueue.Enqueue(dir);
    }

    public SnakeDir GetSuggestedDir(int snakeId, TetrisAiDifficulty diff)
    {
        var s = _snakes.FirstOrDefault(x => x.Id == snakeId && x.IsAlive);
        if (s is null || s.Body.Count == 0) return SnakeDir.Right;
        if (MovementMode == SnakeMovementMode.FreeAngle360)
            return AngleToClosestDir(ChooseHeading360(s));
        if (AiBrain is null) return SnakeDir.Right;
        return AiBrain.ChooseDirection(_occupancy, s.Body[0], s.Dir, s.Body.Count, _treasures, WrapWalls, diff, new Random(_rngState ^ s.Id));
    }

    public double GetSuggestedHeadingRad(int snakeId)
    {
        var s = _snakes.FirstOrDefault(x => x.Id == snakeId && x.IsAlive);
        if (s is null || s.Body.Count == 0) return 0;
        return ChooseHeading360(s);
    }

    private static SnakeDir AngleToClosestDir(double rad)
    {
        double angNorm = ((rad % (Math.PI * 2)) + Math.PI * 2) % (Math.PI * 2);
        return angNorm is >= Math.PI * 0.25 and < Math.PI * 0.75 ? SnakeDir.Down
            : angNorm is >= Math.PI * 0.75 and < Math.PI * 1.25 ? SnakeDir.Left
            : angNorm is >= Math.PI * 1.25 and < Math.PI * 1.75 ? SnakeDir.Up
            : SnakeDir.Right;
    }

    public void AddRandomObstacles(int count)
    {
        for (int i = 0; i < count; i++)
        {
            var pt = FindEmptyCell();
            if (pt.HasValue)
            {
                _obstacles.Add(pt.Value);
                _occupancy[pt.Value.Y * Width + pt.Value.X] = -1;
            }
        }
    }

    public void Tick(double deltaMs, bool autoPlayLocalHuman = false, TetrisAiDifficulty? autoPlayDiff = null)
    {
        if (!IsRunning || IsPaused || IsGameOver) return;
        double dt = Math.Clamp(deltaMs, 0, 80);
        double dtSec = dt / 1000.0;
        _elapsedSec += dtSec;

        // Tick treasure lifetimes
        for (int i = _treasures.Count - 1; i >= 0; i--)
        {
            var tr = _treasures[i];
            if (tr.MaxSec > 0)
            {
                double rem = tr.RemainingSec - dtSec;
                if (rem <= 0)
                {
                    _treasures.RemoveAt(i);
                    TreasureExpired?.Invoke(tr);
                    continue;
                }
                _treasures[i] = tr with { RemainingSec = rem };
            }
        }

        // Dynamic relocating black holes (countdown, 3s telegraph preview, auto-relocate!)
        for (int i = 0; i < _portals.Count; i++)
        {
            var p = _portals[i];
            double rem = p.RemainingSec - dtSec;
            if (rem <= 0)
            {
                RelocatePortal(i);
                continue;
            }
            if ((rem <= 3.0 || p.UsesLeft == 1) && (!p.NextA.HasValue || !p.NextB.HasValue))
            {
                var next = FindSafePortalCoords();
                p = p with { RemainingSec = rem, NextA = next.A, NextB = next.B };
            }
            else
            {
                p = p with { RemainingSec = rem };
            }
            _portals[i] = p;
        }

        _specialSpawnTimer -= dtSec;
        if (_specialSpawnTimer <= 0)
        {
            _specialSpawnTimer = (2.2 + NextRng(14) * 0.1) / Math.Max(0.20, _specialTreasureRateMultiplier);
            SpawnSpecialTreasure();
        }
        EnsureBaseTreasures();

        // Advance each snake according to its own speed
        foreach (var s in _snakes)
        {
            if (!s.IsAlive) continue;
            if (s.ComboTimerSec > 0) { s.ComboTimerSec -= dtSec; if (s.ComboTimerSec <= 0) s.Combo = 0; }
            if (s.MagnetSec > 0) s.MagnetSec = Math.Max(0, s.MagnetSec - dtSec);
            if (s.OverdriveSec > 0) s.OverdriveSec = Math.Max(0, s.OverdriveSec - dtSec);
            if (s.ShieldSec > 0) s.ShieldSec = Math.Max(0, s.ShieldSec - dtSec);
            if (s.FrostSec > 0) s.FrostSec = Math.Max(0, s.FrostSec - dtSec);
            if (s.RamSec > 0) s.RamSec = Math.Max(0, s.RamSec - dtSec);
            if (s.StunSec > 0) s.StunSec = Math.Max(0, s.StunSec - dtSec);
            if (s.PortalCooldownSec > 0) s.PortalCooldownSec = Math.Max(0, s.PortalCooldownSec - dtSec);

            if (s.RespawnFreezeSec > 0)
            {
                s.RespawnFreezeSec = Math.Max(0, s.RespawnFreezeSec - dtSec);
                s.MoveProgress = 1.0;
                continue;
            }
            if (s.InvincibleSec > 0) s.InvincibleSec = Math.Max(0, s.InvincibleSec - dtSec);

            // Real continuous 2D physics reaction: knockback momentum + wall bounce + elastic damping!
            if (Math.Abs(s.KnockVx) > 0.05 || Math.Abs(s.KnockVy) > 0.05 || Math.Abs(s.VisualOffsetX) > 0.02 || Math.Abs(s.VisualOffsetY) > 0.02)
            {
                s.VisualOffsetX += s.KnockVx * dtSec;
                s.VisualOffsetY += s.KnockVy * dtSec;
                s.WhipPhase += dtSec * 18.0;

                double drag = Math.Exp(-4.8 * dtSec);
                s.KnockVx *= drag;
                s.KnockVy *= drag;

                // Soft elastic spring pulls visual offset back once velocity drops, keeping body cohesive
                s.VisualOffsetX *= Math.Exp(-2.6 * dtSec);
                s.VisualOffsetY *= Math.Exp(-2.6 * dtSec);

                // Commit physical displacement into grid cells when offset exceeds 1 cell!
                int shiftX = (int)Math.Truncate(s.VisualOffsetX);
                int shiftY = (int)Math.Truncate(s.VisualOffsetY);
                if (shiftX != 0 || shiftY != 0)
                {
                    var (appliedX, appliedY, hitWallX, hitWallY) = TryPhysicallyShiftSnake(s, shiftX, shiftY);
                    s.VisualOffsetX -= appliedX;
                    s.VisualOffsetY -= appliedY;
                    if (hitWallX) { s.KnockVx = -s.KnockVx * 0.65; s.VisualOffsetX *= -0.4; }
                    if (hitWallY) { s.KnockVy = -s.KnockVy * 0.65; s.VisualOffsetY *= -0.4; }
                }
            }

            // While stunned by a heavy smash, snake slides/recoils physically before steering again!
            if (s.StunSec > 0) continue;

            // Magnet pulls nearby energy orbs right into mouth!
            if (s.MagnetSec > 0 && s.Body.Count > 0)
                ApplyMagnetPull(s);

            if (MovementMode == SnakeMovementMode.FreeAngle360)
            {
                TickFreeAngleSnake(s, dtSec, autoPlayLocalHuman, autoPlayDiff);
                continue;
            }

            double stepMs = ComputeStepIntervalMs(s);
            s.MoveAccumMs += dt;
            while (s.MoveAccumMs >= stepMs && s.IsAlive && s.RespawnFreezeSec <= 0)
            {
                s.MoveAccumMs -= stepMs;
                if ((s.IsAi || (s.Id == 1 && autoPlayLocalHuman)) && AiBrain is not null)
                {
                    var diff = s.Id == 1 && autoPlayLocalHuman && autoPlayDiff.HasValue ? autoPlayDiff.Value : AiDifficulty;
                    s.Dir = AiBrain.ChooseDirection(_occupancy, s.Body[0], s.Dir, s.Body.Count, _treasures, WrapWalls, diff, new Random(_rngState ^ s.Id ^ (int)(_elapsedSec * 100)));
                }
                else if (s.InputQueue.Count > 0)
                {
                    var next = s.InputQueue.Dequeue();
                    if (!IsOpposite(s.Dir, next)) s.Dir = next;
                }

                StepSnake(s);
            }
            s.MoveProgress = s.RespawnFreezeSec > 0 ? 1.0 : Math.Clamp(s.MoveAccumMs / Math.Max(1.0, stepMs), 0.0, 1.0);
        }

        CheckEndCondition();
    }

    private double ComputeStepIntervalMs(SnakeActor s)
    {
        double baseMs = Math.Max(34, 82 - (_startLevel - 1) * 5.0) / Math.Clamp(_speedMultiplier, 0.40, 4.00);
        if (s.OverdriveSec > 0) baseMs *= 0.68;
        if (s.FrostSec > 0) baseMs *= 1.48;
        if (s.Combo >= 3) baseMs *= Math.Max(0.76, 1.0 - s.Combo * 0.03);
        return Math.Clamp(baseMs, 12, 260);
    }

    private void StepSnake(SnakeActor s)
    {
        var head = s.Body[0];
        var (dx, dy) = DirDelta(s.Dir);
        int nx = head.X + dx;
        int ny = head.Y + dy;

        if (WrapWalls)
        {
            nx = (nx + Width) % Width;
            ny = (ny + Height) % Height;
        }
        else if (nx < 0 || nx >= Width || ny < 0 || ny >= Height)
        {
            if (s.InvincibleSec > 0)
            {
                // Bounce/wrap gently back into arena while invincible
                nx = Math.Clamp(nx, 0, Width - 1);
                ny = Math.Clamp(ny, 0, Height - 1);
                TurnTowardCenter(s, nx, ny);
                return;
            }
            HandleSnakeHazard(s, "Wall", null);
            return;
        }

        // Check dynamic portal teleport (uses deplete -> auto-relocate!)
        if (s.PortalCooldownSec <= 0)
        {
            for (int pi = 0; pi < _portals.Count; pi++)
            {
                var p = _portals[pi];
                bool hitA = nx == p.A.X && ny == p.A.Y;
                bool hitB = nx == p.B.X && ny == p.B.Y;
                if (!hitA && !hitB) continue;

                var from = new GridPt(nx, ny);
                var to = hitA ? p.B : p.A;
                nx = to.X; ny = to.Y;
                s.PortalCooldownSec = 0.75;
                SnakeWarped?.Invoke(new SnakePortalEvent(s.Id, from, to, s.ColorTheme));

                int left = p.UsesLeft - 1;
                if (left <= 0)
                    RelocatePortal(pi);
                else if (left == 1 && !p.NextA.HasValue)
                {
                    var next = FindSafePortalCoords();
                    _portals[pi] = p with { UsesLeft = left, NextA = next.A, NextB = next.B };
                }
                else
                    _portals[pi] = p with { UsesLeft = left };
                break;
            }
        }

        int occ = _occupancy[ny * Width + nx];
        var tail = s.Body[^1];
        bool movingIntoOwnVacatingTail = s.GrowPending == 0 && nx == tail.X && ny == tail.Y;

        if (occ != 0 && !movingIntoOwnVacatingTail)
        {
            // KINETIC RAM: smash rival snakes flying with length-scaled physical force!
            if (s.RamSec > 0 && occ > 0 && occ != s.Id)
            {
                var victim = _snakes.FirstOrDefault(v => v.Id == occ && v.IsAlive);
                if (victim is not null)
                {
                    ExecuteKineticRam(s, victim, nx, ny, dx, dy);
                    return;
                }
            }

            if (s.ShieldSec > 0)
            {
                // Phase shield shatters obstacle or phases cleanly!
                s.ShieldSec = 0;
                if (occ == -1)
                {
                    _obstacles.RemoveAll(o => o.X == nx && o.Y == ny);
                    _occupancy[ny * Width + nx] = 0;
                }
            }
            else if (s.InvincibleSec > 0)
            {
                // Post-respawn invincibility lets player safely phase through hazards!
            }
            else
            {
                SnakeActor? killer = occ > 0 && occ != s.Id ? _snakes.FirstOrDefault(k => k.Id == occ) : null;
                HandleSnakeHazard(s, occ == -1 ? "Obstacle" : "Collision", killer);
                return;
            }
        }

        // Snapshot previous body for silky 60fps rendering interpolation
        s.PrevBody.Clear();
        s.PrevBody.AddRange(s.Body);

        // Move head forward
        s.Body.Insert(0, new GridPt(nx, ny));
        if (_occupancy[ny * Width + nx] == 0)
            _occupancy[ny * Width + nx] = s.Id;

        if (s.GrowPending > 0)
            s.GrowPending--;
        else
        {
            var rm = s.Body[^1];
            s.Body.RemoveAt(s.Body.Count - 1);
            if (_occupancy[rm.Y * Width + rm.X] == s.Id)
                _occupancy[rm.Y * Width + rm.X] = 0;
        }

        // Eat any treasure within generous size-scaled hitbox (large 3D gems are easy & satisfying to grab!)
        for (int i = _treasures.Count - 1; i >= 0; i--)
        {
            var tr = _treasures[i];
            double eatR = tr.Scale >= 1.8f ? 1.9 : tr.Scale >= 1.3f ? 1.4 : 1.0;
            int ddx = tr.X - nx, ddy = tr.Y - ny;
            if (ddx * ddx + ddy * ddy <= eatR * eatR + 0.01)
            {
                _treasures.RemoveAt(i);
                ConsumeTreasure(s, tr);
            }
        }
    }

    private void ApplyMagnetPull(SnakeActor s)
    {
        var head = s.Body[0];
        const int radius = 7;
        for (int i = _treasures.Count - 1; i >= 0; i--)
        {
            var tr = _treasures[i];
            if (tr.Kind != SnakeTreasureKind.EnergyOrb && tr.Kind != SnakeTreasureKind.GoldenStar) continue;
            int dist = Math.Abs(tr.X - head.X) + Math.Abs(tr.Y - head.Y);
            if (dist <= 1)
            {
                _treasures.RemoveAt(i);
                ConsumeTreasure(s, tr);
            }
            else if (dist <= radius)
            {
                int mx = tr.X + Math.Sign(head.X - tr.X);
                int my = tr.Y + Math.Sign(head.Y - tr.Y);
                _treasures[i] = tr with { X = mx, Y = my };
            }
        }
    }

    private void ConsumeTreasure(SnakeActor s, SnakeTreasure tr)
    {
        s.Combo = s.ComboTimerSec > 0 ? Math.Min(8, s.Combo + 1) : 1;
        s.ComboTimerSec = 3.5;
        int mult = (s.OverdriveSec > 0 ? 2 : 1) * Math.Max(1, s.Combo);
        int gain = 0;

        switch (tr.Kind)
        {
            case SnakeTreasureKind.EnergyOrb:
                bool giantOrb = tr.Scale >= 1.8f;
                bool medOrb = tr.Scale >= 1.3f;
                gain = (giantOrb ? 260 : medOrb ? 160 : 100) * mult;
                s.GrowPending += giantOrb ? 2 : 1;
                break;
            case SnakeTreasureKind.GoldenStar:
                gain = 500 * mult;
                s.GrowPending += 2;
                break;
            case SnakeTreasureKind.PrismGem:
                gain = 1200 * mult;
                s.GrowPending += 3;
                break;
            case SnakeTreasureKind.Magnet:
                gain = 250;
                s.MagnetSec = 6.0;
                break;
            case SnakeTreasureKind.TailScissors:
                int cutCount = Math.Min(Math.Max(0, s.Body.Count - 4), Math.Max(5, s.Body.Count / 4));
                var cutCells = new List<GridPt>(cutCount);
                ChopSnakeTail(s, cutCount, minLength: 4, cutCells, dropOrbs: false, orbLife: 0, orbScale: 1f, maxTreasures: 0);
                gain = cutCells.Count * 80;
                if (cutCells.Count > 0)
                    TailCut?.Invoke(new SnakeCutEvent(s.Id, cutCells.ToArray(), s.ColorTheme));
                break;
            case SnakeTreasureKind.Overdrive:
                gain = 300;
                s.OverdriveSec = 5.0;
                break;
            case SnakeTreasureKind.PhaseShield:
                gain = 250;
                s.ShieldSec = 5.0;
                break;
            case SnakeTreasureKind.FrostClock:
                gain = 200;
                bool hasRivals = _snakes.Any(o => o.Id != s.Id && o.IsAlive);
                if (hasRivals)
                    foreach (var other in _snakes) { if (other.Id != s.Id && other.IsAlive) other.FrostSec = 5.5; }
                else
                    s.FrostSec = 5.5;
                break;
            case SnakeTreasureKind.BumperRam:
                gain = 350;
                s.RamSec = 8.0;
                break;
            case SnakeTreasureKind.ShockBomb:
                gain = ExecuteShockBomb(s, tr.X, tr.Y);
                break;
            case SnakeTreasureKind.TreasureRain:
                gain = 300;
                ExecuteTreasureRain(s.Id);
                break;
            case SnakeTreasureKind.PlasmaBeam:
                gain = ExecutePlasmaBeam(s);
                break;
            case SnakeTreasureKind.ExtraLife:
                if (s.Lives < s.MaxLives)
                {
                    s.Lives++;
                    gain = 400;
                }
                else
                {
                    gain = 1500;
                }
                break;
        }

        s.Score += gain;
        TreasureEaten?.Invoke(new SnakeEatEvent(s.Id, tr.X, tr.Y, tr.Kind, gain, s.ColorTheme));
    }

    private void TurnTowardCenter(SnakeActor s, int hx, int hy)
    {
        int dx = Width / 2 - hx, dy = Height / 2 - hy;
        s.Dir = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx >= 0 ? SnakeDir.Right : SnakeDir.Left)
            : (dy >= 0 ? SnakeDir.Down : SnakeDir.Up);
    }

    private void HandleSnakeHazard(SnakeActor s, string reason, SnakeActor? killer)
    {
        if (!s.IsAlive) return;
        if (s.Lives > 1)
        {
            s.Lives--;
            var shattered = s.Body.ToArray();
            foreach (var pt in shattered)
                if (_occupancy[pt.Y * Width + pt.X] == s.Id) _occupancy[pt.Y * Width + pt.X] = 0;

            int keepLen = Math.Max(6, (int)Math.Round(shattered.Length * 0.6));
            s.Body.Clear();
            s.PrevBody.Clear();
            s.InputQueue.Clear();
            s.GrowPending = 0;
            s.StunSec = 0;
            s.KnockVx = 0; s.KnockVy = 0;
            s.VisualOffsetX = 0; s.VisualOffsetY = 0;
            s.MoveAccumMs = 0;
            s.MoveProgress = 1.0;
            s.InvincibleSec = 2.5;
            s.RespawnFreezeSec = 0.50;

            // Find safe open spot near center (fallback to center cell)
            int spawnX = Width / 2, spawnY = Height / 2;
            SnakeDir spawnDir = SnakeDir.Right;
            for (int tries = 0; tries < 60; tries++)
            {
                int cx = Width / 4 + NextRng(Math.Max(2, Width / 2));
                int cy = Height / 4 + NextRng(Math.Max(2, Height / 2));
                var dir = (SnakeDir)NextRng(4);
                var (ddx, ddy) = DirDelta(dir);
                bool clear = true;
                for (int i = 0; i < keepLen; i++)
                {
                    int bx = cx - ddx * i, by = cy - ddy * i;
                    if (bx < 2 || bx >= Width - 2 || by < 2 || by >= Height - 2 || _occupancy[by * Width + bx] != 0)
                    { clear = false; break; }
                }
                if (clear) { spawnX = cx; spawnY = cy; spawnDir = dir; break; }
            }

            s.Dir = spawnDir;
            var (dx, dy) = DirDelta(spawnDir);
            double spawnAngle = Math.Atan2(dy, dx);
            s.HeadX = spawnX;
            s.HeadY = spawnY;
            s.HeadingRad = spawnAngle;
            s.TargetHeadingRad = spawnAngle;
            s.HasTargetHeading = false;
            s.RudderSteer = 0;
            s.AiCumulativeTurnRad = 0;
            s.AiBreakoutSec = 0;
            s.AiTargetTreasureId = 0;
            s.AiTargetStaleSec = 0;
            s.AiSkipTreasureId = 0;
            s.AiSkipTreasureSec = 0;
            s.TargetLength = keepLen;
            s.ClearPath();
            var respawnFloat = new float[keepLen * 2];
            for (int i = 0; i < keepLen; i++)
            {
                int bx = ClampOrWrapX(spawnX - dx * i);
                int by = ClampOrWrapY(spawnY - dy * i);
                double fx = spawnX - dx * i * 0.85;
                double fy = spawnY - dy * i * 0.85;
                s.Body.Add(new GridPt(bx, by));
                s.PrevBody.Add(new GridPt(bx, by));
                s.PushBackPath(fx, fy);
                respawnFloat[i * 2] = (float)fx;
                respawnFloat[i * 2 + 1] = (float)fy;
                if (_occupancy[by * Width + bx] == 0) _occupancy[by * Width + bx] = s.Id;
            }
            s.CachedBodyFloatXY = respawnFloat;
            s.PrevBodyFloatXY = null;
            SnakeLifeLost?.Invoke(new SnakeLifeLostEvent(s.Id, s.Lives, s.MaxLives, shattered, s.ColorTheme, reason));
            return;
        }

        s.Lives = 0;
        if (killer is not null) killer.Kills++;
        KillSnake(s, reason);
    }

    private void KillSnake(SnakeActor s, string reason)
    {
        if (!s.IsAlive) return;
        s.IsAlive = false;
        var shattered = s.Body.ToArray();
        for (int i = 0; i < shattered.Length; i++)
        {
            var pt = shattered[i];
            if (_occupancy[pt.Y * Width + pt.X] == s.Id)
                _occupancy[pt.Y * Width + pt.X] = 0;
            // Drop juicy free energy orbs every 3rd segment!
            if (i % 3 == 0 && _treasures.Count < 42)
                _treasures.Add(new SnakeTreasure(_nextTreasureId++, pt.X, pt.Y, SnakeTreasureKind.EnergyOrb, 14, 14));
        }
        s.Body.Clear();
        SnakeDied?.Invoke(new SnakeKillEvent(s.Id, shattered, s.ColorTheme, reason));
    }

    private void CheckEndCondition()
    {
        var p1 = _snakes.FirstOrDefault(s => s.Id == 1);
        int alive = _snakes.Count(s => s.IsAlive);
        bool onlySingle = _snakes.Count == 1;

        if (onlySingle && (p1 is null || !p1.IsAlive))
        {
            IsGameOver = true;
            IsRunning = false;
            WinnerSnakeId = -1;
            GameEnded?.Invoke();
        }
        else if (!onlySingle && (alive <= 1 || (p1 is not null && !p1.IsAlive && _snakes.Count(s => s.IsHuman && s.IsAlive) == 0)))
        {
            IsGameOver = true;
            IsRunning = false;
            WinnerSnakeId = _snakes.FirstOrDefault(s => s.IsAlive)?.Id ?? _snakes.OrderByDescending(s => s.Score).First().Id;
            GameEnded?.Invoke();
        }
    }

    private void EnsureBaseTreasures()
    {
        int baseCount = _treasures.Count(t => t.Kind == SnakeTreasureKind.EnergyOrb);
        while (baseCount < TargetOrbCount)
        {
            var pt = FindEmptyCell();
            if (!pt.HasValue) break;
            int szRoll = NextRng(10);
            float scale = szRoll >= 9 ? 1.9f : szRoll >= 6 ? 1.4f : 1.0f; // Mix of Small / Medium / Giant glowing crystals!
            _treasures.Add(new SnakeTreasure(_nextTreasureId++, pt.Value.X, pt.Value.Y, SnakeTreasureKind.EnergyOrb, 0, 0, scale));
            baseCount++;
        }
    }

    private void ChopSnakeTail(SnakeActor actor, int cutCount, int minLength, List<GridPt> outRemoved, bool dropOrbs, double orbLife, float orbScale, int maxTreasures)
    {
        int actual = Math.Min(Math.Max(0, actor.Body.Count - minLength), Math.Max(0, cutCount));
        for (int i = 0; i < actual; i++)
        {
            var rm = actor.Body[^1];
            actor.Body.RemoveAt(actor.Body.Count - 1);
            if (_occupancy[rm.Y * Width + rm.X] == actor.Id) _occupancy[rm.Y * Width + rm.X] = 0;
            outRemoved.Add(rm);
            if (dropOrbs && _treasures.Count < maxTreasures)
                _treasures.Add(new SnakeTreasure(_nextTreasureId++, rm.X, rm.Y, SnakeTreasureKind.EnergyOrb, orbLife, orbLife, orbScale));
        }
        if (actual > 0)
        {
            actor.TargetLength = Math.Max(minLength, actor.Body.Count);
            if (actor.CachedBodyFloatXY is not null && actor.CachedBodyFloatXY.Length > actor.Body.Count * 2)
            {
                var trimmed = new float[actor.Body.Count * 2];
                Array.Copy(actor.CachedBodyFloatXY, trimmed, trimmed.Length);
                actor.CachedBodyFloatXY = trimmed;
                actor.PrevBodyFloatXY = null;
            }
        }
    }

    private void ExecuteKineticRam(SnakeActor attacker, SnakeActor victim, int hitX, int hitY, double dirX, double dirY)
    {
        // Longer attacker = STRONGER knockback force & longer stun!
        double power = Math.Clamp(14.0 + attacker.Body.Count * 1.15, 16.0, 52.0);
        double vx = dirX;
        double vy = dirY;
        if (victim.Body.Count > 0 && attacker.Body.Count > 0)
        {
            // Add slight radial push away from attacker's head toward victim center
            double rx = (MovementMode == SnakeMovementMode.FreeAngle360 ? victim.HeadX - attacker.HeadX : victim.Body[0].X - attacker.Body[0].X);
            double ry = (MovementMode == SnakeMovementMode.FreeAngle360 ? victim.HeadY - attacker.HeadY : victim.Body[0].Y - attacker.Body[0].Y);
            double rlen = Math.Sqrt(rx * rx + ry * ry);
            if (rlen > 0.1)
            {
                vx = vx * 0.65 + (rx / rlen) * 0.35;
                vy = vy * 0.65 + (ry / rlen) * 0.35;
            }
        }
        double nlen = Math.Max(0.01, Math.Sqrt(vx * vx + vy * vy));
        vx /= nlen; vy /= nlen;

        victim.KnockVx += vx * power;
        victim.KnockVy += vy * power;
        victim.StunSec = Math.Clamp(0.28 + attacker.Body.Count * 0.015, 0.32, 0.80);
        victim.WhipPhase = 0;

        // Newton's 3rd law recoil on attacker!
        attacker.KnockVx -= vx * power * 0.24;
        attacker.KnockVy -= vy * power * 0.24;

        // Knock off tail segments from victim ("把人撞短"!) scaled by attacker length!
        int knockCount = Math.Min(Math.Max(0, victim.Body.Count - 3), Math.Clamp(1 + attacker.Body.Count / 6, 1, 6));
        var knockedCells = new List<GridPt>(knockCount);
        ChopSnakeTail(victim, knockCount, minLength: 3, knockedCells, dropOrbs: true, orbLife: 12, orbScale: 1.0f, maxTreasures: 48);

        int bonus = 120 + attacker.Body.Count * 18 + knockedCells.Count * 65;
        attacker.Score += bonus;
        SnakeRammed?.Invoke(new SnakeRamImpactEvent(attacker.Id, victim.Id, hitX, hitY, power, vx, vy, bonus, knockedCells.Count, knockedCells.ToArray()));
    }

    private (int AppliedX, int AppliedY, bool HitWallX, bool HitWallY) TryPhysicallyShiftSnake(SnakeActor s, int dx, int dy)
    {
        int ax = 0, ay = 0;
        bool wallX = false, wallY = false;

        if (dx != 0)
        {
            int step = Math.Sign(dx);
            bool can = true;
            foreach (var p in s.Body)
            {
                int nx = p.X + step;
                if (nx < 0 || nx >= Width) { can = false; wallX = true; break; }
                int occ = _occupancy[p.Y * Width + nx];
                if (occ != 0 && occ != s.Id) { can = false; wallX = true; break; }
            }
            if (can)
            {
                foreach (var p in s.Body) _occupancy[p.Y * Width + p.X] = 0;
                for (int i = 0; i < s.Body.Count; i++) { var p = new GridPt(s.Body[i].X + step, s.Body[i].Y); s.Body[i] = p; _occupancy[p.Y * Width + p.X] = s.Id; }
                ax = step;
            }
        }
        if (dy != 0)
        {
            int step = Math.Sign(dy);
            bool can = true;
            foreach (var p in s.Body)
            {
                int ny = p.Y + step;
                if (ny < 0 || ny >= Height) { can = false; wallY = true; break; }
                int occ = _occupancy[ny * Width + p.X];
                if (occ != 0 && occ != s.Id) { can = false; wallY = true; break; }
            }
            if (can)
            {
                foreach (var p in s.Body) _occupancy[p.Y * Width + p.X] = 0;
                for (int i = 0; i < s.Body.Count; i++) { var p = new GridPt(s.Body[i].X, s.Body[i].Y + step); s.Body[i] = p; _occupancy[p.Y * Width + p.X] = s.Id; }
                ay = step;
            }
        }

        if (ax != 0 || ay != 0)
        {
            s.HeadX = Math.Clamp(s.HeadX + ax, 0.5, Width - 1.5);
            s.HeadY = Math.Clamp(s.HeadY + ay, 0.5, Height - 1.5);
            s.ShiftPath(ax, ay);
            if (s.CachedBodyFloatXY is not null)
            {
                var shifted = new float[s.CachedBodyFloatXY.Length];
                for (int i = 0; i < shifted.Length; i += 2)
                {
                    shifted[i] = Math.Clamp(s.CachedBodyFloatXY[i] + ax, 0f, Width - 1f);
                    shifted[i + 1] = Math.Clamp(s.CachedBodyFloatXY[i + 1] + ay, 0f, Height - 1f);
                }
                s.CachedBodyFloatXY = shifted;
                s.PrevBodyFloatXY = null;
            }
        }

        return (ax, ay, wallX, wallY);
    }

    private int ExecuteShockBomb(SnakeActor attacker, int cx, int cy)
    {
        const double radius = 14.0;
        int hits = 0, bonus = 320;
        var allKnocked = new List<GridPt>();

        foreach (var v in _snakes)
        {
            if (v.Id == attacker.Id || !v.IsAlive || v.Body.Count == 0) continue;
            double vx0 = MovementMode == SnakeMovementMode.FreeAngle360 ? v.HeadX : v.Body[0].X;
            double vy0 = MovementMode == SnakeMovementMode.FreeAngle360 ? v.HeadY : v.Body[0].Y;
            double dx = vx0 - cx, dy = vy0 - cy;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > radius) continue;

            hits++;
            double len = Math.Max(0.1, dist);
            double nx = dist < 0.1 ? 1.0 : dx / len, ny = dist < 0.1 ? 0.0 : dy / len;
            double power = Math.Clamp(38.0 - dist * 1.1, 22.0, 42.0);
            v.KnockVx += nx * power;
            v.KnockVy += ny * power;
            v.StunSec = Math.Max(v.StunSec, 0.55);
            v.WhipPhase = 0;

            int cut = Math.Min(Math.Max(0, v.Body.Count - 3), 2 + (attacker.Body.Count >= 18 ? 1 : 0));
            int beforeCount = allKnocked.Count;
            ChopSnakeTail(v, cut, minLength: 3, allKnocked, dropOrbs: true, orbLife: 0, orbScale: 1.2f, maxTreasures: 72);
            bonus += 180 + (allKnocked.Count - beforeCount) * 70;
        }
        ShockBombTriggered?.Invoke(new SnakeShockBombEvent(attacker.Id, cx, cy, radius, hits, allKnocked.ToArray()));
        return bonus;
    }

    private void ExecuteTreasureRain(int snakeId)
    {
        var spawned = new List<GridPt>(16);
        for (int i = 0; i < 14; i++)
        {
            var pt = FindEmptyCell();
            if (!pt.HasValue) break;
            float sc = i % 5 == 0 ? 1.9f : i % 2 == 0 ? 1.4f : 1.0f;
            _treasures.Add(new SnakeTreasure(_nextTreasureId++, pt.Value.X, pt.Value.Y, SnakeTreasureKind.EnergyOrb, 0, 0, sc));
            spawned.Add(pt.Value);
        }
        for (int i = 0; i < 2; i++) SpawnSpecialTreasure();
        TreasureRainTriggered?.Invoke(new SnakeTreasureRainEvent(snakeId, spawned.ToArray()));
    }

    private int ExecutePlasmaBeam(SnakeActor shooter)
    {
        var head = shooter.Body[0];
        var sliced = new List<GridPt>();
        int bonus = 280;

        if (MovementMode == SnakeMovementMode.FreeAngle360)
        {
            double ox = shooter.HeadX, oy = shooter.HeadY;
            double rvx = Math.Cos(shooter.HeadingRad), rvy = Math.Sin(shooter.HeadingRad);
            double tMax = double.MaxValue;
            if (Math.Abs(rvx) > 1e-6)
                tMax = Math.Min(tMax, rvx > 0 ? (Width - 1 - ox) / rvx : (0 - ox) / rvx);
            if (Math.Abs(rvy) > 1e-6)
                tMax = Math.Min(tMax, rvy > 0 ? (Height - 1 - oy) / rvy : (0 - oy) / rvy);
            if (tMax < 0 || tMax > 1000) tMax = Math.Max(Width, Height);
            int endX = Math.Clamp((int)Math.Round(ox + rvx * tMax), 0, Width - 1);
            int endY = Math.Clamp((int)Math.Round(oy + rvy * tMax), 0, Height - 1);

            foreach (var v in _snakes)
            {
                if (v.Id == shooter.Id || !v.IsAlive || v.Body.Count == 0) continue;
                bool hit = false;
                foreach (var seg in v.Body)
                {
                    double sx = seg.X - ox, sy = seg.Y - oy;
                    double proj = sx * rvx + sy * rvy;
                    if (proj < 0 || proj > tMax + 1.0) continue;
                    double perp = Math.Abs(sx * (-rvy) + sy * rvx);
                    if (perp <= 1.65) { hit = true; break; }
                }
                if (!hit) continue;

                int before = sliced.Count;
                ChopSnakeTail(v, 4, minLength: 3, sliced, dropOrbs: true, orbLife: 0, orbScale: 1.3f, maxTreasures: 72);
                v.KnockVx += rvx * 18.0;
                v.KnockVy += rvy * 18.0;
                v.StunSec = Math.Max(v.StunSec, 0.35);
                bonus += 220 + (sliced.Count - before) * 75;
            }
            PlasmaBeamFired?.Invoke(new SnakePlasmaBeamEvent(shooter.Id, (int)Math.Round(ox), (int)Math.Round(oy), endX, endY, shooter.ColorTheme, sliced.ToArray()));
            return bonus;
        }

        var (dx, dy) = DirDelta(shooter.Dir);
        int gEndX = dx > 0 ? Width - 1 : dx < 0 ? 0 : head.X;
        int gEndY = dy > 0 ? Height - 1 : dy < 0 ? 0 : head.Y;

        foreach (var v in _snakes)
        {
            if (v.Id == shooter.Id || !v.IsAlive || v.Body.Count == 0) continue;
            bool hit = false;
            foreach (var seg in v.Body)
            {
                bool onRay = dx != 0
                    ? Math.Abs(seg.Y - head.Y) <= 1 && Math.Sign(seg.X - head.X) == dx
                    : Math.Abs(seg.X - head.X) <= 1 && Math.Sign(seg.Y - head.Y) == dy;
                if (onRay) { hit = true; break; }
            }
            if (!hit) continue;

            int before = sliced.Count;
            ChopSnakeTail(v, 4, minLength: 3, sliced, dropOrbs: true, orbLife: 0, orbScale: 1.3f, maxTreasures: 72);
            v.KnockVx += (dx == 0 ? 1.0 : dx) * 18.0;
            v.KnockVy += (dy == 0 ? 1.0 : dy) * 18.0;
            v.StunSec = Math.Max(v.StunSec, 0.35);
            bonus += 220 + (sliced.Count - before) * 75;
        }
        PlasmaBeamFired?.Invoke(new SnakePlasmaBeamEvent(shooter.Id, head.X, head.Y, gEndX, gEndY, shooter.ColorTheme, sliced.ToArray()));
        return bonus;
    }

    private SnakePortalPair CreateRandomPortalPair(int colorTheme)
    {
        var (a, b) = FindSafePortalCoords();
        double life = 20.0 + NextRng(9); // 20s - 28s before dynamic relocation!
        return new SnakePortalPair(a, b, colorTheme, UsesLeft: 3, MaxUses: 3, RemainingSec: life, MaxSec: life);
    }

    private (GridPt A, GridPt B) FindSafePortalCoords()
    {
        int marginX = Math.Min(6, Math.Max(2, Width / 10));
        int marginY = Math.Min(5, Math.Max(2, Height / 9));
        int minSep = Math.Max(14, Math.Min(Width, Height) / 2);

        GridPt Pick()
        {
            for (int t = 0; t < 80; t++)
            {
                int x = marginX + NextRng(Math.Max(2, Width - marginX * 2));
                int y = marginY + NextRng(Math.Max(2, Height - marginY * 2));
                if (_occupancy[y * Width + x] != 0) continue;
                bool nearHead = false;
                foreach (var s in _snakes)
                {
                    if (!s.IsAlive || s.Body.Count == 0) continue;
                    if (Math.Abs(s.Body[0].X - x) + Math.Abs(s.Body[0].Y - y) < 6) { nearHead = true; break; }
                }
                if (nearHead) continue;
                if (_portals.Any(p => Math.Abs(p.A.X - x) + Math.Abs(p.A.Y - y) < 6 || Math.Abs(p.B.X - x) + Math.Abs(p.B.Y - y) < 6))
                    continue;
                return new GridPt(x, y);
            }
            return new GridPt(Width / 4 + NextRng(Math.Max(2, Width / 2)), Height / 4 + NextRng(Math.Max(2, Height / 2)));
        }

        var a = Pick();
        var b = Pick();
        for (int t = 0; t < 25 && Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < minSep; t++)
            b = Pick();
        return (a, b);
    }

    private void RelocatePortal(int index)
    {
        var oldP = _portals[index];
        var nextCoords = (oldP.NextA.HasValue && oldP.NextB.HasValue)
            ? (A: oldP.NextA.Value, B: oldP.NextB.Value)
            : FindSafePortalCoords();
        double life = 20.0 + NextRng(9);
        _portals[index] = new SnakePortalPair(nextCoords.A, nextCoords.B, oldP.ColorTheme, UsesLeft: 3, MaxUses: 3, RemainingSec: life, MaxSec: life);
        SnakePortalMoved?.Invoke(new SnakePortalMovedEvent(oldP.A, oldP.B, nextCoords.A, nextCoords.B, oldP.ColorTheme));
    }

    private void SpawnSpecialTreasure()
    {
        if (_treasures.Count(t => t.Kind != SnakeTreasureKind.EnergyOrb) >= MaxSpecialTreasures) return;
        var pt = FindEmptyCell();
        if (!pt.HasValue) return;
        int roll = NextRng(100);
        var kind = roll switch
        {
            < 22 => SnakeTreasureKind.BumperRam,     // 22% knockback ram!
            < 40 => SnakeTreasureKind.ShockBomb,     // 18% AoE blast!
            < 54 => SnakeTreasureKind.PlasmaBeam,    // 14% tail-slice laser!
            < 64 => SnakeTreasureKind.GoldenStar,    // 10%
            < 72 => SnakeTreasureKind.Magnet,        // 8%
            < 79 => SnakeTreasureKind.Overdrive,     // 7%
            < 85 => SnakeTreasureKind.TreasureRain,  // 6%
            < 90 => SnakeTreasureKind.TailScissors,  // 5%
            < 94 => SnakeTreasureKind.PhaseShield,   // 4%
            < 97 => SnakeTreasureKind.FrostClock,    // 3%
            _ => _treasures.Any(t => t.Kind == SnakeTreasureKind.ExtraLife) ? SnakeTreasureKind.PrismGem : SnakeTreasureKind.ExtraLife // 3%
        };
        double life = 45.0 + NextRng(16); // 45s - 60s generous lifetime!
        float scale = kind is SnakeTreasureKind.GoldenStar or SnakeTreasureKind.PrismGem or SnakeTreasureKind.ShockBomb or SnakeTreasureKind.TreasureRain or SnakeTreasureKind.ExtraLife
            ? 1.9f : 1.4f;
        _treasures.Add(new SnakeTreasure(_nextTreasureId++, pt.Value.X, pt.Value.Y, kind, life, life, scale));
    }

    private GridPt? FindEmptyCell()
    {
        for (int tries = 0; tries < 80; tries++)
        {
            int x = NextRng(Width);
            int y = NextRng(Height);
            if (_occupancy[y * Width + x] == 0 && !_treasures.Any(t => t.X == x && t.Y == y))
                return new GridPt(x, y);
        }
        return null;
    }

    private void TickFreeAngleSnake(SnakeActor s, double dtSec, bool autoPlayLocalHuman, TetrisAiDifficulty? autoPlayDiff)
    {
        const double segSpacing = 0.85;
        double speedCellsPerSec = 1000.0 / ComputeStepIntervalMs(s);
        // Gently scale turn rate with speed so high-speed/Overdrive snakes stay crisp instead of having huge turning circles
        double turnRateRad = Math.Clamp(7.5 * Math.Sqrt(Math.Max(1.0, speedCellsPerSec / 14.5)), 7.5, 12.5);
        double prevHeading = s.HeadingRad;

        bool isAiControlled = s.IsAi || (s.Id == 1 && autoPlayLocalHuman);
        if (isAiControlled)
        {
            var effDiff = s.Id == 1 && autoPlayLocalHuman && autoPlayDiff.HasValue ? autoPlayDiff.Value : AiDifficulty;
            s.TargetHeadingRad = ChooseHeading360Core(s, dtSec, speedCellsPerSec, turnRateRad, effDiff, mutateAiState: true);
            s.HasTargetHeading = true;
            s.RudderSteer = 0;
        }

        if (s.RudderSteer != 0)
        {
            s.HeadingRad = NormalizeAngle(s.HeadingRad + s.RudderSteer * turnRateRad * dtSec);
        }
        else if (s.HasTargetHeading)
        {
            double diff = NormalizeAngle(s.TargetHeadingRad - s.HeadingRad);
            double maxTurn = turnRateRad * dtSec;
            s.HeadingRad = Math.Abs(diff) <= maxTurn
                ? s.TargetHeadingRad
                : NormalizeAngle(s.HeadingRad + Math.Sign(diff) * maxTurn);
        }

        // Track cumulative same-direction turning for AI anti-orbit circuit breaker
        if (isAiControlled)
        {
            double turned = NormalizeAngle(s.HeadingRad - prevHeading);
            s.AiCumulativeTurnRad = s.AiCumulativeTurnRad * Math.Exp(-0.85 * dtSec) + turned;
            if (Math.Abs(s.AiCumulativeTurnRad) >= 4.3 && s.AiBreakoutSec <= 0)
            {
                s.AiBreakoutSec = 0.72;
                s.AiCumulativeTurnRad = 0;
                if (s.AiTargetTreasureId != 0)
                {
                    s.AiSkipTreasureId = s.AiTargetTreasureId;
                    s.AiSkipTreasureSec = 2.8;
                    s.AiTargetStaleSec = 0;
                }
            }
        }

        // Update closest cardinal Dir for legacy icon/eye fallbacks
        s.Dir = AngleToClosestDir(s.HeadingRad);

        double vx = Math.Cos(s.HeadingRad);
        double vy = Math.Sin(s.HeadingRad);
        double nx = s.HeadX + vx * speedCellsPerSec * dtSec;
        double ny = s.HeadY + vy * speedCellsPerSec * dtSec;

        bool wrapped = false;
        if (WrapWalls)
        {
            if (nx < 0) { nx += Width; wrapped = true; }
            else if (nx >= Width) { nx -= Width; wrapped = true; }
            if (ny < 0) { ny += Height; wrapped = true; }
            else if (ny >= Height) { ny -= Height; wrapped = true; }
        }
        else if (nx < 0.4 || nx >= Width - 0.4 || ny < 0.4 || ny >= Height - 0.4)
        {
            if (s.InvincibleSec > 0)
            {
                // Bounce smoothly back toward arena center while invincible (matches Grid4Way invincibility protection)
                nx = Math.Clamp(nx, 0.6, Width - 1.6);
                ny = Math.Clamp(ny, 0.6, Height - 1.6);
                double inward = Math.Atan2(Height * 0.5 - ny, Width * 0.5 - nx);
                s.HeadingRad = inward;
                if (s.HasTargetHeading) s.TargetHeadingRad = inward;
                s.Dir = AngleToClosestDir(inward);
                vx = Math.Cos(inward);
                vy = Math.Sin(inward);
            }
            else
            {
                HandleSnakeHazard(s, "Wall", null);
                return;
            }
        }

        // Portal check
        if (s.PortalCooldownSec <= 0)
        {
            for (int pi = 0; pi < _portals.Count; pi++)
            {
                var p = _portals[pi];
                double dAx = nx - p.A.X, dAy = ny - p.A.Y;
                double dBx = nx - p.B.X, dBy = ny - p.B.Y;
                if (dAx * dAx + dAy * dAy <= 2.4 || dBx * dBx + dBy * dBy <= 2.4)
                {
                    bool fromA = dAx * dAx + dAy * dAy <= dBx * dBx + dBy * dBy;
                    var from = fromA ? p.A : p.B;
                    var to = fromA ? p.B : p.A;
                    nx = to.X + vx * 1.5;
                    ny = to.Y + vy * 1.5;
                    if (WrapWalls)
                    {
                        nx = ((nx % Width) + Width) % Width;
                        ny = ((ny % Height) + Height) % Height;
                    }
                    else
                    {
                        nx = Math.Clamp(nx, 0.8, Width - 1.8);
                        ny = Math.Clamp(ny, 0.8, Height - 1.8);
                    }
                    wrapped = true;
                    s.PortalCooldownSec = 0.85;
                    SnakeWarped?.Invoke(new SnakePortalEvent(s.Id, from, to, p.ColorTheme));
                    int left = p.UsesLeft - 1;
                    if (left <= 0)
                    {
                        RelocatePortal(pi);
                    }
                    else if (left == 1 && (!p.NextA.HasValue || !p.NextB.HasValue))
                    {
                        var next = FindSafePortalCoords();
                        _portals[pi] = p with { UsesLeft = left, NextA = next.A, NextB = next.B };
                    }
                    else
                    {
                        _portals[pi] = p with { UsesLeft = left };
                    }
                    break;
                }
            }
        }

        // Rival body collision (circle distance; NO self-collision in FreeAngle360 mode!)
        foreach (var rival in _snakes)
        {
            if (rival.Id == s.Id || !rival.IsAlive) continue;
            for (int bi = 0; bi < rival.Body.Count; bi++)
            {
                var rb = rival.Body[bi];
                double ddx = nx - rb.X, ddy = ny - rb.Y;
                if (ddx * ddx + ddy * ddy <= 1.35 * 1.35)
                {
                    if (s.RamSec > 0)
                    {
                        ExecuteKineticRam(s, rival, (int)Math.Round(nx), (int)Math.Round(ny), vx, vy);
                        return;
                    }
                    if (s.ShieldSec > 0)
                    {
                        s.ShieldSec = 0;
                        break;
                    }
                    if (s.InvincibleSec <= 0)
                    {
                        HandleSnakeHazard(s, "Collision", rival);
                        return;
                    }
                    break;
                }
            }
        }

        // Obstacle collision
        for (int oi = _obstacles.Count - 1; oi >= 0; oi--)
        {
            var o = _obstacles[oi];
            double ddx = nx - o.X, ddy = ny - o.Y;
            if (ddx * ddx + ddy * ddy <= 1.05 * 1.05)
            {
                if (s.ShieldSec > 0)
                {
                    s.ShieldSec = 0;
                    _obstacles.RemoveAt(oi);
                    _occupancy[o.Y * Width + o.X] = 0;
                    break;
                }
                if (s.InvincibleSec <= 0)
                {
                    HandleSnakeHazard(s, "Obstacle", null);
                    return;
                }
            }
        }

        s.HeadX = nx;
        s.HeadY = ny;
        if (wrapped)
        {
            s.ClearPath();
            s.PushFrontPath(nx, ny);
        }
        else if (s.PathCount == 0)
        {
            s.PushFrontPath(nx, ny);
        }
        else
        {
            var prev = s.GetPath(0);
            double ddx = nx - prev.X, ddy = ny - prev.Y;
            if (ddx * ddx + ddy * ddy >= 0.12 * 0.12)
                s.PushFrontPath(nx, ny);
        }

        // Consume pending growth cleanly
        if (s.GrowPending > 0)
        {
            s.TargetLength = Math.Min(140, s.TargetLength + s.GrowPending);
            s.GrowPending = 0;
        }
        int desired = Math.Max(3, s.TargetLength);

        // O(1) ring buffer trim
        int maxHist = Math.Min(2000, desired * 12 + 32);
        s.TrimPath(maxHist);

        // Clear old occupancy and single-pass resample smooth equidistant float + grid body segments!
        foreach (var old in s.Body)
            if (old.X >= 0 && old.X < Width && old.Y >= 0 && old.Y < Height && _occupancy[old.Y * Width + old.X] == s.Id)
                _occupancy[old.Y * Width + old.X] = 0;

        s.PrevBody.Clear();
        s.PrevBody.AddRange(s.Body);
        s.Body.Clear();

        var nextFloat = new float[desired * 2];
        double curX = s.HeadX, curY = s.HeadY;
        nextFloat[0] = (float)curX;
        nextFloat[1] = (float)curY;
        s.Body.Add(new GridPt(ClampOrWrapX((int)Math.Round(curX)), ClampOrWrapY((int)Math.Round(curY))));
        int hi = 0;
        double accumDist = 0;
        int pathCount = s.PathCount;
        for (int seg = 1; seg < desired; seg++)
        {
            double targetDist = seg * segSpacing;
            while (hi + 1 < pathCount)
            {
                var a = s.GetPath(hi);
                var b = s.GetPath(hi + 1);
                double d = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                if (accumDist + d >= targetDist || d < 0.0001)
                {
                    double frac = d < 0.0001 ? 0 : (targetDist - accumDist) / d;
                    curX = a.X + (b.X - a.X) * frac;
                    curY = a.Y + (b.Y - a.Y) * frac;
                    break;
                }
                accumDist += d;
                hi++;
                curX = b.X;
                curY = b.Y;
            }
            nextFloat[seg * 2] = (float)curX;
            nextFloat[seg * 2 + 1] = (float)curY;
            s.Body.Add(new GridPt(ClampOrWrapX((int)Math.Round(curX)), ClampOrWrapY((int)Math.Round(curY))));
        }

        s.PrevBodyFloatXY = wrapped ? null : s.CachedBodyFloatXY;
        s.CachedBodyFloatXY = nextFloat;
        s.LastFreeTickMs = Math.Clamp(dtSec * 1000.0, 4.0, 80.0);

        foreach (var seg in s.Body)
            if (seg.X >= 0 && seg.X < Width && seg.Y >= 0 && seg.Y < Height && _occupancy[seg.Y * Width + seg.X] == 0)
                _occupancy[seg.Y * Width + seg.X] = s.Id;

        s.MoveProgress = 0;

        // Generous circular treasure eat hitbox
        for (int i = _treasures.Count - 1; i >= 0; i--)
        {
            var tr = _treasures[i];
            double eatR = tr.Scale >= 1.8f ? 2.0 : tr.Scale >= 1.3f ? 1.55 : 1.15;
            double ddx = tr.X - s.HeadX, ddy = tr.Y - s.HeadY;
            if (ddx * ddx + ddy * ddy <= eatR * eatR)
            {
                _treasures.RemoveAt(i);
                ConsumeTreasure(s, tr);
            }
        }
    }

    private double ChooseHeading360(SnakeActor s)
    {
        double speed = 1000.0 / ComputeStepIntervalMs(s);
        double turnRate = Math.Clamp(7.5 * Math.Sqrt(Math.Max(1.0, speed / 14.5)), 7.5, 12.5);
        return ChooseHeading360Core(s, 0.0, speed, turnRate, AiDifficulty, mutateAiState: false);
    }

    private (double Dx, double Dy) ShortestDelta360(double fromX, double fromY, double toX, double toY)
    {
        double dx = toX - fromX;
        double dy = toY - fromY;
        if (WrapWalls)
        {
            if (dx > Width * 0.5) dx -= Width;
            else if (dx < -Width * 0.5) dx += Width;
            if (dy > Height * 0.5) dy -= Height;
            else if (dy < -Height * 0.5) dy += Height;
        }
        return (dx, dy);
    }

    private double ChooseHeading360Core(SnakeActor s, double dtSec, double speedCellsPerSec, double turnRateRad, TetrisAiDifficulty diff, bool mutateAiState)
    {
        if (mutateAiState && dtSec > 0)
        {
            if (s.AiBreakoutSec > 0) s.AiBreakoutSec = Math.Max(0, s.AiBreakoutSec - dtSec);
            if (s.AiSkipTreasureSec > 0)
            {
                s.AiSkipTreasureSec = Math.Max(0, s.AiSkipTreasureSec - dtSec);
                if (s.AiSkipTreasureSec <= 0) s.AiSkipTreasureId = 0;
            }
        }

        double minTurnRadius = speedCellsPerSec / Math.Max(1.0, turnRateRad);
        double lookaheadMaxDist = speedCellsPerSec * 0.65 + 4.0;

        // 1. Pre-collect nearby obstacles & rival segments once (zero per-ray allocations)
        _aiHazardCache.Clear();
        bool ignoreHazards = s.InvincibleSec > 0;
        if (!ignoreHazards)
        {
            if (s.ShieldSec <= 0)
            {
                for (int i = 0; i < _obstacles.Count; i++)
                {
                    var o = _obstacles[i];
                    var (odx, ody) = ShortestDelta360(s.HeadX, s.HeadY, o.X, o.Y);
                    if (Math.Abs(odx) <= lookaheadMaxDist && Math.Abs(ody) <= lookaheadMaxDist)
                        _aiHazardCache.Add((s.HeadX + odx, s.HeadY + ody, 1.35, 3.0));
                }
            }
            if (s.RamSec <= 0 && s.ShieldSec <= 0)
            {
                for (int ri = 0; ri < _snakes.Count; ri++)
                {
                    var rival = _snakes[ri];
                    if (rival.Id == s.Id || !rival.IsAlive || rival.Body.Count == 0) continue;
                    // Predict rival head position slightly ahead for Hard/Master to avoid head-on collisions
                    if (diff >= TetrisAiDifficulty.Hard)
                    {
                        double rSpd = 1000.0 / ComputeStepIntervalMs(rival);
                        double predX = rival.HeadX + Math.Cos(rival.HeadingRad) * rSpd * 0.28;
                        double predY = rival.HeadY + Math.Sin(rival.HeadingRad) * rSpd * 0.28;
                        var (pdx, pdy) = ShortestDelta360(s.HeadX, s.HeadY, predX, predY);
                        if (Math.Abs(pdx) <= lookaheadMaxDist && Math.Abs(pdy) <= lookaheadMaxDist)
                            _aiHazardCache.Add((s.HeadX + pdx, s.HeadY + pdy, 1.95, 4.2));
                    }
                    int stride = rival.Body.Count > 28 ? 2 : 1;
                    for (int bi = 0; bi < rival.Body.Count; bi += stride)
                    {
                        double rx = rival.CachedBodyFloatXY is not null && bi * 2 + 1 < rival.CachedBodyFloatXY.Length
                            ? rival.CachedBodyFloatXY[bi * 2] : rival.Body[bi].X;
                        double ry = rival.CachedBodyFloatXY is not null && bi * 2 + 1 < rival.CachedBodyFloatXY.Length
                            ? rival.CachedBodyFloatXY[bi * 2 + 1] : rival.Body[bi].Y;
                        var (rdx, rdy) = ShortestDelta360(s.HeadX, s.HeadY, rx, ry);
                        if (Math.Abs(rdx) <= lookaheadMaxDist && Math.Abs(rdy) <= lookaheadMaxDist)
                            _aiHazardCache.Add((s.HeadX + rdx, s.HeadY + rdy, 1.75, 3.6));
                    }
                }
            }
        }

        // 2. Select best KINEMATICALLY REACHABLE goal (turning-circle check eliminates infinite orbiting!)
        bool inBreakout = s.AiBreakoutSec > 0;
        bool hasGoal = false;
        double goalAngle = s.HeadingRad;
        int chosenTreasureId = 0;

        if (!inBreakout && s.RamSec > 0 && diff >= TetrisAiDifficulty.Medium)
        {
            // Active BumperRam hunter: target nearest alive rival!
            double bestRivalDist = 24.0;
            for (int ri = 0; ri < _snakes.Count; ri++)
            {
                var rival = _snakes[ri];
                if (rival.Id == s.Id || !rival.IsAlive || rival.Body.Count == 0) continue;
                var (dx, dy) = ShortestDelta360(s.HeadX, s.HeadY, rival.HeadX, rival.HeadY);
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < bestRivalDist)
                {
                    bestRivalDist = d;
                    goalAngle = Math.Atan2(dy, dx);
                    hasGoal = true;
                }
            }
        }

        if (!inBreakout && !hasGoal && _treasures.Count > 0)
        {
            double sinH = Math.Sin(s.HeadingRad), cosH = Math.Cos(s.HeadingRad);
            double leftCx = -sinH * minTurnRadius, leftCy = cosH * minTurnRadius;
            double rightCx = sinH * minTurnRadius, rightCy = -cosH * minTurnRadius;

            double bestScore = double.MaxValue;
            double specialWeight = diff >= TetrisAiDifficulty.Hard ? 0.42 : 0.55;

            for (int ti = 0; ti < _treasures.Count; ti++)
            {
                var tr = _treasures[ti];
                if (tr.Id == s.AiSkipTreasureId && s.AiSkipTreasureSec > 0) continue;
                var (dx, dy) = ShortestDelta360(s.HeadX, s.HeadY, tr.X, tr.Y);
                double d = Math.Sqrt(dx * dx + dy * dy);
                double ang = Math.Atan2(dy, dx);
                double absAng = Math.Abs(NormalizeAngle(ang - s.HeadingRad));
                double eatR = tr.Scale >= 1.8f ? 2.0 : tr.Scale >= 1.3f ? 1.55 : 1.15;

                // Exact kinematic check: is this treasure tucked inside either minimum turning circle?
                double deadR = Math.Max(0.35, minTurnRadius - eatR * 0.55);
                double dL2 = (dx - leftCx) * (dx - leftCx) + (dy - leftCy) * (dy - leftCy);
                double dR2 = (dx - rightCx) * (dx - rightCx) + (dy - rightCy) * (dy - rightCy);
                bool insideTurnCircle = d > eatR * 0.95 && (dL2 < deadR * deadR || dR2 < deadR * deadR);

                double weight = tr.Kind is SnakeTreasureKind.BumperRam or SnakeTreasureKind.ShockBomb or SnakeTreasureKind.PlasmaBeam or SnakeTreasureKind.GoldenStar or SnakeTreasureKind.PrismGem or SnakeTreasureKind.ExtraLife
                    ? specialWeight
                    : (tr.Scale >= 1.8f ? 0.72 : 1.0);

                double score = d * weight + absAng * minTurnRadius * 1.15;
                if (insideTurnCircle)
                    score += minTurnRadius * 7.0; // Never orbit an unreachable side orb; swoop elsewhere or pass first!

                if (!WrapWalls && (tr.X < 1.3 || tr.X > Width - 2.3 || tr.Y < 1.3 || tr.Y > Height - 2.3))
                    score += 2.6;

                // Penalize treasures sitting right on top of a rival or obstacle
                if (!ignoreHazards && _aiHazardCache.Count > 0)
                {
                    double txAbs = s.HeadX + dx, tyAbs = s.HeadY + dy;
                    for (int hi = 0; hi < _aiHazardCache.Count; hi++)
                    {
                        var hz = _aiHazardCache[hi];
                        double hdx = txAbs - hz.X, hdy = tyAbs - hz.Y;
                        if (hdx * hdx + hdy * hdy < 3.0 * 3.0) { score += 14.0; break; }
                    }
                }

                // Target commitment hysteresis (prevents frame-to-frame chattering between equidistant orbs)
                if (tr.Id == s.AiTargetTreasureId && !insideTurnCircle)
                    score *= 0.84;

                if (score < bestScore)
                {
                    bestScore = score;
                    goalAngle = ang;
                    chosenTreasureId = tr.Id;
                    hasGoal = true;
                }
            }
        }

        if (mutateAiState && dtSec > 0)
        {
            if (chosenTreasureId != 0 && chosenTreasureId == s.AiTargetTreasureId)
            {
                s.AiTargetStaleSec += dtSec;
                if (s.AiTargetStaleSec >= 2.2)
                {
                    // Couldn't reach this treasure in 2.2s -> blacklist briefly & pick another!
                    s.AiSkipTreasureId = chosenTreasureId;
                    s.AiSkipTreasureSec = 3.0;
                    s.AiTargetTreasureId = 0;
                    s.AiTargetStaleSec = 0;
                    s.AiBreakoutSec = Math.Max(s.AiBreakoutSec, 0.45);
                    inBreakout = true;
                    hasGoal = false;
                }
            }
            else
            {
                s.AiTargetTreasureId = chosenTreasureId;
                s.AiTargetStaleSec = 0;
            }
        }

        // 3. Multi-ray kinematic arc lookahead scoring (17 candidate rays + direct goal ray)
        double centerAngle = Math.Atan2(Height * 0.5 - s.HeadY, Width * 0.5 - s.HeadX);
        int steps = diff == TetrisAiDifficulty.Easy ? 2 : 3;
        double stepDt = 0.19; // 0.19s, 0.38s, 0.57s lookahead arc

        double bestCandAngle = s.HeadingRad;
        double bestCandScore = double.NegativeInfinity;
        int candCount = Ai360RayOffsets.Length + (hasGoal && !inBreakout ? 1 : 0);

        for (int ci = 0; ci < candCount; ci++)
        {
            double cand = ci < Ai360RayOffsets.Length
                ? NormalizeAngle(s.HeadingRad + Ai360RayOffsets[ci])
                : goalAngle;

            double simX = s.HeadX, simY = s.HeadY, simAng = s.HeadingRad;
            double safetyScore = 0.0;

            for (int st = 0; st < steps; st++)
            {
                double angDiff = NormalizeAngle(cand - simAng);
                double maxStepTurn = turnRateRad * stepDt;
                simAng = Math.Abs(angDiff) <= maxStepTurn
                    ? cand
                    : NormalizeAngle(simAng + Math.Sign(angDiff) * maxStepTurn);
                double svx = Math.Cos(simAng), svy = Math.Sin(simAng);
                simX += svx * speedCellsPerSec * stepDt;
                simY += svy * speedCellsPerSec * stepDt;

                double stepWeight = 1.0 / (st + 1);

                if (!WrapWalls && !ignoreHazards)
                {
                    if (simX < 0.7 || simX > Width - 1.7 || simY < 0.7 || simY > Height - 1.7)
                    {
                        safetyScore -= 950.0 * stepWeight;
                        break;
                    }
                    // Only penalize proximity to a wall when actively moving toward it (allows smooth parallel wall grazing!)
                    double wallWarn = Math.Max(2.2, minTurnRadius * 1.15);
                    if (simX < wallWarn && svx < 0) safetyScore -= (wallWarn - simX) * (-svx) * 32.0 * stepWeight;
                    else if (simX > Width - 1.0 - wallWarn && svx > 0) safetyScore -= (simX - (Width - 1.0 - wallWarn)) * svx * 32.0 * stepWeight;
                    if (simY < wallWarn && svy < 0) safetyScore -= (wallWarn - simY) * (-svy) * 32.0 * stepWeight;
                    else if (simY > Height - 1.0 - wallWarn && svy > 0) safetyScore -= (simY - (Height - 1.0 - wallWarn)) * svy * 32.0 * stepWeight;
                }

                for (int hi = 0; hi < _aiHazardCache.Count; hi++)
                {
                    var hz = _aiHazardCache[hi];
                    double hdx = simX - hz.X, hdy = simY - hz.Y;
                    double d2 = hdx * hdx + hdy * hdy;
                    if (d2 < hz.HardR * hz.HardR)
                    {
                        safetyScore -= 850.0 * stepWeight;
                    }
                    else if (d2 < hz.SoftR * hz.SoftR)
                    {
                        double dist = Math.Sqrt(d2);
                        safetyScore -= (1.0 - dist / hz.SoftR) * 145.0 * stepWeight;
                    }
                }
            }

            double turnSmoothness = Math.Cos(NormalizeAngle(cand - s.HeadingRad));
            double goalScore;
            if (inBreakout)
            {
                // Breakout mode: strongly favor flying straight / toward open center to shatter any loop
                goalScore = turnSmoothness * 22.0 + Math.Cos(NormalizeAngle(cand - centerAngle)) * 16.0;
            }
            else if (hasGoal)
            {
                goalScore = Math.Cos(NormalizeAngle(cand - goalAngle)) * 42.0 + turnSmoothness * 5.5;
            }
            else
            {
                goalScore = Math.Cos(NormalizeAngle(cand - centerAngle)) * 14.0 + turnSmoothness * 10.0;
            }

            double total = safetyScore + goalScore;
            if (total > bestCandScore)
            {
                bestCandScore = total;
                bestCandAngle = cand;
            }
        }

        return bestCandAngle;
    }

    private static double NormalizeAngle(double rad)
    {
        while (rad > Math.PI) rad -= Math.PI * 2;
        while (rad < -Math.PI) rad += Math.PI * 2;
        return rad;
    }

    public SnakeSnapshot CreateSnapshot()
    {
        bool free = MovementMode == SnakeMovementMode.FreeAngle360;
        var actors = _snakes.Select(s => new SnakeActorSnapshot(
            s.Id, s.Name, s.ColorTheme, s.IsHuman, s.IsAlive, s.Dir, s.Body.ToArray(),
            s.Score, s.Kills, s.Combo, s.MagnetSec, s.OverdriveSec, s.ShieldSec, s.FrostSec,
            s.RamSec, s.StunSec, s.VisualOffsetX, s.VisualOffsetY, s.WhipPhase,
            s.Lives, s.MaxLives, s.InvincibleSec, s.RespawnFreezeSec, s.MoveProgress, s.PrevBody.ToArray(), ComputeStepIntervalMs(s),
            free ? s.HeadingRad : Math.Atan2(DirDelta(s.Dir).Dy, DirDelta(s.Dir).Dx),
            free,
            free && s.IsAlive ? s.CachedBodyFloatXY : null,
            free && s.IsAlive ? s.PrevBodyFloatXY : null,
            free ? s.LastFreeTickMs : 0)).ToArray();
        var p1 = actors.FirstOrDefault(a => a.Id == 1);
        long ts = (IsPaused || IsGameOver) ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        return new SnakeSnapshot(
            Width, Height, actors, _treasures.ToArray(), _portals.ToArray(), _obstacles.ToArray(),
            WrapWalls, IsGameOver, WinnerSnakeId, _elapsedSec,
            p1?.Score ?? 0, p1?.Body.Length ?? 0, actors.Count(a => a.IsAlive), ts);
    }

    /// <summary>
    /// Computes smooth [0, 1] interpolation factor for FreeAngle360 snakes between
    /// PrevBodyFloatXY and BodyFloatXY across the snapshot interval (works for both
    /// local 144Hz DX11 rendering and 28Hz/12Hz LAN Client snapshots).
    /// </summary>
    public static double ComputeFloatInterpT(SnakeActorSnapshot s, long snapshotTimestamp, long nowTimestamp)
    {
        if (!s.IsFreeAngle || s.PrevBodyFloatXY is null || s.FloatInterpWindowMs <= 1.0
            || s.RespawnFreezeSec > 0 || s.StunSec > 0 || snapshotTimestamp <= 0)
            return 1.0;
        double elapsedMs = Math.Max(0.0, (nowTimestamp - snapshotTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        return Math.Clamp(elapsedMs / s.FloatInterpWindowMs, 0.0, 1.0);
    }

    /// <summary>
    /// Computes continuous sub-frame movement progress in [0, 1] using the snapshot's
    /// Stopwatch timestamp and each snake's StepMs, eliminating double-clock judder
    /// between the simulation tick and the display renderer.
    /// </summary>
    public static double ComputeInterpolatedProgress(SnakeActorSnapshot s, long snapshotTimestamp, long nowTimestamp)
    {
        double rawT = Math.Clamp(s.MoveProgress, 0.0, 1.0);
        if (s.RespawnFreezeSec > 0 || s.StunSec > 0 || snapshotTimestamp <= 0)
            return rawT;
        double elapsedMs = Math.Max(0.0, (nowTimestamp - snapshotTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        return Math.Clamp(rawT + elapsedMs / Math.Max(1.0, s.StepMs), 0.0, 1.0);
    }

    private int ClampOrWrapX(int x) => WrapWalls ? (x + Width * 4) % Width : Math.Clamp(x, 0, Width - 1);
    private int ClampOrWrapY(int y) => WrapWalls ? (y + Height * 4) % Height : Math.Clamp(y, 0, Height - 1);
    private int NextRng(int max) { uint x = (uint)_rngState; x ^= x << 13; x ^= x >> 17; x ^= x << 5; _rngState = (int)x; return (int)(x % (uint)max); }

    public static (int Dx, int Dy) DirDelta(SnakeDir d) => d switch
    {
        SnakeDir.Up => (0, -1),
        SnakeDir.Right => (1, 0),
        SnakeDir.Down => (0, 1),
        _ => (-1, 0)
    };

    public static bool IsOpposite(SnakeDir a, SnakeDir b) =>
        (a == SnakeDir.Up && b == SnakeDir.Down) ||
        (a == SnakeDir.Down && b == SnakeDir.Up) ||
        (a == SnakeDir.Left && b == SnakeDir.Right) ||
        (a == SnakeDir.Right && b == SnakeDir.Left);
}
