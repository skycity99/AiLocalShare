namespace AiLocalShare.Core.Games;

public readonly record struct AiMovePlan(
    bool UseHold,
    int TargetRotation,
    int TargetX,
    double Score,
    bool IsBlunder = false);

/// <summary>
/// Heuristic Tetris AI supporting 4 difficulty levels (Easy / Medium / Hard / Master)
/// across 10, 16, and 20 column boards.
/// Each difficulty exhibits distinct human-like mistakes (side slips, mis-rotations,
/// tunnel vision, greed for Tetris, hesitation, and high-stack panic) while using
/// visible row-by-row soft dropping instead of instant teleport hard-drop.
/// </summary>
public sealed class TetrisAiPlayer
{
    private enum AiPhase
    {
        Thinking,
        Aligning,
        SoftDropping
    }

    private readonly TetrisEngine _engine;
    private readonly Random _rng;
    private TetrisAiDifficulty _difficulty;
    private AiMovePlan? _currentPlan;
    private TetrominoKind _plannedPiece;
    private AiPhase _phase;
    private double _actionCooldownMs;
    private double _replanWaitMs;
    private readonly double _replanStaggerMs;
    private bool _holdExecuted;
    private bool _needsReplan;
    private bool _hesitatedThisPiece;
    private bool _slipAppliedThisPiece;
    private int _mistakesMade;

    public int MistakesMade => _mistakesMade;

    public TetrisAiDifficulty Difficulty
    {
        get => _difficulty;
        set => _difficulty = value;
    }

    public TetrisAiPlayer(TetrisEngine engine, TetrisAiDifficulty difficulty = TetrisAiDifficulty.Medium, int? seed = null, double replanStaggerMs = 0)
    {
        _engine = engine;
        _difficulty = difficulty;
        _replanStaggerMs = Math.Max(0, replanStaggerMs);
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
        _engine.GarbageApplied += _ =>
        {
            _needsReplan = true;
            _replanWaitMs = _replanStaggerMs;
        };
    }

    public void Reset()
    {
        _engine.SetSoftDrop(false);
        _currentPlan = null;
        _plannedPiece = TetrominoKind.None;
        _phase = AiPhase.Thinking;
        _actionCooldownMs = GetInitialDelayMs() + _replanStaggerMs * 1.5;
        _replanWaitMs = 0;
        _holdExecuted = false;
        _needsReplan = false;
        _hesitatedThisPiece = false;
        _slipAppliedThisPiece = false;
        _mistakesMade = 0;
    }

