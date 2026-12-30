namespace AiLocalShare.Core.Games;

public enum GomokuStone : byte
{
    Empty = 0,
    Black = 1, // P1 (Cyan Neon)
    White = 2  // P2 (Magenta Neon)
}

public readonly record struct GomokuCell(int X, int Y);

public sealed record GomokuConfig(
    int BoardSize = 15,
    int Seed = 0,
    bool LocalIsBlack = true)
{
    public static int NormalizeSize(int size) => size switch
    {
        <= 13 => 13,
        >= 18 => 19,
        _ => 15
    };
}

public sealed record GomokuMoveRecord(int X, int Y, GomokuStone Stone, int MoveNumber);

public sealed record GomokuThreat(GomokuCell[] Cells, GomokuStone Owner, int Severity, GomokuCell[]? CriticalCells = null); // Severity: 3=live3, 4=rush4/open4 (1-move to win!)

public sealed record GomokuSnapshot(
    int Size,
    byte[] Cells,
    GomokuStone CurrentTurn,
    GomokuStone Winner,
    bool IsDraw,
    bool IsGameOver,
    int MoveCount,
    GomokuCell? LastMove,
    GomokuCell[] WinLine,
    GomokuThreat[] Threats,
    int BlackWins = 0,
    int WhiteWins = 0);

/// <summary>
/// Pure deterministic free-rule Gomoku (5-in-a-row, no forbidden moves) engine
/// supporting 13x13, 15x15, and 19x19 boards with win-line coordinates,
/// tactical threat highlights (live-3 / rush-4 / open-4), and clean undo support.
/// </summary>
public sealed class GomokuEngine
{
    private static readonly (int Dx, int Dy)[] Axes = [(1, 0), (0, 1), (1, 1), (1, -1)];

    private byte[] _board;
    private readonly List<GomokuMoveRecord> _history = new(256);

    public int Size { get; }
    public GomokuStone CurrentTurn { get; private set; } = GomokuStone.Black;
    public GomokuStone Winner { get; private set; } = GomokuStone.Empty;
    public bool IsDraw { get; private set; }
    public bool IsGameOver => Winner != GomokuStone.Empty || IsDraw;
    public int MoveCount => _history.Count;
    public GomokuCell? LastMove => _history.Count > 0 ? new GomokuCell(_history[^1].X, _history[^1].Y) : null;
    public GomokuCell[] WinLine { get; private set; } = [];
    public GomokuThreat[] Threats { get; private set; } = [];

    public event Action<GomokuMoveRecord>? MovePlaced;
    public event Action<GomokuStone, GomokuCell[]>? GameEnded;
    public event Action? BoardReset;

    public GomokuEngine(GomokuConfig? config = null)
    {
        var cfg = config ?? new GomokuConfig();
        Size = GomokuConfig.NormalizeSize(cfg.BoardSize);
        _board = new byte[Size * Size];
    }

    public void Reset()
    {
        Array.Clear(_board);
        _history.Clear();
        CurrentTurn = GomokuStone.Black;
        Winner = GomokuStone.Empty;
        IsDraw = false;
        WinLine = [];
        Threats = [];
        BoardReset?.Invoke();
    }

    public GomokuStone GetCell(int x, int y)
    {
        if (x < 0 || x >= Size || y < 0 || y >= Size) return GomokuStone.Empty;
        return (GomokuStone)_board[y * Size + x];
    }

    public byte[] CloneRawBoard() => (byte[])_board.Clone();

    public IReadOnlyList<GomokuMoveRecord> GetHistory() => _history;

