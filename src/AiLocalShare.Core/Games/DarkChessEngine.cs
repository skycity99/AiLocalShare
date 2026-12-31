namespace AiLocalShare.Core.Games;

public enum DarkChessSide : byte
{
    None = 0,
    Red = 1,
    Black = 2
}

public enum DarkChessRank : byte
{
    None = 0,
    Pawn = 1,     // 兵 / 卒 (5) — captures Pawn & General!
    Cannon = 2,   // 炮 / 包 (2) — jumps 1 screen to capture ANY revealed enemy!
    Horse = 3,    // 傌 / 馬 (2)
    Chariot = 4,  // 俥 / 車 (2)
    Elephant = 5, // 相 / 象 (2)
    Advisor = 6,  // 仕 / 士 (2)
    General = 7   // 帥 / 將 (1) — cannot capture Pawn!
}

public enum DarkChessCellState : byte
{
    Empty = 0,
    FaceDown = 1,
    Revealed = 2
}

public enum DarkChessAction : byte
{
    Flip = 0,
    Move = 1,
    Capture = 2
}

public readonly record struct DarkChessPiece(DarkChessSide Side, DarkChessRank Rank)
{
    public bool IsEmpty => Side == DarkChessSide.None || Rank == DarkChessRank.None;

    public string GetHanzi() => (Side, Rank) switch
    {
        (DarkChessSide.Red, DarkChessRank.General) => "帥",
        (DarkChessSide.Red, DarkChessRank.Advisor) => "仕",
        (DarkChessSide.Red, DarkChessRank.Elephant) => "相",
        (DarkChessSide.Red, DarkChessRank.Chariot) => "俥",
        (DarkChessSide.Red, DarkChessRank.Horse) => "傌",
        (DarkChessSide.Red, DarkChessRank.Cannon) => "炮",
        (DarkChessSide.Red, DarkChessRank.Pawn) => "兵",
        (DarkChessSide.Black, DarkChessRank.General) => "將",
        (DarkChessSide.Black, DarkChessRank.Advisor) => "士",
        (DarkChessSide.Black, DarkChessRank.Elephant) => "象",
        (DarkChessSide.Black, DarkChessRank.Chariot) => "車",
        (DarkChessSide.Black, DarkChessRank.Horse) => "馬",
        (DarkChessSide.Black, DarkChessRank.Cannon) => "包",
        (DarkChessSide.Black, DarkChessRank.Pawn) => "卒",
        _ => ""
    };

    /// <summary>
    /// Taiwan Banqi capture rule:
    /// - Cannon captures ONLY via 1-screen jump (any rank, revealed only).
    /// - Pawn captures Pawn or General.
    /// - General captures Advisor..Cannon (cannot capture Pawn).
    /// - All other ranks capture any rank &lt;= own rank.
    /// </summary>
    public bool CanCapture(DarkChessPiece target, bool isCannonJump)
    {
        if (IsEmpty || target.IsEmpty || Side == target.Side) return false;
        if (Rank == DarkChessRank.Cannon) return isCannonJump;
        if (isCannonJump) return false;
        if (Rank == DarkChessRank.Pawn) return target.Rank is DarkChessRank.Pawn or DarkChessRank.General;
        if (Rank == DarkChessRank.General) return target.Rank != DarkChessRank.Pawn;
        return (byte)Rank >= (byte)target.Rank;
    }

    public int TypeIndex => IsEmpty ? -1 : ((Side == DarkChessSide.Black ? 7 : 0) + ((int)Rank - 1));

    public static DarkChessPiece FromTypeIndex(int idx)
    {
        if (idx < 0 || idx >= 14) return default;
        var side = idx < 7 ? DarkChessSide.Red : DarkChessSide.Black;
        var rank = (DarkChessRank)((idx % 7) + 1);
        return new DarkChessPiece(side, rank);
    }
}

public readonly record struct DarkChessPublicCell(DarkChessCellState State, DarkChessPiece Piece);

public readonly record struct DarkChessMove(
    DarkChessAction Action,
    int FromX,
    int FromY,
    int ToX,
    int ToY);

