namespace AiLocalShare.Core.Games;

public enum PinballMapLayout : byte
{
    NeonMatrix = 0,
    PinballArena = 1,
    TwinFortress = 2
}

public enum PinballOrientation : byte
{
    Vertical = 0,    // Top (Opponent) vs Bottom (Self)
    Horizontal = 1   // Left (Self) vs Right (Opponent)
}

public enum PinballPowerUpKind : byte
{
    None = 0,
    MultiBall = 1,      // Split active ball into 3
    FlameSurge = 2,     // Piercing high-speed fireball
    ExpandPaddle = 3,   // Widen owner paddle 1.45x
    ShrinkOpponent = 4, // Shrink rival paddle 0.65x
    EnergyShield = 5,   // Backline neon barrier blocking leaks
    BrickRegen = 6,     // Rebuild defensive neon brick wall
    TwinLaser = 7,      // Dual wing cannons firing neon bolts
    MagnetCatch = 8,    // Sticky paddle with aimed sniper release
    GravityVortex = 9,  // Swirling black hole in opponent half
    TitanBall = 10,     // 1.65x golden giant ball crushing armor in 1 hit
    ChaosStorm = 11     // Supernova mega-multiball eruption (escalates up to 20 balls!)
}

public enum PinballBrickKind : byte
{
    Normal = 1,    // 1 HP neon brick
    Armor = 2,     // 2 HP metallic armor brick
    PowerCore = 3, // 1 HP glowing core (100% power-up drop)
    Steel = 4,     // 3 HP reinforced deflector block
    Bomb = 5,      // 1 HP explosive brick -> 118px chain blast + launches balls outward!
    Prism = 6,     // 1 HP rainbow prism -> splits hitting ball into 2 on impact!
    Moving = 7     // 2 HP sliding rail patrol brick
}

public enum PinballBumperKind : byte
{
    Standard = 0,  // 1.22x neon pinball bumper
    Turbo = 1,     // 1.42x hyper-boost bumper + flame trail + lightning arc!
    Orbiting = 2   // 1.28x swaying dynamic bumper
}

public enum PinballEventKind : byte
{
    PaddleHit = 1,
    WallHit = 2,
    BrickHit = 3,
    BrickBreak = 4,
    BumperHit = 5,
    SlingshotHit = 6,
    PerfectSmash = 7,
    SmashWhiff = 8,
    ShieldBlock = 9,
    PowerUpSpawn = 10,
    PowerUpCollect = 11,
    LaserFire = 12,
    GoalScored = 13,
    BrickRegenWave = 14,
    VortexSpawn = 15,
    SuddenDeath = 16,
    BallClash = 17,
    MultiBallSurge = 18,
    TurboBumperHit = 19,
    BombExplosion = 20,
    PrismSplit = 21,
    PortalWarp = 22,
    BoostPadHit = 23
}

public readonly record struct PinballEvent(
    PinballEventKind Kind,
    double X,
    double Y,
    int PlayerIndex, // 0 = bottom (Host/P0), 1 = top (AI/Client/P1), -1 = neutral
    int Value,       // combo / power-up kind / color index / remaining HP
    double DirX = 0,
    double DirY = 0);

public sealed record PinballBreakoutConfig(
    PinballMapLayout Map = PinballMapLayout.NeonMatrix,
    PinballOrientation Orientation = PinballOrientation.Vertical,
    int StartingHp = 5,
    bool EnableExtendedPowerUps = true,
    int Seed = 0)
{
    public int NormalizedHp => StartingHp >= 7 ? 7 : 5;
}

public readonly record struct PinballPaddleState(
    double X,
    double Y,
    double HalfWidth,
    double HalfHeight,
    double Vx,
    double LungeOffset,
    double SmashEnergy,      // 0..100
    double SmashWindowTimer, // >0 when active hit window
    double ExpandTimer,
    double ShrinkTimer,
    double LaserTimer,
    double MagnetTimer,
    int ShieldCharges,
    double ShieldTimer,
    int Hp,
    int MaxHp,
    int Score,
    int Combo,
    int MaxCombo);

public readonly record struct PinballBallState(
    int Id,
    double X,
    double Y,
    double Vx,
    double Vy,
    double Radius,
    double Spin,
    int LastOwner,           // 0 or 1
    double FlameTimer,
    int PierceCharges,
    double TitanTimer,
    int StuckToPlayer,       // -1 if free, 0 or 1 if held by Magnet/Serve
    double StuckOffsetX,
    double StuckTimer);

public readonly record struct PinballBrickState(
    int Id,
    double X,
    double Y,
    double Width,
    double Height,
    PinballBrickKind Kind,
    int Hp,
    int MaxHp,
    int ColorIdx,
    double HitFlash);

public readonly record struct PinballBumperState(
    int Id,
    double X,
    double Y,
    double Radius,
    int ColorIdx,
    double Pulse,
    PinballBumperKind Kind = PinballBumperKind.Standard);

public readonly record struct PinballPortalState(
    int Id,
    int PairId,
    double X,
    double Y,
    double Radius,
    int ColorIdx,
    double Pulse);

public readonly record struct PinballBoostPadState(
    double X,
    double Y,
    double Width,
    double Height,
    double Pulse);

public readonly record struct PinballSlingshotState(
    double X1, double Y1,
    double X2, double Y2,
    double Nx, double Ny,
    double Pulse);

public readonly record struct PinballPowerUpState(
    int Id,
    double X,
    double Y,
    double Vy,
    PinballPowerUpKind Kind,
    int TargetPlayer);

public readonly record struct PinballLaserState(
    int Id,
    double X,
    double Y,
    double Vy,
    int Owner);

public readonly record struct PinballVortexState(
    double X,
    double Y,
    double Radius,
    double Timer,
    int CasterPlayer);

public sealed record PinballSnapshot(
    PinballMapLayout Map,
    PinballOrientation Orientation,
    double ArenaWidth,
    double ArenaHeight,
    double ElapsedSeconds,
    bool IsSuddenDeath,
    double HitStopTimer,
    PinballPaddleState BottomPaddle,
    PinballPaddleState TopPaddle,
    PinballBallState[] Balls,
    PinballBrickState[] Bricks,
    PinballBumperState[] Bumpers,
    PinballSlingshotState[] Slingshots,
    PinballPowerUpState[] PowerUps,
    PinballLaserState[] Lasers,
    PinballVortexState[] Vortexes,
    PinballPortalState[] Portals,
    PinballBoostPadState[] BoostPads,
    bool IsGameOver,
    int WinnerPlayer, // -1 none, 0 bottom, 1 top
    int TickCount);

/// <summary>
/// High-precision 4-substep 2D physics engine for 1v1 Neon Pinball Breakout.
/// Always simulates in canonical vertical coordinates (600x900: P0=Bottom, P1=Top).
/// Vertical/Horizontal orientations and Client perspective mirroring are applied cleanly
/// at the input &amp; rendering layers so physics, AI, and LAN sync share one exact truth.
/// </summary>
public sealed class PinballBreakoutEngine
{
    public const double ArenaWidth = 600.0;
    public const double ArenaHeight = 900.0;
    public const int Substeps = 4;
    public const double FixedStepSec = 1.0 / 120.0; // 120Hz fixed physics x 4 substeps = 480Hz collision precision

    public const double BottomPaddleY = 852.0;
    public const double TopPaddleY = 48.0;
    public const double BasePaddleHalfW = 58.0;
    public const double PaddleHalfH = 9.5;
    public const double MaxPaddleSpeed = 660.0;

    public const double BaseBallRadius = 9.0;
    public const double TitanBallRadius = 14.85;
    public const double BaseBallSpeed = 385.0;
    public const double MaxNormalSpeed = 740.0;
    public const double MaxFlameSpeed = 900.0;
    public const int MaxSimultaneousBalls = 24;
    public const double SuddenDeathTimeSec = 120.0;
    private static readonly int[] MultiBallTiers = [3, 5, 9, 12, 20];

    private struct PaddleInternal
    {
        public double X, Y, PrevX;
        public double TargetX;
        public bool HasTargetX;
        public double MoveDir; // -1, 0, +1 keyboard fallback
        public double SpeedScale; // 1.0 human, AI can scale
        public double Vx;
        public double LungeOffset, PrevLungeOffset;
        public double SmashEnergy;
        public double SmashWindowTimer;
        public double SmashCooldown;
        public double ExpandTimer;
        public double ShrinkTimer;
        public double LaserTimer;
        public double LaserFireCooldown;
        public double MagnetTimer;
        public int ShieldCharges;
        public double ShieldTimer;
        public int Hp;
        public int MaxHp;
        public double DamageInvulnTimer;
        public int Score;
        public int Combo;
        public int MaxCombo;
        public bool SmashQueued;
    }

    private struct BallInternal
    {
        public int Id;
        public double X, Y, PrevX, PrevY;
        public double Vx, Vy;
        public double Spin;
        public int LastOwner;
        public double FlameTimer;
        public int PierceCharges;
        public double TitanTimer;
        public double PortalCooldown;
        public double BoostCooldown;
        public int StuckToPlayer;
        public double StuckOffsetX;
        public double StuckTimer;
    }

    private struct BrickInternal
    {
        public int Id;
        public double X, Y, W, H, PrevX;
        public double MinX, MaxX, MoveVx;
        public PinballBrickKind Kind;
        public int Hp, MaxHp;
        public int ColorIdx;
        public double HitFlash;
    }

    private struct BumperInternal
    {
        public int Id;
        public double X, Y, PrevX, OriginX, OrbitAmp, OrbitFreq, OrbitPhase;
        public double Radius;
        public int ColorIdx;
        public double Pulse;
        public PinballBumperKind Kind;
    }

    private struct PortalInternal
    {
        public int Id, PairId;
        public double X, Y, Radius;
        public int ColorIdx;
        public double Pulse;
    }

    private struct BoostPadInternal
    {
        public double X, Y, W, H;
        public double Pulse;
    }

    private struct SlingshotInternal
    {
        public double X1, Y1, X2, Y2;
        public double Nx, Ny;
        public double Pulse;
    }

    private struct PowerUpInternal
    {
        public int Id;
        public double X, Y, Vy;
        public PinballPowerUpKind Kind;
        public int TargetPlayer;
    }

    private struct LaserInternal
    {
        public int Id;
        public double X, Y, Vy;
        public int Owner;
    }

    private struct VortexInternal
    {
        public double X, Y, Radius, Timer;
        public int CasterPlayer;
    }

    private readonly PinballBreakoutConfig _config;
    private readonly Random _rng;
    private readonly PaddleInternal[] _paddles = new PaddleInternal[2];
    private readonly List<BallInternal> _balls = new(8);
    private readonly List<BrickInternal> _bricks = new(96);
    private readonly List<BumperInternal> _bumpers = new(12);
    private readonly List<SlingshotInternal> _slingshots = new(6);
    private readonly List<PowerUpInternal> _powerUps = new(12);
    private readonly List<LaserInternal> _lasers = new(24);
    private readonly List<VortexInternal> _vortexes = new(4);
    private readonly List<PortalInternal> _portals = new(4);
    private readonly List<BoostPadInternal> _boostPads = new(4);

    /// <summary>Bitmask of players allowed to trigger brief Hit-Stop on Perfect Smash (bit 0 = P0, bit 1 = P1). Default 3 (both) for tests; UI sets 1 (local only) so AI Smash never stutters screen!</summary>
    public int HitStopPlayerMask { get; set; } = 3;

    private int _nextId = 1;
    private double _elapsedSec;
    private bool _suddenDeathAnnounced;
    private double _hitStopTimer;
    private double _physAccumSec;
    private int _tickCount;
    private bool _isGameOver;
    private int _winnerPlayer = -1;
    private double _regenCooldown;

    public PinballBreakoutConfig Config => _config;
    public bool IsGameOver => _isGameOver;
    public int WinnerPlayer => _winnerPlayer;
    public int TickCount => _tickCount;
    public double ElapsedSeconds => _elapsedSec;
    public double HitStopTimer => _hitStopTimer;
    public double InterpolationAlpha => Math.Clamp(_physAccumSec / FixedStepSec, 0.0, 1.0);
    public bool IsSuddenDeath => _elapsedSec >= SuddenDeathTimeSec;

    public event Action<PinballEvent>? EventOccurred;
    public event Action<int>? GameEnded; // winnerPlayer: 0 or 1

    public PinballBreakoutEngine(PinballBreakoutConfig? config = null)
    {
        _config = config ?? new PinballBreakoutConfig();
        int seed = _config.Seed != 0 ? _config.Seed : Environment.TickCount ^ 0x51A7F3;
        _rng = new Random(seed);
        Reset();
    }