    public void Tick(double deltaMs)
    {
        if (!_engine.IsRunning || _engine.IsPaused || _engine.IsGameOver || _engine.ActiveKind == TetrominoKind.None)
            return;

        _engine.Tick(deltaMs);

        if (_engine.IsGameOver || _engine.ActiveKind == TetrominoKind.None)
            return;

        // Re-plan cleanly if a new piece spawned naturally or garbage shifted the stack
        if (_currentPlan is null || _plannedPiece != _engine.ActiveKind || _needsReplan)
        {
            _engine.SetSoftDrop(false);
            if (_needsReplan && _replanWaitMs > 0)
            {
                _replanWaitMs -= deltaMs;
                return;
            }
            bool wasGarbage = _needsReplan;
            _needsReplan = false;
            _replanWaitMs = 0;
            _holdExecuted = false;
            _hesitatedThisPiece = false;
            _slipAppliedThisPiece = false;
            int maxHeight = ComputeMaxStackHeight(_engine);

            // Experienced AI occasionally fires emergency ClearBottom or Shift when nearly topped out!
            if (_difficulty >= TetrisAiDifficulty.Hard && maxHeight >= _engine.Height - 3)
            {
                if (_engine.EnableSkillsAndZone && _engine.Energy >= 50)
                    _engine.TryUseSkill(GameSkillKind.ClearBottom);
                else if (_engine.ShiftAvailable && _difficulty == TetrisAiDifficulty.Master && maxHeight >= _engine.Height - 2)
                    _engine.TryShiftBoard();
                maxHeight = ComputeMaxStackHeight(_engine);
            }

            _currentPlan = ChooseBestMove(_engine, _difficulty, _rng, maxStackHeight: maxHeight);
            if (_currentPlan.Value.IsBlunder) _mistakesMade++;
            _plannedPiece = _engine.ActiveKind;
            _phase = AiPhase.Thinking;

            // Human-like panic slowdown when stacked high (stronger on lower difficulties)
            double panicMult = GetPanicThinkMultiplier(maxHeight);
            _actionCooldownMs = (wasGarbage ? GetStepDelayMs() * 1.15 : GetThinkDelayMs()) * panicMult;
            return;
        }

        _actionCooldownMs -= deltaMs;
        if (_actionCooldownMs > 0)
            return;

        var plan = _currentPlan.Value;

        if (_phase == AiPhase.Thinking)
        {
            if (plan.UseHold && !_holdExecuted)
            {
                _holdExecuted = true;
                _engine.TryHold();
                _plannedPiece = _engine.ActiveKind;
                int maxH = ComputeMaxStackHeight(_engine);
                _currentPlan = ChooseBestMove(_engine, _difficulty, _rng, allowHold: false, maxStackHeight: maxH);
                if (_currentPlan.Value.IsBlunder) _mistakesMade++;
                _actionCooldownMs = GetStepDelayMs();
                return;
            }
            _phase = AiPhase.Aligning;
        }

        if (_phase == AiPhase.Aligning)
        {
            // Human hesitation mid-thought on Easy / Medium
            if (!_hesitatedThisPiece && ShouldHesitate())
            {
                _hesitatedThisPiece = true;
                _actionCooldownMs = GetThinkDelayMs() * (0.55 + _rng.NextDouble() * 0.65);
                return;
            }

            if (_engine.ActiveRotation != plan.TargetRotation)
            {
                int diff = ((plan.TargetRotation - _engine.ActiveRotation) % 4 + 4) % 4;
                int dir = diff == 3 ? -1 : 1;
                if (!_engine.TryRotate(dir))
                    _currentPlan = null;
                _actionCooldownMs = GetStepDelayMs();
                return;
            }

            if (_engine.ActiveX != plan.TargetX)
            {
                int dx = plan.TargetX > _engine.ActiveX ? 1 : -1;
                if (!_engine.TryMove(dx, 0))
                {
                    _currentPlan = null;
                    _actionCooldownMs = GetStepDelayMs();
                    return;
                }
                _actionCooldownMs = GetStepDelayMs();
                return;
            }

            // Human-like last-second lateral slip right before dropping!
            if (!_slipAppliedThisPiece && TryTriggerDropSlip())
            {
                _slipAppliedThisPiece = true;
                _mistakesMade++;
                _actionCooldownMs = GetStepDelayMs() * 1.1;
                return;
            }

            _phase = AiPhase.SoftDropping;
            _engine.SetSoftDrop(true, GetSoftDropStepMs());
            _actionCooldownMs = 0;
            return;
        }

        // Smooth engine-driven soft drop (continuous FallProgress interpolation, zero row-jumping!)
        if (!_engine.IsGrounded)
        {
            _engine.SetSoftDrop(true, GetSoftDropStepMs());
            return;
        }

        // Already touching surface (0 rows left to drop) -> lock cleanly in place
        _engine.SetSoftDrop(false);
        _currentPlan = null;
        _plannedPiece = TetrominoKind.None;
        _holdExecuted = false;
        _phase = AiPhase.Thinking;
        _engine.HardDrop();
        _actionCooldownMs = GetPostLockDelayMs();
    }

    private bool ShouldHesitate() => _difficulty switch
    {
        TetrisAiDifficulty.Easy => _rng.NextDouble() < 0.24,
        TetrisAiDifficulty.Medium => _rng.NextDouble() < 0.12,
        TetrisAiDifficulty.Hard => _rng.NextDouble() < 0.04,
        _ => false
    };

