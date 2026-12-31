namespace AiLocalShare.Core.Games;

public enum GameKind
{
    Tetris = 0,
    Gomoku = 1,
    Puyo = 2,
    Columns = 3,
    Snake = 4,
    Game2048 = 5,
    Reversi = 6,
    DarkChess = 7,
    PinballBreakout = 8
}

public static class GameKindHelper
{
    public static GameKind Parse(string? value) => value?.Trim() switch
    {
        "Gomoku" or "1" => GameKind.Gomoku,
        "Puyo" or "2" => GameKind.Puyo,
        "Columns" or "3" => GameKind.Columns,
        "Snake" or "4" => GameKind.Snake,
        "Game2048" or "2048" or "5" => GameKind.Game2048,
        "Reversi" or "Othello" or "6" => GameKind.Reversi,
        "DarkChess" or "Banqi" or "7" => GameKind.DarkChess,
        "PinballBreakout" or "Pinball" or "Breakout" or "8" => GameKind.PinballBreakout,
        _ => GameKind.Tetris
    };

    public static string ToProtocolName(this GameKind kind) => kind switch
    {
        GameKind.Gomoku => "Gomoku",
        GameKind.Puyo => "Puyo",
        GameKind.Columns => "Columns",
        GameKind.Snake => "Snake",
        GameKind.Game2048 => "Game2048",
        GameKind.Reversi => "Reversi",
        GameKind.DarkChess => "DarkChess",
        GameKind.PinballBreakout => "PinballBreakout",
        _ => "Tetris"
    };

    public static string GetDisplayName(this GameKind kind) => kind switch
    {
        GameKind.Gomoku => "Neon Gomoku",
        GameKind.Puyo => "Neon Puyo",
        GameKind.Columns => "Neon Columns",
        GameKind.Snake => "Neon Snake 3D",
        GameKind.Game2048 => "Neon 2048",
        GameKind.Reversi => "Neon Reversi",
        GameKind.DarkChess => "Neon Dark Chess",
        GameKind.PinballBreakout => "Neon Pinball Breakout",
        _ => "Neon Tetris"
    };
}

public enum TetrisWidthPreset
{
    Classic = 10,
    Medium = 16,
    Wide = 20
}

public enum TetrisAiDifficulty
{
    Easy = 0,
    Medium = 1,
    Hard = 2,
    Master = 3
}

public enum GameLayoutRatio
{
    Equal = 0,           // 1:1 side-by-side (auto-optimal grid/row for 3-4 players)
    OpponentLarge = 3,   // Self centered, opponent scaled ~76%
    FocusSelf = 1,       // Self centered, opponent scaled ~56% (Medium)
    CompactOpponent = 2  // Self centered, opponent scaled ~40% (Small)
}

public enum GameAttackTargetMode
{
    All = 0,          // Attack all alive opponents (default)
    RandomAlive = 1,  // Attack one random alive opponent
    TopScore = 2      // Attack alive opponent with highest score
}

public enum GameGarbageMode
{
    Colored = 0,  // Clearable normal colored blocks/gems (default)
    Classic = 1   // Legacy gray nuisance / petrified stone (adjacent-clear only)
}

public enum GameVfxPreset
{
    Minimal = 0,
    Standard = 1,
    NeonOverdrive = 2,
    Ultra = 3
}

public enum PieceRngMode
{
    DynamicDroughtBoost = 0,
    ClassicSevenBag = 1
}

public enum SpecialCellKind : byte
{
    None = 0,
    Bomb3x3 = 1,
    CrossLaser = 2,
    PurifyCore = 3
}

public enum GameSkillKind : byte
{
    None = 0,
    ClearBottom = 1,
    SpeedSpike = 2,
    BlindNext = 3,
    LockHold = 4,
    Zone = 5
}

public enum TetrominoKind : byte
{
    None = 0,
    I = 1,
    O = 2,
    T = 3,
    S = 4,
    Z = 5,
    J = 6,
    L = 7,
    Garbage = 8
}

public sealed record TetrisConfig(
    int Width = 10,
    int Height = 20,
    int StartLevel = 1,
    int Seed = 0,
    PieceRngMode RngMode = PieceRngMode.DynamicDroughtBoost,
    bool EnableSkillsAndZone = true,
    bool EnableSpecialBlocks = true,
    bool EnableCascadeGravity = false,
    bool EnablePartialClear = false,
    int MaxShiftCharges = 3)
{
    public static int NormalizeWidth(int width) => width switch
    {
        <= 12 => (int)TetrisWidthPreset.Classic,
        <= 18 => (int)TetrisWidthPreset.Medium,
        _ => (int)TetrisWidthPreset.Wide
    };

    public int GarbageHolesPerRow => Width <= 10 ? 1 : 2;
}

public sealed record ActivePieceState(
    TetrominoKind Kind,
    int Rotation,
    int X,
    int Y,
    int GhostY,
    SpecialCellKind SpecialKind = SpecialCellKind.None,
    int SpecialCellIndex = -1,
    double FallProgress = 0);

public sealed record ShiftBlockMove(
    int FromX,
    int FromY,
    int ToX,
    int ToY,
    byte ColorId,
    SpecialCellKind SpecialKind,
    double DelayNorm,
    double ArcOffset,
    int GroupId = 0,
    double FloatXNorm = 0,
    double FloatYNorm = 0,
    double TargetRotationDeg = 0);

public sealed record TetrisShiftEvent(
    ShiftBlockMove[] Moves,
    int[] OpportunityRows);

public sealed record TetrisSnapshot(
    int Width,
    int Height,
    byte[] VisibleCells,
    ActivePieceState? Active,
    TetrominoKind HoldKind,
    TetrominoKind[] NextQueue,
    int Score,
    int Lines,
    int Level,
    int Combo,
    int PendingGarbage,
    bool IsGameOver,
    bool IsPaused,
    byte[]? SpecialCells = null,
    int Energy = 0,
    bool ShiftAvailable = true,
    bool IsZoneActive = false,
    double ZoneTimeRemainingSec = 0,
    int ZoneBankedLines = 0,
    bool IsBackToBack = false,
    double SpeedSpikeSec = 0,
    double BlindNextSec = 0,
    double HoldLockedSec = 0,
    int LastChainCount = 0,
    int ShiftsRemaining = 3,
    double GravityIntervalMs = 820.0,
    long SnapshotTimestamp = 0);

public sealed record TetrisClearedLineEvent(
    int[] VisibleRows,
    byte[][] RowColors,
    int Combo,
    int LineCount,
    int AttackLines,
    bool IsTSpin = false,
    bool IsBackToBack = false,
    bool IsCounterBonus = false,
    int ChainCount = 0,
    string? SpecialLabel = null);

public sealed record TetrisLockEvent(
    TetrominoKind Kind,
    (int X, int Y)[] VisibleCells,
    bool WasHardDrop);

public sealed record GameScoreRecord(
    long Id,
    string GameKind,
    int BoardWidth,
    string Mode,
    int Score,
    int Lines,
    int Level,
    bool Won,
    string? OpponentName,
    DateTime PlayedUtc);

public sealed record GameStatsSummary(
    int BestSoloScore,
    int BestSoloLines,
    int PvpWins,
    int PvpLosses,
    int AiWins,
    int AiLosses);
