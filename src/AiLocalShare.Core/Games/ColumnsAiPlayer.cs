namespace AiLocalShare.Core.Games;

public enum ColumnsAiStrategy : byte
{
    BuildBig = 0,  // Large board with plenty of headroom: hold small 3-clears, build multi-axis crosses & huge chains!
    Balanced = 1,  // Medium board or mid-fill: blend solid 4-5 clears with 2-chains
    Survive = 2    // Narrow board or high danger: clear immediately, drop height, smash stone rows!
}

public readonly record struct ColumnsMovePlan(
    int TargetX,
    int TargetRotation,
    int Cycles,
    ColumnsPieceKind Kind,
    ColumnsGem[] CycledGems,
    ColumnsPieceCell[] LandingCells,
    int ExpectedChain,
    int ExpectedCleared,
    double Score,
    ColumnsAiStrategy Strategy = ColumnsAiStrategy.Balanced);

/// <summary>
/// Smart adaptive 4-tier Columns AI supporting dynamic strategy switching based on board size,
/// fill ratio, headroom, spawn column safety, and pending stone rows.
/// On spacious boards (10x10 / 12x12 / 12x10), it actively suppresses greedy 3-gem clears
/// to construct massive multi-axis crosses and chains, then snaps back to Survive under pressure.
/// Uses Top-K pruned 2-ply lookahead on Master across all board sizes without UI hitching.
/// </summary>
public sealed class ColumnsAiPlayer
{
    private enum Phase { Aligning, SoftDropping }

    private static readonly (int Dx, int Dy)[] Axes = [(1, 0), (0, 1), (1, 1), (1, -1)];

    private readonly ColumnsEngine _engine;
    private readonly Random _rng;
    private ColumnsMovePlan? _plan;
    private int _cyclesDone;
    private Phase _phase;
    private double _cooldownMs;
    private readonly double _initialStaggerMs;

    public TetrisAiDifficulty Difficulty { get; set; }
    public ColumnsAiStrategy CurrentStrategy { get; private set; } = ColumnsAiStrategy.Balanced;

