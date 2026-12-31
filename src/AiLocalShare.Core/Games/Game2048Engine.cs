namespace AiLocalShare.Core.Games;

public enum MoveDir2048 : byte
{
    Left = 0,
    Right = 1,
    Up = 2,
    Down = 3
}

public sealed record Game2048Config(
    int Size = 4,
    int Seed = 0,
    bool BattleMode = false)
{
    public int NormalizedSize => Size >= 5 ? 5 : 4;
}

public sealed record TileSlideTrack(
    int FromX,
    int FromY,
    int ToX,
    int ToY,
    int Value,
    bool MergedAway);

public sealed record Game2048MoveAnim(
    MoveDir2048 Dir,
    TileSlideTrack[] Slides,
    (int X, int Y, int Value)[] MergedCells,
    (int X, int Y, int Value)? SpawnedTile,
    (int X, int Y)? SpawnedIce);

public sealed record Game2048MergeEvent(
    int MaxTileMerged,
    int MergeCount,
    int AttackSent,
    (int X, int Y, int Value)[] MergedCells);

public sealed record Game2048Snapshot(
    int Size,
    int[] Cells,       // 0=empty, >0=tile value, -1=locked ice brick!
    int Score,
    int MaxTile,
    int Moves,
    int UndoLeft,
    int PendingIce,
    bool Reached2048,
    bool IsGameOver,
    bool IsPaused);

/// <summary>
/// Deterministic 2048 Battle engine supporting 4x4 & 5x5 boards,
/// Undo (Solo/AI), Shuffle, Battle Ice-Brick attacks (128+ sends ice, 512+ melts own ice),
/// and clean snapshot sync for LAN PvP and AI duels.
/// </summary>
public sealed class Game2048Engine
{
    private int[] _cells;
    private readonly List<(int[] Cells, int Score, int Moves)> _undoStack = new();
    private int _rngState;
    private bool _battleMode;

    public int Size { get; }
    public int Seed { get; }
    public int Score { get; private set; }
    public int MaxTile { get; private set; }
    public int Moves { get; private set; }
    public int UndoLeft { get; private set; } = 3;
    public int PendingIce { get; private set; }
    public bool Reached2048 { get; private set; }
    public bool IsGameOver { get; private set; }
    public bool IsPaused { get; set; }

    public event Action<Game2048MergeEvent>? Merged;
    public event Action<Game2048MoveAnim>? MoveAnimated;
    public event Action<int>? AttackGenerated;
    public event Action? GameOverTriggered;
    public event Action? Reached2048Triggered;

    public Game2048Engine(Game2048Config? config = null)
    {
        var cfg = config ?? new Game2048Config();
        Size = cfg.NormalizedSize;
        Seed = cfg.Seed == 0 ? Environment.TickCount : cfg.Seed;
        _battleMode = cfg.BattleMode;
        _cells = new int[Size * Size];
        Reset(Seed);
    }

    public void Reset(int? seed = null)
    {
        int s = seed ?? Seed;
        _rngState = s == 0 ? 0x2048BEEF : s;
        Array.Clear(_cells);
        _undoStack.Clear();
        Score = 0;
        MaxTile = 0;
        Moves = 0;
        UndoLeft = 3;
        PendingIce = 0;
        Reached2048 = false;
        IsGameOver = false;
        IsPaused = false;
        SpawnRandomTile();
        SpawnRandomTile();
    }

    public int[] CloneCells() => (int[])_cells.Clone();

    public void ReceiveIceAttack(int count)
    {
        if (count <= 0 || IsGameOver) return;
        PendingIce = Math.Min(4, PendingIce + count);
    }

