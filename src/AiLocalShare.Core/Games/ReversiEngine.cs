namespace AiLocalShare.Core.Games;

public enum ReversiDisc : byte
{
    Empty = 0,
    Black = 1, // P1 (Cyan / Obsidian Neon)
    White = 2  // P2 (Magenta / Pearl Neon)
}

public readonly record struct ReversiCell(int X, int Y);

public sealed record ReversiConfig(
    int BoardSize = 8,
    bool LocalIsBlack = true)
{
    public static int NormalizeSize(int size) => size switch
    {
        <= 6 => 6,
        <= 8 => 8,
        <= 10 => 10,
        _ => 12
    };
}

public sealed record ReversiMoveRecord(
    int X,
    int Y,
    ReversiDisc Disc,
    ReversiCell[] Flipped,
    int MoveNumber,
    bool OpponentPassed,
    bool IsCorner);

public sealed record ReversiSnapshot(
    int Size,
    byte[] Cells,
    ReversiDisc CurrentTurn,
    ReversiDisc Winner,
    bool IsDraw,
    bool IsGameOver,
    int BlackCount,
    int WhiteCount,
    int MoveCount,
    ReversiCell? LastMove,
    ReversiCell[] LastFlipped,
    ReversiCell[] ValidMoves,
    bool LastMoveCausedPass,
    int StateHash);

/// <summary>
/// Deterministic Reversi / Othello engine supporting 6x6, 8x8 (standard), and 10x10 boards.
/// Provides distance-ordered flip coordinates for domino 3D flip animation, automatic PASS
/// detection, lossless undo stack, and deterministic state hashing for 1v1 LAN verification.
/// </summary>
public sealed class ReversiEngine
{
    private static readonly (int Dx, int Dy)[] Dirs =
        [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];

    private sealed record UndoFrame(
        byte[] Board,
        ReversiDisc CurrentTurn,
        int MoveCount,
        ReversiCell? LastMove,
        ReversiCell[] LastFlipped,
        bool LastMoveCausedPass);

    private byte[] _board;
    private readonly Stack<UndoFrame> _undoStack = new(100);
    private readonly List<ReversiMoveRecord> _history = new(100);

    public int Size { get; }
    public ReversiDisc CurrentTurn { get; private set; } = ReversiDisc.Black;
    public ReversiDisc Winner { get; private set; } = ReversiDisc.Empty;
    public bool IsDraw { get; private set; }
    public bool IsGameOver => Winner != ReversiDisc.Empty || IsDraw;
    public int MoveCount { get; private set; }
    public ReversiCell? LastMove { get; private set; }
    public ReversiCell[] LastFlipped { get; private set; } = [];
    public bool LastMoveCausedPass { get; private set; }
    public int BlackCount { get; private set; }
    public int WhiteCount { get; private set; }

    public event Action<ReversiMoveRecord>? MovePlaced;
    public event Action<ReversiDisc>? TurnPassed;
    public event Action<ReversiDisc, bool>? GameEnded;

    public ReversiEngine(ReversiConfig? config = null)
    {
        var cfg = config ?? new ReversiConfig();
        Size = ReversiConfig.NormalizeSize(cfg.BoardSize);
        _board = new byte[Size * Size];
        Reset();
    }

    public static ReversiDisc OpponentOf(ReversiDisc d) => d == ReversiDisc.Black ? ReversiDisc.White : ReversiDisc.Black;

    public void Reset()
    {
        Array.Clear(_board);
        _undoStack.Clear();
        _history.Clear();
        int m = Size / 2;
        _board[(m - 1) * Size + (m - 1)] = (byte)ReversiDisc.White;
        _board[(m - 1) * Size + m] = (byte)ReversiDisc.Black;
        _board[m * Size + (m - 1)] = (byte)ReversiDisc.Black;
        _board[m * Size + m] = (byte)ReversiDisc.White;
        CurrentTurn = ReversiDisc.Black;
        Winner = ReversiDisc.Empty;
        IsDraw = false;
        MoveCount = 0;
        LastMove = null;
        LastFlipped = [];
        LastMoveCausedPass = false;
        Recount();
    }