    public ColumnsAiPlayer(ColumnsEngine engine, TetrisAiDifficulty difficulty = TetrisAiDifficulty.Medium, int? seed = null, double initialStaggerMs = 0)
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
        _cyclesDone = 0;
        _phase = Phase.Aligning;
        _cooldownMs = 280 + _initialStaggerMs;
    }

    public void Tick(double deltaMs)
    {
        if (!_engine.IsRunning || _engine.IsPaused || _engine.IsGameOver) return;
        _engine.Tick(deltaMs);

        if (_engine.Phase != ColumnsPhase.Falling || !_engine.HasActivePiece || _engine.IsGameOver)
        {
            _engine.SetSoftDrop(false);
            _plan = null;
            return;
        }

        if (_plan is null)
        {
            _engine.SetSoftDrop(false);
            _plan = ChooseBestMove(_engine, Difficulty, _rng);
            CurrentStrategy = _plan.Value.Strategy;
            _cyclesDone = 0;
            _phase = Phase.Aligning;
            _cooldownMs = GetThinkDelayMs();
            return;
        }

        _cooldownMs -= deltaMs;
        if (_cooldownMs > 0) return;

        var p = _plan.Value;
        if (_phase == Phase.Aligning)
        {
            if (_engine.ActiveRotation != p.TargetRotation && _engine.ActiveKind is not ColumnsPieceKind.MagicBar and not ColumnsPieceKind.Square2x2)
            {
                int diff = ((p.TargetRotation - _engine.ActiveRotation) % 4 + 4) % 4;
                if (!_engine.TryRotate(diff == 3 ? -1 : 1))
                    _plan = null;
                _cooldownMs = GetStepDelayMs();
                return;
            }
            if (_cyclesDone < p.Cycles)
            {
                _engine.TryCycle(+1);
                _cyclesDone++;
                _cooldownMs = GetStepDelayMs();
                return;
            }
            if (_engine.ActiveX != p.TargetX)
            {
                if (!_engine.TryMove(p.TargetX > _engine.ActiveX ? 1 : -1, 0))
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

    public static ColumnsAiStrategy DetermineStrategy(byte[] grid, int w, int h, int buf, int pendingGarbageRows)
    {
        int totalH = h + buf;
        int area = w * h;
        int occupied = 0;
        int maxH = 0;
        int spawnX = w / 2;
        int spawnH = 0;

        for (int x = 0; x < w; x++)
        {
            int colH = 0;
            for (int y = buf; y < totalH; y++)
            {
                if (grid[y * w + x] != 0)
                {
                    if (colH == 0) colH = totalH - y;
                    occupied++;
                }
            }
            if (colH > maxH) maxH = colH;
            if (x == spawnX) spawnH = colH;
        }

        double fillRatio = area > 0 ? (double)occupied / area : 1.0;

        // Immediate danger on ANY board size -> Survive!
        if (pendingGarbageRows >= 2 || maxH >= h - 2 || spawnH >= h - 3 || fillRatio >= 0.68)
            return ColumnsAiStrategy.Survive;

        // Narrow classic board defaults to survival-smart quick clears
        if (area < 84)
            return maxH >= h - 4 || fillRatio >= 0.50 ? ColumnsAiStrategy.Survive : ColumnsAiStrategy.Balanced;

        // Spacious arena (10x10=100, 12x12=144, 12x10=120, 8x12=96) with safe headroom -> BuildBig!
        if (area >= 96 && fillRatio < 0.48 && maxH < h - 4 && pendingGarbageRows == 0)
            return ColumnsAiStrategy.BuildBig;

        return ColumnsAiStrategy.Balanced;
    }

    private static ColumnsGem[] CycleGems(ColumnsGem[] src, int count, int cycles)
    {
        var arr = new ColumnsGem[Math.Max(4, count)];
        for (int i = 0; i < count; i++)
            arr[(i + cycles) % count] = src[i];
        return arr;
    }

    public static ColumnsMovePlan ChooseBestMove(ColumnsEngine engine, TetrisAiDifficulty difficulty, Random rng)
    {
        var baseGrid = engine.CloneRawGrid();
        int w = engine.Width, h = engine.Height, buf = ColumnsEngine.BufferRows;
        var kind = engine.ActiveKind;
        int n = engine.ActiveGemCount;
        bool isMagic = kind == ColumnsPieceKind.MagicBar;
        int maxCycles = isMagic ? 1 : n;
        int maxRots = kind switch
        {
            ColumnsPieceKind.Bar3 => 2,
            ColumnsPieceKind.LShape3 => 4,
            _ => 1
        };

        var strategy = difficulty == TetrisAiDifficulty.Easy
            ? ColumnsAiStrategy.Balanced
            : DetermineStrategy(baseGrid, w, h, buf, engine.PendingGarbageRows);

        var cands = new List<(ColumnsMovePlan Plan, byte[] AfterGrid)>(w * maxCycles * maxRots);

        for (int rot = 0; rot < maxRots; rot++)
        {
            int shapeW = ColumnsEngine.GetShapeWidth(kind, rot);
            for (int cyc = 0; cyc < maxCycles; cyc++)
            {
                var cycled = CycleGems(engine.ActiveGems, n, cyc);
                for (int x = 0; x + shapeW <= w; x++)
                {
                    if (!engine.CanPlace(kind, x, buf, rot)) continue;
                    var sim = (byte[])baseGrid.Clone();
                    ColumnsEngine.SimulateApplyShapeAndCascadeEx(sim, w, h, buf, kind, x, cycled,
                        out int chain, out int cleared, out int stones, out int matchLines, rot);

                    double score = EvaluateBoard(sim, w, h, buf, chain, cleared, stones, matchLines, strategy, difficulty, rng);
                    var landing = engine.ComputeLandingCells(kind, x, cycled, rot);
                    var plan = new ColumnsMovePlan(x, rot, cyc, kind, cycled, landing, chain, cleared, score, strategy);
                    cands.Add((plan, sim));
                }
            }
        }

        if (cands.Count == 0)
        {
            var fallback = CycleGems(engine.ActiveGems, n, 0);
            return new ColumnsMovePlan(w / 2, 0, 0, kind, fallback, [], 0, 0, -9999, strategy);
        }

        cands.Sort((a, b) => b.Plan.Score.CompareTo(a.Plan.Score));

        // Top-K pruned 2-ply lookahead unlocked for ALL board sizes (including 10x10 & 12x12)!
        var nextQ = engine.GetNextQueue();
        if (difficulty == TetrisAiDifficulty.Master && nextQ.Length > 0)
        {
            int topK = Math.Min(8, cands.Count);
            var nxt = nextQ[0];
            int nMaxC = nxt.Kind == ColumnsPieceKind.MagicBar ? 1 : nxt.Gems.Length;
            int nMaxR = nxt.Kind == ColumnsPieceKind.Bar3 ? 2 : 1;

            for (int i = 0; i < topK; i++)
            {
                var (p1, after1) = cands[i];
                if (after1[buf * w + (w / 2)] != 0) continue;

                double bestNext = double.NegativeInfinity;
                for (int nr = 0; nr < nMaxR; nr++)
                {
                    int nW = ColumnsEngine.GetShapeWidth(nxt.Kind, nr);
                    for (int nc = 0; nc < nMaxC; nc++)
                    {
                        var ng = CycleGems(nxt.Gems, nxt.Gems.Length, nc);
                        for (int nx = 0; nx + nW <= w; nx++)
                        {
                            if (after1[buf * w + nx] != 0) continue;
                            var sim2 = (byte[])after1.Clone();
                            ColumnsEngine.SimulateApplyShapeAndCascadeEx(sim2, w, h, buf, nxt.Kind, nx, ng,
                                out int c2, out int cl2, out int s2, out int ml2, nr);
                            double sc2 = EvaluateBoard(sim2, w, h, buf, c2, cl2, s2, ml2, strategy, difficulty, rng);
                            if (sc2 > bestNext) bestNext = sc2;
                        }
                    }
                }

                if (bestNext > double.NegativeInfinity)
                {
                    double w1 = strategy == ColumnsAiStrategy.BuildBig ? 0.38 : 0.52;
                    double w2 = strategy == ColumnsAiStrategy.BuildBig ? 0.72 : 0.55;
                    cands[i] = (p1 with { Score = p1.Score * w1 + bestNext * w2 }, after1);
                }
            }
            cands.Sort((a, b) => b.Plan.Score.CompareTo(a.Plan.Score));
        }

        if (difficulty == TetrisAiDifficulty.Easy && cands.Count > 2 && rng.NextDouble() < 0.30)
            return cands[rng.Next(1, Math.Min(4, cands.Count))].Plan;

        return cands[0].Plan;
    }

    private static double EvaluateBoard(
        byte[] grid, int w, int h, int buf,
        int chain, int cleared, int stones, int matchLines,
        ColumnsAiStrategy strategy, TetrisAiDifficulty diff, Random rng)
    {
        int totalH = h + buf;
        int spawnX = w / 2;
        if (grid[buf * w + spawnX] != 0) return -100_000;

        double score = 0;

        if (strategy == ColumnsAiStrategy.BuildBig && diff >= TetrisAiDifficulty.Medium)
        {
            // Actively suppress greedy 1-line 3-gem clears on spacious boards so AI builds BIG bursts!
            if (cleared > 0)
            {
                if (chain == 1 && cleared <= 3 && matchLines <= 1)
                    score -= (diff >= TetrisAiDifficulty.Hard ? 26.0 : 10.0);
                else if (cleared >= 6 || matchLines >= 2 || chain >= 2)
                    score += Math.Pow(cleared, 1.58) * 16.0 + matchLines * matchLines * 42.0 + chain * chain * 58.0;
                else
                    score += Math.Pow(cleared, 1.32) * 11.0;
            }
            score += stones * 18.0;
        }
        else if (strategy == ColumnsAiStrategy.Survive)
        {
            // Emergency clearing: value ANY clear heavily + huge priority on dropping stack & smashing stones!
            score += cleared * 22.0 + matchLines * 24.0 + chain * chain * 38.0 + stones * 36.0;
        }
        else
        {
            // Balanced: smooth incentive toward 4+ / dual-axis / chains
            score += (cleared > 0 ? Math.Pow(cleared, 1.28) * 15.0 : 0) + matchLines * 18.0 + chain * chain * 32.0 + stones * 24.0;
        }

        // Column height penalty adapts dramatically to strategy!
        double heightMult = strategy switch
        {
            ColumnsAiStrategy.BuildBig => 0.08, // Calmly stack on spacious arenas!
            ColumnsAiStrategy.Balanced => 0.24,
            _ => 0.58                           // Urgent flattening under pressure!
        };

        double heightPenalty = 0;
        int maxH = 0;
        for (int x = 0; x < w; x++)
        {
            int colH = 0;
            for (int y = buf; y < totalH; y++)
                if (grid[y * w + x] != 0) { colH = totalH - y; break; }
            if (colH > maxH) maxH = colH;
            heightPenalty += colH * colH * (x == spawnX ? heightMult * 2.1 : heightMult);
        }

        // Count 4-axis near pairs & CROSS-SEED hubs (same color aligned along >=2 distinct axes!)
        int nearPairs = 0;
        int crossSeeds = 0;
        for (int y = buf; y < totalH; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte c = grid[y * w + x];
                if (c == 0 || c == (byte)ColumnsGem.Stone || c == (byte)ColumnsGem.Magic) continue;
                int axesMatched = 0;
                foreach (var (dx, dy) in Axes)
                {
                    int nx = x + dx, ny = y + dy;
                    int px = x - dx, py = y - dy;
                    bool fwd = nx >= 0 && nx < w && ny >= buf && ny < totalH && grid[ny * w + nx] == c;
                    bool bwd = px >= 0 && px < w && py >= buf && py < totalH && grid[py * w + px] == c;
                    if (fwd) nearPairs++;
                    if (fwd || bwd) axesMatched++;
                }
                if (axesMatched >= 2) crossSeeds++;
            }
        }

        double pairWeight = strategy switch
        {
            ColumnsAiStrategy.BuildBig => diff >= TetrisAiDifficulty.Hard ? 7.8 : 4.5,
            ColumnsAiStrategy.Balanced => diff >= TetrisAiDifficulty.Hard ? 4.4 : 2.6,
            _ => 1.6
        };
        double crossWeight = strategy == ColumnsAiStrategy.BuildBig ? 9.5 : 3.2;

        score += nearPairs * pairWeight + crossSeeds * crossWeight;
        score -= heightPenalty;

        if (maxH >= h - 2) score -= (maxH - (h - 3)) * 34;
        if (diff == TetrisAiDifficulty.Easy) score += (rng.NextDouble() - 0.5) * 20;
        else if (diff == TetrisAiDifficulty.Medium) score += (rng.NextDouble() - 0.5) * 3.5;

        return score;
    }

    private double GetThinkDelayMs() => Difficulty switch
    {
        TetrisAiDifficulty.Easy => 470,
        TetrisAiDifficulty.Medium => 290,
        TetrisAiDifficulty.Hard => 185,
        _ => 110
    };

    private double GetStepDelayMs() => Difficulty switch
    {
        TetrisAiDifficulty.Easy => 130,
        TetrisAiDifficulty.Medium => 92,
        TetrisAiDifficulty.Hard => 64,
        _ => 42
    };

    private double GetSoftDropMs() => Difficulty switch
    {
        TetrisAiDifficulty.Easy => 72,
        TetrisAiDifficulty.Medium => 48,
        TetrisAiDifficulty.Hard => 32,
        _ => 22
    };
}