    public void Reset()
    {
        _balls.Clear();
        _bricks.Clear();
        _bumpers.Clear();
        _slingshots.Clear();
        _powerUps.Clear();
        _lasers.Clear();
        _vortexes.Clear();
        _portals.Clear();
        _boostPads.Clear();
        _nextId = 1;
        _elapsedSec = 0;
        _suddenDeathAnnounced = false;
        _hitStopTimer = 0;
        _physAccumSec = 0;
        _tickCount = 0;
        _isGameOver = false;
        _winnerPlayer = -1;
        _regenCooldown = 0;

        int hp = _config.NormalizedHp;
        for (int p = 0; p < 2; p++)
        {
            _paddles[p] = new PaddleInternal
            {
                X = ArenaWidth * 0.5,
                PrevX = ArenaWidth * 0.5,
                Y = p == 0 ? BottomPaddleY : TopPaddleY,
                TargetX = ArenaWidth * 0.5,
                HasTargetX = false,
                MoveDir = 0,
                SpeedScale = 1.0,
                SmashEnergy = 65.0, // start ready to charge quickly!
                Hp = hp,
                MaxHp = hp
            };
        }

        BuildMap(_config.Map);
        SpawnServeBall(serverPlayer: 0, serveDelaySec: 0.75);
    }

    private void BuildMap(PinballMapLayout map)
    {
        switch (map)
        {
            case PinballMapLayout.NeonMatrix:
                BuildNeonMatrixMap();
                break;
            case PinballMapLayout.PinballArena:
                BuildPinballArenaMap();
                break;
            case PinballMapLayout.TwinFortress:
                BuildTwinFortressMap();
                break;
        }
    }