    public ReversiDisc GetCell(int x, int y)
    {
        if (x < 0 || x >= Size || y < 0 || y >= Size) return ReversiDisc.Empty;
        return (ReversiDisc)_board[y * Size + x];
    }

    public byte[] CloneRawBoard() => (byte[])_board.Clone();

    public bool IsCorner(int x, int y) => (x == 0 || x == Size - 1) && (y == 0 || y == Size - 1);

    public ReversiCell[] GetFlippedCells(int x, int y, ReversiDisc disc)
    {
        if (disc == ReversiDisc.Empty || x < 0 || x >= Size || y < 0 || y >= Size) return [];
        if (_board[y * Size + x] != 0) return [];
        byte my = (byte)disc;
        byte opp = (byte)OpponentOf(disc);
        List<ReversiCell>? result = null;

        for (int d = 0; d < 8; d++)
        {
            int dx = Dirs[d].Dx, dy = Dirs[d].Dy;
            int cx = x + dx, cy = y + dy;
            int count = 0;
            while (cx >= 0 && cx < Size && cy >= 0 && cy < Size && _board[cy * Size + cx] == opp)
            {
                cx += dx;
                cy += dy;
                count++;
            }
            if (count > 0 && cx >= 0 && cx < Size && cy >= 0 && cy < Size && _board[cy * Size + cx] == my)
            {
                result ??= new List<ReversiCell>(12);
                int fx = x + dx, fy = y + dy;
                for (int i = 0; i < count; i++)
                {
                    result.Add(new ReversiCell(fx, fy));
                    fx += dx;
                    fy += dy;
                }
            }
        }

        if (result is null || result.Count == 0) return [];
        // Order outward from placed disc for crisp domino-wave flip animations!
        result.Sort((a, b) =>
        {
            int da = Math.Max(Math.Abs(a.X - x), Math.Abs(a.Y - y));
            int db = Math.Max(Math.Abs(b.X - x), Math.Abs(b.Y - y));
            return da.CompareTo(db);
        });
        return result.ToArray();
    }

    public ReversiCell[] GetValidMoves(ReversiDisc disc)
    {
        if (disc == ReversiDisc.Empty || IsGameOver) return [];
        var list = new List<ReversiCell>(24);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (_board[y * Size + x] == 0 && HasAnyFlip(x, y, disc))
                    list.Add(new ReversiCell(x, y));
        return list.ToArray();
    }