    public bool TryMove(MoveDir2048 dir)
    {
        if (IsGameOver || IsPaused) return false;
        var prevCells = (int[])_cells.Clone();
        int prevScore = Score;

        var merged = new List<(int X, int Y, int Value)>();
        var slides = new List<TileSlideTrack>(Size * Size);
        bool moved = ApplyMoveInternal(_cells, Size, dir, out int gain, out int maxMerged, merged, slides);
        if (!moved) return false;

        _undoStack.Add((prevCells, prevScore, Moves));
        while (_undoStack.Count > 10) _undoStack.RemoveAt(0);

        Score += gain;
        Moves++;
        if (maxMerged > MaxTile) MaxTile = maxMerged;

        // Melt ice adjacent to merges!
        if (merged.Count > 0)
        {
            foreach (var (mx, my, _) in merged)
            {
                MeltIfIce(mx + 1, my); MeltIfIce(mx - 1, my);
                MeltIfIce(mx, my + 1); MeltIfIce(mx, my - 1);
            }
        }

        int attack = 0;
        if (maxMerged >= 512)
        {
            for (int i = 0; i < _cells.Length; i++) if (_cells[i] == -1) _cells[i] = 0;
            attack = 2;
        }
        else if (maxMerged >= 256) attack = 2;
        else if (maxMerged >= 128 || merged.Count >= 3) attack = 1;

        if (merged.Count > 0)
            Merged?.Invoke(new Game2048MergeEvent(maxMerged, merged.Count, attack, merged.ToArray()));
        if (attack > 0)
            AttackGenerated?.Invoke(attack);

        if (!Reached2048 && MaxTile >= 2048)
        {
            Reached2048 = true;
            Reached2048Triggered?.Invoke();
            if (_battleMode)
            {
                MoveAnimated?.Invoke(new Game2048MoveAnim(dir, slides.ToArray(), merged.ToArray(), null, null));
                IsGameOver = true;
                return true;
            }
        }

        var spawnedTile = SpawnRandomTile();

        // Drop pending ice brick if safe space remains
        (int X, int Y)? spawnedIce = null;
        if (PendingIce > 0 && CountEmpty(_cells) >= 3)
        {
            PendingIce--;
            spawnedIce = SpawnIceBrick();
        }

        MoveAnimated?.Invoke(new Game2048MoveAnim(dir, slides.ToArray(), merged.ToArray(), spawnedTile, spawnedIce));

        if (!HasAnyMove(_cells, Size))
        {
            IsGameOver = true;
            GameOverTriggered?.Invoke();
        }

        return true;
    }

    public bool TryUndo()
    {
        if (UndoLeft <= 0 || _undoStack.Count == 0 || IsGameOver) return false;
        var (cells, score, moves) = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _cells = cells;
        Score = score;
        Moves = moves;
        UndoLeft--;
        MaxTile = _cells.Where(v => v > 0).DefaultIfEmpty(0).Max();
        return true;
    }

    public bool TryShuffle()
    {
        if (IsGameOver) return false;
        var vals = new List<int>(_cells.Length);
        for (int i = 0; i < _cells.Length; i++) { if (_cells[i] > 0) vals.Add(_cells[i]); _cells[i] = 0; }
        for (int i = vals.Count - 1; i > 0; i--) { int j = NextRng(i + 1); (vals[i], vals[j]) = (vals[j], vals[i]); }
        for (int i = 0; i < vals.Count; i++) _cells[i] = vals[i];
        return true;
    }

    private void MeltIfIce(int x, int y)
    {
        if (x < 0 || x >= Size || y < 0 || y >= Size) return;
        if (_cells[y * Size + x] == -1) _cells[y * Size + x] = 0;
    }

    private (int X, int Y, int Value)? SpawnRandomTile()
    {
        var empties = new List<int>(_cells.Length);
        for (int i = 0; i < _cells.Length; i++)
            if (_cells[i] == 0) empties.Add(i);
        if (empties.Count == 0) return null;
        int idx = empties[NextRng(empties.Count)];
        int val = NextRng(10) < 9 ? 2 : 4;
        _cells[idx] = val;
        if (val > MaxTile) MaxTile = val;
        return (idx % Size, idx / Size, val);
    }

    private (int X, int Y)? SpawnIceBrick()
    {
        var empties = new List<int>(_cells.Length);
        for (int i = 0; i < _cells.Length; i++)
            if (_cells[i] == 0) empties.Add(i);
        if (empties.Count == 0) return null;
        int idx = empties[NextRng(empties.Count)];
        _cells[idx] = -1;
        return (idx % Size, idx / Size);
    }