    public bool TryPlace(int x, int y, GomokuStone? expectedStone = null)
    {
        if (IsGameOver) return false;
        if (x < 0 || x >= Size || y < 0 || y >= Size) return false;
        if (expectedStone.HasValue && expectedStone.Value != CurrentTurn) return false;
        int idx = y * Size + x;
        if (_board[idx] != 0) return false;

        var stone = CurrentTurn;
        _board[idx] = (byte)stone;
        var rec = new GomokuMoveRecord(x, y, stone, _history.Count + 1);
        _history.Add(rec);

        var winLine = FindWinLine(x, y, stone);
        if (winLine.Length >= 5)
        {
            Winner = stone;
            WinLine = winLine;
            Threats = [];
            MovePlaced?.Invoke(rec);
            GameEnded?.Invoke(Winner, winLine);
            return true;
        }

        if (_history.Count >= Size * Size)
        {
            IsDraw = true;
            Threats = [];
            MovePlaced?.Invoke(rec);
            GameEnded?.Invoke(GomokuStone.Empty, []);
            return true;
        }

        CurrentTurn = stone == GomokuStone.Black ? GomokuStone.White : GomokuStone.Black;
        Threats = ScanThreats(_board, Size);
        MovePlaced?.Invoke(rec);
        return true;
    }

    public bool UndoLast(int count = 1)
    {
        if (_history.Count == 0 || count <= 0) return false;
        int remove = Math.Min(count, _history.Count);
        for (int i = 0; i < remove; i++)
        {
            var last = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            _board[last.Y * Size + last.X] = 0;
            CurrentTurn = last.Stone;
        }
        Winner = GomokuStone.Empty;
        IsDraw = false;
        WinLine = [];
        Threats = ScanThreats(_board, Size);
        return true;
    }