    public bool HasValidMove(ReversiDisc disc)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (_board[y * Size + x] == 0 && HasAnyFlip(x, y, disc))
                    return true;
        return false;
    }

    private bool HasAnyFlip(int x, int y, ReversiDisc disc)
    {
        byte my = (byte)disc;
        byte opp = (byte)OpponentOf(disc);
        for (int d = 0; d < 8; d++)
        {
            int dx = Dirs[d].Dx, dy = Dirs[d].Dy;
            int cx = x + dx, cy = y + dy;
            int count = 0;
            while (cx >= 0 && cx < Size && cy >= 0 && cy < Size && _board[cy * Size + cx] == opp)
            {
                cx += dx;
                cy += dy;
                count++;
            }
            if (count > 0 && cx >= 0 && cx < Size && cy >= 0 && cy < Size && _board[cy * Size + cx] == my)
                return true;
        }
        return false;
    }

    public bool TryPlace(int x, int y, ReversiDisc? expectedDisc = null)
    {
        if (IsGameOver) return false;
        if (expectedDisc.HasValue && expectedDisc.Value != CurrentTurn) return false;
        var disc = CurrentTurn;
        var flipped = GetFlippedCells(x, y, disc);
        if (flipped.Length == 0) return false;

        _undoStack.Push(new UndoFrame((byte[])_board.Clone(), CurrentTurn, MoveCount, LastMove, LastFlipped, LastMoveCausedPass));

        byte my = (byte)disc;
        _board[y * Size + x] = my;
        foreach (var fc in flipped)
            _board[fc.Y * Size + fc.X] = my;

        MoveCount++;
        LastMove = new ReversiCell(x, y);
        LastFlipped = flipped;
        Recount();

        var opp = OpponentOf(disc);
        bool oppHasMove = HasValidMove(opp);
        bool myHasMove = !oppHasMove && HasValidMove(disc);
        bool oppPassed = false;

        if (oppHasMove)
        {
            CurrentTurn = opp;
            LastMoveCausedPass = false;
        }
        else if (myHasMove)
        {
            // Opponent has no legal move -> automatic PASS back to current player
            CurrentTurn = disc;
            oppPassed = true;
            LastMoveCausedPass = true;
        }
        else
        {
            // Neither side can move (or board full) -> game over!
            LastMoveCausedPass = false;
            if (BlackCount > WhiteCount) Winner = ReversiDisc.Black;
            else if (WhiteCount > BlackCount) Winner = ReversiDisc.White;
            else IsDraw = true;
        }

        var rec = new ReversiMoveRecord(x, y, disc, flipped, MoveCount, oppPassed, IsCorner(x, y));
        _history.Add(rec);
        MovePlaced?.Invoke(rec);

        if (oppPassed)
            TurnPassed?.Invoke(opp);
        if (IsGameOver)
            GameEnded?.Invoke(Winner, IsDraw);
        return true;
    }

    public bool TryUndo(int steps = 1)
    {
        if (_undoStack.Count == 0 || steps <= 0) return false;
        int n = Math.Min(steps, _undoStack.Count);
        UndoFrame? frame = null;
        for (int i = 0; i < n; i++)
        {
            frame = _undoStack.Pop();
            if (_history.Count > 0) _history.RemoveAt(_history.Count - 1);
        }
        if (frame is null) return false;
        _board = frame.Board;
        CurrentTurn = frame.CurrentTurn;
        MoveCount = frame.MoveCount;
        LastMove = frame.LastMove;
        LastFlipped = frame.LastFlipped;
        LastMoveCausedPass = frame.LastMoveCausedPass;
        Winner = ReversiDisc.Empty;
        IsDraw = false;
        Recount();
        return true;
    }

    public bool TryUndoToTurn(ReversiDisc targetTurn)
    {
        if (_undoStack.Count == 0) return false;
        bool popped = false;
        while (_undoStack.Count > 0)
        {
            TryUndo(1);
            popped = true;
            if (CurrentTurn == targetTurn) break;
        }
        return popped;
    }

    /// <summary>
    /// Self-healing authoritative state restore for 1v1 LAN sync recovery.
    /// </summary>
    public bool LoadAuthoritativeState(byte[] cells, ReversiDisc currentTurn, int moveCount, ReversiCell? lastMove)
    {
        if (cells.Length != Size * Size) return false;
        Array.Copy(cells, _board, _board.Length);
        CurrentTurn = currentTurn;
        MoveCount = Math.Max(0, moveCount);
        LastMove = lastMove;
        LastFlipped = [];
        LastMoveCausedPass = false;
        Winner = ReversiDisc.Empty;
        IsDraw = false;
        Recount();
        if (!HasValidMove(ReversiDisc.Black) && !HasValidMove(ReversiDisc.White))
        {
            if (BlackCount > WhiteCount) Winner = ReversiDisc.Black;
            else if (WhiteCount > BlackCount) Winner = ReversiDisc.White;
            else IsDraw = true;
        }
        return true;
    }

    public int ComputeStateHash()
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + Size;
            h = h * 31 + (int)CurrentTurn;
            h = h * 31 + MoveCount;
            for (int i = 0; i < _board.Length; i++)
                h = h * 31 + _board[i];
            return h;
        }
    }

    public ReversiSnapshot CreateSnapshot() => new(
        Size,
        (byte[])_board.Clone(),
        CurrentTurn,
        Winner,
        IsDraw,
        IsGameOver,
        BlackCount,
        WhiteCount,
        MoveCount,
        LastMove,
        LastFlipped,
        GetValidMoves(CurrentTurn),
        LastMoveCausedPass,
        ComputeStateHash());

    private void Recount()
    {
        int b = 0, w = 0;
        for (int i = 0; i < _board.Length; i++)
        {
            if (_board[i] == (byte)ReversiDisc.Black) b++;
            else if (_board[i] == (byte)ReversiDisc.White) w++;
        }
        BlackCount = b;
        WhiteCount = w;
    }
}