    private void BuildNeonMatrixMap()
    {
        // Symmetric 7x6 cyber matrix with Bomb chain-blast bricks, Prism splitters, Turbo bumpers & Boost pads
        const int cols = 7;
        const int rows = 6;
        const double bw = 58.0;
        const double bh = 22.0;
        const double gapX = 8.0;
        const double gapY = 8.0;
        double totalW = cols * bw + (cols - 1) * gapX;
        double startX = (ArenaWidth - totalW) * 0.5;
        double totalH = rows * bh + (rows - 1) * gapY;
        double startY = (ArenaHeight - totalH) * 0.5;

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                bool isCenterRow = r is 2 or 3;
                bool isBomb = (r is 1 or 4) && (c is 1 or 5);
                bool isPrism = isCenterRow && (c is 0 or 6);
                bool isPowerCell = (isCenterRow && c == 3) || ((r == 0 || r == 5) && c == 3);
                bool isArmor = isCenterRow && (c is 2 or 4);
                var kind = isBomb ? PinballBrickKind.Bomb
                    : isPrism ? PinballBrickKind.Prism
                    : isPowerCell ? PinballBrickKind.PowerCore
                    : isArmor ? PinballBrickKind.Armor
                    : PinballBrickKind.Normal;
                int hp = kind == PinballBrickKind.Armor ? 2 : 1;
                AddBrick(startX + c * (bw + gapX), startY + r * (bh + gapY), bw, bh, kind, hp, (r + c) % 6);
            }
        }

        // Flanking Turbo Booster circles (rocket-launches balls away!) + Boost Pads
        AddBumper(44.0, ArenaHeight * 0.5, 25.0, 5, PinballBumperKind.Turbo);
        AddBumper(ArenaWidth - 44.0, ArenaHeight * 0.5, 25.0, 3, PinballBumperKind.Turbo);
        AddBoostPad(20, 290, 42, 64);
        AddBoostPad(ArenaWidth - 62, ArenaHeight - 354, 42, 64);
    }

    private void BuildPinballArenaMap()
    {
        // Central GIANT Turbo Bumper + 2 Orbiting dynamic bumpers + 2 Standard bumpers
        AddBumper(ArenaWidth * 0.5, ArenaHeight * 0.5, 33.0, 5, PinballBumperKind.Turbo);
        AddBumper(175.0, 345.0, 24.0, 0, PinballBumperKind.Standard);
        AddBumper(425.0, 345.0, 24.0, 1, PinballBumperKind.Standard);
        AddBumper(ArenaWidth * 0.5, 265.0, 22.0, 2, PinballBumperKind.Orbiting, orbitAmp: 120.0, orbitFreq: 1.5, orbitPhase: 0);
        AddBumper(ArenaWidth * 0.5, ArenaHeight - 265.0, 22.0, 2, PinballBumperKind.Orbiting, orbitAmp: 120.0, orbitFreq: 1.5, orbitPhase: Math.PI);

        // 4 angled 45° pinball slingshots deflecting balls back into the bumper pit
        AddSlingshot(16, 220, 92, 290, inwardRight: true, inwardDown: false);
        AddSlingshot(ArenaWidth - 16, 220, ArenaWidth - 92, 290, inwardRight: false, inwardDown: false);
        AddSlingshot(16, ArenaHeight - 220, 92, ArenaHeight - 290, inwardRight: true, inwardDown: true);
        AddSlingshot(ArenaWidth - 16, ArenaHeight - 220, ArenaWidth - 92, ArenaHeight - 290, inwardRight: false, inwardDown: true);

        // Paired Warp Portals (left midfield <-> right midfield surprise turbo teleports!)
        AddPortalPair(54, 385, ArenaWidth - 54, ArenaHeight - 385, radius: 22.0, colorIdx: 4);

        // Side Prism, Bomb & PowerCore targets
        AddBrick(24, 430, 46, 22, PinballBrickKind.Prism, 1, 0);
        AddBrick(24, 460, 46, 22, PinballBrickKind.Bomb, 1, 5);
        AddBrick(ArenaWidth - 70, 430, 46, 22, PinballBrickKind.Prism, 1, 1);
        AddBrick(ArenaWidth - 70, 460, 46, 22, PinballBrickKind.Bomb, 1, 5);

        // Mid-flank Speed Boost Pads
        AddBoostPad(145, ArenaHeight * 0.5 - 32, 38, 64);
        AddBoostPad(ArenaWidth - 183, ArenaHeight * 0.5 - 32, 38, 64);

        // Top & bottom power-core gates
        AddBrick(238, 548, 56, 20, PinballBrickKind.PowerCore, 1, 3);
        AddBrick(306, 548, 56, 20, PinballBrickKind.Armor, 2, 4);
        AddBrick(238, 332, 56, 20, PinballBrickKind.Armor, 2, 4);
        AddBrick(306, 332, 56, 20, PinballBrickKind.PowerCore, 1, 3);
    }

    private void BuildTwinFortressMap()
    {
        // Symmetric 2-layer armored fortress walls with embedded Bomb weak-points & Moving midfield patrols!
        const int cols = 8;
        const double bw = 62.0;
        const double bh = 22.0;
        const double gapX = 7.0;
        double totalW = cols * bw + (cols - 1) * gapX;
        double startX = (ArenaWidth - totalW) * 0.5;

        // Top Fortress (defending P1)
        for (int c = 0; c < cols; c++)
        {
            bool isGate = c is 3 or 4;
            bool isBomb = c is 1 or 6;
            AddBrick(startX + c * (bw + gapX), 186, bw, bh,
                isGate ? PinballBrickKind.PowerCore : isBomb ? PinballBrickKind.Bomb : PinballBrickKind.Armor,
                isGate || isBomb ? 1 : 2, isGate ? 3 : isBomb ? 5 : 4);
            AddBrick(startX + c * (bw + gapX), 216, bw, bh,
                c is 3 or 4 ? PinballBrickKind.Prism : PinballBrickKind.Normal, 1, 0);
        }

        // Bottom Fortress (defending P0)
        for (int c = 0; c < cols; c++)
        {
            bool isGate = c is 3 or 4;
            bool isBomb = c is 1 or 6;
            AddBrick(startX + c * (bw + gapX), ArenaHeight - 208, bw, bh,
                isGate ? PinballBrickKind.PowerCore : isBomb ? PinballBrickKind.Bomb : PinballBrickKind.Armor,
                isGate || isBomb ? 1 : 2, isGate ? 3 : isBomb ? 5 : 2);
            AddBrick(startX + c * (bw + gapX), ArenaHeight - 238, bw, bh,
                c is 3 or 4 ? PinballBrickKind.Prism : PinballBrickKind.Normal, 1, 1);
        }

        // Midfield: 2 Turbo Bumpers + 2 Moving Patrol Bricks + Paired Flank Warp Portals!
        AddBumper(195.0, ArenaHeight * 0.5, 27.0, 5, PinballBumperKind.Turbo);
        AddBumper(405.0, ArenaHeight * 0.5, 27.0, 3, PinballBumperKind.Turbo);
        AddMovingBrick(260, 360, 76, 20, minX: 90, maxX: ArenaWidth - 166, moveVx: 135.0, colorIdx: 2);
        AddMovingBrick(260, ArenaHeight - 380, 76, 20, minX: 90, maxX: ArenaWidth - 166, moveVx: -135.0, colorIdx: 0);
        AddPortalPair(56, 310, ArenaWidth - 56, ArenaHeight - 310, radius: 21.0, colorIdx: 0);
    }

    private void AddBrick(double x, double y, double w, double h, PinballBrickKind kind, int hp, int colorIdx)
    {
        _bricks.Add(new BrickInternal
        {
            Id = _nextId++,
            X = x, Y = y, W = w, H = h, PrevX = x,
            Kind = kind, Hp = hp, MaxHp = hp,
            ColorIdx = colorIdx
        });
    }

    private void AddMovingBrick(double x, double y, double w, double h, double minX, double maxX, double moveVx, int colorIdx)
    {
        _bricks.Add(new BrickInternal
        {
            Id = _nextId++,
            X = x, Y = y, W = w, H = h, PrevX = x,
            MinX = minX, MaxX = maxX, MoveVx = moveVx,
            Kind = PinballBrickKind.Moving, Hp = 2, MaxHp = 2,
            ColorIdx = colorIdx
        });
    }

    private void AddBumper(double x, double y, double r, int colorIdx,
        PinballBumperKind kind = PinballBumperKind.Standard, double orbitAmp = 0, double orbitFreq = 0, double orbitPhase = 0)
    {
        _bumpers.Add(new BumperInternal
        {
            Id = _nextId++,
            X = x, Y = y, PrevX = x, OriginX = x,
            OrbitAmp = orbitAmp, OrbitFreq = orbitFreq, OrbitPhase = orbitPhase,
            Radius = r, ColorIdx = colorIdx, Kind = kind
        });
    }

    private void AddPortalPair(double ax, double ay, double bx, double by, double radius, int colorIdx)
    {
        int pairId = _nextId++;
        _portals.Add(new PortalInternal { Id = _nextId++, PairId = pairId, X = ax, Y = ay, Radius = radius, ColorIdx = colorIdx });
        _portals.Add(new PortalInternal { Id = _nextId++, PairId = pairId, X = bx, Y = by, Radius = radius, ColorIdx = colorIdx });
    }

    private void AddBoostPad(double x, double y, double w, double h)
    {
        _boostPads.Add(new BoostPadInternal { X = x, Y = y, W = w, H = h });
    }

    private void AddSlingshot(double x1, double y1, double x2, double y2, bool inwardRight, bool inwardDown)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double nx = -dy / len, ny = dx / len;
        if ((inwardRight && nx < 0) || (!inwardRight && nx > 0)) { nx = -nx; ny = -ny; }
        _ = inwardDown;
        _slingshots.Add(new SlingshotInternal { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Nx = nx, Ny = ny });
    }

    // ==================== Controls ====================

    public void SetPaddleTargetX(int playerIndex, double targetX, double speedScale = 1.0)
    {
        if (playerIndex is < 0 or > 1) return;
        ref var p = ref _paddles[playerIndex];
        double hw = GetPaddleHalfWidth(in p);
        p.TargetX = Math.Clamp(targetX, hw + 6.0, ArenaWidth - hw - 6.0);
        p.HasTargetX = true;
        p.SpeedScale = Math.Clamp(speedScale, 0.35, 4.0);
    }

    public void SetPaddleMoveDir(int playerIndex, double dir, double speedScale = 1.0)
    {
        if (playerIndex is < 0 or > 1) return;
        ref var p = ref _paddles[playerIndex];
        p.MoveDir = Math.Clamp(dir, -1.0, 1.0);
        if (Math.Abs(dir) > 0.01) p.HasTargetX = false;
        p.SpeedScale = Math.Clamp(speedScale, 0.35, 2.0);
    }

    public bool TriggerSmash(int playerIndex)
    {
        if (_isGameOver || playerIndex is < 0 or > 1) return false;
        ref var p = ref _paddles[playerIndex];

        // First: if player holds a Magnet/Serve ball, release it immediately with high precision!
        bool released = false;
        for (int i = 0; i < _balls.Count; i++)
        {
            if (_balls[i].StuckToPlayer == playerIndex)
            {
                var b = _balls[i];
                ReleaseStuckBall(ref b, playerIndex, boosted: true);
                _balls[i] = b;
                released = true;
            }
        }
        if (released) return true;

        // Second: if Twin Laser is active & ready, also fire a manual volley!
        if (p.LaserTimer > 0 && p.LaserFireCooldown <= 0.06)
            FireTwinLasers(playerIndex);

        if (p.SmashCooldown > 0 || p.SmashEnergy < 35.0) return false;
        p.SmashEnergy = Math.Max(0.0, p.SmashEnergy - 35.0);
        p.SmashWindowTimer = 0.19; // generous 190ms Perfect Smash window
        p.SmashCooldown = 0.55;
        p.SmashQueued = true;
        Emit(PinballEventKind.SmashWhiff, p.X, p.Y, playerIndex, (int)p.SmashEnergy);
        return true;
    }

    // ==================== Direct Test / Tactical Helpers ====================

    public void ApplyPowerUp(int playerIndex, PinballPowerUpKind kind)
    {
        if (playerIndex is < 0 or > 1 || kind == PinballPowerUpKind.None) return;
        int rival = 1 - playerIndex;
        ref var me = ref _paddles[playerIndex];
        ref var opp = ref _paddles[rival];

        switch (kind)
        {
            case PinballPowerUpKind.MultiBall:
                SpawnMultiBalls(playerIndex);
                break;
            case PinballPowerUpKind.FlameSurge:
                for (int i = 0; i < _balls.Count; i++)
                {
                    var b = _balls[i];
                    if (b.LastOwner == playerIndex || _balls.Count == 1)
                    {
                        b.LastOwner = playerIndex;
                        b.FlameTimer = Math.Max(b.FlameTimer, 5.2);
                        b.PierceCharges = Math.Max(b.PierceCharges, 5);
                        BoostBallSpeed(ref b, 1.25, MaxFlameSpeed);
                        _balls[i] = b;
                    }
                }
                break;
            case PinballPowerUpKind.ExpandPaddle:
                me.ExpandTimer = Math.Max(me.ExpandTimer, 10.0);
                me.ShrinkTimer = 0;
                break;
            case PinballPowerUpKind.ShrinkOpponent:
                opp.ShrinkTimer = Math.Max(opp.ShrinkTimer, 8.0);
                opp.ExpandTimer = 0;
                break;
            case PinballPowerUpKind.EnergyShield:
                me.ShieldCharges = Math.Min(3, me.ShieldCharges + 2);
                me.ShieldTimer = Math.Max(me.ShieldTimer, 14.0);
                break;
            case PinballPowerUpKind.BrickRegen:
                RegenerateDefensiveBricks(playerIndex);
                break;
            case PinballPowerUpKind.TwinLaser:
                me.LaserTimer = Math.Max(me.LaserTimer, 7.5);
                me.LaserFireCooldown = 0.05;
                break;
            case PinballPowerUpKind.MagnetCatch:
                me.MagnetTimer = Math.Max(me.MagnetTimer, 10.0);
                break;
            case PinballPowerUpKind.GravityVortex:
                SpawnGravityVortex(playerIndex);
                break;
            case PinballPowerUpKind.TitanBall:
                for (int i = 0; i < _balls.Count; i++)
                {
                    var b = _balls[i];
                    if (b.LastOwner == playerIndex || i == 0)
                    {
                        b.TitanTimer = Math.Max(b.TitanTimer, 7.5);
                        _balls[i] = b;
                        break;
                    }
                }
                break;
            case PinballPowerUpKind.ChaosStorm:
                SpawnChaosStormBalls(playerIndex);
                break;
        }
        me.Score += 150;
        Emit(PinballEventKind.PowerUpCollect, me.X, me.Y, playerIndex, (int)kind);
    }

    public void SpawnBallForTest(double x, double y, double vx, double vy, int owner = 0, double flameTimer = 0, int pierce = 0)
    {
        _balls.Clear();
        _physAccumSec = 0;
        _balls.Add(new BallInternal
        {
            Id = _nextId++,
            X = x, Y = y, PrevX = x, PrevY = y,
            Vx = vx, Vy = vy,
            LastOwner = owner,
            FlameTimer = flameTimer,
            PierceCharges = pierce,
            StuckToPlayer = -1
        });
    }

    // ==================== Fixed 120Hz x 4-Substep Simulation Loop (Alpha Interpolated) ====================

    public void Tick(double dtSec)
    {
        if (_isGameOver || dtSec <= 0) return;
        double dt = Math.Min(dtSec, 0.05);
        _tickCount++;
        _elapsedSec += dt;

        if (!_suddenDeathAnnounced && _elapsedSec >= SuddenDeathTimeSec)
        {
            _suddenDeathAnnounced = true;
            Emit(PinballEventKind.SuddenDeath, ArenaWidth * 0.5, ArenaHeight * 0.5, -1, 1);
        }

        // Visual decay timers always advance smoothly even during Hit-Stop
        DecayTimers(dt);

        // Hit-Stop freeze (Perfect Smash impact punctuation!)
        if (_hitStopTimer > 0)
        {
            _hitStopTimer = Math.Max(0, _hitStopTimer - dt);
            CapturePreviousState();
            UpdatePaddles(dt * 0.35);
            return;
        }

        // Sudden death gentle speed escalation
        double speedFloor = BaseBallSpeed + Math.Min(150.0, _elapsedSec * 1.15)
            + (_elapsedSec >= SuddenDeathTimeSec ? Math.Min(140.0, (_elapsedSec - SuddenDeathTimeSec) * 4.5) : 0.0);

        _physAccumSec += dt;
        int maxSteps = 8;
        while (_physAccumSec >= FixedStepSec && maxSteps-- > 0 && !_isGameOver)
        {
            CapturePreviousState();
            double subDt = FixedStepSec / Substeps;
            for (int step = 0; step < Substeps; step++)
            {
                if (_isGameOver) break;
                UpdatePaddles(subDt);
                UpdateDynamicObstacles(subDt);
                UpdateVortexes(subDt);
                UpdateLasers(subDt);
                UpdatePowerUps(subDt);
                UpdateBalls(subDt, speedFloor);
                if (_balls.Count >= 2)
                    CollideBallsWithEachOther();
            }
            _physAccumSec -= FixedStepSec;
            // If Smash hit-stop just triggered mid-loop, halt remaining accumulated steps cleanly!
            if (_hitStopTimer > 0)
            {
                _physAccumSec = 0;
                break;
            }
        }
        if (_physAccumSec > FixedStepSec) _physAccumSec = FixedStepSec;

        // If all bricks are cleared on NeonMatrix/TwinFortress, gently respawn midfield wave after short delay
        if (_bricks.Count == 0 && _regenCooldown <= 0)
        {
            _regenCooldown = 4.0;
        }
        else if (_bricks.Count == 0 && _regenCooldown > 0)
        {
            _regenCooldown -= dt;
            if (_regenCooldown <= 0)
                SpawnBonusMidfieldWave();
        }
    }

    private void CapturePreviousState()
    {
        for (int p = 0; p < 2; p++)
        {
            _paddles[p].PrevX = _paddles[p].X;
            _paddles[p].PrevLungeOffset = _paddles[p].LungeOffset;
        }
        for (int i = 0; i < _balls.Count; i++)
        {
            var b = _balls[i];
            b.PrevX = b.X;
            b.PrevY = b.Y;
            _balls[i] = b;
        }
        for (int i = 0; i < _bricks.Count; i++)
        {
            if (_bricks[i].Kind == PinballBrickKind.Moving)
            {
                var br = _bricks[i];
                br.PrevX = br.X;
                _bricks[i] = br;
            }
        }
        for (int i = 0; i < _bumpers.Count; i++)
        {
            if (_bumpers[i].Kind == PinballBumperKind.Orbiting)
            {
                var bm = _bumpers[i];
                bm.PrevX = bm.X;
                _bumpers[i] = bm;
            }
        }
    }

    private void UpdateDynamicObstacles(double dt)
    {
        for (int i = 0; i < _bricks.Count; i++)
        {
            if (_bricks[i].Kind != PinballBrickKind.Moving) continue;
            var br = _bricks[i];
            br.X += br.MoveVx * dt;
            if (br.X <= br.MinX) { br.X = br.MinX; br.MoveVx = Math.Abs(br.MoveVx); }
            else if (br.X >= br.MaxX) { br.X = br.MaxX; br.MoveVx = -Math.Abs(br.MoveVx); }
            _bricks[i] = br;
        }

        for (int i = 0; i < _bumpers.Count; i++)
        {
            if (_bumpers[i].Kind != PinballBumperKind.Orbiting) continue;
            var bm = _bumpers[i];
            bm.X = Math.Clamp(bm.OriginX + Math.Sin(_elapsedSec * bm.OrbitFreq + bm.OrbitPhase) * bm.OrbitAmp,
                bm.Radius + 16, ArenaWidth - bm.Radius - 16);
            _bumpers[i] = bm;
        }
    }

    private void DecayTimers(double dt)
    {
        for (int p = 0; p < 2; p++)
        {
            ref var pad = ref _paddles[p];
            pad.SmashEnergy = Math.Min(100.0, pad.SmashEnergy + dt * 6.5);
            if (pad.SmashWindowTimer > 0) pad.SmashWindowTimer = Math.Max(0, pad.SmashWindowTimer - dt);
            if (pad.SmashCooldown > 0) pad.SmashCooldown = Math.Max(0, pad.SmashCooldown - dt);
            if (pad.ExpandTimer > 0) pad.ExpandTimer = Math.Max(0, pad.ExpandTimer - dt);
            if (pad.ShrinkTimer > 0) pad.ShrinkTimer = Math.Max(0, pad.ShrinkTimer - dt);
            if (pad.DamageInvulnTimer > 0) pad.DamageInvulnTimer = Math.Max(0, pad.DamageInvulnTimer - dt);
            if (pad.MagnetTimer > 0) pad.MagnetTimer = Math.Max(0, pad.MagnetTimer - dt);
            if (pad.ShieldTimer > 0)
            {
                pad.ShieldTimer = Math.Max(0, pad.ShieldTimer - dt);
                if (pad.ShieldTimer <= 0) pad.ShieldCharges = 0;
            }
            if (pad.LaserTimer > 0)
            {
                pad.LaserTimer = Math.Max(0, pad.LaserTimer - dt);
                pad.LaserFireCooldown -= dt;
                if (pad.LaserFireCooldown <= 0)
                    FireTwinLasers(p);
            }

            // Smooth smash lunge visual offset
            double targetLunge = pad.SmashWindowTimer > 0 ? (p == 0 ? -15.0 : 15.0) : 0.0;
            pad.LungeOffset += (targetLunge - pad.LungeOffset) * Math.Min(1.0, dt * 26.0);
        }

        for (int i = 0; i < _bricks.Count; i++)
        {
            if (_bricks[i].HitFlash > 0)
            {
                var br = _bricks[i];
                br.HitFlash = Math.Max(0, br.HitFlash - dt * 5.0);
                _bricks[i] = br;
            }
        }
        for (int i = 0; i < _bumpers.Count; i++)
        {
            if (_bumpers[i].Pulse > 0)
            {
                var bm = _bumpers[i];
                bm.Pulse = Math.Max(0, bm.Pulse - dt * 4.5);
                _bumpers[i] = bm;
            }
        }
        for (int i = 0; i < _slingshots.Count; i++)
        {
            if (_slingshots[i].Pulse > 0)
            {
                var sl = _slingshots[i];
                sl.Pulse = Math.Max(0, sl.Pulse - dt * 5.0);
                _slingshots[i] = sl;
            }
        }
        for (int i = 0; i < _portals.Count; i++)
        {
            if (_portals[i].Pulse > 0)
            {
                var pt = _portals[i];
                pt.Pulse = Math.Max(0, pt.Pulse - dt * 3.8);
                _portals[i] = pt;
            }
        }
        for (int i = 0; i < _boostPads.Count; i++)
        {
            if (_boostPads[i].Pulse > 0)
            {
                var bp = _boostPads[i];
                bp.Pulse = Math.Max(0, bp.Pulse - dt * 4.5);
                _boostPads[i] = bp;
            }
        }
    }

    private void UpdatePaddles(double dt)
    {
        for (int p = 0; p < 2; p++)
        {
            ref var pad = ref _paddles[p];
            double hw = GetPaddleHalfWidth(in pad);
            double minX = hw + 6.0;
            double maxX = ArenaWidth - hw - 6.0;
            double maxStep = MaxPaddleSpeed * pad.SpeedScale * dt;
            double prevX = pad.X;

            if (pad.HasTargetX)
            {
                double diff = Math.Clamp(pad.TargetX, minX, maxX) - pad.X;
                if (Math.Abs(diff) <= maxStep) pad.X += diff;
                else pad.X += Math.Sign(diff) * maxStep;
            }
            else if (Math.Abs(pad.MoveDir) > 0.01)
            {
                pad.X = Math.Clamp(pad.X + pad.MoveDir * maxStep, minX, maxX);
            }
            else
            {
                pad.X = Math.Clamp(pad.X, minX, maxX);
            }

            pad.Vx = dt > 1e-6 ? (pad.X - prevX) / dt : 0.0;
        }
    }

    private void UpdateVortexes(double dt)
    {
        for (int i = _vortexes.Count - 1; i >= 0; i--)
        {
            var v = _vortexes[i];
            v.Timer -= dt;
            if (v.Timer <= 0) _vortexes.RemoveAt(i);
            else _vortexes[i] = v;
        }
    }

    private void UpdateLasers(double dt)
    {
        for (int i = _lasers.Count - 1; i >= 0; i--)
        {
            var l = _lasers[i];
            l.Y += l.Vy * dt;

            if (l.Y < 8 || l.Y > ArenaHeight - 8)
            {
                _lasers.RemoveAt(i);
                continue;
            }

            // Laser vs Bricks
            bool hit = false;
            for (int b = _bricks.Count - 1; b >= 0; b--)
            {
                if (b >= _bricks.Count) continue;
                var br = _bricks[b];
                if (l.X >= br.X - 3 && l.X <= br.X + br.W + 3 && l.Y >= br.Y - 6 && l.Y <= br.Y + br.H + 6)
                {
                    DamageBrick(b, 1, l.Owner, isFlame: false);
                    hit = true;
                    break;
                }
            }
            if (hit)
            {
                _lasers.RemoveAt(i);
                continue;
            }

            // Laser vs Opponent Paddle -> knocks back Smash energy slightly + visual spark!
            int rival = 1 - l.Owner;
            ref var opp = ref _paddles[rival];
            double hw = GetPaddleHalfWidth(in opp);
            if (Math.Abs(l.X - opp.X) <= hw && Math.Abs(l.Y - (opp.Y + opp.LungeOffset)) <= PaddleHalfH + 6)
            {
                opp.SmashEnergy = Math.Max(0, opp.SmashEnergy - 8.0);
                _paddles[l.Owner].Score += 35;
                Emit(PinballEventKind.WallHit, l.X, l.Y, l.Owner, 1);
                _lasers.RemoveAt(i);
                continue;
            }

            _lasers[i] = l;
        }
    }

    private void UpdatePowerUps(double dt)
    {
        for (int i = _powerUps.Count - 1; i >= 0; i--)
        {
            var pu = _powerUps[i];
            pu.Y += pu.Vy * dt;

            if (pu.Y < -24 || pu.Y > ArenaHeight + 24)
            {
                _powerUps.RemoveAt(i);
                continue;
            }

            bool collected = false;
            // Paddle pickup
            for (int p = 0; p < 2; p++)
            {
                ref var pad = ref _paddles[p];
                double hw = GetPaddleHalfWidth(in pad);
                if (Math.Abs(pu.X - pad.X) <= hw + 15.0 && Math.Abs(pu.Y - (pad.Y + pad.LungeOffset)) <= PaddleHalfH + 15.0)
                {
                    ApplyPowerUp(p, pu.Kind);
                    collected = true;
                    break;
                }
            }

            // Mid-air ball pickup (rewards sharp aim!)
            if (!collected)
            {
                for (int b = 0; b < _balls.Count; b++)
                {
                    var ball = _balls[b];
                    if (ball.StuckToPlayer >= 0) continue;
                    double dx = ball.X - pu.X, dy = ball.Y - pu.Y;
                    double r = GetBallRadius(in ball) + 15.0;
                    if (dx * dx + dy * dy <= r * r)
                    {
                        ApplyPowerUp(ball.LastOwner, pu.Kind);
                        collected = true;
                        break;
                    }
                }
            }

            if (collected) _powerUps.RemoveAt(i);
            else _powerUps[i] = pu;
        }
    }

    private void UpdateBalls(double dt, double speedFloor)
    {
        for (int i = _balls.Count - 1; i >= 0; i--)
        {
            var b = _balls[i];
            if (b.FlameTimer > 0) b.FlameTimer = Math.Max(0, b.FlameTimer - dt);
            if (b.TitanTimer > 0) b.TitanTimer = Math.Max(0, b.TitanTimer - dt);
            if (b.PortalCooldown > 0) b.PortalCooldown = Math.Max(0, b.PortalCooldown - dt);
            if (b.BoostCooldown > 0) b.BoostCooldown = Math.Max(0, b.BoostCooldown - dt);

            // Magnet / Serve held ball
            if (b.StuckToPlayer is 0 or 1)
            {
                ref var holder = ref _paddles[b.StuckToPlayer];
                double hw = GetPaddleHalfWidth(in holder);
                double clampedOff = Math.Clamp(b.StuckOffsetX, -hw * 0.72, hw * 0.72);
                double r = GetBallRadius(in b);
                b.X = holder.X + clampedOff;
                b.Y = b.StuckToPlayer == 0
                    ? holder.Y + holder.LungeOffset - PaddleHalfH - r - 1.5
                    : holder.Y + holder.LungeOffset + PaddleHalfH + r + 1.5;
                b.StuckTimer -= dt;
                if (b.StuckTimer <= 0)
                    ReleaseStuckBall(ref b, b.StuckToPlayer, boosted: false);
                _balls[i] = b;
                continue;
            }

            // Apply Magnus curveball spin!
            if (Math.Abs(b.Spin) > 0.01)
            {
                double spd = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
                if (spd > 1.0)
                {
                    // Perpendicular acceleration proportional to spin
                    double nx = -b.Vy / spd;
                    double ny = b.Vx / spd;
                    double curveAcc = b.Spin * 260.0;
                    b.Vx += nx * curveAcc * dt;
                    b.Vy += ny * curveAcc * dt;
                    // Re-normalize speed so spin curves without energy explosion
                    double newSpd = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
                    if (newSpd > 1.0)
                    {
                        b.Vx = b.Vx / newSpd * spd;
                        b.Vy = b.Vy / newSpd * spd;
                    }
                }
                b.Spin *= Math.Max(0.0, 1.0 - dt * 1.45);
            }

            // Apply Gravity Vortex deflection
            for (int v = 0; v < _vortexes.Count; v++)
            {
                var vx = _vortexes[v];
                double dx = vx.X - b.X;
                double dy = vx.Y - b.Y;
                double distSq = dx * dx + dy * dy;
                double maxR = vx.Radius * 2.15;
                if (distSq > 64.0 && distSq < maxR * maxR)
                {
                    double dist = Math.Sqrt(distSq);
                    double falloff = 1.0 - dist / maxR;
                    double nx = dx / dist, ny = dy / dist;
                    // Swirl tangential + mild radial pull so ball curves dramatically without getting stuck
                    double pull = 340.0 * falloff * dt;
                    double swirl = 420.0 * falloff * dt;
                    b.Vx += (nx * pull - ny * swirl);
                    b.Vy += (ny * pull + nx * swirl);
                }
            }

            // Advance position
            b.X += b.Vx * dt;
            b.Y += b.Vy * dt;
            double radius = GetBallRadius(in b);

            // Side wall collisions
            if (b.X < radius)
            {
                b.X = radius;
                if (b.Vx < 0) b.Vx = -b.Vx;
                b.Spin *= 0.65;
                Emit(PinballEventKind.WallHit, b.X, b.Y, b.LastOwner, 0);
            }
            else if (b.X > ArenaWidth - radius)
            {
                b.X = ArenaWidth - radius;
                if (b.Vx > 0) b.Vx = -b.Vx;
                b.Spin *= 0.65;
                Emit(PinballEventKind.WallHit, b.X, b.Y, b.LastOwner, 0);
            }

            // Slingshot, Bumper, Portal, BoostPad & Brick interactions
            CollideBallWithSlingshots(ref b, radius);
            CollideBallWithBumpers(ref b, radius);
            CheckBallWarpPortals(ref b, radius);
            CheckBallBoostPads(ref b, radius);
            CollideBallWithBricks(ref b, radius);

            // Paddle collisions (Bottom = P0, Top = P1)
            CollideBallWithPaddle(ref b, radius, playerIndex: 0);
            CollideBallWithPaddle(ref b, radius, playerIndex: 1);

            // Keep speed within healthy playable envelope & prevent horizontal stalemate
            EnforceBallSpeedAndAngle(ref b, speedFloor);

            // Goal line checks (Bottom = P0 goal, Top = P1 goal)
            if (b.Y > ArenaHeight - radius)
            {
                if (TryShieldBounce(ref b, playerIndex: 0, radius))
                {
                    _balls[i] = b;
                    continue;
                }
                _balls.RemoveAt(i);
                HandleGoalLeak(leakedPlayer: 0, b.X, ArenaHeight - 8);
                continue;
            }
            if (b.Y < radius)
            {
                if (TryShieldBounce(ref b, playerIndex: 1, radius))
                {
                    _balls[i] = b;
                    continue;
                }
                _balls.RemoveAt(i);
                HandleGoalLeak(leakedPlayer: 1, b.X, 8);
                continue;
            }

            _balls[i] = b;
        }
    }

    private void CollideBallsWithEachOther()
    {
        int n = _balls.Count;
        int clashEvents = 0;
        for (int i = 0; i < n; i++)
        {
            var a = _balls[i];
            if (a.StuckToPlayer >= 0) continue;
            double ra = GetBallRadius(in a);

            for (int j = i + 1; j < n; j++)
            {
                var b = _balls[j];
                if (b.StuckToPlayer >= 0) continue;
                double rb = GetBallRadius(in b);
                double minD = ra + rb;
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double distSq = dx * dx + dy * dy;
                if (distSq >= minD * minD || distSq < 1e-8) continue;

                double dist = Math.Sqrt(distSq);
                double nx = dx / dist;
                double ny = dy / dist;
                double overlap = (minD - dist) * 0.5 + 0.15;
                a.X = Math.Clamp(a.X - nx * overlap, ra, ArenaWidth - ra);
                a.Y = Math.Clamp(a.Y - ny * overlap, ra + 2, ArenaHeight - ra - 2);
                b.X = Math.Clamp(b.X + nx * overlap, rb, ArenaWidth - rb);
                b.Y = Math.Clamp(b.Y + ny * overlap, rb + 2, ArenaHeight - rb - 2);

                // Elastic impulse (Titan ball has 2.4x mass!)
                double invMa = a.TitanTimer > 0 ? 1.0 / 2.4 : 1.0;
                double invMb = b.TitanTimer > 0 ? 1.0 / 2.4 : 1.0;
                double rvx = b.Vx - a.Vx;
                double rvy = b.Vy - a.Vy;
                double velAlongNormal = rvx * nx + rvy * ny;
                if (velAlongNormal < 0)
                {
                    const double restitution = 1.02;
                    double jImp = -(1.0 + restitution) * velAlongNormal / (invMa + invMb);
                    a.Vx -= jImp * invMa * nx;
                    a.Vy -= jImp * invMa * ny;
                    b.Vx += jImp * invMb * nx;
                    b.Vy += jImp * invMb * ny;
                    if (clashEvents < 3)
                    {
                        clashEvents++;
                        Emit(PinballEventKind.BallClash, (a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5, a.LastOwner, n);
                    }
                }
                _balls[j] = b;
            }
            _balls[i] = a;
        }
    }

    private void CollideBallWithSlingshots(ref BallInternal b, double r)
    {
        for (int s = 0; s < _slingshots.Count; s++)
        {
            var sl = _slingshots[s];
            double abx = sl.X2 - sl.X1, aby = sl.Y2 - sl.Y1;
            double abLenSq = abx * abx + aby * aby;
            if (abLenSq < 1e-6) continue;
            double t = Math.Clamp(((b.X - sl.X1) * abx + (b.Y - sl.Y1) * aby) / abLenSq, 0.0, 1.0);
            double cx = sl.X1 + abx * t;
            double cy = sl.Y1 + aby * t;
            double dx = b.X - cx, dy = b.Y - cy;
            double distSq = dx * dx + dy * dy;
            double minD = r + 5.0;
            if (distSq < minD * minD)
            {
                double dist = Math.Sqrt(Math.Max(1e-6, distSq));
                double nx = dist > 1e-3 ? dx / dist : sl.Nx;
                double ny = dist > 1e-3 ? dy / dist : sl.Ny;
                b.X = cx + nx * (minD + 0.5);
                b.Y = cy + ny * (minD + 0.5);
                double vn = b.Vx * nx + b.Vy * ny;
                if (vn < 0)
                {
                    b.Vx -= 2.0 * vn * nx;
                    b.Vy -= 2.0 * vn * ny;
                    BoostBallSpeed(ref b, 1.12, MaxNormalSpeed);
                    sl.Pulse = 1.0;
                    _slingshots[s] = sl;
                    AddCombo(b.LastOwner, 45);
                    Emit(PinballEventKind.SlingshotHit, cx, cy, b.LastOwner, _paddles[b.LastOwner].Combo, nx, ny);
                }
            }
        }
    }

    private void CollideBallWithBumpers(ref BallInternal b, double r)
    {
        for (int k = 0; k < _bumpers.Count; k++)
        {
            var bm = _bumpers[k];
            double dx = b.X - bm.X;
            double dy = b.Y - bm.Y;
            double minD = r + bm.Radius;
            double distSq = dx * dx + dy * dy;
            if (distSq < minD * minD)
            {
                double dist = Math.Sqrt(Math.Max(1e-6, distSq));
                double nx = dx / dist;
                double ny = dy / dist;
                b.X = bm.X + nx * (minD + 0.6);
                b.Y = bm.Y + ny * (minD + 0.6);

                double spd = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
                double vn = b.Vx * nx + b.Vy * ny;
                if (vn < 0)
                {
                    b.Vx -= 2.0 * vn * nx;
                    b.Vy -= 2.0 * vn * ny;
                }
                else
                {
                    b.Vx = nx * spd;
                    b.Vy = ny * spd;
                }

                // Elastic Bumper Rocket Kick! Turbo bumpers rocket-boost 1.42x + brief flame trail!
                bool isTurbo = bm.Kind == PinballBumperKind.Turbo;
                double boostFactor = isTurbo ? 1.42 : bm.Kind == PinballBumperKind.Orbiting ? 1.28 : 1.22;
                double capSpeed = isTurbo ? MaxFlameSpeed : (b.FlameTimer > 0 ? MaxFlameSpeed : MaxNormalSpeed);
                BoostBallSpeed(ref b, boostFactor, capSpeed);
                if (isTurbo)
                {
                    b.FlameTimer = Math.Max(b.FlameTimer, 1.25);
                    b.PierceCharges = Math.Max(b.PierceCharges, 1);
                }

                bm.Pulse = 1.0;
                _bumpers[k] = bm;

                ref var owner = ref _paddles[b.LastOwner];
                owner.SmashEnergy = Math.Min(100.0, owner.SmashEnergy + (isTurbo ? 20.0 : 15.0));
                AddCombo(b.LastOwner, isTurbo ? 135 : 85);
                Emit(isTurbo ? PinballEventKind.TurboBumperHit : PinballEventKind.BumperHit,
                    bm.X, bm.Y, b.LastOwner, owner.Combo, nx, ny);
            }
        }
    }

    private void CheckBallWarpPortals(ref BallInternal b, double r)
    {
        if (b.PortalCooldown > 0 || _portals.Count < 2) return;
        for (int i = 0; i < _portals.Count; i++)
        {
            var src = _portals[i];
            double dx = b.X - src.X, dy = b.Y - src.Y;
            double hitR = src.Radius + r * 0.35;
            if (dx * dx + dy * dy > hitR * hitR) continue;

            // Find partner portal with matching PairId
            for (int j = 0; j < _portals.Count; j++)
            {
                if (j == i || _portals[j].PairId != src.PairId) continue;
                var dst = _portals[j];
                double spd = Math.Max(BaseBallSpeed, Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy));
                double nx = b.Vx / spd, ny = b.Vy / spd;
                b.X = Math.Clamp(dst.X + nx * (dst.Radius + r + 3.0), r + 4, ArenaWidth - r - 4);
                b.Y = Math.Clamp(dst.Y + ny * (dst.Radius + r + 3.0), r + 60, ArenaHeight - r - 60);
                b.PrevX = b.X;
                b.PrevY = b.Y;
                BoostBallSpeed(ref b, 1.22, MaxFlameSpeed);
                b.PortalCooldown = 0.42;
                src.Pulse = 1.0; _portals[i] = src;
                dst.Pulse = 1.0; _portals[j] = dst;
                Emit(PinballEventKind.PortalWarp, src.X, src.Y, b.LastOwner, src.ColorIdx, dst.X, dst.Y);
                return;
            }
        }
    }

    private void CheckBallBoostPads(ref BallInternal b, double r)
    {
        if (b.BoostCooldown > 0) return;
        for (int i = 0; i < _boostPads.Count; i++)
        {
            var bp = _boostPads[i];
            if (b.X + r < bp.X || b.X - r > bp.X + bp.W || b.Y + r < bp.Y || b.Y - r > bp.Y + bp.H) continue;
            BoostBallSpeed(ref b, 1.30, MaxFlameSpeed);
            b.BoostCooldown = 0.35;
            bp.Pulse = 1.0;
            _boostPads[i] = bp;
            AddCombo(b.LastOwner, 50);
            Emit(PinballEventKind.BoostPadHit, bp.X + bp.W * 0.5, bp.Y + bp.H * 0.5, b.LastOwner, 1, b.Vx, b.Vy);
            return;
        }
    }

    private void CollideBallWithBricks(ref BallInternal b, double r)
    {
        for (int k = _bricks.Count - 1; k >= 0; k--)
        {
            if (k >= _bricks.Count) continue;
            var br = _bricks[k];
            double cx = Math.Clamp(b.X, br.X, br.X + br.W);
            double cy = Math.Clamp(b.Y, br.Y, br.Y + br.H);
            double dx = b.X - cx;
            double dy = b.Y - cy;
            double distSq = dx * dx + dy * dy;
            if (distSq >= r * r) continue;

            bool isPiercingFlame = b.FlameTimer > 0 && b.PierceCharges > 0;
            bool isTitan = b.TitanTimer > 0;
            int dmg = isPiercingFlame || isTitan ? 2 : 1;

            bool destroyed = DamageBrick(k, dmg, b.LastOwner, isPiercingFlame);
            if (isPiercingFlame)
            {
                b.PierceCharges = Math.Max(0, b.PierceCharges - 1);
                if (destroyed)
                {
                    // Piercing fireball smashes straight through without losing momentum!
                    continue;
                }
            }

            // Compute reflection normal
            double nx, ny;
            if (distSq > 1e-6)
            {
                double dist = Math.Sqrt(distSq);
                nx = dx / dist;
                ny = dy / dist;
                b.X = cx + nx * (r + 0.4);
                b.Y = cy + ny * (r + 0.4);
            }
            else
            {
                // Center penetrated rect: choose minimum penetration axis
                double leftPen = Math.Abs(b.X - br.X);
                double rightPen = Math.Abs((br.X + br.W) - b.X);
                double topPen = Math.Abs(b.Y - br.Y);
                double botPen = Math.Abs((br.Y + br.H) - b.Y);
                double minPen = Math.Min(Math.Min(leftPen, rightPen), Math.Min(topPen, botPen));
                if (minPen == leftPen) { nx = -1; ny = 0; b.X = br.X - r - 0.4; }
                else if (minPen == rightPen) { nx = 1; ny = 0; b.X = br.X + br.W + r + 0.4; }
                else if (minPen == topPen) { nx = 0; ny = -1; b.Y = br.Y - r - 0.4; }
                else { nx = 0; ny = 1; b.Y = br.Y + br.H + r + 0.4; }
            }

            double vn = b.Vx * nx + b.Vy * ny;
            if (vn < 0)
            {
                b.Vx -= 2.0 * vn * nx;
                b.Vy -= 2.0 * vn * ny;
            }
            break; // one solid brick bounce per substep for rock-solid determinism
        }
    }

    private bool DamageBrick(int idx, int damage, int ownerPlayer, bool isFlame)
    {
        if ((uint)idx >= (uint)_bricks.Count) return false;
        var br = _bricks[idx];
        br.Hp -= damage;
        br.HitFlash = 1.0;
        double cx = br.X + br.W * 0.5;
        double cy = br.Y + br.H * 0.5;

        if (br.Hp <= 0)
        {
            _bricks.RemoveAt(idx);
            ref var owner = ref _paddles[ownerPlayer];
            owner.SmashEnergy = Math.Min(100.0, owner.SmashEnergy + (isFlame ? 6.0 : 10.0));
            AddCombo(ownerPlayer, br.Kind is PinballBrickKind.Armor or PinballBrickKind.Moving ? 160 : 100);
            Emit(PinballEventKind.BrickBreak, cx, cy, ownerPlayer, br.ColorIdx);

            // Special brick triggers!
            if (br.Kind == PinballBrickKind.Bomb)
            {
                TriggerBombBrickExplosion(cx, cy, ownerPlayer);
            }
            else if (br.Kind == PinballBrickKind.Prism)
            {
                TriggerPrismBallSplit(cx, cy, ownerPlayer);
            }

            // Power-up drop roll (100% for PowerCore & Moving, ~24% for others)
            bool drop = br.Kind is PinballBrickKind.PowerCore or PinballBrickKind.Moving || _rng.NextDouble() < 0.24;
            if (drop && _powerUps.Count < 4)
                SpawnRandomPowerUp(cx, cy, ownerPlayer);
            return true;
        }
        else
        {
            _bricks[idx] = br;
            Emit(PinballEventKind.BrickHit, cx, cy, ownerPlayer, br.ColorIdx);
            return false;
        }
    }

    private void TriggerBombBrickExplosion(double cx, double cy, int ownerPlayer)
    {
        const double blastRadius = 118.0;
        Emit(PinballEventKind.BombExplosion, cx, cy, ownerPlayer, 1);

        // Chain-damage all bricks within blast radius (re-entrancy safe for nested Bomb chains!)
        for (int k = _bricks.Count - 1; k >= 0; k--)
        {
            if (k >= _bricks.Count) continue;
            var nb = _bricks[k];
            double bx = nb.X + nb.W * 0.5, by = nb.Y + nb.H * 0.5;
            double dx = bx - cx, dy = by - cy;
            if (dx * dx + dy * dy <= blastRadius * blastRadius)
                DamageBrick(k, 2, ownerPlayer, isFlame: true);
        }

        // Shockwave blasts nearby balls violently outward!
        for (int i = 0; i < _balls.Count; i++)
        {
            var b = _balls[i];
            if (b.StuckToPlayer >= 0) continue;
            double dx = b.X - cx, dy = b.Y - cy;
            double distSq = dx * dx + dy * dy;
            if (distSq > 1.0 && distSq <= (blastRadius * 1.35) * (blastRadius * 1.35))
            {
                double dist = Math.Sqrt(distSq);
                double spd = Math.Min(MaxFlameSpeed, Math.Max(BaseBallSpeed * 1.25, Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy) * 1.28));
                b.Vx = dx / dist * spd;
                b.Vy = dy / dist * spd;
                _balls[i] = b;
            }
        }
    }

    private void TriggerPrismBallSplit(double cx, double cy, int ownerPlayer)
    {
        if (_balls.Count >= MaxSimultaneousBalls) return;
        double baseAng = ownerPlayer == 0 ? -Math.PI * 0.5 : Math.PI * 0.5;
        double spd = BaseBallSpeed * 1.12;
        if (_balls.Count > 0)
        {
            var src = _balls[0];
            double bestDist = double.MaxValue;
            for (int i = 0; i < _balls.Count; i++)
            {
                double d = (_balls[i].X - cx) * (_balls[i].X - cx) + (_balls[i].Y - cy) * (_balls[i].Y - cy);
                if (d < bestDist) { bestDist = d; src = _balls[i]; }
            }
            spd = Math.Max(BaseBallSpeed * 1.08, Math.Sqrt(src.Vx * src.Vx + src.Vy * src.Vy));
            baseAng = Math.Atan2(src.Vy, src.Vx);
        }

        double a = baseAng + (_rng.Next(2) == 0 ? 0.38 : -0.38);
        double vx = Math.Cos(a) * spd;
        double vy = Math.Sin(a) * spd;
        if (Math.Abs(vy) < spd * 0.32) vy = (ownerPlayer == 0 ? -1.0 : 1.0) * spd * 0.52;
        double bx = Math.Clamp(cx + Math.Cos(a) * 14, BaseBallRadius + 8, ArenaWidth - BaseBallRadius - 8);
        double by = Math.Clamp(cy + Math.Sin(a) * 14, 95, ArenaHeight - 95);
        _balls.Add(new BallInternal
        {
            Id = _nextId++,
            X = bx, Y = by, PrevX = bx, PrevY = by,
            Vx = vx, Vy = vy,
            LastOwner = ownerPlayer,
            StuckToPlayer = -1
        });
        Emit(PinballEventKind.PrismSplit, cx, cy, ownerPlayer, _balls.Count);
    }

    private void CollideBallWithPaddle(ref BallInternal b, double r, int playerIndex)
    {
        // P0 is Bottom (intercepts Vy > 0), P1 is Top (intercepts Vy < 0)
        if (playerIndex == 0 && b.Vy <= 0) return;
        if (playerIndex == 1 && b.Vy >= 0) return;

        ref var pad = ref _paddles[playerIndex];
        double hw = GetPaddleHalfWidth(in pad);
        double py = pad.Y + pad.LungeOffset;
        double left = pad.X - hw;
        double right = pad.X + hw;
        double top = py - PaddleHalfH;
        double bot = py + PaddleHalfH;

        double cx = Math.Clamp(b.X, left, right);
        double cy = Math.Clamp(b.Y, top, bot);
        double dx = b.X - cx;
        double dy = b.Y - cy;
        if (dx * dx + dy * dy > r * r) return;

        // Place ball cleanly outside paddle front face
        b.Y = playerIndex == 0 ? top - r - 0.5 : bot + r + 0.5;
        b.LastOwner = playerIndex;

        // Cut angle from hit offset [-1, +1] -> max ±62°
        double hitOffset = Math.Clamp((b.X - pad.X) / (hw + r * 0.5), -1.0, 1.0);
        double maxAngle = 62.0 * Math.PI / 180.0;
        double angle = hitOffset * maxAngle;

        double curSpeed = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
        double newSpeed = Math.Min(MaxNormalSpeed, Math.Max(curSpeed * 1.035, BaseBallSpeed));

        // Paddle English (spin from lateral paddle movement — clamped so fast mouse tracking stays controllable!)
        b.Spin = Math.Clamp(pad.Vx * 0.0018 + hitOffset * 0.25, -1.65, 1.65);

        // PERFECT SMASH CHECK!
        if (pad.SmashWindowTimer > 0)
        {
            pad.SmashWindowTimer = 0;
            pad.SmashQueued = false;
            // Only trigger brief crisp 30ms hit-stop for enabled players (prevents AI Smash freezing user's view!)
            if ((HitStopPlayerMask & (1 << playerIndex)) != 0)
                _hitStopTimer = 0.030;
            b.FlameTimer = Math.Max(b.FlameTimer, 2.85);
            b.PierceCharges = Math.Max(b.PierceCharges, 4);
            newSpeed = Math.Min(MaxFlameSpeed, Math.Max(curSpeed * 1.42, 710.0));
            b.Vx = Math.Sin(angle) * newSpeed;
            b.Vy = (playerIndex == 0 ? -1.0 : 1.0) * Math.Cos(angle) * newSpeed;
            AddCombo(playerIndex, 180);
            Emit(PinballEventKind.PerfectSmash, b.X, py, playerIndex, pad.Combo, b.Vx, b.Vy);
            return;
        }

        // MAGNET CATCH CHECK!
        if (pad.MagnetTimer > 0 && !HasStuckBall(playerIndex))
        {
            b.StuckToPlayer = playerIndex;
            b.StuckOffsetX = b.X - pad.X;
            b.StuckTimer = 1.15;
            b.Vx = Math.Sin(angle) * newSpeed;
            b.Vy = (playerIndex == 0 ? -1.0 : 1.0) * Math.Cos(angle) * newSpeed;
            Emit(PinballEventKind.PaddleHit, b.X, py, playerIndex, 1);
            return;
        }

        b.Vx = Math.Sin(angle) * newSpeed;
        b.Vy = (playerIndex == 0 ? -1.0 : 1.0) * Math.Cos(angle) * newSpeed;
        pad.SmashEnergy = Math.Min(100.0, pad.SmashEnergy + 16.0);
        // Reset rival combo when we cleanly return their attack
        _paddles[1 - playerIndex].Combo = 0;
        Emit(PinballEventKind.PaddleHit, b.X, py, playerIndex, 0, b.Vx, b.Vy);
    }

    private bool TryShieldBounce(ref BallInternal b, int playerIndex, double r)
    {
        ref var pad = ref _paddles[playerIndex];
        if (pad.ShieldCharges <= 0) return false;
        pad.ShieldCharges--;
        if (pad.ShieldCharges <= 0) pad.ShieldTimer = 0;

        b.Y = playerIndex == 0 ? ArenaHeight - r - 2.0 : r + 2.0;
        b.Vy = playerIndex == 0 ? -Math.Abs(b.Vy) : Math.Abs(b.Vy);
        b.LastOwner = playerIndex;
        BoostBallSpeed(ref b, 1.15, MaxNormalSpeed);
        Emit(PinballEventKind.ShieldBlock, b.X, b.Y, playerIndex, pad.ShieldCharges);
        return true;
    }

    private void HandleGoalLeak(int leakedPlayer, double x, double y)
    {
        int scorer = 1 - leakedPlayer;
        ref var victim = ref _paddles[leakedPlayer];
        ref var attacker = ref _paddles[scorer];

        if (victim.DamageInvulnTimer <= 0)
        {
            victim.Hp = Math.Max(0, victim.Hp - 1);
            victim.DamageInvulnTimer = 0.85; // protects against 20-ball simultaneous leak wipeout
            victim.Combo = 0;
            attacker.Score += 350;
            Emit(PinballEventKind.GoalScored, x, y, leakedPlayer, victim.Hp);

            if (victim.Hp <= 0)
            {
                _isGameOver = true;
                _winnerPlayer = scorer;
                GameEnded?.Invoke(scorer);
                return;
            }
        }

        // If no balls remain on arena, serve a fresh ball from the player who just conceded!
        if (_balls.Count == 0 && !_isGameOver)
            SpawnServeBall(serverPlayer: leakedPlayer, serveDelaySec: 0.72);
    }

    // ==================== Power-Up Helpers ====================

    private void SpawnRandomPowerUp(double x, double y, int targetPlayer)
    {
        int maxKind = _config.EnableExtendedPowerUps ? 11 : 6;
        var kind = (PinballPowerUpKind)_rng.Next(1, maxKind + 1);
        double vy = targetPlayer == 0 ? 155.0 : -155.0;
        _powerUps.Add(new PowerUpInternal
        {
            Id = _nextId++,
            X = Math.Clamp(x, 28, ArenaWidth - 28),
            Y = y,
            Vy = vy,
            Kind = kind,
            TargetPlayer = targetPlayer
        });
        Emit(PinballEventKind.PowerUpSpawn, x, y, targetPlayer, (int)kind);
    }

    private void SpawnMultiBalls(int owner)
    {
        if (_balls.Count == 0)
        {
            SpawnServeBall(owner, 0.2);
            return;
        }
        // Escalate progressively through 3 -> 5 -> 9 -> 12 -> 20 balls for glorious pinball chaos!
        int targetCount = MultiBallTiers[^1];
        for (int t = 0; t < MultiBallTiers.Length; t++)
        {
            if (_balls.Count < MultiBallTiers[t])
            {
                targetCount = MultiBallTiers[t];
                break;
            }
        }
        targetCount = Math.Min(MaxSimultaneousBalls, Math.Max(targetCount, _balls.Count + 2));
        SpawnBallsUpToTarget(owner, targetCount, centerEruption: false);
    }

    private void SpawnChaosStormBalls(int owner)
    {
        if (_balls.Count == 0)
            SpawnServeBall(owner, 0.1);
        // Jumps straight into massive 9 -> 12 -> 20 ball pinball mayhem!
        int targetCount = _balls.Count < 9 ? 9
            : _balls.Count < 12 ? 12
            : 20;
        SpawnBallsUpToTarget(owner, Math.Min(MaxSimultaneousBalls, targetCount), centerEruption: true);
    }

    private void SpawnBallsUpToTarget(int owner, int targetCount, bool centerEruption)
    {
        int toSpawn = Math.Max(0, Math.Min(MaxSimultaneousBalls, targetCount) - _balls.Count);
        if (toSpawn <= 0) return;

        // Release any stuck ball first so it joins the storm
        for (int i = 0; i < _balls.Count; i++)
        {
            if (_balls[i].StuckToPlayer >= 0)
            {
                var st = _balls[i];
                ReleaseStuckBall(ref st, st.StuckToPlayer, boosted: true);
                _balls[i] = st;
            }
        }

        var src = _balls[0];
        double originX = centerEruption ? ArenaWidth * 0.5 : src.X;
        double originY = centerEruption ? ArenaHeight * 0.5 : src.Y;
        double spd = Math.Max(BaseBallSpeed * 1.05, Math.Sqrt(src.Vx * src.Vx + src.Vy * src.Vy));

        for (int k = 0; k < toSpawn; k++)
        {
            double frac = (k + 0.5) / toSpawn;
            double ang = centerEruption
                ? frac * Math.PI * 2.0 + (_rng.NextDouble() - 0.5) * 0.25
                : (owner == 0 ? -Math.PI * 0.5 : Math.PI * 0.5) + (frac - 0.5) * 1.95;
            double vx = Math.Cos(ang) * spd;
            double vy = Math.Sin(ang) * spd;
            if (Math.Abs(vy) < spd * 0.32)
                vy = (owner == 0 ? -1.0 : 1.0) * spd * 0.52;

            // Slight ring offset prevents initial zero-distance overlap
            double ringR = 14.0 + (k % 3) * 10.0;
            double bx = Math.Clamp(originX + Math.Cos(ang) * ringR, BaseBallRadius + 8, ArenaWidth - BaseBallRadius - 8);
            double by = Math.Clamp(originY + Math.Sin(ang) * ringR, 95, ArenaHeight - 95);

            _balls.Add(new BallInternal
            {
                Id = _nextId++,
                X = bx, Y = by,
                PrevX = bx, PrevY = by,
                Vx = vx, Vy = vy,
                LastOwner = owner,
                FlameTimer = src.FlameTimer > 0.5 ? src.FlameTimer * 0.65 : 0,
                PierceCharges = src.FlameTimer > 0.5 ? Math.Max(1, src.PierceCharges - 1) : 0,
                StuckToPlayer = -1
            });
        }

        Emit(PinballEventKind.MultiBallSurge, originX, originY, owner, _balls.Count);
    }

    private void RegenerateDefensiveBricks(int owner)
    {
        // Rebuild a defensive neon shield row in front of owner's half!
        double rowY = owner == 0 ? ArenaHeight - 220.0 : 198.0;
        const int cols = 7;
        const double bw = 64.0;
        const double bh = 20.0;
        const double gap = 10.0;
        double startX = (ArenaWidth - (cols * bw + (cols - 1) * gap)) * 0.5;
        int added = 0;

        for (int c = 0; c < cols; c++)
        {
            double bx = startX + c * (bw + gap);
            bool occupied = false;
            for (int k = 0; k < _bricks.Count; k++)
            {
                var ex = _bricks[k];
                if (bx < ex.X + ex.W + 2 && bx + bw + 2 > ex.X && rowY < ex.Y + ex.H + 2 && rowY + bh + 2 > ex.Y)
                {
                    occupied = true;
                    break;
                }
            }
            if (!occupied)
            {
                var kind = c == 3 ? PinballBrickKind.PowerCore : PinballBrickKind.Normal;
                AddBrick(bx, rowY, bw, bh, kind, 1, owner == 0 ? 1 : 5);
                added++;
            }
        }
        Emit(PinballEventKind.BrickRegenWave, ArenaWidth * 0.5, rowY + bh * 0.5, owner, added);
    }

    private void FireTwinLasers(int playerIndex)
    {
        ref var pad = ref _paddles[playerIndex];
        pad.LaserFireCooldown = 0.42;
        double hw = GetPaddleHalfWidth(in pad);
        double y = playerIndex == 0 ? pad.Y - PaddleHalfH - 8 : pad.Y + PaddleHalfH + 8;
        double vy = playerIndex == 0 ? -820.0 : 820.0;
        _lasers.Add(new LaserInternal { Id = _nextId++, X = pad.X - hw * 0.78, Y = y, Vy = vy, Owner = playerIndex });
        _lasers.Add(new LaserInternal { Id = _nextId++, X = pad.X + hw * 0.78, Y = y, Vy = vy, Owner = playerIndex });
        Emit(PinballEventKind.LaserFire, pad.X, y, playerIndex, 2);
    }

    private void SpawnGravityVortex(int caster)
    {
        // Place swirling black hole inside opponent's midfield zone
        double vx = 175.0 + _rng.NextDouble() * 250.0;
        double vy = caster == 0 ? 250.0 + _rng.NextDouble() * 90.0 : ArenaHeight - 250.0 - _rng.NextDouble() * 90.0;
        if (_vortexes.Count >= 2) _vortexes.RemoveAt(0);
        _vortexes.Add(new VortexInternal
        {
            X = vx, Y = vy,
            Radius = 64.0,
            Timer = 5.8,
            CasterPlayer = caster
        });
        Emit(PinballEventKind.VortexSpawn, vx, vy, caster, 1);
    }

    private void SpawnBonusMidfieldWave()
    {
        const int cols = 6;
        const double bw = 64.0, bh = 22.0, gap = 12.0;
        double startX = (ArenaWidth - (cols * bw + (cols - 1) * gap)) * 0.5;
        for (int c = 0; c < cols; c++)
        {
            var kind = (c == 1 || c == 4) ? PinballBrickKind.PowerCore : PinballBrickKind.Normal;
            AddBrick(startX + c * (bw + gap), ArenaHeight * 0.5 - bh * 0.5, bw, bh, kind, 1, c % 6);
        }
        Emit(PinballEventKind.BrickRegenWave, ArenaWidth * 0.5, ArenaHeight * 0.5, -1, cols);
    }

    private void SpawnServeBall(int serverPlayer, double serveDelaySec)
    {
        ref var pad = ref _paddles[serverPlayer];
        double r = BaseBallRadius;
        double sy = serverPlayer == 0 ? pad.Y - PaddleHalfH - r - 2 : pad.Y + PaddleHalfH + r + 2;
        _balls.Add(new BallInternal
        {
            Id = _nextId++,
            X = pad.X,
            Y = sy,
            PrevX = pad.X,
            PrevY = sy,
            Vx = 0, Vy = 0,
            LastOwner = serverPlayer,
            StuckToPlayer = serverPlayer,
            StuckOffsetX = 0,
            StuckTimer = serveDelaySec
        });
    }

    private void ReleaseStuckBall(ref BallInternal b, int playerIndex, bool boosted)
    {
        ref var pad = ref _paddles[playerIndex];
        double hw = GetPaddleHalfWidth(in pad);
        double offset = Math.Clamp(b.StuckOffsetX / Math.Max(1.0, hw), -0.85, 0.85);
        double angle = offset * 0.85 + (_rng.NextDouble() - 0.5) * 0.14;
        double speed = boosted ? BaseBallSpeed * 1.24 : BaseBallSpeed * 1.04;
        b.Vx = Math.Sin(angle) * speed;
        b.Vy = (playerIndex == 0 ? -1.0 : 1.0) * Math.Cos(angle) * speed;
        b.StuckToPlayer = -1;
        b.StuckTimer = 0;
        b.LastOwner = playerIndex;
        Emit(PinballEventKind.PaddleHit, b.X, pad.Y, playerIndex, boosted ? 2 : 0, b.Vx, b.Vy);
    }

    private bool HasStuckBall(int playerIndex)
    {
        for (int i = 0; i < _balls.Count; i++)
            if (_balls[i].StuckToPlayer == playerIndex) return true;
        return false;
    }

    private void AddCombo(int playerIndex, int basePoints)
    {
        if (playerIndex is < 0 or > 1) return;
        ref var p = ref _paddles[playerIndex];
        p.Combo++;
        if (p.Combo > p.MaxCombo) p.MaxCombo = p.Combo;
        double mult = 1.0 + Math.Min(3.0, (p.Combo - 1) * 0.25);
        p.Score += (int)(basePoints * mult);
    }

    private static void BoostBallSpeed(ref BallInternal b, double factor, double maxSpeed)
    {
        double spd = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
        if (spd < 1.0) return;
        double next = Math.Min(maxSpeed, spd * factor);
        b.Vx = b.Vx / spd * next;
        b.Vy = b.Vy / spd * next;
    }

    private static void EnforceBallSpeedAndAngle(ref BallInternal b, double speedFloor)
    {
        double spd = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
        double maxSpd = b.FlameTimer > 0 ? MaxFlameSpeed : MaxNormalSpeed;
        double targetSpd = Math.Clamp(spd, speedFloor, maxSpd);
        if (spd < 1.0)
        {
            b.Vx = 80.0;
            b.Vy = -targetSpd;
            spd = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
        }

        // Anti-horizontal trap: guarantee |Vy| >= 0.25 * speed
        double minVy = spd * 0.25;
        if (Math.Abs(b.Vy) < minVy)
        {
            double sy = b.Vy >= 0 ? 1.0 : -1.0;
            b.Vy = sy * minVy;
            double sx = b.Vx >= 0 ? 1.0 : -1.0;
            b.Vx = sx * Math.Sqrt(Math.Max(1.0, spd * spd - b.Vy * b.Vy));
        }

        double cur = Math.Sqrt(b.Vx * b.Vx + b.Vy * b.Vy);
        if (Math.Abs(cur - targetSpd) > 0.5)
        {
            b.Vx = b.Vx / cur * targetSpd;
            b.Vy = b.Vy / cur * targetSpd;
        }
    }

    private static double GetPaddleHalfWidth(in PaddleInternal p)
    {
        double hw = BasePaddleHalfW;
        if (p.ExpandTimer > 0) hw *= 1.45;
        if (p.ShrinkTimer > 0) hw *= 0.65;
        return hw;
    }

    private static double GetBallRadius(in BallInternal b)
        => b.TitanTimer > 0 ? TitanBallRadius : BaseBallRadius;

    private void Emit(PinballEventKind kind, double x, double y, int player, int val, double dx = 0, double dy = 0)
        => EventOccurred?.Invoke(new PinballEvent(kind, x, y, player, val, dx, dy));

    // ==================== Snapshot & Host-Authoritative LAN Sync ====================

    public PinballSnapshot CreateSnapshot() => BuildSnapshot(alpha: 1.0);

    /// <summary>
    /// Creates a sub-frame alpha-interpolated snapshot blending (Prev -> Curr) by the exact
    /// residual fixed-timestep fraction, eliminating 60/120/144Hz beat judder completely.
    /// </summary>
    public PinballSnapshot CreateInterpolatedSnapshot()
        => BuildSnapshot(alpha: _hitStopTimer > 0 ? 1.0 : InterpolationAlpha);

    private PinballSnapshot BuildSnapshot(double alpha)
    {
        double a = Math.Clamp(alpha, 0.0, 1.0);
        var balls = new PinballBallState[_balls.Count];
        for (int i = 0; i < _balls.Count; i++)
        {
            var b = _balls[i];
            double rx = b.PrevX + (b.X - b.PrevX) * a;
            double ry = b.PrevY + (b.Y - b.PrevY) * a;
            balls[i] = new PinballBallState(
                b.Id, rx, ry, b.Vx, b.Vy, GetBallRadius(in b), b.Spin,
                b.LastOwner, b.FlameTimer, b.PierceCharges, b.TitanTimer,
                b.StuckToPlayer, b.StuckOffsetX, b.StuckTimer);
        }

        var bricks = new PinballBrickState[_bricks.Count];
        for (int i = 0; i < _bricks.Count; i++)
        {
            var br = _bricks[i];
            double rx = br.Kind == PinballBrickKind.Moving ? br.PrevX + (br.X - br.PrevX) * a : br.X;
            bricks[i] = new PinballBrickState(br.Id, rx, br.Y, br.W, br.H, br.Kind, br.Hp, br.MaxHp, br.ColorIdx, br.HitFlash);
        }

        var bumpers = new PinballBumperState[_bumpers.Count];
        for (int i = 0; i < _bumpers.Count; i++)
        {
            var bm = _bumpers[i];
            double rx = bm.Kind == PinballBumperKind.Orbiting ? bm.PrevX + (bm.X - bm.PrevX) * a : bm.X;
            bumpers[i] = new PinballBumperState(bm.Id, rx, bm.Y, bm.Radius, bm.ColorIdx, bm.Pulse, bm.Kind);
        }

        var slings = new PinballSlingshotState[_slingshots.Count];
        for (int i = 0; i < _slingshots.Count; i++)
        {
            var sl = _slingshots[i];
            slings[i] = new PinballSlingshotState(sl.X1, sl.Y1, sl.X2, sl.Y2, sl.Nx, sl.Ny, sl.Pulse);
        }

        var pus = new PinballPowerUpState[_powerUps.Count];
        for (int i = 0; i < _powerUps.Count; i++)
        {
            var pu = _powerUps[i];
            pus[i] = new PinballPowerUpState(pu.Id, pu.X, pu.Y, pu.Vy, pu.Kind, pu.TargetPlayer);
        }

        var lasers = new PinballLaserState[_lasers.Count];
        for (int i = 0; i < _lasers.Count; i++)
        {
            var l = _lasers[i];
            lasers[i] = new PinballLaserState(l.Id, l.X, l.Y, l.Vy, l.Owner);
        }

        var vortexes = new PinballVortexState[_vortexes.Count];
        for (int i = 0; i < _vortexes.Count; i++)
        {
            var vx = _vortexes[i];
            vortexes[i] = new PinballVortexState(vx.X, vx.Y, vx.Radius, vx.Timer, vx.CasterPlayer);
        }

        var portals = new PinballPortalState[_portals.Count];
        for (int i = 0; i < _portals.Count; i++)
        {
            var pt = _portals[i];
            portals[i] = new PinballPortalState(pt.Id, pt.PairId, pt.X, pt.Y, pt.Radius, pt.ColorIdx, pt.Pulse);
        }

        var boostPads = new PinballBoostPadState[_boostPads.Count];
        for (int i = 0; i < _boostPads.Count; i++)
        {
            var bp = _boostPads[i];
            boostPads[i] = new PinballBoostPadState(bp.X, bp.Y, bp.W, bp.H, bp.Pulse);
        }

        return new PinballSnapshot(
            _config.Map, _config.Orientation, ArenaWidth, ArenaHeight,
            _elapsedSec, IsSuddenDeath, _hitStopTimer,
            ToPaddleState(in _paddles[0], a),
            ToPaddleState(in _paddles[1], a),
            balls, bricks, bumpers, slings, pus, lasers, vortexes, portals, boostPads,
            _isGameOver, _winnerPlayer, _tickCount);
    }

    private static PinballPaddleState ToPaddleState(in PaddleInternal p, double a) => new(
        p.PrevX + (p.X - p.PrevX) * a,
        p.Y,
        GetPaddleHalfWidth(in p), PaddleHalfH, p.Vx,
        p.PrevLungeOffset + (p.LungeOffset - p.PrevLungeOffset) * a,
        p.SmashEnergy, p.SmashWindowTimer, p.ExpandTimer, p.ShrinkTimer,
        p.LaserTimer, p.MagnetTimer, p.ShieldCharges, p.ShieldTimer,
        p.Hp, p.MaxHp, p.Score, p.Combo, p.MaxCombo);
}

