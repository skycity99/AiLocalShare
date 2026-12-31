using System.Diagnostics;

namespace AiLocalShare.Core.Games;

public readonly record struct GomokuMovePlan(int X, int Y, double Score, bool IsWinning = false, bool IsMustBlock = false);

/// <summary>
/// Grandmaster-strength 4-tier Gomoku AI (Easy / Medium / Hard / Master):
/// - Full 9-cell directional pattern recognizer detecting BOTH contiguous and gapped threats:
///   Five, Open-4, Rush-4 &amp; Broken-4 (●●_●● / ●_●●●), Live-3 &amp; Broken Live-3 (_●_●●_),
///   Sleep-3, Live-2 &amp; Broken Live-2, plus lethal combos (Double-4, Four-Three, Double-Live-3)
/// - Dedicated VCF (Victory by Continuous Fours) forcing-attack solver (Hard: 7 ply, Master: 13 ply)
///   plus defensive opponent-VCF refutation on Master
/// - Iterative Deepening Negamax Alpha-Beta with 64K Zobrist Transposition Table, PV ordering,
///   and radius-2 jump-point candidate generation
/// - Clearly calibrated 4-tier difficulty ladder from casual Easy to sharp tactical Master
/// </summary>
public sealed class GomokuAiPlayer
{
    private static readonly (int Dx, int Dy)[] Axes = [(1, 0), (0, 1), (1, 1), (1, -1)];

    private const int Inf = 20_000_000;
    private const int ScoreFive = 10_000_000;
    private const int ScoreOpenFour = 1_200_000;
    private const int ScoreDoubleFour = 850_000;
    private const int ScoreFourThree = 650_000;
    private const int ScoreDoubleThree = 240_000;
    private const int ScoreRushFour = 52_000;
    private const int ScoreLiveThree = 22_000;
    private const int ScoreBrokenLiveThree = 19_500;
    private const int ScoreSleepThree = 2_800;
    private const int ScoreLiveTwo = 1_100;
    private const int ScoreBrokenLiveTwo = 850;
    private const int ScoreSleepTwo = 140;

    private const int TtSize = 1 << 16;
    private const int TtMask = TtSize - 1;
    private static readonly ulong[,] Zobrist = new ulong[361, 3]; // up to 19x19
    private const ulong ZobristSide = 0xD6E8FEB86659FD93ul;

    static GomokuAiPlayer()
    {
        ulong s = 0x6A09E667F3BCC909ul;
        static ulong Next(ref ulong st)
        {
            st += 0x9E3779B97F4A7C15ul;
            ulong z = st;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return z ^ (z >> 31);
        }
        for (int i = 0; i < 361; i++)
        {
            Zobrist[i, 1] = Next(ref s);
            Zobrist[i, 2] = Next(ref s);
        }
    }

    private struct TtEntry
    {
        public ulong Key;
        public int Score;
        public sbyte Depth;
        public byte Flag; // 1=exact, 2=lower, 3=upper
        public short BestIdx;
    }

    public static GomokuMovePlan ChooseBestMove(
        byte[] board,
        int size,
        GomokuStone myStone,
        TetrisAiDifficulty difficulty,
        Random rng,
        int timeLimitMs = 400)
    {
        byte me = (byte)myStone;
        byte opp = (byte)(myStone == GomokuStone.Black ? GomokuStone.White : GomokuStone.Black);

        if (CountStones(board) == 0)
        {
            int mid = size / 2;
            return new GomokuMovePlan(mid, mid, 0);
        }

        var candidates = GenerateCandidates(board, size, radius: 2);
        if (candidates.Count == 0)
        {
            int mid = size / 2;
            return new GomokuMovePlan(mid, mid, 0);
        }

        // 1. Instant 1-move Win check (all difficulties)
        foreach (var c in candidates)
        {
            int idx = c.Y * size + c.X;
            board[idx] = me;
            bool win = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, me);
            board[idx] = 0;
            if (win) return new GomokuMovePlan(c.X, c.Y, ScoreFive, IsWinning: true);
        }