    private bool TryTriggerDropSlip()
    {
        int maxH = ComputeMaxStackHeight(_engine);
        double dangerBoost = maxH >= 13 ? 1.55 : 1.0;

        double slipChance = _difficulty switch
        {
            TetrisAiDifficulty.Easy => 0.16 * dangerBoost,
            TetrisAiDifficulty.Medium => 0.06 * dangerBoost,
            TetrisAiDifficulty.Hard => 0.015 * dangerBoost,
            _ => 0.0
        };

        if (_rng.NextDouble() >= slipChance)
            return false;

        int slipDir = _rng.Next(2) == 0 ? -1 : 1;
        return _engine.TryMove(slipDir, 0);
    }

    private double GetPanicThinkMultiplier(int maxStackHeight)
    {
        if (maxStackHeight < 12) return 1.0;
        double severity = Math.Clamp((maxStackHeight - 11) / 8.0, 0, 1);
        return _difficulty switch
        {
            TetrisAiDifficulty.Easy => 1.0 + severity * 0.48,   // Beginner freezes/slows down under pressure
            TetrisAiDifficulty.Medium => 1.0 + severity * 0.22,
            TetrisAiDifficulty.Hard => 1.0 - severity * 0.10,   // Experienced plays slightly faster when high
            _ => 1.0 - severity * 0.18                          // Master locks in faster!
        };
    }

    public static AiMovePlan ChooseBestMove(
        TetrisEngine engine,
        TetrisAiDifficulty difficulty,
        Random rng,
        bool allowHold = true,
        int maxStackHeight = 0,
        bool allowErrors = true)
    {
        var grid = engine.CloneRawGrid();
        int width = engine.Width;
        int totalHeight = engine.TotalHeight;

        var candidates = new List<AiMovePlan>(width * 4 * 2);
        EvaluatePiecePlacements(grid, width, totalHeight, engine.ActiveKind, useHold: false, difficulty, candidates);

        bool canUseHold = allowHold && engine.CanHoldNow && (!allowErrors || difficulty switch
        {
            TetrisAiDifficulty.Easy => false,                     // Beginners rarely think ahead with Hold
            TetrisAiDifficulty.Medium => rng.NextDouble() < 0.72, // Casual sometimes forgets Hold
            TetrisAiDifficulty.Hard => true,
            _ => true
        });

        if (canUseHold)
        {
            var holdKind = engine.HoldKind != TetrominoKind.None
                ? engine.HoldKind
                : engine.GetNextQueue().FirstOrDefault();

            if (holdKind != TetrominoKind.None && holdKind != engine.ActiveKind)
                EvaluatePiecePlacements(grid, width, totalHeight, holdKind, useHold: true, difficulty, candidates);
        }

        if (candidates.Count == 0)
            return new AiMovePlan(false, engine.ActiveRotation, engine.ActiveX, double.NegativeInfinity);

        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

        if (!allowErrors)
            return candidates[0];

        double dangerMult = maxStackHeight >= 13 ? 1.45 : 1.0;
        double roll = rng.NextDouble();
        bool isBlunder = false;

        // Distinct human-like mistake archetypes per difficulty
        switch (difficulty)
        {
            case TetrisAiDifficulty.Easy:
            {
                // Archetype 1: Mis-rotation (forgets or over-rotates by 1)
                if (engine.ActiveKind != TetrominoKind.O && roll < 0.16 * dangerMult)
                {
                    var best = candidates[0];
                    int wrongRot = (best.TargetRotation + (rng.Next(2) == 0 ? 1 : 3)) % 4;
                    var wrongOpt = candidates.FirstOrDefault(c => c.TargetRotation == wrongRot && Math.Abs(c.TargetX - best.TargetX) <= 1 && !c.UseHold);
                    if (wrongOpt.Score > double.NegativeInfinity)
                        return wrongOpt with { IsBlunder = true };
                }

                // Archetype 2: Suboptimal placement (tunnel vision picking from top 2..7)
                if (roll < 0.58 * dangerMult && candidates.Count > 1)
                {
                    int idx = rng.Next(1, Math.Min(7, candidates.Count));
                    return candidates[idx] with { IsBlunder = idx >= 2 };
                }
                break;
            }
            case TetrisAiDifficulty.Medium:
            {
                // Archetype 1: Occasional mis-read / greed picking 2nd or 3rd best
                if (roll < 0.20 * dangerMult && candidates.Count > 1)
                {
                    int maxIdx = Math.Min(candidates.Count, roll < 0.08 ? 4 : 3);
                    int idx = rng.Next(1, maxIdx);
                    isBlunder = idx >= 2;
                    return candidates[idx] with { IsBlunder = isBlunder };
                }
                // Archetype 2: Rare mis-rotation under pressure
                if (maxStackHeight >= 12 && engine.ActiveKind != TetrominoKind.O && roll > 0.94)
                {
                    var best = candidates[0];
                    int wrongRot = (best.TargetRotation + 1) % 4;
                    var wrongOpt = candidates.FirstOrDefault(c => c.TargetRotation == wrongRot && Math.Abs(c.TargetX - best.TargetX) <= 1 && !c.UseHold);
                    if (wrongOpt.Score > double.NegativeInfinity)
                        return wrongOpt with { IsBlunder = true };
                }
                break;
            }
            case TetrisAiDifficulty.Hard:
            {
                // Experienced player: mostly optimal, rare slight suboptimal move (2nd best)
                if (roll < 0.065 * dangerMult && candidates.Count > 1)
                    return candidates[1] with { IsBlunder = true };
                break;
            }
            case TetrisAiDifficulty.Master:
            {
                // Master player: razor sharp, tiny human edge error only under high stack pressure
                double errChance = maxStackHeight >= 15 ? 0.025 : 0.008;
                if (roll < errChance && candidates.Count > 1)
                    return candidates[1] with { IsBlunder = true };
                break;
            }
        }

        return candidates[0];
    }