/// <summary>
/// Ultra-compact fixed-point delta wire format for 1v1 Pinball Breakout LAN sync.
/// Shrinks per-frame payloads from ~10-15 KB (full snapshot JSON) down to ~220-780 bytes
/// so every 30Hz update fits cleanly inside a single 1206-byte UDP/RUDP MTU without fragmentation!
/// Static bricks are only transmitted when their layout/HP hash changes (plus periodic 1s keyframe).
/// </summary>
public sealed class PinballNetFrameDto
{
    public int T { get; set; }      // TickCount
    public int E { get; set; }      // ElapsedSeconds * 10
    public int F { get; set; }      // Bit flags: 0=Over, 1=SuddenDeath, 2=HitStop, 3..4=(Winner+1), 5..6=Map, 7=Orient
    public int[] P0 { get; set; } = []; // 10 ints: X*10, HW*10, Lunge*10, Energy, Flags, Shield, Hp, MaxHp, Score, Combo
    public int[] P1 { get; set; } = [];
    public int[] B { get; set; } = [];  // 7 ints/ball: Id, X*10, Y*10, Vx, Vy, Flags, StuckOff*10
    public int[]? Bm { get; set; }      // 3 ints/bumper: Id, X*10, Pulse*10 (only dynamic X + pulse)
    public int[]? Mb { get; set; }      // 2 ints/moving brick: Id, X*10
    public int[]? U { get; set; }       // 6 ints/powerup: Id, X*10, Y*10, Vy, Kind, Target
    public int[]? L { get; set; }       // 5 ints/laser: Id, X*10, Y*10, Vy, Owner
    public int[]? V { get; set; }       // 5 ints/vortex: X*10, Y*10, R*10, Timer*10, Caster
    public int[]? K { get; set; }       // Delta-only bricks (7 ints/brick): Id, X*10, Y*10, W*10, H*10, PackedKindHp, ColorIdx
}