public sealed record DarkChessMoveRecord(
    DarkChessAction Action,
    int FromX,
    int FromY,
    int ToX,
    int ToY,
    DarkChessPiece Piece,
    DarkChessPiece? CapturedPiece,
    bool IsCannonShot,
    bool IsGiantSlayer,
    int MoverSeat,
    DarkChessSide SideAssigned,
    int MoveNumber);

/// <summary>
/// Strictly observable public board view exposed to UI and AI.
/// Face-down squares NEVER contain their hidden piece identity, making AI cheating impossible.
/// </summary>
public sealed record DarkChessPublicState(
    DarkChessPublicCell[] Cells,
    int[] RemainingHiddenByType,
    int CurrentSeat,
    DarkChessSide Seat0Side,
    DarkChessSide Seat1Side,
    int NoProgressPlies,
    ulong[] RecentStateHashes);

public sealed record DarkChessSnapshot(
    DarkChessPublicCell[] Cells,
    int CurrentSeat,
    DarkChessSide Seat0Side,
    DarkChessSide Seat1Side,
    DarkChessSide CurrentSide,
    int WinnerSeat,
    DarkChessSide WinnerSide,
    bool IsDraw,
    bool IsGameOver,
    int MoveCount,
    int NoProgressPlies,
    int MaxNoProgressPlies,
    int FaceDownCount,
    DarkChessPiece[] RedCaptured,
    DarkChessPiece[] BlackCaptured,
    DarkChessMoveRecord? LastMove,
    int[] ThreatenedCells,
    int StateHash);

public sealed record DarkChessConfig(
    int Seed = 0,
    bool LocalMovesFirst = true);

/// <summary>
/// Deterministic Taiwan Chinese Dark Chess (Banqi) engine on a 4x8 (8 columns x 4 rows) board
/// with 32 standard Xiangqi pieces, first-flip color assignment, Cannon 1-screen jump capture,
/// Pawn-kills-General rule, 50-ply no-progress draw, lossless undo, and zero-leak public views.
/// </summary>
public sealed class DarkChessEngine
{
    public const int Cols = 8;
    public const int Rows = 4;
    public const int TotalCells = Cols * Rows;
    public const int MaxNoProgressPlies = 50;

    public static readonly int[] StandardCountsPerRank = [0, 5, 2, 2, 2, 2, 2, 1]; // indexed by DarkChessRank (1..7)
    private static readonly (int Dx, int Dy)[] OrthoDirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private sealed record UndoFrame(
        DarkChessCellState[] States,
        DarkChessPiece[] HiddenBoard,
        int CurrentSeat,
        DarkChessSide Seat0Side,
        DarkChessSide Seat1Side,
        int MoveCount,
        int NoProgressPlies,
        DarkChessPiece[] RedCaptured,
        DarkChessPiece[] BlackCaptured,
        DarkChessMoveRecord? LastMove);

    private DarkChessCellState[] _states = new DarkChessCellState[TotalCells];
    private DarkChessPiece[] _hiddenBoard = new DarkChessPiece[TotalCells];
    private readonly List<DarkChessPiece> _redCaptured = new(16);
    private readonly List<DarkChessPiece> _blackCaptured = new(16);
    private readonly Stack<UndoFrame> _undoStack = new(128);
    private readonly List<ulong> _recentHashes = new(32);

    public int Seed { get; private set; }
    public int CurrentSeat { get; private set; } // 0 = first mover, 1 = second mover
    public DarkChessSide Seat0Side { get; private set; } = DarkChessSide.None;
    public DarkChessSide Seat1Side { get; private set; } = DarkChessSide.None;
    public DarkChessSide CurrentSide => CurrentSeat == 0 ? Seat0Side : Seat1Side;
    public int WinnerSeat { get; private set; } = -1;
    public DarkChessSide WinnerSide => WinnerSeat == 0 ? Seat0Side : WinnerSeat == 1 ? Seat1Side : DarkChessSide.None;
    public bool IsDraw { get; private set; }
    public bool IsGameOver => WinnerSeat >= 0 || IsDraw;
    public int MoveCount { get; private set; }
    public int NoProgressPlies { get; private set; }
    public DarkChessMoveRecord? LastMove { get; private set; }

    public event Action<DarkChessMoveRecord>? MoveExecuted;
    public event Action<int, DarkChessSide, bool>? GameEnded;

    public DarkChessEngine(DarkChessConfig? config = null)
    {
        var cfg = config ?? new DarkChessConfig();
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        Reset(Seed);
    }