    public void LoadSnapshot(byte[] cells, GomokuStone currentTurn, GomokuStone winner, bool isDraw, GomokuCell? lastMove, GomokuCell[]? winLine)
    {
        if (cells.Length != _board.Length) return;
        Array.Copy(cells, _board, _board.Length);
        _history.Clear();
        int count = 0;
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] != 0) count++;
        if (lastMove.HasValue && GetCell(lastMove.Value.X, lastMove.Value.Y) != GomokuStone.Empty)
            _history.Add(new GomokuMoveRecord(lastMove.Value.X, lastMove.Value.Y, GetCell(lastMove.Value.X, lastMove.Value.Y), count));
        CurrentTurn = currentTurn;
        Winner = winner;
        IsDraw = isDraw;
        WinLine = winLine ?? [];
        Threats = IsGameOver ? [] : ScanThreats(_board, Size);
    }

    public GomokuSnapshot CreateSnapshot() => new(
        Size,
        (byte[])_board.Clone(),
        CurrentTurn,
        Winner,
        IsDraw,
        IsGameOver,
        MoveCount,
        LastMove,
        WinLine,
        Threats);

    public GomokuCell[] FindWinLine(int x, int y, GomokuStone stone) => FindWinLine(_board, Size, x, y, (byte)stone);

    public static GomokuCell[] FindWinLine(byte[] board, int size, int x, int y, byte stone)
    {
        if (stone == 0) return [];
        foreach (var (dx, dy) in Axes)
        {
            var line = new List<GomokuCell>(9) { new(x, y) };
            for (int dir = -1; dir <= 1; dir += 2)
            {
                for (int step = 1; step < 8; step++)
                {
                    int nx = x + dx * step * dir;
                    int ny = y + dy * step * dir;
                    if (nx < 0 || nx >= size || ny < 0 || ny >= size) break;
                    if (board[ny * size + nx] != stone) break;
                    if (dir < 0) line.Insert(0, new GomokuCell(nx, ny));
                    else line.Add(new GomokuCell(nx, ny));
                }
            }
            if (line.Count >= 5)
                return line.ToArray();
        }
        return [];
    }

    public static bool HasFiveInARow(byte[] board, int size, int x, int y, byte stone)
    {
        foreach (var (dx, dy) in Axes)
        {
            int cnt = 1;
            for (int dir = -1; dir <= 1; dir += 2)
            {
                for (int step = 1; step <= 4; step++)
                {
                    int nx = x + dx * step * dir;
                    int ny = y + dy * step * dir;
                    if (nx < 0 || nx >= size || ny < 0 || ny >= size) break;
                    if (board[ny * size + nx] != stone) break;
                    cnt++;
                }
            }
            if (cnt >= 5) return true;
        }
        return false;
    }

    public static GomokuThreat[] ScanThreats(byte[] board, int size)
    {
        var results = new List<GomokuThreat>(12);
        var seen = new HashSet<string>();

        bool InBounds(int x, int y) => x >= 0 && x < size && y >= 0 && y < size;

        void AddThreat(GomokuCell[] cells, byte st, int sev, GomokuCell[] crit)
        {
            if (crit.Length == 0) return;
            var sortedCrit = crit.OrderBy(c => c.Y * size + c.X).ToArray();
            string key = $"{st}:{sev}:{string.Join(",", sortedCrit.Select(c => $"{c.X}_{c.Y}"))}";
            if (!seen.Add(key)) return;
            results.Add(new GomokuThreat(cells, (GomokuStone)st, sev, sortedCrit));
        }

        // 1. Scan 5-cell windows for contiguous 4 AND broken-4 (XXXX_, _XXXX, XXX_X, XX_XX, X_XXX)
        //    and 6-cell windows for live-3 (_XXX_) AND broken live-3 (_X_XX_, _XX_X_)
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                foreach (var (dx, dy) in Axes)
                {
                    // 5-cell window -> Severity 4 (1 move to win!)
                    int ex5 = x + dx * 4, ey5 = y + dy * 4;
                    if (InBounds(ex5, ey5))
                    {
                        byte st = 0;
                        bool mixed = false;
                        int stoneCnt = 0;
                        var empties = new List<GomokuCell>(2);
                        var stones = new List<GomokuCell>(4);
                        for (int i = 0; i < 5; i++)
                        {
                            int cx = x + dx * i, cy = y + dy * i;
                            byte v = board[cy * size + cx];
                            if (v == 0) empties.Add(new GomokuCell(cx, cy));
                            else
                            {
                                if (st == 0) st = v;
                                else if (st != v) { mixed = true; break; }
                                stoneCnt++;
                                stones.Add(new GomokuCell(cx, cy));
                            }
                        }
                        if (!mixed && st != 0 && stoneCnt == 4 && empties.Count == 1)
                            AddThreat(stones.ToArray(), st, 4, empties.ToArray());
                    }

                    // 6-cell window with empty ends -> Severity 3 (contiguous live-3 OR broken live-3: _XXX_, _X_XX_, _XX_X_)
                    int ex6 = x + dx * 5, ey6 = y + dy * 5;
                    if (InBounds(ex6, ey6) && board[y * size + x] == 0 && board[ey6 * size + ex6] == 0)
                    {
                        byte st = 0;
                        bool mixed = false;
                        int stoneCnt = 0;
                        var innerEmpties = new List<GomokuCell>(2);
                        var stones = new List<GomokuCell>(3);
                        for (int i = 1; i <= 4; i++)
                        {
                            int cx = x + dx * i, cy = y + dy * i;
                            byte v = board[cy * size + cx];
                            if (v == 0) innerEmpties.Add(new GomokuCell(cx, cy));
                            else
                            {
                                if (st == 0) st = v;
                                else if (st != v) { mixed = true; break; }
                                stoneCnt++;
                                stones.Add(new GomokuCell(cx, cy));
                            }
                        }
                        if (!mixed && st != 0 && stoneCnt == 3 && innerEmpties.Count == 1)
                        {
                            // Priority critical cells: the inner gap (for broken live-3) or both open ends (for contiguous live-3)
                            bool isContiguous = innerEmpties[0].X == x + dx && innerEmpties[0].Y == y + dy
                                             || innerEmpties[0].X == x + dx * 4 && innerEmpties[0].Y == y + dy * 4;
                            var crit = isContiguous
                                ? new[] { new GomokuCell(x + dx, y + dy), new GomokuCell(x + dx * 4, y + dy * 4) }
                                : innerEmpties.ToArray();
                            AddThreat(stones.ToArray(), st, 3, crit);
                        }
                    }
                }
            }
        }

        // 2. Scan empty intersection FORK / KEY cells (playing here creates >= 2 simultaneous threats: 4+3, 3+3, 4+4!)
        var existingCrit = new HashSet<int>();
        foreach (var t in results)
            if (t.Severity >= 4 && t.CriticalCells is not null)
                foreach (var c in t.CriticalCells) existingCrit.Add(c.Y * size + c.X);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int idx = y * size + x;
                if (board[idx] != 0 || existingCrit.Contains(idx)) continue;
                bool hasNeighbor = false;
                for (int ny = Math.Max(0, y - 2); ny <= Math.Min(size - 1, y + 2) && !hasNeighbor; ny++)
                    for (int nx = Math.Max(0, x - 2); nx <= Math.Min(size - 1, x + 2); nx++)
                        if (board[ny * size + nx] != 0) { hasNeighbor = true; break; }
                if (!hasNeighbor) continue;

                for (byte st = 1; st <= 2; st++)
                {
                    board[idx] = st;
                    int rush4 = 0, live3 = 0;
                    foreach (var (dx, dy) in Axes)
                    {
                        var (len, openEnds, hasGapFour, hasGapLiveThree) = InspectAxisThreats(board, size, x, y, dx, dy, st);
                        if (len == 4 && openEnds >= 1) rush4++;
                        else if (hasGapFour) rush4++;
                        else if (len == 3 && openEnds == 2) live3++;
                        else if (hasGapLiveThree) live3++;
                    }
                    board[idx] = 0;

                    if (rush4 >= 2 || (rush4 >= 1 && live3 >= 1) || live3 >= 2)
                    {
                        // Severity 3 with single critical cell marked as key fork point!
                        AddThreat([new GomokuCell(x, y)], st, 3, [new GomokuCell(x, y)]);
                    }
                }
            }
        }

        return results.ToArray();
    }

    private static (int ContigLen, int OpenEnds, bool HasGapFour, bool HasGapLiveThree)
        InspectAxisThreats(byte[] board, int size, int x, int y, int dx, int dy, byte st)
    {
        bool InB(int cx, int cy) => cx >= 0 && cx < size && cy >= 0 && cy < size;
        int len = 1, opens = 0;
        int cx = x + dx, cy = y + dy;
        while (InB(cx, cy) && board[cy * size + cx] == st) { len++; cx += dx; cy += dy; }
        if (InB(cx, cy) && board[cy * size + cx] == 0) opens++;
        cx = x - dx; cy = y - dy;
        while (InB(cx, cy) && board[cy * size + cx] == st) { len++; cx -= dx; cy -= dy; }
        if (InB(cx, cy) && board[cy * size + cx] == 0) opens++;

        bool gap4 = false, gapL3 = false;
        for (int off = -4; off <= 0; off++)
        {
            int sx = x + dx * off, sy = y + dy * off;
            int ex = sx + dx * 4, ey = sy + dy * 4;
            if (!InB(sx, sy) || !InB(ex, ey)) continue;
            int cnt = 0; bool bad = false;
            for (int i = 0; i < 5; i++)
            {
                byte v = board[(sy + dy * i) * size + (sx + dx * i)];
                if (v == st) cnt++;
                else if (v != 0) { bad = true; break; }
            }
            if (!bad && cnt == 4) gap4 = true;
        }
        for (int off = -4; off <= -1; off++)
        {
            int sx = x + dx * off, sy = y + dy * off;
            int ex = sx + dx * 5, ey = sy + dy * 5;
            if (!InB(sx, sy) || !InB(ex, ey)) continue;
            if (board[sy * size + sx] != 0 || board[ey * size + ex] != 0) continue;
            int cnt = 0; bool bad = false;
            for (int i = 1; i <= 4; i++)
            {
                byte v = board[(sy + dy * i) * size + (sx + dx * i)];
                if (v == st) cnt++;
                else if (v != 0) { bad = true; break; }
            }
            if (!bad && cnt == 3) gapL3 = true;
        }

        return (len, opens, gap4, gapL3);
    }
}