public static class PinballWireCodec
{
    public static int ComputeBrickLayoutHash(PinballBrickState[] bricks)
    {
        unchecked
        {
            int h = bricks.Length * 397;
            for (int i = 0; i < bricks.Length; i++)
            {
                var b = bricks[i];
                h = (h * 31) ^ (b.Id * 17 + b.Hp * 7 + (int)b.Kind);
            }
            return h;
        }
    }

    public static PinballNetFrameDto Encode(PinballSnapshot snap, bool includeBricks)
    {
        int flags = (snap.IsGameOver ? 1 : 0)
            | (snap.IsSuddenDeath ? 2 : 0)
            | (snap.HitStopTimer > 0 ? 4 : 0)
            | ((Math.Clamp(snap.WinnerPlayer + 1, 0, 3)) << 3)
            | (((int)snap.Map & 3) << 5)
            | (((int)snap.Orientation & 1) << 7);

        var balls = new int[snap.Balls.Length * 7];
        for (int i = 0; i < snap.Balls.Length; i++)
        {
            var b = snap.Balls[i];
            int bf = (b.LastOwner & 1)
                | (b.FlameTimer > 0 ? 2 : 0)
                | (b.TitanTimer > 0 ? 4 : 0)
                | ((Math.Clamp(b.StuckToPlayer + 1, 0, 3)) << 3);
            int o = i * 7;
            balls[o] = b.Id;
            balls[o + 1] = (int)Math.Round(b.X * 10.0);
            balls[o + 2] = (int)Math.Round(b.Y * 10.0);
            balls[o + 3] = (int)Math.Round(b.Vx);
            balls[o + 4] = (int)Math.Round(b.Vy);
            balls[o + 5] = bf;
            balls[o + 6] = (int)Math.Round(b.StuckOffsetX * 10.0);
        }

        int[]? bmArr = null;
        if (snap.Bumpers.Length > 0)
        {
            bmArr = new int[snap.Bumpers.Length * 3];
            for (int i = 0; i < snap.Bumpers.Length; i++)
            {
                var bm = snap.Bumpers[i];
                bmArr[i * 3] = bm.Id;
                bmArr[i * 3 + 1] = (int)Math.Round(bm.X * 10.0);
                bmArr[i * 3 + 2] = (int)Math.Round(bm.Pulse * 10.0);
            }
        }

        List<int>? mbList = null;
        for (int i = 0; i < snap.Bricks.Length; i++)
        {
            if (snap.Bricks[i].Kind == PinballBrickKind.Moving)
            {
                mbList ??= new List<int>(6);
                mbList.Add(snap.Bricks[i].Id);
                mbList.Add((int)Math.Round(snap.Bricks[i].X * 10.0));
            }
        }

        int[]? puArr = null;
        if (snap.PowerUps.Length > 0)
        {
            puArr = new int[snap.PowerUps.Length * 6];
            for (int i = 0; i < snap.PowerUps.Length; i++)
            {
                var pu = snap.PowerUps[i];
                int o = i * 6;
                puArr[o] = pu.Id;
                puArr[o + 1] = (int)Math.Round(pu.X * 10.0);
                puArr[o + 2] = (int)Math.Round(pu.Y * 10.0);
                puArr[o + 3] = (int)Math.Round(pu.Vy);
                puArr[o + 4] = (int)pu.Kind;
                puArr[o + 5] = pu.TargetPlayer;
            }
        }

        int[]? lasArr = null;
        if (snap.Lasers.Length > 0)
        {
            lasArr = new int[snap.Lasers.Length * 5];
            for (int i = 0; i < snap.Lasers.Length; i++)
            {
                var l = snap.Lasers[i];
                int o = i * 5;
                lasArr[o] = l.Id;
                lasArr[o + 1] = (int)Math.Round(l.X * 10.0);
                lasArr[o + 2] = (int)Math.Round(l.Y * 10.0);
                lasArr[o + 3] = (int)Math.Round(l.Vy);
                lasArr[o + 4] = l.Owner;
            }
        }

        int[]? vxArr = null;
        if (snap.Vortexes.Length > 0)
        {
            vxArr = new int[snap.Vortexes.Length * 5];
            for (int i = 0; i < snap.Vortexes.Length; i++)
            {
                var v = snap.Vortexes[i];
                int o = i * 5;
                vxArr[o] = (int)Math.Round(v.X * 10.0);
                vxArr[o + 1] = (int)Math.Round(v.Y * 10.0);
                vxArr[o + 2] = (int)Math.Round(v.Radius * 10.0);
                vxArr[o + 3] = (int)Math.Round(v.Timer * 10.0);
                vxArr[o + 4] = v.CasterPlayer;
            }
        }

        int[]? kArr = null;
        if (includeBricks)
        {
            kArr = new int[snap.Bricks.Length * 7];
            for (int i = 0; i < snap.Bricks.Length; i++)
            {
                var br = snap.Bricks[i];
                int o = i * 7;
                kArr[o] = br.Id;
                kArr[o + 1] = (int)Math.Round(br.X * 10.0);
                kArr[o + 2] = (int)Math.Round(br.Y * 10.0);
                kArr[o + 3] = (int)Math.Round(br.Width * 10.0);
                kArr[o + 4] = (int)Math.Round(br.Height * 10.0);
                kArr[o + 5] = (((int)br.Kind & 0xF) << 8) | ((br.Hp & 0xF) << 4) | (br.MaxHp & 0xF);
                kArr[o + 6] = br.ColorIdx;
            }
        }

        return new PinballNetFrameDto
        {
            T = snap.TickCount,
            E = (int)Math.Round(snap.ElapsedSeconds * 10.0),
            F = flags,
            P0 = EncodePaddle(snap.BottomPaddle),
            P1 = EncodePaddle(snap.TopPaddle),
            B = balls,
            Bm = bmArr,
            Mb = mbList?.ToArray(),
            U = puArr,
            L = lasArr,
            V = vxArr,
            K = kArr
        };
    }