    private static void EvaluatePiecePlacements(
        byte[] baseGrid,
        int width,
        int totalHeight,
        TetrominoKind kind,
        bool useHold,
        TetrisAiDifficulty difficulty,
        List<AiMovePlan> results)
    {
        int maxRot = kind == TetrominoKind.O ? 1 : 4;
        var tempGrid = new byte[baseGrid.Length];

        for (int rot = 0; rot < maxRot; rot++)
        {
            var cells = TetrisEngine.GetPieceCells(kind, rot);
            int minCx = cells.Min(c => c.X);
            int maxCx = cells.Max(c => c.X);
            int minX = -minCx;
            int maxX = width - 1 - maxCx;

            for (int x = minX; x <= maxX; x++)
            {
                int y = 0;
                if (!CanPlaceOnGrid(baseGrid, width, totalHeight, cells, x, y))
                    continue;

                while (CanPlaceOnGrid(baseGrid, width, totalHeight, cells, x, y + 1))
                    y++;

                Array.Copy(baseGrid, tempGrid, baseGrid.Length);
                foreach (var (cx, cy) in cells)
                {
                    int px = x + cx;
                    int py = y + cy;
                    if (py >= 0 && py < totalHeight && px >= 0 && px < width)
                        tempGrid[py * width + px] = (byte)kind;
                }

                double score = ScoreBoard(tempGrid, width, totalHeight, difficulty);
                if (useHold) score -= 0.05;
                results.Add(new AiMovePlan(useHold, rot, x, score));
            }
        }
    }

