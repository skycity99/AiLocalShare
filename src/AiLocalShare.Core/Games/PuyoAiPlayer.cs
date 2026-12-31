namespace AiLocalShare.Core.Games;

public readonly record struct PuyoMovePlan(
    int TargetX,
    int TargetRotation,
    double Score,
    int GhostPivotVisY = 0,
    int GhostSubVisY = 0,
    PuyoColor PivotColor = PuyoColor.Empty,
    PuyoColor SubColor = PuyoColor.Empty,
    int ExpectedChain = 0,
    int ExpectedPopped = 0);

/// <summary>
/// 4-tier Puyo AI (Easy / Medium / Hard / Master) with chain simulation,
/// adjacency clustering, death-column protection, garbage clearing incentive,
/// 2-ply lookahead on Master, and visible step-by-step soft dropping.
/// </summary>
public sealed class PuyoAiPlayer
{
    private enum Phase { Thinking, Aligning, SoftDropping }

    private readonly PuyoEngine _engine;
    private readonly Random _rng;
    private PuyoMovePlan? _plan;
    private Phase _phase;
    private double _cooldownMs;
    private readonly double _initialStaggerMs;

    public TetrisAiDifficulty Difficulty { get; set; }

    public PuyoAiPlayer(PuyoEngine engine, TetrisAiDifficulty difficulty = TetrisAiDifficulty.Medium, int? seed = null, double initialStaggerMs = 0)
    {
        _engine = engine;
        Difficulty = difficulty;
        _initialStaggerMs = Math.Max(0, initialStaggerMs);
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public void Reset()
    {
        _engine.SetSoftDrop(false);
        _plan = null;
        _phase = Phase.Thinking;
        _cooldownMs = 300 + _initialStaggerMs;
    }

    public void Tick(double deltaMs)
    {
        if (!_engine.IsRunning || _engine.IsPaused || _engine.IsGameOver) return;
        _engine.Tick(deltaMs);

        if (_engine.Phase != PuyoPhase.Falling || _engine.ActivePivotColor == PuyoColor.Empty || _engine.IsGameOver)
        {
            _engine.SetSoftDrop(false);
            _plan = null;
            return;
        }

        if (_plan is null)
        {
            _engine.SetSoftDrop(false);
            _plan = ChooseBestMove(_engine, Difficulty, _rng);
            _phase = Phase.Aligning;
            _cooldownMs = GetThinkDelayMs();
            return;
        }

        _cooldownMs -= deltaMs;
        if (_cooldownMs > 0) return;

        var p = _plan.Value;
        if (_phase == Phase.Aligning)
        {
            if (_engine.Rotation != p.TargetRotation)
            {
                int diff = ((p.TargetRotation - _engine.Rotation) % 4 + 4) % 4;
                if (!_engine.TryRotate(diff == 3 ? -1 : 1))
                    _plan = null;
                _cooldownMs = GetStepDelayMs();
                return;
            }
            if (_engine.PivotX != p.TargetX)
            {
                if (!_engine.TryMove(p.TargetX > _engine.PivotX ? 1 : -1, 0))
                    _plan = null;
                _cooldownMs = GetStepDelayMs();
                return;
            }
            _phase = Phase.SoftDropping;
            _engine.SetSoftDrop(true, GetSoftDropMs());
            _cooldownMs = 0;
            return;
        }

        // Smooth engine-driven soft drop (continuous FallProgress interpolation, zero jumping!)
        if (!_engine.IsGrounded)
        {
            _engine.SetSoftDrop(true, GetSoftDropMs());
            return;
        }

        _engine.SetSoftDrop(false);
        _plan = null;
        _engine.HardDrop();
        _cooldownMs = GetThinkDelayMs() * 0.7;
    }

    public static PuyoMovePlan ChooseBestMove(PuyoEngine engine, TetrisAiDifficulty difficulty, Random rng)
    {
        var baseGrid = engine.CloneRawGrid();
        int w = engine.Width, h = engine.Height, buf = PuyoEngine.BufferRows;
        var nextQueue = engine.GetNextQueue();
        bool useLookahead = difficulty == TetrisAiDifficulty.Master && nextQueue.Length > 0;
        var nextPair = nextQueue.Length > 0 ? nextQueue[0] : new PuyoNextPair(PuyoColor.Empty, PuyoColor.Empty);

        var candidates = new List<PuyoMovePlan>(w * 4);
        int deathX = Math.Min(2, w - 1);

        for (int rot = 0; rot < 4; rot++)
        {
            var (sdx, _) = PuyoEngine.GetSubOffset(rot);
            for (int px = 0; px < w; px++)
            {
                int sx = px + sdx;
                if (sx < 0 || sx >= w) continue;

                // Ensure top column has room
                if (baseGrid[buf * w + px] != 0 || baseGrid[buf * w + sx] != 0) continue;

                var sim = (byte[])baseGrid.Clone();
                PuyoEngine.SimulateApplyAndCascade(sim, w, h, buf, px, rot, (byte)engine.ActivePivotColor, (byte)engine.ActiveSubColor,
                    out int chain, out int popped, out int garbPopped);

                double score = EvaluateBoard(sim, w, h, buf, chain, popped, garbPopped, deathX, difficulty, rng);

                if (useLookahead && sim[buf * w + deathX] == 0)
                {
                    double bestNext = double.NegativeInfinity;
                    for (int nRot = 0; nRot < 4; nRot++)
                    {
                        var (nsdx, _) = PuyoEngine.GetSubOffset(nRot);
                        for (int npx = 0; npx < w; npx++)
                        {
                            int nsx = npx + nsdx;
                            if (nsx < 0 || nsx >= w) continue;
                            if (sim[buf * w + npx] != 0 || sim[buf * w + nsx] != 0) continue;
                            var sim2 = (byte[])sim.Clone();
                            PuyoEngine.SimulateApplyAndCascade(sim2, w, h, buf, npx, nRot, (byte)nextPair.PivotColor, (byte)nextPair.SubColor,
                                out int c2, out int p2, out int g2);
                            double s2 = EvaluateBoard(sim2, w, h, buf, c2, p2, g2, deathX, difficulty, rng);
                            if (s2 > bestNext) bestNext = s2;
                        }
                    }
                    if (bestNext > double.NegativeInfinity)
                        score = Math.Max(score, score * 0.45 + bestNext * 0.65);
                }

                var (gpy, gsy) = ComputeSimulatedLandingYs(baseGrid, w, h, buf, px, rot);
                candidates.Add(new PuyoMovePlan(px, rot, score, gpy, gsy, engine.ActivePivotColor, engine.ActiveSubColor, chain, popped));
            }
        }

        if (candidates.Count == 0)
            return new PuyoMovePlan(deathX, 0, -9999);

        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

        if (difficulty == TetrisAiDifficulty.Easy && candidates.Count > 2 && rng.NextDouble() < 0.32)
            return candidates[rng.Next(1, Math.Min(4, candidates.Count))];

        return candidates[0];
    }

    private static (int PivotVisY, int SubVisY) ComputeSimulatedLandingYs(byte[] grid, int w, int h, int buf, int px, int rot)
    {
        int totalH = h + buf;
        var (sdx, sdy) = PuyoEngine.GetSubOffset(rot);
        int sx = px + sdx;
        if (sdx == 0)
        {
            int py = totalH - 1;
            while (py >= buf && grid[py * w + px] != 0) py--;
            if (sdy > 0) return (py - 1 - buf, py - buf);
            return (py - buf, py - 1 - buf);
        }
        else
        {
            int py = totalH - 1;
            while (py >= buf && grid[py * w + px] != 0) py--;
            int sy = totalH - 1;
            while (sy >= buf && grid[sy * w + sx] != 0) sy--;
            return (py - buf, sy - buf);
        }
    }

    private static double EvaluateBoard(byte[] grid, int w, int h, int buf, int chain, int popped, int garbPopped, int deathX,
        TetrisAiDifficulty diff, Random rng)
    {
        int totalH = h + buf;
        if (grid[buf * w + deathX] != 0) return -100_000;

        double score = 0;
        if (diff == TetrisAiDifficulty.Easy)
            score += popped * 4.0 + chain * 5.0 + (rng.NextDouble() - 0.5) * 18;
        else
            score += popped * 6.5 + chain * chain * 24.0 + garbPopped * 10.0;

        // Adjacency clusters (2s & 3s build chains!)
        int pairs = 0, triples = 0;
        int maxColH = 0;
        double heightPenalty = 0;
        var visited = new bool[w * totalH];
        var q = new Queue<(int X, int Y)>();

        for (int x = 0; x < w; x++)
        {
            int colH = 0;
            for (int y = buf; y < totalH; y++)
            {
                if (grid[y * w + x] != 0) { colH = totalH - y; break; }
            }
            if (colH > maxColH) maxColH = colH;
            heightPenalty += colH * colH * (x == deathX ? 0.55 : 0.25);
        }

        for (int y = buf; y < totalH; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                byte c = grid[idx];
                if (c == 0 || c == (byte)PuyoColor.Garbage || visited[idx]) continue;
                visited[idx] = true;
                q.Enqueue((x, y));
                int sz = 0;
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    sz++;
                    if (cur.X + 1 < w && !visited[cur.Y * w + cur.X + 1] && grid[cur.Y * w + cur.X + 1] == c)
                    { visited[cur.Y * w + cur.X + 1] = true; q.Enqueue((cur.X + 1, cur.Y)); }
                    if (cur.X - 1 >= 0 && !visited[cur.Y * w + cur.X - 1] && grid[cur.Y * w + cur.X - 1] == c)
                    { visited[cur.Y * w + cur.X - 1] = true; q.Enqueue((cur.X - 1, cur.Y)); }
                    if (cur.Y + 1 < totalH && !visited[(cur.Y + 1) * w + cur.X] && grid[(cur.Y + 1) * w + cur.X] == c)
                    { visited[(cur.Y + 1) * w + cur.X] = true; q.Enqueue((cur.X, cur.Y + 1)); }
                    if (cur.Y - 1 >= buf && !visited[(cur.Y - 1) * w + cur.X] && grid[(cur.Y - 1) * w + cur.X] == c)
                    { visited[(cur.Y - 1) * w + cur.X] = true; q.Enqueue((cur.X, cur.Y - 1)); }
                }
                if (sz == 2) pairs++;
                else if (sz == 3) triples++;
            }
        }

        double clusterMult = diff >= TetrisAiDifficulty.Hard ? 1.55 : 0.9;
        score += (pairs * 3.8 + triples * 11.5) * clusterMult;
        score -= heightPenalty;
        if (maxColH >= h - 2) score -= (maxColH - (h - 3)) * 18;
        if (diff == TetrisAiDifficulty.Medium) score += (rng.NextDouble() - 0.5) * 4.5;

        return score;
    }

    private double GetThinkDelayMs() => Difficulty switch
    {
        TetrisAiDifficulty.Easy => 480,
        TetrisAiDifficulty.Medium => 300,
        TetrisAiDifficulty.Hard => 190,
        _ => 110
    };

    private double GetStepDelayMs() => Difficulty switch
    {
        TetrisAiDifficulty.Easy => 135,
        TetrisAiDifficulty.Medium => 95,
        TetrisAiDifficulty.Hard => 65,
        _ => 42
    };

    private double GetSoftDropMs() => Difficulty switch
    {
        TetrisAiDifficulty.Easy => 75,
        TetrisAiDifficulty.Medium => 48,
        TetrisAiDifficulty.Hard => 32,
        _ => 22
    };
}