        // 2. Instant 1-move Must-Block check (Easy occasionally slips for forgiving beginner feel)
        if (difficulty != TetrisAiDifficulty.Easy || rng.NextDouble() > 0.20)
        {
            foreach (var c in candidates)
            {
                int idx = c.Y * size + c.X;
                board[idx] = opp;
                bool oppWin = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, opp);
                board[idx] = 0;
                if (oppWin) return new GomokuMovePlan(c.X, c.Y, ScoreFive * 0.9, IsMustBlock: true);
            }
        }

        bool fullPatterns = difficulty >= TetrisAiDifficulty.Medium;
        double center = (size - 1) * 0.5;

        // 3. Evaluate immediate tactical score of every candidate (detects Open-4, Broken-4, Double-3, etc.)
        var scored = new List<(int X, int Y, int Atk, int Def, double Total)>(candidates.Count);
        int bestImmediateAtk = 0;
        GomokuCell bestAtkCell = candidates[0];
        int bestOppThreat = 0;
        GomokuCell bestOppThreatCell = candidates[0];

        foreach (var c in candidates)
        {
            int atk = fullPatterns
                ? EvaluatePointFull(board, size, c.X, c.Y, me)
                : EvaluatePointSimple(board, size, c.X, c.Y, me);
            int def = fullPatterns
                ? EvaluatePointFull(board, size, c.X, c.Y, opp)
                : EvaluatePointSimple(board, size, c.X, c.Y, opp);

            if (atk > bestImmediateAtk) { bestImmediateAtk = atk; bestAtkCell = c; }
            if (def > bestOppThreat) { bestOppThreat = def; bestOppThreatCell = c; }

            double centerBias = Math.Max(0, 14.0 - (Math.Abs(c.X - center) + Math.Abs(c.Y - center)));
            double total = difficulty switch
            {
                TetrisAiDifficulty.Easy => atk * 1.0 + def * 0.68 + centerBias + (rng.NextDouble() - 0.5) * 6000,
                TetrisAiDifficulty.Medium => atk * 1.08 + def * 1.04 + centerBias + (rng.NextDouble() - 0.5) * 350,
                _ => atk * 1.12 + def * 1.06 + centerBias
            };
            scored.Add((c.X, c.Y, atk, def, total));
        }
        scored.Sort((a, b) => b.Total.CompareTo(a.Total));

        // Easy: shallow contiguous-only heuristic + randomized top-3 pick
        if (difficulty == TetrisAiDifficulty.Easy)
        {
            int pick = rng.Next(Math.Min(3, scored.Count));
            return new GomokuMovePlan(scored[pick].X, scored[pick].Y, scored[pick].Total);
        }

        // Immediate unstoppable Open-4 / Double-4 / Four-Three win!
        if (bestImmediateAtk >= ScoreOpenFour)
            return new GomokuMovePlan(bestAtkCell.X, bestAtkCell.Y, bestImmediateAtk, IsWinning: true);

        // Medium: understands broken 3/4 patterns + blocks immediate Open-4 / Double-4, but no deep search or VCF
        if (difficulty == TetrisAiDifficulty.Medium)
        {
            if (bestOppThreat >= ScoreOpenFour)
                return new GomokuMovePlan(bestOppThreatCell.X, bestOppThreatCell.Y, bestOppThreat, IsMustBlock: true);
            return new GomokuMovePlan(scored[0].X, scored[0].Y, scored[0].Total);
        }

        var sw = Stopwatch.StartNew();

        // 4. Hard / Master: Dedicated VCF (Victory by Continuous Fours) Solver!
        int vcfMaxPly = difficulty == TetrisAiDifficulty.Master ? 13 : 7;
        int vcfBudgetMs = difficulty == TetrisAiDifficulty.Master ? Math.Min(95, timeLimitMs / 3) : Math.Min(45, timeLimitMs / 4);
        if (TryFindVcfWin(board, size, me, opp, vcfMaxPly, sw, vcfBudgetMs, out var vcfMove))
            return new GomokuMovePlan(vcfMove.X, vcfMove.Y, ScoreFive * 0.95, IsWinning: true);

        // If we have an immediate Double-4 / Four-Three and opponent doesn't have an immediate Open-4, take it!
        if (bestImmediateAtk >= ScoreFourThree && bestOppThreat < ScoreOpenFour)
            return new GomokuMovePlan(bestAtkCell.X, bestAtkCell.Y, bestImmediateAtk, IsWinning: true);

        // Must block opponent's immediate Open-4 (unless we can counter-check with a Rush-4 -> let search verify!)
        if (bestOppThreat >= ScoreOpenFour && bestImmediateAtk < ScoreRushFour)
            return new GomokuMovePlan(bestOppThreatCell.X, bestOppThreatCell.Y, bestOppThreat, IsMustBlock: true);

        // 5. Hard / Master: Iterative Deepening Negamax Alpha-Beta with 64K Zobrist TT!
        int maxDepth = difficulty == TetrisAiDifficulty.Master ? 5 : 4;
        int branchWidth = difficulty == TetrisAiDifficulty.Master ? 14 : 10;
        int searchBudgetMs = difficulty == TetrisAiDifficulty.Master ? Math.Max(timeLimitMs, 380) : Math.Min(timeLimitMs, 220);

        var top = scored.Take(Math.Min(branchWidth, scored.Count)).ToList();

        // Master defensive VCF check: if opponent currently has a forced VCF win, boost moves that break it!
        bool oppHasVcf = difficulty == TetrisAiDifficulty.Master
            && TryFindVcfWin(board, size, opp, me, maxPly: 9, sw, (int)sw.ElapsedMilliseconds + 45, out _);

        var tt = new TtEntry[TtSize];
        ulong rootHash = ComputeBoardHash(board, size, isMeTurn: true);
        var bestPlan = new GomokuMovePlan(top[0].X, top[0].Y, top[0].Total);
        int bestIdxPrev = top[0].Y * size + top[0].X;
        bool timedOut = false;
        int nodes = 0;

        for (int depth = 2; depth <= maxDepth; depth++)
        {
            // Move PV best to front for optimal alpha-beta pruning
            int pvPos = top.FindIndex(t => t.Y * size + t.X == bestIdxPrev);
            if (pvPos > 0)
            {
                var pvItem = top[pvPos];
                top.RemoveAt(pvPos);
                top.Insert(0, pvItem);
            }

            int alpha = -Inf, beta = Inf;
            int iterBestVal = -Inf;
            var iterBestMove = bestPlan;
            int iterBestIdx = bestIdxPrev;

            foreach (var cand in top)
            {
                if (sw.ElapsedMilliseconds >= searchBudgetMs) { timedOut = true; break; }

                int idx = cand.Y * size + cand.X;
                board[idx] = me;
                ulong nextHash = rootHash ^ Zobrist[idx, me] ^ ZobristSide;

                int val = -Negamax(board, size, depth - 1, -beta, -alpha, nextHash,
                    mover: opp, other: me, isMeMover: false, tt, sw, searchBudgetMs, ref timedOut, ref nodes,
                    innerWidth: difficulty == TetrisAiDifficulty.Master ? 10 : 8);

                // If opponent had a VCF before our move, check if this move actually refutes it!
                if (oppHasVcf && !timedOut && val > -ScoreFive / 2 && sw.ElapsedMilliseconds < searchBudgetMs - 30)
                {
                    if (TryFindVcfWin(board, size, opp, me, maxPly: 7, sw, (int)sw.ElapsedMilliseconds + 18, out _))
                        val -= 1_500_000; // Still loses to opponent VCF -> avoid!
                }

                board[idx] = 0;
                if (timedOut) break;

                // Small tie-break with local tactical richness
                int tieVal = val + Math.Clamp((int)(cand.Total * 0.002), -200, 200);
                if (tieVal > iterBestVal)
                {
                    iterBestVal = tieVal;
                    iterBestIdx = idx;
                    iterBestMove = new GomokuMovePlan(cand.X, cand.Y, tieVal,
                        IsWinning: val >= ScoreFive / 2,
                        IsMustBlock: oppHasVcf || cand.Def >= ScoreOpenFour);
                }
                if (val > alpha) alpha = val;
                if (alpha >= ScoreFive / 2) break; // Found forced win!
            }

            if (!timedOut)
            {
                bestPlan = iterBestMove;
                bestIdxPrev = iterBestIdx;
                if (iterBestVal >= ScoreFive / 2) break;
            }
            else
            {
                break;
            }
        }

        return bestPlan;
    }

    // ==================== VCF (Victory by Continuous Fours) Solver ====================

    private static bool TryFindVcfWin(
        byte[] board, int size, byte atk, byte def, int maxPly, Stopwatch sw, int deadlineMs, out GomokuCell winMove)
    {
        winMove = default;
        if (maxPly <= 0 || sw.ElapsedMilliseconds >= deadlineMs) return false;

        var cands = GenerateCandidates(board, size, radius: 2);
        var forcing = new List<(int X, int Y, int Priority, GomokuCell ForcedReply)>(12);

        foreach (var c in cands)
        {
            int idx = c.Y * size + c.X;
            board[idx] = atk;
            bool isFive = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, atk);
            if (isFive)
            {
                board[idx] = 0;
                winMove = c;
                return true;
            }

            int fourThreatCount = CountImmediateFiveSquares(board, size, c.X, c.Y, atk, out var firstBlock);
            board[idx] = 0;

            if (fourThreatCount >= 2)
            {
                // Open-4 or Double-4 -> unstoppable next move!
                winMove = c;
                return true;
            }
            if (fourThreatCount == 1)
                forcing.Add((c.X, c.Y, EvaluatePointFull(board, size, c.X, c.Y, atk), firstBlock));
        }

        if (maxPly <= 2 || forcing.Count == 0) return false;
        forcing.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        int limit = Math.Min(6, forcing.Count);

        for (int i = 0; i < limit; i++)
        {
            if (sw.ElapsedMilliseconds >= deadlineMs) return false;
            var f = forcing[i];
            int aIdx = f.Y * size + f.X;
            int bIdx = f.ForcedReply.Y * size + f.ForcedReply.X;
            if (board[bIdx] != 0) continue;

            board[aIdx] = atk;
            // If defender's forced block actually gives defender an immediate Five, this forcing move fails!
            board[bIdx] = def;
            bool defWins = GomokuEngine.HasFiveInARow(board, size, f.ForcedReply.X, f.ForcedReply.Y, def);
            bool solved = !defWins && TryFindVcfWin(board, size, atk, def, maxPly - 2, sw, deadlineMs, out _);
            board[bIdx] = 0;
            board[aIdx] = 0;

            if (solved)
            {
                winMove = new GomokuCell(f.X, f.Y);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Given a newly placed stone at (x, y) on board, counts distinct empty squares within +-4 cells along all 4 axes
    /// where <paramref name="stone"/> would immediately complete 5-in-a-row.
    /// Returns 0 (not a four), 1 (Rush-4 / Broken-4 with unique forced block), or >=2 (Open-4 / Double-4).
    /// </summary>
    private static int CountImmediateFiveSquares(byte[] board, int size, int x, int y, byte stone, out GomokuCell firstSquare)
    {
        firstSquare = default;
        int count = 0;
        int firstIdx = -1;

        for (int a = 0; a < 4; a++)
        {
            int dx = Axes[a].Dx, dy = Axes[a].Dy;
            for (int off = -4; off <= 4; off++)
            {
                if (off == 0) continue;
                int nx = x + dx * off, ny = y + dy * off;
                if (nx < 0 || nx >= size || ny < 0 || ny >= size) continue;
                int nIdx = ny * size + nx;
                if (board[nIdx] != 0 || nIdx == firstIdx) continue;

                board[nIdx] = stone;
                bool five = GomokuEngine.HasFiveInARow(board, size, nx, ny, stone);
                board[nIdx] = 0;
                if (five)
                {
                    if (count == 0) { firstSquare = new GomokuCell(nx, ny); firstIdx = nIdx; }
                    count++;
                    if (count >= 2) return count;
                }
            }
        }
        return count;
    }

    // ==================== Iterative Negamax Alpha-Beta + Zobrist TT ====================

    private static int Negamax(
        byte[] board, int size, int depth, int alpha, int beta, ulong hash,
        byte mover, byte other, bool isMeMover,
        TtEntry[] tt, Stopwatch sw, int budgetMs, ref bool timedOut, ref int nodes, int innerWidth)
    {
        if ((++nodes & 255) == 0 && sw.ElapsedMilliseconds >= budgetMs)
        {
            timedOut = true;
            return 0;
        }

        int origAlpha = alpha;
        ref var entry = ref tt[hash & TtMask];
        int ttBestIdx = -1;
        if (entry.Flag != 0 && entry.Key == hash)
        {
            ttBestIdx = entry.BestIdx;
            if (entry.Depth >= depth)
            {
                if (entry.Flag == 1) return entry.Score;
                if (entry.Flag == 2 && entry.Score > alpha) alpha = entry.Score;
                else if (entry.Flag == 3 && entry.Score < beta) beta = entry.Score;
                if (alpha >= beta) return entry.Score;
            }
        }

        if (depth <= 0)
            return EvaluateBoardFull(board, size, mover, other);

        var cands = GenerateCandidates(board, size, radius: 2);
        if (cands.Count == 0) return 0;

        // Fast check for immediate 1-move win & must-block (restricts search to forced replies!)
        int mustBlockIdx = -1;
        var ordered = new List<(int Idx, int X, int Y, int Score)>(cands.Count);
        foreach (var c in cands)
        {
            int idx = c.Y * size + c.X;
            board[idx] = mover;
            bool win = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, mover);
            board[idx] = 0;
            if (win) return ScoreFive + depth * 1000;

            board[idx] = other;
            bool oppWin = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, other);
            board[idx] = 0;
            if (oppWin) mustBlockIdx = idx;

            int s = idx == ttBestIdx ? 50_000_000 : 0;
            s += EvaluatePointFull(board, size, c.X, c.Y, mover) + (int)(EvaluatePointFull(board, size, c.X, c.Y, other) * 0.92);
            ordered.Add((idx, c.X, c.Y, s));
        }

        // If opponent threatens an immediate Five, mover MUST play the blocking cell (forced ply!)
        if (mustBlockIdx >= 0)
        {
            board[mustBlockIdx] = mover;
            ulong nh = hash ^ Zobrist[mustBlockIdx, mover] ^ ZobristSide;
            int val = -Negamax(board, size, depth - 1, -beta, -alpha, nh, other, mover, !isMeMover, tt, sw, budgetMs, ref timedOut, ref nodes, innerWidth);
            board[mustBlockIdx] = 0;
            return val;
        }

        ordered.Sort((a, b) => b.Score.CompareTo(a.Score));
        int limit = Math.Min(innerWidth, ordered.Count);
        int bestVal = -Inf;
        int bestIdx = ordered[0].Idx;

        for (int i = 0; i < limit; i++)
        {
            var m = ordered[i];
            board[m.Idx] = mover;
            ulong nh = hash ^ Zobrist[m.Idx, mover] ^ ZobristSide;
            int val = -Negamax(board, size, depth - 1, -beta, -alpha, nh, other, mover, !isMeMover, tt, sw, budgetMs, ref timedOut, ref nodes, innerWidth);
            board[m.Idx] = 0;

            if (timedOut) return 0;
            if (val > bestVal) { bestVal = val; bestIdx = m.Idx; }
            if (val > alpha) alpha = val;
            if (alpha >= beta) break;
        }

        entry.Key = hash;
        entry.Score = bestVal;
        entry.Depth = (sbyte)depth;
        entry.BestIdx = (short)bestIdx;
        entry.Flag = bestVal <= origAlpha ? (byte)3 : bestVal >= beta ? (byte)2 : (byte)1;
        return bestVal;
    }

    // ==================== 9-Cell Sliding-Window Full Pattern Recognizer (Contiguous + Broken 3/4!) ====================

    private static int EvaluatePointFull(byte[] board, int size, int x, int y, byte stone)
    {
        int rush4 = 0, live3 = 0;
        int sum = 0;

        board[y * size + x] = stone;
        Span<byte> win = stackalloc byte[9];

        for (int a = 0; a < 4; a++)
        {
            int dx = Axes[a].Dx, dy = Axes[a].Dy;
            for (int k = -4; k <= 4; k++)
            {
                int nx = x + dx * k, ny = y + dy * k;
                if (nx < 0 || nx >= size || ny < 0 || ny >= size) win[k + 4] = 2;
                else
                {
                    byte v = board[ny * size + nx];
                    win[k + 4] = v == 0 ? (byte)0 : v == stone ? (byte)1 : (byte)2;
                }
            }

            int pat = ClassifyWindow9(win, out bool isRush4, out bool isLive3);
            if (pat >= ScoreFive) { board[y * size + x] = 0; return ScoreFive; }
            if (pat >= ScoreOpenFour) { board[y * size + x] = 0; return ScoreOpenFour; }
            if (isRush4) rush4++;
            if (isLive3) live3++;
            sum += pat;
        }

        board[y * size + x] = 0;

        if (rush4 >= 2) sum += ScoreDoubleFour;
        else if (rush4 >= 1 && live3 >= 1) sum += ScoreFourThree;
        else if (live3 >= 2) sum += ScoreDoubleThree;

        return sum;
    }

    /// <summary>
    /// Classifies the 9-cell window centered at index 4 (where win[4] == 1):
    /// 0 = empty, 1 = own stone, 2 = opponent or wall.
    /// Accurately detects Five, Open-4, Rush-4/Broken-4 (11101, 10111, 11011),
    /// Live-3 &amp; Broken Live-3 (010110, 011010), Sleep-3, Live-2 &amp; Broken Live-2.
    /// </summary>
    private static int ClassifyWindow9(ReadOnlySpan<byte> w, out bool isRush4, out bool isLive3)
    {
        isRush4 = false;
        isLive3 = false;

        // 1. Check Five (any 5-span containing center 4 that is all 1s)
        int run = 1;
        for (int i = 5; i < 9 && w[i] == 1; i++) run++;
        for (int i = 3; i >= 0 && w[i] == 1; i--) run++;
        if (run >= 5) return ScoreFive;

        // 2. Count distinct empty cells in [0..8] that would immediately complete a 5-in-a-row through center!
        int winSpots = 0;
        for (int e = 0; e < 9; e++)
        {
            if (w[e] != 0) continue;
            // Would placing 1 at index e make a contiguous run >= 5?
            int l = e - 1; while (l >= 0 && w[l] == 1) l--;
            int r = e + 1; while (r < 9 && w[r] == 1) r++;
            if (r - l - 1 >= 5) winSpots++;
        }
        if (winSpots >= 2) return ScoreOpenFour; // True Open-4 or double-4 on same line (e.g. 1011101)!
        if (winSpots == 1)
        {
            isRush4 = true;
            return ScoreRushFour; // Contiguous Rush-4 OR Broken-4 (11011 / 11101 / 10111)!
        }

        // 3. Check Live-3 & Broken Live-3: is there an empty cell e such that placing 1 at e creates an Open-4 (2+ winSpots)?
        bool hasOpen4Promo = false;
        int rush4Promos = 0;
        for (int e = 1; e < 8; e++)
        {
            if (w[e] != 0) continue;
            // Temporarily test placing 1 at e: check if the resulting span has >= 2 open ends for a 4-run (i.e. 011110)!
            int l = e - 1; while (l >= 0 && w[l] == 1) l--;
            int r = e + 1; while (r < 9 && w[r] == 1) r++;
            int span = r - l - 1;
            if (span == 4)
            {
                bool openL = l >= 0 && w[l] == 0;
                bool openR = r < 9 && w[r] == 0;
                if (openL && openR) { hasOpen4Promo = true; break; }
                if (openL || openR) rush4Promos++;
            }
        }
        if (hasOpen4Promo)
        {
            isLive3 = true;
            return run == 3 ? ScoreLiveThree : ScoreBrokenLiveThree;
        }
        if (rush4Promos >= 1)
            return ScoreSleepThree;

        // 4. Check Live-2 & Broken Live-2 (can promote to Live-3 in 1 move)
        int open2Spaces = 0;
        for (int s = 0; s <= 4; s++)
        {
            // Check 5-window [s..s+4] containing center 4 with zero blockers and 2 stones
            if (s > 4 || s + 4 < 4) continue;
            int ones = 0, blocked = 0;
            for (int k = s; k < s + 5; k++)
            {
                if (w[k] == 1) ones++;
                else if (w[k] == 2) { blocked = 1; break; }
            }
            if (blocked == 0 && ones == 2) open2Spaces++;
        }
        if (open2Spaces >= 2)
            return run == 2 ? ScoreLiveTwo : ScoreBrokenLiveTwo;
        if (open2Spaces == 1)
            return ScoreSleepTwo;

        return 0;
    }

    /// <summary>
    /// Full-board evaluation scanning all 4 axes using 5/6-cell sliding windows so gapped 3s &amp; 4s
    /// are accurately reflected at every leaf node (not just contiguous runs!).
    /// </summary>
    private static int EvaluateBoardFull(byte[] board, int size, byte me, byte opp)
    {
        int myScore = 0, oppScore = 0;
        int myFours = 0, myThrees = 0;
        int oppFours = 0, oppThrees = 0;

        // Scan every 5-cell segment across all 4 axes once (fast O(4 * N^2), catches ALL broken 3s & 4s!)
        for (int a = 0; a < 4; a++)
        {
            int dx = Axes[a].Dx, dy = Axes[a].Dy;
            int maxY = dy > 0 ? size - 4 : size;
            int minY = dy < 0 ? 4 : 0;
            int maxX = dx > 0 ? size - 4 : size;

            for (int y = minY; y < maxY; y++)
            {
                for (int x = 0; x < maxX; x++)
                {
                    int meCnt = 0, oppCnt = 0;
                    for (int k = 0; k < 5; k++)
                    {
                        byte v = board[(y + dy * k) * size + (x + dx * k)];
                        if (v == me) meCnt++;
                        else if (v == opp) oppCnt++;
                    }
                    if (meCnt > 0 && oppCnt > 0) continue; // Contested dead window
                    if (meCnt == 0 && oppCnt == 0) continue;

                    if (meCnt > 0)
                    {
                        if (meCnt == 5) return ScoreFive;
                        if (meCnt == 4) { myScore += 36_000; myFours++; }
                        else if (meCnt == 3)
                        {
                            // Check if both flanking ends outside the 5-window or inside are open
                            int bx = x - dx, by = y - dy;
                            int ex = x + dx * 5, ey = y + dy * 5;
                            bool openA = bx >= 0 && bx < size && by >= 0 && by < size && board[by * size + bx] == 0;
                            bool openB = ex >= 0 && ex < size && ey >= 0 && ey < size && board[ey * size + ex] == 0;
                            if (openA && openB) { myScore += 6_500; myThrees++; }
                            else if (openA || openB) myScore += 1_800;
                            else myScore += 420;
                        }
                        else if (meCnt == 2) myScore += 220;
                        else myScore += 18;
                    }
                    else
                    {
                        if (oppCnt == 5) return -ScoreFive;
                        if (oppCnt == 4) { oppScore += 42_000; oppFours++; }
                        else if (oppCnt == 3)
                        {
                            int bx = x - dx, by = y - dy;
                            int ex = x + dx * 5, ey = y + dy * 5;
                            bool openA = bx >= 0 && bx < size && by >= 0 && by < size && board[by * size + bx] == 0;
                            bool openB = ex >= 0 && ex < size && ey >= 0 && ey < size && board[ey * size + ex] == 0;
                            if (openA && openB) { oppScore += 7_600; oppThrees++; }
                            else if (openA || openB) oppScore += 2_100;
                            else oppScore += 480;
                        }
                        else if (oppCnt == 2) oppScore += 250;
                        else oppScore += 18;
                    }
                }
            }
        }

        // Tempo bonuses: mover (me) acts NEXT, so live threats by mover are huge!
        if (myFours > 0) myScore += 180_000;
        else if (oppFours >= 2) oppScore += 320_000;
        if (myThrees >= 2) myScore += 45_000;
        if (oppThrees >= 2) oppScore += 55_000;

        return myScore - oppScore;
    }

    // Simple contiguous-only evaluator reserved for Easy tier (intentionally misses broken 3s/4s!)
    private static int EvaluatePointSimple(byte[] board, int size, int x, int y, byte stone)
    {
        int sum = 0;
        board[y * size + x] = stone;
        for (int a = 0; a < 4; a++)
        {
            int dx = Axes[a].Dx, dy = Axes[a].Dy;
            int len = 1, opens = 0;
            int cx = x + dx, cy = y + dy;
            while (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == stone) { len++; cx += dx; cy += dy; }
            if (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == 0) opens++;
            cx = x - dx; cy = y - dy;
            while (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == stone) { len++; cx -= dx; cy -= dy; }
            if (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == 0) opens++;

            if (len >= 5) { board[y * size + x] = 0; return ScoreFive; }
            if (opens > 0)
                sum += (len, opens) switch
                {
                    (4, 2) => ScoreOpenFour,
                    (4, 1) => ScoreRushFour,
                    (3, 2) => ScoreLiveThree,
                    (3, 1) => ScoreSleepThree,
                    (2, 2) => ScoreLiveTwo,
                    (2, 1) => ScoreSleepTwo,
                    _ => 0
                };
        }
        board[y * size + x] = 0;
        return sum;
    }

    private static ulong ComputeBoardHash(byte[] board, int size, bool isMeTurn)
    {
        ulong h = isMeTurn ? 0ul : ZobristSide;
        int n = size * size;
        for (int i = 0; i < n; i++)
            if (board[i] != 0) h ^= Zobrist[i, board[i]];
        return h;
    }

    private static List<GomokuCell> GenerateCandidates(byte[] board, int size, int radius)
    {
        var seen = new bool[size * size];
        var list = new List<GomokuCell>(64);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (board[y * size + x] == 0) continue;
                int minY = Math.Max(0, y - radius), maxY = Math.Min(size - 1, y + radius);
                int minX = Math.Max(0, x - radius), maxX = Math.Min(size - 1, x + radius);
                for (int ny = minY; ny <= maxY; ny++)
                {
                    for (int nx = minX; nx <= maxX; nx++)
                    {
                        int idx = ny * size + nx;
                        if (board[idx] == 0 && !seen[idx])
                        {
                            seen[idx] = true;
                            list.Add(new GomokuCell(nx, ny));
                        }
                    }
                }
            }
        }
        return list;
    }

    private static int CountStones(byte[] board)
    {
        int c = 0;
        for (int i = 0; i < board.Length; i++)
            if (board[i] != 0) c++;
        return c;
    }
}