    public static PinballSnapshot Decode(PinballNetFrameDto d, PinballSnapshot prev, out List<(double X, double Y, int ColorIdx)>? brokenBricks)
    {
        brokenBricks = null;
        bool isOver = (d.F & 1) != 0;
        bool sudden = (d.F & 2) != 0;
        double hitStop = (d.F & 4) != 0 ? 0.03 : 0.0;
        int winner = ((d.F >> 3) & 3) - 1;
        var map = (PinballMapLayout)((d.F >> 5) & 3);
        var orient = (PinballOrientation)((d.F >> 7) & 1);

        var p0 = DecodePaddle(d.P0, PinballBreakoutEngine.BottomPaddleY, prev.BottomPaddle);
        var p1 = DecodePaddle(d.P1, PinballBreakoutEngine.TopPaddleY, prev.TopPaddle);

        int bCount = d.B.Length / 7;
        var balls = new PinballBallState[bCount];
        for (int i = 0; i < bCount; i++)
        {
            int o = i * 7;
            int bf = d.B[o + 5];
            bool titan = (bf & 4) != 0;
            balls[i] = new PinballBallState(
                d.B[o], d.B[o + 1] * 0.1, d.B[o + 2] * 0.1, d.B[o + 3], d.B[o + 4],
                titan ? PinballBreakoutEngine.TitanBallRadius : PinballBreakoutEngine.BaseBallRadius,
                0, bf & 1, (bf & 2) != 0 ? 1.5 : 0.0, (bf & 2) != 0 ? 2 : 0, titan ? 3.0 : 0.0,
                ((bf >> 3) & 3) - 1, d.B[o + 6] * 0.1, 0.5);
        }

        // Update bumpers in-place from previous static template (keeps Radius, ColorIdx, Kind!)
        var bumpers = prev.Bumpers;
        if (d.Bm is { Length: >= 3 } && prev.Bumpers.Length > 0)
        {
            bumpers = new PinballBumperState[prev.Bumpers.Length];
            for (int i = 0; i < prev.Bumpers.Length; i++)
            {
                var old = prev.Bumpers[i];
                for (int j = 0; j + 2 < d.Bm.Length; j += 3)
                {
                    if (d.Bm[j] == old.Id)
                    {
                        old = old with { X = d.Bm[j + 1] * 0.1, Pulse = d.Bm[j + 2] * 0.1 };
                        break;
                    }
                }
                bumpers[i] = old;
            }
        }

        // Reconstruct bricks from delta K or carry forward prev bricks + apply Moving brick X updates!
        PinballBrickState[] bricks;
        if (d.K is not null)
        {
            int kCount = d.K.Length / 7;
            bricks = new PinballBrickState[kCount];
            var newIds = new HashSet<int>(kCount);
            for (int i = 0; i < kCount; i++)
            {
                int o = i * 7;
                int id = d.K[o];
                newIds.Add(id);
                int packed = d.K[o + 5];
                bricks[i] = new PinballBrickState(
                    id, d.K[o + 1] * 0.1, d.K[o + 2] * 0.1, d.K[o + 3] * 0.1, d.K[o + 4] * 0.1,
                    (PinballBrickKind)((packed >> 8) & 0xF), (packed >> 4) & 0xF, packed & 0xF,
                    d.K[o + 6], 0);
            }
            // Detect broken bricks locally on Client for zero-extra-packet shatter VFX!
            for (int i = 0; i < prev.Bricks.Length; i++)
            {
                var ob = prev.Bricks[i];
                if (!newIds.Contains(ob.Id))
                {
                    brokenBricks ??= new List<(double, double, int)>(8);
                    brokenBricks.Add((ob.X + ob.Width * 0.5, ob.Y + ob.Height * 0.5, ob.ColorIdx));
                }
            }
        }
        else if (d.Mb is { Length: >= 2 } && prev.Bricks.Length > 0)
        {
            bricks = (PinballBrickState[])prev.Bricks.Clone();
            for (int i = 0; i < bricks.Length; i++)
            {
                if (bricks[i].Kind != PinballBrickKind.Moving) continue;
                for (int j = 0; j + 1 < d.Mb.Length; j += 2)
                {
                    if (d.Mb[j] == bricks[i].Id)
                    {
                        bricks[i] = bricks[i] with { X = d.Mb[j + 1] * 0.1 };
                        break;
                    }
                }
            }
        }
        else
        {
            bricks = prev.Bricks;
        }

        PinballPowerUpState[] pus = [];
        if (d.U is { Length: >= 6 })
        {
            int n = d.U.Length / 6;
            pus = new PinballPowerUpState[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * 6;
                pus[i] = new PinballPowerUpState(d.U[o], d.U[o + 1] * 0.1, d.U[o + 2] * 0.1, d.U[o + 3], (PinballPowerUpKind)d.U[o + 4], d.U[o + 5]);
            }
        }

        PinballLaserState[] lasers = [];
        if (d.L is { Length: >= 5 })
        {
            int n = d.L.Length / 5;
            lasers = new PinballLaserState[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * 5;
                lasers[i] = new PinballLaserState(d.L[o], d.L[o + 1] * 0.1, d.L[o + 2] * 0.1, d.L[o + 3], d.L[o + 4]);
            }
        }

        PinballVortexState[] vortexes = [];
        if (d.V is { Length: >= 5 })
        {
            int n = d.V.Length / 5;
            vortexes = new PinballVortexState[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * 5;
                vortexes[i] = new PinballVortexState(d.V[o] * 0.1, d.V[o + 1] * 0.1, d.V[o + 2] * 0.1, d.V[o + 3] * 0.1, d.V[o + 4]);
            }
        }

        return new PinballSnapshot(
            map, orient, PinballBreakoutEngine.ArenaWidth, PinballBreakoutEngine.ArenaHeight,
            d.E * 0.1, sudden, hitStop, p0, p1,
            balls, bricks, bumpers, prev.Slingshots, pus, lasers, vortexes, prev.Portals, prev.BoostPads,
            isOver, winner, d.T);
    }