    private static bool CanPlaceOnGrid(byte[] grid, int width, int totalHeight, (int X, int Y)[] cells, int x, int y)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            int px = x + cells[i].X;
            int py = y + cells[i].Y;
            if (px < 0 || px >= width || py >= totalHeight)
                return false;
            if (py >= 0 && grid[py * width + px] != 0)
                return false;
        }
        return true;
    }

    private static int ComputeMaxStackHeight(TetrisEngine engine)
    {
        for (int y = 0; y < engine.Height; y++)
        {
            for (int x = 0; x < engine.Width; x++)
            {
                if (engine.GetVisibleCell(x, y) != 0)
                    return engine.Height - y;
            }
        }
        return 0;
    }

    private static double ScoreBoard(byte[] grid, int width, int totalHeight, TetrisAiDifficulty difficulty)
    {
        int cleared = 0;
        var fullRows = new bool[totalHeight];
        for (int y = 0; y < totalHeight; y++)
        {
            int start = y * width;
            bool full = true;
            for (int x = 0; x < width; x++)
            {
                if (grid[start + x] == 0) { full = false; break; }
            }
            if (full) { fullRows[y] = true; cleared++; }
        }

        Span<int> heights = stackalloc int[width];
        int holes = 0;
        int maxH = 0;
        int aggH = 0;
        bool overflow = false;

        for (int x = 0; x < width; x++)
        {
            bool seenBlock = false;
            int colH = 0;
            int rowFromBottom = 0;
            for (int y = totalHeight - 1; y >= 0; y--)
            {
                if (fullRows[y]) continue;
                rowFromBottom++;
                if (grid[y * width + x] != 0)
                {
                    colH = rowFromBottom;
                    if (rowFromBottom > totalHeight - TetrisEngine.BufferRows)
                        overflow = true;
                }
            }
            heights[x] = colH;
            aggH += colH;
            if (colH > maxH) maxH = colH;

            for (int y = 0; y < totalHeight; y++)
            {
                if (fullRows[y]) continue;
                if (grid[y * width + x] != 0)
                    seenBlock = true;
                else if (seenBlock)
                    holes++;
            }
        }

        int bumpiness = 0;
        for (int x = 0; x < width - 1; x++)
            bumpiness += Math.Abs(heights[x] - heights[x + 1]);

        // Each difficulty values board features differently like a real human player!
        double holePenalty = difficulty switch
        {
            TetrisAiDifficulty.Easy => 0.36,     // Tunnel vision: ignores holes often
            TetrisAiDifficulty.Medium => 0.62,   // Notices most holes, misses some
            TetrisAiDifficulty.Hard => 0.80,
            _ => 0.92                            // Master fiercely protects clean surface
        };

        double bumpPenalty = difficulty switch
        {
            TetrisAiDifficulty.Easy => 0.09,     // Jagged skyline
            TetrisAiDifficulty.Medium => 0.16,
            TetrisAiDifficulty.Hard => 0.21,
            _ => 0.24
        };

        double clearWeight = difficulty switch
        {
            TetrisAiDifficulty.Easy => cleared switch { 0 => 0, 1 => 1.4, 2 => 1.9, 3 => 2.6, _ => 3.5 }, // Over-values quick single clears
            TetrisAiDifficulty.Hard => cleared switch { 0 => 0, 1 => 0.7, 2 => 2.0, 3 => 4.1, _ => 7.6 }, // Greedy for 4-line Tetris!
            TetrisAiDifficulty.Master => cleared switch { 0 => 0, 1 => 0.8, 2 => 2.3, 3 => 4.5, _ => 9.2 },
            _ => cleared switch { 0 => 0, 1 => 0.85, 2 => 2.1, 3 => 3.8, _ => 6.8 }
        };

        double norm = 10.0 / width;
        double score =
            clearWeight
            - 0.51 * aggH * norm
            - holePenalty * holes
            - bumpPenalty * bumpiness * norm
            - (maxH > totalHeight - 8 ? (maxH - (totalHeight - 8)) * 0.9 : 0);

        if (overflow) score -= 1000.0;
        return score;
    }

    private double GetInitialDelayMs() => _difficulty switch
    {
        TetrisAiDifficulty.Easy => 650,
        TetrisAiDifficulty.Medium => 420,
        TetrisAiDifficulty.Hard => 250,
        _ => 150
    };

    private double GetThinkDelayMs() => _difficulty switch
    {
        TetrisAiDifficulty.Easy => 480,
        TetrisAiDifficulty.Medium => 240,
        TetrisAiDifficulty.Hard => 110,
        _ => 50
    };

    private double GetStepDelayMs() => _difficulty switch
    {
        TetrisAiDifficulty.Easy => 125,
        TetrisAiDifficulty.Medium => 72,
        TetrisAiDifficulty.Hard => 40,
        _ => 22
    };

    private double GetSoftDropStepMs() => _difficulty switch
    {
        TetrisAiDifficulty.Easy => 125,
        TetrisAiDifficulty.Medium => 70,
        TetrisAiDifficulty.Hard => 38,
        _ => 20
    };

    private double GetPostLockDelayMs() => _difficulty switch
    {
        TetrisAiDifficulty.Easy => 240,
        TetrisAiDifficulty.Medium => 140,
        TetrisAiDifficulty.Hard => 70,
        _ => 32
    };
}