    public static DarkChessSide OpponentOf(DarkChessSide side) => side switch
    {
        DarkChessSide.Red => DarkChessSide.Black,
        DarkChessSide.Black => DarkChessSide.Red,
        _ => DarkChessSide.None
    };

    public static int CellIndex(int x, int y) => y * Cols + x;

    public void Reset(int? seed = null)
    {
        if (seed.HasValue) Seed = seed.Value == 0 ? 0x2468ACE1 : seed.Value;
        _undoStack.Clear();
        _redCaptured.Clear();
        _blackCaptured.Clear();
        _recentHashes.Clear();

        var deck = BuildStandard32Deck();
        uint rng = (uint)(Seed == 0 ? 0x2468ACE1 : Seed);
        for (int i = deck.Length - 1; i > 0; i--)
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            int j = (int)(rng % (uint)(i + 1));
            (deck[i], deck[j]) = (deck[j], deck[i]);
        }

        for (int i = 0; i < TotalCells; i++)
        {
            _hiddenBoard[i] = deck[i];
            _states[i] = DarkChessCellState.FaceDown;
        }

        CurrentSeat = 0;
        Seat0Side = DarkChessSide.None;
        Seat1Side = DarkChessSide.None;
        WinnerSeat = -1;
        IsDraw = false;
        MoveCount = 0;
        NoProgressPlies = 0;
        LastMove = null;
        RecordRecentHash();
    }

    private static DarkChessPiece[] BuildStandard32Deck()
    {
        var deck = new DarkChessPiece[TotalCells];
        int idx = 0;
        foreach (var side in new[] { DarkChessSide.Red, DarkChessSide.Black })
        {
            for (int r = 1; r <= 7; r++)
            {
                int cnt = StandardCountsPerRank[r];
                for (int c = 0; c < cnt; c++)
                    deck[idx++] = new DarkChessPiece(side, (DarkChessRank)r);
            }
        }
        return deck;
    }

    public DarkChessPublicCell GetPublicCell(int x, int y)
    {
        if (x < 0 || x >= Cols || y < 0 || y >= Rows) return default;
        int idx = CellIndex(x, y);
        return _states[idx] == DarkChessCellState.Revealed
            ? new DarkChessPublicCell(DarkChessCellState.Revealed, _hiddenBoard[idx])
            : new DarkChessPublicCell(_states[idx], default);
    }

    public DarkChessSide GetSideForSeat(int seat) => seat == 0 ? Seat0Side : seat == 1 ? Seat1Side : DarkChessSide.None;

    public List<DarkChessMove> GetLegalMovesForCell(int x, int y)
    {
        var list = new List<DarkChessMove>(8);
        if (IsGameOver || x < 0 || x >= Cols || y < 0 || y >= Rows) return list;
        int idx = CellIndex(x, y);
        if (_states[idx] == DarkChessCellState.FaceDown)
        {
            list.Add(new DarkChessMove(DarkChessAction.Flip, x, y, x, y));
            return list;
        }
        if (_states[idx] != DarkChessCellState.Revealed) return list;
        var piece = _hiddenBoard[idx];
        var mySide = CurrentSide;
        if (mySide == DarkChessSide.None || piece.Side != mySide) return list;

        // 1. Orthogonal adjacent 1-step move or capture
        for (int d = 0; d < 4; d++)
        {
            int nx = x + OrthoDirs[d].Dx, ny = y + OrthoDirs[d].Dy;
            if (nx < 0 || nx >= Cols || ny < 0 || ny >= Rows) continue;
            int nIdx = CellIndex(nx, ny);
            if (_states[nIdx] == DarkChessCellState.Empty)
            {
                list.Add(new DarkChessMove(DarkChessAction.Move, x, y, nx, ny));
            }
            else if (_states[nIdx] == DarkChessCellState.Revealed && piece.CanCapture(_hiddenBoard[nIdx], isCannonJump: false))
            {
                list.Add(new DarkChessMove(DarkChessAction.Capture, x, y, nx, ny));
            }
        }

        // 2. Cannon 1-screen jump capture (any rank, revealed enemy only)
        if (piece.Rank == DarkChessRank.Cannon)
        {
            for (int d = 0; d < 4; d++)
            {
                int dx = OrthoDirs[d].Dx, dy = OrthoDirs[d].Dy;
                int cx = x + dx, cy = y + dy;
                bool foundScreen = false;
                while (cx >= 0 && cx < Cols && cy >= 0 && cy < Rows)
                {
                    int cIdx = CellIndex(cx, cy);
                    if (_states[cIdx] != DarkChessCellState.Empty)
                    {
                        if (!foundScreen)
                        {
                            foundScreen = true;
                        }
                        else
                        {
                            if (_states[cIdx] == DarkChessCellState.Revealed && piece.CanCapture(_hiddenBoard[cIdx], isCannonJump: true))
                                list.Add(new DarkChessMove(DarkChessAction.Capture, x, y, cx, cy));
                            break;
                        }
                    }
                    cx += dx;
                    cy += dy;
                }
            }
        }

        return list;
    }

    public List<DarkChessMove> GetAllLegalMoves()
    {
        var all = new List<DarkChessMove>(48);
        if (IsGameOver) return all;
        for (int y = 0; y < Rows; y++)
            for (int x = 0; x < Cols; x++)
                all.AddRange(GetLegalMovesForCell(x, y));
        return all;
    }

    public bool TryExecute(DarkChessMove move, int? expectedSeat = null)
    {
        if (IsGameOver) return false;
        if (expectedSeat.HasValue && expectedSeat.Value != CurrentSeat) return false;
        if (move.FromX < 0 || move.FromX >= Cols || move.FromY < 0 || move.FromY >= Rows) return false;
        if (move.ToX < 0 || move.ToX >= Cols || move.ToY < 0 || move.ToY >= Rows) return false;

        int fromIdx = CellIndex(move.FromX, move.FromY);
        int toIdx = CellIndex(move.ToX, move.ToY);

        if (move.Action == DarkChessAction.Flip)
        {
            if (fromIdx != toIdx || _states[fromIdx] != DarkChessCellState.FaceDown) return false;
            PushUndo();
            _states[fromIdx] = DarkChessCellState.Revealed;
            var revealed = _hiddenBoard[fromIdx];
            var assigned = DarkChessSide.None;
            if (Seat0Side == DarkChessSide.None)
            {
                Seat0Side = revealed.Side;
                Seat1Side = OpponentOf(revealed.Side);
                assigned = revealed.Side;
            }
            MoveCount++;
            NoProgressPlies = 0;
            int mover = CurrentSeat;
            var rec = new DarkChessMoveRecord(DarkChessAction.Flip, move.FromX, move.FromY, move.ToX, move.ToY,
                revealed, null, false, false, mover, assigned, MoveCount);
            LastMove = rec;
            CurrentSeat = 1 - CurrentSeat;
            RecordRecentHash();
            EvaluateEndState(mover);
            MoveExecuted?.Invoke(rec);
            if (IsGameOver) GameEnded?.Invoke(WinnerSeat, WinnerSide, IsDraw);
            return true;
        }

        if (_states[fromIdx] != DarkChessCellState.Revealed) return false;
        var moverPiece = _hiddenBoard[fromIdx];
        if (CurrentSide == DarkChessSide.None || moverPiece.Side != CurrentSide) return false;

        if (move.Action == DarkChessAction.Move)
        {
            if (_states[toIdx] != DarkChessCellState.Empty) return false;
            if (Math.Abs(move.ToX - move.FromX) + Math.Abs(move.ToY - move.FromY) != 1) return false;
            PushUndo();
            _states[toIdx] = DarkChessCellState.Revealed;
            _hiddenBoard[toIdx] = moverPiece;
            _states[fromIdx] = DarkChessCellState.Empty;
            _hiddenBoard[fromIdx] = default;
            MoveCount++;
            NoProgressPlies++;
            int mover = CurrentSeat;
            var rec = new DarkChessMoveRecord(DarkChessAction.Move, move.FromX, move.FromY, move.ToX, move.ToY,
                moverPiece, null, false, false, mover, DarkChessSide.None, MoveCount);
            LastMove = rec;
            CurrentSeat = 1 - CurrentSeat;
            RecordRecentHash();
            EvaluateEndState(mover);
            MoveExecuted?.Invoke(rec);
            if (IsGameOver) GameEnded?.Invoke(WinnerSeat, WinnerSide, IsDraw);
            return true;
        }

        if (move.Action == DarkChessAction.Capture)
        {
            if (_states[toIdx] != DarkChessCellState.Revealed) return false;
            var targetPiece = _hiddenBoard[toIdx];
            bool isCannonShot = false;
            if (moverPiece.Rank == DarkChessRank.Cannon)
            {
                if (!IsValidCannonJump(move.FromX, move.FromY, move.ToX, move.ToY)) return false;
                if (!moverPiece.CanCapture(targetPiece, isCannonJump: true)) return false;
                isCannonShot = true;
            }
            else
            {
                if (Math.Abs(move.ToX - move.FromX) + Math.Abs(move.ToY - move.FromY) != 1) return false;
                if (!moverPiece.CanCapture(targetPiece, isCannonJump: false)) return false;
            }

            PushUndo();
            bool isGiantSlayer = moverPiece.Rank == DarkChessRank.Pawn && targetPiece.Rank == DarkChessRank.General;
            if (targetPiece.Side == DarkChessSide.Red) _redCaptured.Add(targetPiece);
            else _blackCaptured.Add(targetPiece);

            _states[toIdx] = DarkChessCellState.Revealed;
            _hiddenBoard[toIdx] = moverPiece;
            _states[fromIdx] = DarkChessCellState.Empty;
            _hiddenBoard[fromIdx] = default;
            MoveCount++;
            NoProgressPlies = 0;
            int mover = CurrentSeat;
            var rec = new DarkChessMoveRecord(DarkChessAction.Capture, move.FromX, move.FromY, move.ToX, move.ToY,
                moverPiece, targetPiece, isCannonShot, isGiantSlayer, mover, DarkChessSide.None, MoveCount);
            LastMove = rec;
            CurrentSeat = 1 - CurrentSeat;
            RecordRecentHash();
            EvaluateEndState(mover);
            MoveExecuted?.Invoke(rec);
            if (IsGameOver) GameEnded?.Invoke(WinnerSeat, WinnerSide, IsDraw);
            return true;
        }

        return false;
    }

    private bool IsValidCannonJump(int fx, int fy, int tx, int ty)
    {
        if (fx != tx && fy != ty) return false;
        if (fx == tx && fy == ty) return false;
        int dx = Math.Sign(tx - fx), dy = Math.Sign(ty - fy);
        int cx = fx + dx, cy = fy + dy;
        int screens = 0;
        while (cx != tx || cy != ty)
        {
            if (_states[CellIndex(cx, cy)] != DarkChessCellState.Empty) screens++;
            cx += dx;
            cy += dy;
        }
        return screens == 1;
    }

    private void EvaluateEndState(int lastMoverSeat)
    {
        if (Seat0Side == DarkChessSide.None) return;
        // Check if either side lost all 16 pieces
        if (_redCaptured.Count >= 16)
        {
            WinnerSeat = Seat0Side == DarkChessSide.Black ? 0 : 1;
            return;
        }
        if (_blackCaptured.Count >= 16)
        {
            WinnerSeat = Seat0Side == DarkChessSide.Red ? 0 : 1;
            return;
        }

        // Check if the player whose turn it now is has zero legal moves
        if (GetAllLegalMoves().Count == 0)
        {
            WinnerSeat = lastMoverSeat;
            return;
        }

        if (NoProgressPlies >= MaxNoProgressPlies)
        {
            IsDraw = true;
        }
    }

    private void PushUndo()
    {
        _undoStack.Push(new UndoFrame(
            (DarkChessCellState[])_states.Clone(),
            (DarkChessPiece[])_hiddenBoard.Clone(),
            CurrentSeat, Seat0Side, Seat1Side, MoveCount, NoProgressPlies,
            _redCaptured.ToArray(), _blackCaptured.ToArray(), LastMove));
    }

    public bool TryUndo(int steps = 1)
    {
        if (_undoStack.Count == 0 || steps <= 0) return false;
        int n = Math.Min(steps, _undoStack.Count);
        UndoFrame? f = null;
        for (int i = 0; i < n; i++) f = _undoStack.Pop();
        if (f is null) return false;
        _states = f.States;
        _hiddenBoard = f.HiddenBoard;
        CurrentSeat = f.CurrentSeat;
        Seat0Side = f.Seat0Side;
        Seat1Side = f.Seat1Side;
        MoveCount = f.MoveCount;
        NoProgressPlies = f.NoProgressPlies;
        _redCaptured.Clear(); _redCaptured.AddRange(f.RedCaptured);
        _blackCaptured.Clear(); _blackCaptured.AddRange(f.BlackCaptured);
        LastMove = f.LastMove;
        WinnerSeat = -1;
        IsDraw = false;
        if (_recentHashes.Count > n) _recentHashes.RemoveRange(_recentHashes.Count - n, n);
        return true;
    }

    public bool TryUndoToSeat(int seat)
    {
        if (_undoStack.Count == 0) return false;
        bool popped = false;
        while (_undoStack.Count > 0)
        {
            TryUndo(1);
            popped = true;
            if (CurrentSeat == seat) break;
        }
        return popped;
    }

    /// <summary>
    /// Builds the strictly fair public view (ZERO hidden piece leakage) for AI and UI.
    /// </summary>
    public DarkChessPublicState CreatePublicState()
    {
        var cells = new DarkChessPublicCell[TotalCells];
        var hiddenCounts = new int[14];
        for (int side = 0; side < 2; side++)
            for (int r = 1; r <= 7; r++)
                hiddenCounts[side * 7 + (r - 1)] = StandardCountsPerRank[r];

        for (int i = 0; i < TotalCells; i++)
        {
            if (_states[i] == DarkChessCellState.Revealed)
            {
                var p = _hiddenBoard[i];
                cells[i] = new DarkChessPublicCell(DarkChessCellState.Revealed, p);
                int ti = p.TypeIndex;
                if (ti >= 0) hiddenCounts[ti] = Math.Max(0, hiddenCounts[ti] - 1);
            }
            else
            {
                cells[i] = new DarkChessPublicCell(_states[i], default);
            }
        }
        foreach (var c in _redCaptured) { int ti = c.TypeIndex; if (ti >= 0) hiddenCounts[ti] = Math.Max(0, hiddenCounts[ti] - 1); }
        foreach (var c in _blackCaptured) { int ti = c.TypeIndex; if (ti >= 0) hiddenCounts[ti] = Math.Max(0, hiddenCounts[ti] - 1); }

        return new DarkChessPublicState(
            cells,
            hiddenCounts,
            CurrentSeat,
            Seat0Side,
            Seat1Side,
            NoProgressPlies,
            _recentHashes.ToArray());
    }

    private int[] ComputeThreatenedCells(DarkChessSide defenderSide)
    {
        if (defenderSide == DarkChessSide.None || IsGameOver) return [];
        var enemySide = OpponentOf(defenderSide);
        var threatened = new HashSet<int>();
        for (int y = 0; y < Rows; y++)
        {
            for (int x = 0; x < Cols; x++)
            {
                int idx = CellIndex(x, y);
                if (_states[idx] != DarkChessCellState.Revealed) continue;
                var attacker = _hiddenBoard[idx];
                if (attacker.Side != enemySide) continue;

                // Adjacent predator
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + OrthoDirs[d].Dx, ny = y + OrthoDirs[d].Dy;
                    if (nx < 0 || nx >= Cols || ny < 0 || ny >= Rows) continue;
                    int nIdx = CellIndex(nx, ny);
                    if (_states[nIdx] == DarkChessCellState.Revealed && attacker.CanCapture(_hiddenBoard[nIdx], false))
                        threatened.Add(nIdx);
                }
                // Enemy Cannon sightlines
                if (attacker.Rank == DarkChessRank.Cannon)
                {
                    for (int d = 0; d < 4; d++)
                    {
                        int dx = OrthoDirs[d].Dx, dy = OrthoDirs[d].Dy;
                        int cx = x + dx, cy = y + dy;
                        bool screen = false;
                        while (cx >= 0 && cx < Cols && cy >= 0 && cy < Rows)
                        {
                            int cIdx = CellIndex(cx, cy);
                            if (_states[cIdx] != DarkChessCellState.Empty)
                            {
                                if (!screen) screen = true;
                                else
                                {
                                    if (_states[cIdx] == DarkChessCellState.Revealed && _hiddenBoard[cIdx].Side == defenderSide)
                                        threatened.Add(cIdx);
                                    break;
                                }
                            }
                            cx += dx; cy += dy;
                        }
                    }
                }
            }
        }
        return threatened.ToArray();
    }

    public int ComputeStateHash()
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + CurrentSeat;
            h = h * 31 + (int)Seat0Side;
            h = h * 31 + MoveCount;
            h = h * 31 + NoProgressPlies;
            for (int i = 0; i < TotalCells; i++)
            {
                h = h * 31 + (int)_states[i];
                if (_states[i] == DarkChessCellState.Revealed)
                    h = h * 31 + _hiddenBoard[i].TypeIndex + 1;
            }
            return h;
        }
    }

    private ulong ComputePositionHash()
    {
        unchecked
        {
            ulong h = (ulong)CurrentSeat * 0x9E3779B97F4A7C15ul;
            for (int i = 0; i < TotalCells; i++)
            {
                ulong v = (ulong)_states[i] << 5;
                if (_states[i] == DarkChessCellState.Revealed) v |= (ulong)(uint)(_hiddenBoard[i].TypeIndex + 1);
                h = (h * 0x100000001B3ul) ^ (v + (ulong)i * 131ul);
            }
            return h;
        }
    }

    private void RecordRecentHash()
    {
        _recentHashes.Add(ComputePositionHash());
        if (_recentHashes.Count > 24) _recentHashes.RemoveAt(0);
    }

    public byte[] ExportAuthoritativeBytes()
    {
        // 32 bytes states + 32 bytes hidden (packed side<<4 | rank)
        var buf = new byte[TotalCells * 2];
        for (int i = 0; i < TotalCells; i++)
        {
            buf[i] = (byte)_states[i];
            buf[TotalCells + i] = (byte)(((byte)_hiddenBoard[i].Side << 4) | (byte)_hiddenBoard[i].Rank);
        }
        return buf;
    }

    public bool LoadAuthoritativeState(byte[] packed, int currentSeat, DarkChessSide seat0Side, DarkChessSide seat1Side, int moveCount, int noProgressPlies)
    {
        if (packed.Length != TotalCells * 2) return false;
        _redCaptured.Clear();
        _blackCaptured.Clear();
        var presentCounts = new int[14];
        for (int i = 0; i < TotalCells; i++)
        {
            _states[i] = (DarkChessCellState)packed[i];
            byte p = packed[TotalCells + i];
            _hiddenBoard[i] = new DarkChessPiece((DarkChessSide)(p >> 4), (DarkChessRank)(p & 0x0F));
            if (_states[i] != DarkChessCellState.Empty)
            {
                int ti = _hiddenBoard[i].TypeIndex;
                if (ti >= 0) presentCounts[ti]++;
            }
        }
        for (int ti = 0; ti < 14; ti++)
        {
            var piece = DarkChessPiece.FromTypeIndex(ti);
            int missing = StandardCountsPerRank[(int)piece.Rank] - presentCounts[ti];
            for (int m = 0; m < missing; m++)
            {
                if (piece.Side == DarkChessSide.Red) _redCaptured.Add(piece);
                else _blackCaptured.Add(piece);
            }
        }
        CurrentSeat = currentSeat;
        Seat0Side = seat0Side;
        Seat1Side = seat1Side;
        MoveCount = moveCount;
        NoProgressPlies = noProgressPlies;
        WinnerSeat = -1;
        IsDraw = false;
        EvaluateEndState(1 - currentSeat);
        return true;
    }

    public DarkChessSnapshot CreateSnapshot()
    {
        var pub = CreatePublicState();
        int faceDown = 0;
        for (int i = 0; i < TotalCells; i++)
            if (_states[i] == DarkChessCellState.FaceDown) faceDown++;
        return new DarkChessSnapshot(
            pub.Cells,
            CurrentSeat,
            Seat0Side,
            Seat1Side,
            CurrentSide,
            WinnerSeat,
            WinnerSide,
            IsDraw,
            IsGameOver,
            MoveCount,
            NoProgressPlies,
            MaxNoProgressPlies,
            faceDown,
            _redCaptured.ToArray(),
            _blackCaptured.ToArray(),
            LastMove,
            ComputeThreatenedCells(CurrentSide),
            ComputeStateHash());
    }
}