    private static int[] EncodePaddle(PinballPaddleState p)
    {
        int f = (p.SmashWindowTimer > 0 ? 1 : 0)
            | (p.ExpandTimer > 0 ? 2 : 0)
            | (p.ShrinkTimer > 0 ? 4 : 0)
            | (p.LaserTimer > 0 ? 8 : 0)
            | (p.MagnetTimer > 0 ? 16 : 0);
        return
        [
            (int)Math.Round(p.X * 10.0),
            (int)Math.Round(p.HalfWidth * 10.0),
            (int)Math.Round(p.LungeOffset * 10.0),
            (int)Math.Round(p.SmashEnergy),
            f,
            p.ShieldCharges,
            p.Hp,
            p.MaxHp,
            p.Score,
            p.Combo
        ];
    }

    private static PinballPaddleState DecodePaddle(int[] a, double y, in PinballPaddleState fallback)
    {
        if (a.Length < 10) return fallback;
        int f = a[4];
        return new PinballPaddleState(
            a[0] * 0.1, y, a[1] * 0.1, PinballBreakoutEngine.PaddleHalfH, 0, a[2] * 0.1,
            a[3], (f & 1) != 0 ? 0.12 : 0, (f & 2) != 0 ? 2.0 : 0, (f & 4) != 0 ? 2.0 : 0,
            (f & 8) != 0 ? 2.0 : 0, (f & 16) != 0 ? 2.0 : 0,
            a[5], a[5] > 0 ? 5.0 : 0, a[6], a[7], a[8], a[9], Math.Max(fallback.MaxCombo, a[9]));
    }
}
