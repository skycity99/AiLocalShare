namespace AiLocalShare.Core.Games;

public enum GameKind
{
    Tetris = 0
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
    Equal = 0,           // 1:1 side-by-side (pair centered)
    OpponentLarge = 3,   // Self centered, opponent scaled ~76%
    FocusSelf = 1,       // Self centered, opponent scaled ~56% (Medium)
    CompactOpponent = 2  // Self centered, opponent scaled ~40% (Small)
}

public enum GameVfxPreset
{
    Minimal = 0,
    Standard = 1,
    NeonOverdrive = 2,
    Ultra = 3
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
    int Seed = 0)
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
    int GhostY);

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
    bool IsPaused);

public sealed record TetrisClearedLineEvent(
    int[] VisibleRows,
    byte[][] RowColors,
    int Combo,
    int LineCount,
    int AttackLines);

public sealed record TetrisLockEvent(
    TetrominoKind Kind,
    (int X, int Y)[] VisibleCells,
    bool WasHardDrop);

public sealed record GameScoreRecord(
    long Id,
    string GameKind,
    int BoardWidth,
    string Mode,       // "Solo", "AiEasy", "AiMedium", "AiHard", "AiMaster", "Pvp"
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
