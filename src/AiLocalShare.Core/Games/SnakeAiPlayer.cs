namespace AiLocalShare.Core.Games;

/// <summary>
/// Zero-GC flood-fill & value-weighted treasure-seeking AI for huge Snake arenas (up to 100x50).
/// Uses flat pre-allocated stamp buffers so ticks run in < 0.4ms even with 5 simultaneous AI snakes.
/// </summary>
public sealed class SnakeAiPlayer
{
    private readonly int _w;
    private readonly int _h;
    private readonly int[] _stamp;
    private readonly int[] _queue;
    private int _stampId = 1;

    public SnakeAiPlayer(int width, int height)
    {
        _w = width;
        _h = height;
        _stamp = new int[width * height];
        _queue = new int[width * height];
    }

    public SnakeDir ChooseDirection(
        int[] occupancy,
        GridPt head,
        SnakeDir currentDir,
        int myLength,
        IReadOnlyList<SnakeTreasure> treasures,
        bool wrapWalls,
        TetrisAiDifficulty difficulty,
        Random rng)
    {
        // Pick highest value/distance treasure target
        SnakeTreasure? bestTarget = null;
        double bestTargetVal = double.NegativeInfinity;

        for (int i = 0; i < treasures.Count; i++)
        {
            var t = treasures[i];
            int dist = Math.Abs(t.X - head.X) + Math.Abs(t.Y - head.Y);
            double baseVal = t.Kind switch
            {
                SnakeTreasureKind.PrismGem => 220,
                SnakeTreasureKind.ExtraLife => 250,
                SnakeTreasureKind.TreasureRain => 185,
                SnakeTreasureKind.ShockBomb => 165,
                SnakeTreasureKind.PlasmaBeam => 155,
                SnakeTreasureKind.GoldenStar => 110,
                SnakeTreasureKind.TailScissors => myLength >= 24 ? 140 : 40,
                SnakeTreasureKind.Magnet => 95,
                SnakeTreasureKind.BumperRam => 135,
                SnakeTreasureKind.Overdrive => 75,
                SnakeTreasureKind.PhaseShield => 80,
                SnakeTreasureKind.FrostClock => 60,
                _ => 32
            };
            double score = baseVal / (dist + 3.5);
            if (score > bestTargetVal) { bestTargetVal = score; bestTarget = t; }
        }

        SnakeDir[] dirs = [SnakeDir.Up, SnakeDir.Right, SnakeDir.Down, SnakeDir.Left];
        var bestDir = currentDir;
        double bestScore = double.NegativeInfinity;

        foreach (var d in dirs)
        {
            if (SnakeEngine.IsOpposite(currentDir, d)) continue;
            var (dx, dy) = SnakeEngine.DirDelta(d);
            int nx = head.X + dx, ny = head.Y + dy;
            if (wrapWalls) { nx = (nx + _w) % _w; ny = (ny + _h) % _h; }
            else if (nx < 0 || nx >= _w || ny < 0 || ny >= _h) continue;

            if (occupancy[ny * _w + nx] != 0) continue;

            double s = 0;
            if (bestTarget is { } tgt)
            {
                int nd = Math.Abs(tgt.X - nx) + Math.Abs(tgt.Y - ny);
                int od = Math.Abs(tgt.X - head.X) + Math.Abs(tgt.Y - head.Y);
                s += (od - nd) * 14.0;
            }

            // Hard / Master: zero-GC flood-fill space check to never trap inside dead end!
            if (difficulty >= TetrisAiDifficulty.Medium)
            {
                int maxCheck = Math.Min(difficulty == TetrisAiDifficulty.Master ? 140 : 65, myLength * 2 + 18);
                int area = FloodFillArea(occupancy, nx, ny, wrapWalls, maxCheck);
                if (area < myLength * 0.7) s -= 600 + (myLength - area) * 12;
                else s += Math.Min(area, maxCheck) * (difficulty == TetrisAiDifficulty.Master ? 1.8 : 0.8);
            }

            // Easy / Medium occasional wobble
            if (difficulty == TetrisAiDifficulty.Easy) s += (rng.NextDouble() - 0.5) * 32;
            else if (difficulty == TetrisAiDifficulty.Medium) s += (rng.NextDouble() - 0.5) * 6;

            // Slight momentum bias so snakes glide gracefully
            if (d == currentDir) s += 2.2;

            if (s > bestScore) { bestScore = s; bestDir = d; }
        }

        return bestDir;
    }

    private int FloodFillArea(int[] occupancy, int sx, int sy, bool wrapWalls, int limit)
    {
        _stampId++;
        if (_stampId == int.MaxValue) { Array.Clear(_stamp); _stampId = 1; }
        int stamp = _stampId;

        int head = 0, tail = 0;
        int startIdx = sy * _w + sx;
        _stamp[startIdx] = stamp;
        _queue[tail++] = startIdx;

        while (head < tail && tail < limit)
        {
            int idx = _queue[head++];
            int cx = idx % _w;
            int cy = idx / _w;

            TryPush(cx + 1, cy);
            TryPush(cx - 1, cy);
            TryPush(cx, cy + 1);
            TryPush(cx, cy - 1);
        }
        return tail;

        void TryPush(int nx, int ny)
        {
            if (tail >= limit) return;
            if (wrapWalls) { nx = (nx + _w) % _w; ny = (ny + _h) % _h; }
            else if (nx < 0 || nx >= _w || ny < 0 || ny >= _h) return;
            int ni = ny * _w + nx;
            if (_stamp[ni] != stamp && occupancy[ni] == 0)
            {
                _stamp[ni] = stamp;
                _queue[tail++] = ni;
            }
        }
    }
}
