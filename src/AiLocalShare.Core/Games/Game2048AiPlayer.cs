namespace AiLocalShare.Core.Games;

public sealed record Game2048HintPlan(
    MoveDir2048 BestDir,
    int ScoreGain,
    int MaxMerged,
    TileSlideTrack[] Slides,
    (int X, int Y, int Value)[] MergedCells,
    double[] DirNormScores, // Indexed by (int)MoveDir2048 [Left, Right, Up, Down]; [0.15..1.0], or -1 if illegal
    bool[] DirLegal);

/// <summary>
/// 4-tier 2048 AI using Snake monotonic corner-weight heuristic, smoothness, empty-cell bonus,
/// and bounded Expectimax search on Hard / Master.
/// </summary>
public sealed class Game2048AiPlayer
{
    private readonly Game2048Engine _engine;
    private readonly Random _rng;
    private double _cooldownMs;

    public TetrisAiDifficulty Difficulty { get; set; }

    public Game2048AiPlayer(Game2048Engine engine, TetrisAiDifficulty difficulty = TetrisAiDifficulty.Medium, int? seed = null)
    {
        _engine = engine;
        Difficulty = difficulty;
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public void Reset() => _cooldownMs = 300;

    public void Tick(double deltaMs)
    {
        if (_engine.IsGameOver || _engine.IsPaused) return;
        _cooldownMs -= deltaMs;
        if (_cooldownMs > 0) return;

        var dir = ChooseBestDirection(_engine.CloneCells(), _engine.Size, Difficulty, _rng);
        if (dir.HasValue) _engine.TryMove(dir.Value);

        _cooldownMs = Difficulty switch
        {
            TetrisAiDifficulty.Easy => 480,
            TetrisAiDifficulty.Medium => 320,
            TetrisAiDifficulty.Hard => 210,
            _ => 135
        };
    }

    public static MoveDir2048? ChooseBestDirection(int[] cells, int size, TetrisAiDifficulty diff, Random rng)
    {
        MoveDir2048[] dirs = [MoveDir2048.Left, MoveDir2048.Up, MoveDir2048.Right, MoveDir2048.Down];
        MoveDir2048? bestDir = null;
        double bestScore = double.NegativeInfinity;
        var scored = new List<(MoveDir2048 Dir, double Score)>(4);

        foreach (var d in dirs)
        {
            var sim = (int[])cells.Clone();
            if (!Game2048Engine.ApplyMoveInternal(sim, size, d, out int gain, out _)) continue;

            double val = diff >= TetrisAiDifficulty.Hard
                ? Expectimax(sim, size, diff == TetrisAiDifficulty.Master ? 2 : 1, isChance: true)
                : Evaluate(sim, size) + gain * (diff == TetrisAiDifficulty.Easy ? 1.5 : 0.4);

            if (diff == TetrisAiDifficulty.Easy) val += (rng.NextDouble() - 0.5) * 4000;
            else if (diff == TetrisAiDifficulty.Medium) val += (rng.NextDouble() - 0.5) * 350;

            scored.Add((d, val));
            if (val > bestScore) { bestScore = val; bestDir = d; }
        }

        if (diff == TetrisAiDifficulty.Easy && scored.Count > 1 && rng.NextDouble() < 0.25)
            return scored[rng.Next(scored.Count)].Dir;

        return bestDir;
    }

    /// <summary>
    /// Builds a rich visual hint plan containing the recommended direction, exact tile slides,
    /// merged cell previews, score gain, and normalized 4-direction confidence scores.
    /// </summary>
    public static Game2048HintPlan? BuildHintPlan(int[] cells, int size, TetrisAiDifficulty diff, Random rng)
    {
        MoveDir2048[] dirs = [MoveDir2048.Left, MoveDir2048.Right, MoveDir2048.Up, MoveDir2048.Down];
        double[] rawScores = new double[4];
        bool[] legal = new bool[4];
        MoveDir2048? bestDir = null;
        double bestScore = double.NegativeInfinity;
        double minScore = double.PositiveInfinity;
        double maxScore = double.NegativeInfinity;

        foreach (var d in dirs)
        {
            var sim = (int[])cells.Clone();
            if (!Game2048Engine.ApplyMoveInternal(sim, size, d, out int gain, out _)) continue;

            double val = diff >= TetrisAiDifficulty.Hard
                ? Expectimax(sim, size, diff == TetrisAiDifficulty.Master ? 2 : 1, isChance: true)
                : Evaluate(sim, size) + gain * (diff == TetrisAiDifficulty.Easy ? 1.5 : 0.4);

            if (diff == TetrisAiDifficulty.Easy) val += (rng.NextDouble() - 0.5) * 4000;
            else if (diff == TetrisAiDifficulty.Medium) val += (rng.NextDouble() - 0.5) * 350;

            int idx = (int)d;
            legal[idx] = true;
            rawScores[idx] = val;
            if (val > maxScore) maxScore = val;
            if (val < minScore) minScore = val;
            if (val > bestScore) { bestScore = val; bestDir = d; }
        }

        if (!bestDir.HasValue) return null;

        double[] norm = [-1, -1, -1, -1];
        double span = maxScore - minScore;
        for (int i = 0; i < 4; i++)
        {
            if (!legal[i]) continue;
            norm[i] = span > 1e-6 ? 0.18 + 0.82 * Math.Clamp((rawScores[i] - minScore) / span, 0.0, 1.0) : 1.0;
        }

        var bestSim = (int[])cells.Clone();
        var merged = new List<(int X, int Y, int Value)>();
        var slides = new List<TileSlideTrack>();
        Game2048Engine.ApplyMoveInternal(bestSim, size, bestDir.Value, out int bestGain, out int bestMaxMerged, merged, slides);

        return new Game2048HintPlan(
            bestDir.Value,
            bestGain,
            bestMaxMerged,
            slides.ToArray(),
            merged.ToArray(),
            norm,
            legal);
    }

    private static double Expectimax(int[] cells, int size, int depth, bool isChance)
    {
        if (depth <= 0) return Evaluate(cells, size);

        if (isChance)
        {
            var empties = new List<int>(size * size);
            for (int i = 0; i < cells.Length; i++) if (cells[i] == 0) empties.Add(i);
            if (empties.Count == 0) return Evaluate(cells, size);

            // Sample up to 6 empty cells for fast silky-smooth 60fps evaluation
            int step = Math.Max(1, empties.Count / 6);
            double sum = 0;
            int cnt = 0;
            for (int i = 0; i < empties.Count; i += step)
            {
                int idx = empties[i];
                cells[idx] = 2;
                sum += 0.9 * Expectimax(cells, size, depth - 1, false);
                cells[idx] = 4;
                sum += 0.1 * Expectimax(cells, size, depth - 1, false);
                cells[idx] = 0;
                cnt++;
            }
            return sum / Math.Max(1, cnt);
        }
        else
        {
            double best = double.NegativeInfinity;
            bool any = false;
            MoveDir2048[] dirs = [MoveDir2048.Left, MoveDir2048.Up, MoveDir2048.Right, MoveDir2048.Down];
            foreach (var d in dirs)
            {
                var sim = (int[])cells.Clone();
                if (!Game2048Engine.ApplyMoveInternal(sim, size, d, out _, out _)) continue;
                any = true;
                double v = Expectimax(sim, size, depth - 1, true);
                if (v > best) best = v;
            }
            return any ? best : -1_000_000;
        }
    }

    private static double Evaluate(int[] cells, int size)
    {
        int empty = 0;
        double snake = 0;
        double smooth = 0;
        int icePenalty = 0;
        int maxVal = 0;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int v = cells[y * size + x];
                if (v == 0) { empty++; continue; }
                if (v == -1) { icePenalty += 120; continue; }
                if (v > maxVal) maxVal = v;

                // Snake monotonic weight locked to top-left corner!
                int order = y % 2 == 0 ? y * size + x : y * size + (size - 1 - x);
                double weight = Math.Pow(0.26, order);
                snake += v * weight * 120.0;

                if (x + 1 < size && cells[y * size + x + 1] > 0)
                    smooth -= Math.Abs(Math.Log2(v) - Math.Log2(cells[y * size + x + 1]));
                if (y + 1 < size && cells[(y + 1) * size + x] > 0)
                    smooth -= Math.Abs(Math.Log2(v) - Math.Log2(cells[(y + 1) * size + x]));
            }
        }

        double cornerBonus = cells[0] == maxVal ? maxVal * 3.5 : 0;
        return snake + cornerBonus + empty * 340.0 + smooth * 42.0 - icePenalty;
    }
}