    private static int CountEmpty(int[] c) { int n = 0; for (int i = 0; i < c.Length; i++) if (c[i] == 0) n++; return n; }

    public Game2048Snapshot CreateSnapshot() =>
        new(Size, (int[])_cells.Clone(), Score, MaxTile, Moves, UndoLeft, PendingIce, Reached2048, IsGameOver, IsPaused);

    public static bool HasAnyMove(int[] cells, int size)
    {
        for (int i = 0; i < cells.Length; i++) if (cells[i] == 0) return true;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int v = cells[y * size + x];
                if (v <= 0) continue;
                if (x + 1 < size && cells[y * size + x + 1] == v) return true;
                if (y + 1 < size && cells[(y + 1) * size + x] == v) return true;
            }
        }
        return false;
    }

    public static bool ApplyMoveInternal(int[] cells, int size, MoveDir2048 dir,
        out int scoreGain, out int maxMerged,
        List<(int X, int Y, int Value)>? mergedOut = null,
        List<TileSlideTrack>? slidesOut = null)
    {
        bool anyMoved = false;
        scoreGain = 0;
        maxMerged = 0;
        var line = new int[size];

        for (int i = 0; i < size; i++)
        {
            for (int j = 0; j < size; j++)
            {
                var (x, y) = MapCoord(size, dir, i, j);
                line[j] = cells[y * size + x];
            }

            // Compress segments split by locked ice (-1)
            var outLine = (int[])line.Clone();
            int segStart = 0;
            while (segStart < size)
            {
                if (line[segStart] == -1) { segStart++; continue; }
                int segEnd = segStart;
                while (segEnd < size && line[segEnd] != -1) segEnd++;

                var vals = new List<(int Val, int SrcJ)>(segEnd - segStart);
                for (int k = segStart; k < segEnd; k++) if (line[k] > 0) vals.Add((line[k], k));

                int write = segStart;
                for (int k = 0; k < vals.Count; k++)
                {
                    if (k + 1 < vals.Count && vals[k].Val == vals[k + 1].Val)
                    {
                        int nv = vals[k].Val * 2;
                        outLine[write] = nv;
                        scoreGain += nv;
                        if (nv > maxMerged) maxMerged = nv;
                        var (mx, my) = MapCoord(size, dir, i, write);
                        mergedOut?.Add((mx, my, nv));
                        if (slidesOut is not null)
                        {
                            var (f1x, f1y) = MapCoord(size, dir, i, vals[k].SrcJ);
                            var (f2x, f2y) = MapCoord(size, dir, i, vals[k + 1].SrcJ);
                            slidesOut.Add(new TileSlideTrack(f1x, f1y, mx, my, vals[k].Val, true));
                            slidesOut.Add(new TileSlideTrack(f2x, f2y, mx, my, vals[k + 1].Val, true));
                        }
                        write++;
                        k++;
                    }
                    else
                    {
                        outLine[write] = vals[k].Val;
                        if (slidesOut is not null)
                        {
                            var (fx, fy) = MapCoord(size, dir, i, vals[k].SrcJ);
                            var (tx, ty) = MapCoord(size, dir, i, write);
                            slidesOut.Add(new TileSlideTrack(fx, fy, tx, ty, vals[k].Val, false));
                        }
                        write++;
                    }
                }
                while (write < segEnd) outLine[write++] = 0;
                segStart = segEnd;
            }

            for (int j = 0; j < size; j++)
            {
                if (outLine[j] != line[j]) anyMoved = true;
                var (x, y) = MapCoord(size, dir, i, j);
                cells[y * size + x] = outLine[j];
            }
        }
        return anyMoved;
    }

    private static (int X, int Y) MapCoord(int size, MoveDir2048 dir, int i, int j) => dir switch
    {
        MoveDir2048.Left => (j, i),
        MoveDir2048.Right => (size - 1 - j, i),
        MoveDir2048.Up => (i, j),
        _ => (i, size - 1 - j)
    };

    private int NextRng(int max) { uint x = (uint)_rngState; x ^= x << 13; x ^= x >> 17; x ^= x << 5; _rngState = (int)x; return (int)(x % (uint)max); }
}
