using System.Diagnostics;

namespace AiLocalShare.Core.Games;

public readonly record struct GomokuMovePlan(int X, int Y, double Score, bool IsWinning = false, bool IsMustBlock = false);

/// <summary>
/// 4-tier Gomoku AI (Easy / Medium / Hard / Master) with neighbor pruning,
/// pattern scoring (Five / Open-4 / Rush-4 / Live-3 / Sleep-3 / Live-2),
/// instant win/block priority, and time-bounded Alpha-Beta search.
/// </summary>
public sealed class GomokuAiPlayer
{
    private static readonly (int Dx, int Dy)[] Axes = [(1, 0), (0, 1), (1, 1), (1, -1)];

    private const double ScoreFive = 10_000_000;
    private const double ScoreOpenFour = 1_000_000;
    private const double ScoreDoubleRushFour = 600_000;
    private const double ScoreRushFourLiveThree = 450_000;
    private const double ScoreDoubleLiveThree = 200_000;
    private const double ScoreRushFour = 45_000;
    private const double ScoreLiveThree = 18_000;
    private const double ScoreSleepThree = 2_400;
    private const double ScoreLiveTwo = 900;
    private const double ScoreSleepTwo = 120;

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

        var candidates = GenerateCandidates(board, size, radius: 2);
        if (candidates.Count == 0)
        {
            int mid = size / 2;
            return new GomokuMovePlan(mid, mid, 0);
        }

        // First move -> center
        if (CountStones(board) == 0)
        {
            int mid = size / 2;
            return new GomokuMovePlan(mid, mid, 0);
        }

        // Instant win check (all levels except occasional Easy miss)
        bool allowBlunder = difficulty == TetrisAiDifficulty.Easy;
        foreach (var c in candidates)
        {
            board[c.Y * size + c.X] = me;
            bool win = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, me);
            board[c.Y * size + c.X] = 0;
            if (win) return new GomokuMovePlan(c.X, c.Y, ScoreFive, IsWinning: true);
        }

        // Instant block opponent win
        if (!allowBlunder || rng.NextDouble() > 0.22)
        {
            foreach (var c in candidates)
            {
                board[c.Y * size + c.X] = opp;
                bool oppWin = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, opp);
                board[c.Y * size + c.X] = 0;
                if (oppWin) return new GomokuMovePlan(c.X, c.Y, ScoreFive * 0.9, IsMustBlock: true);
            }
        }

        // Score candidates heuristically for ordering / shallow levels
        var scored = new List<(int X, int Y, double Score)>(candidates.Count);
        double center = (size - 1) * 0.5;
        foreach (var c in candidates)
        {
            double atk = EvaluatePointPattern(board, size, c.X, c.Y, me);
            double def = EvaluatePointPattern(board, size, c.X, c.Y, opp);
            double centerBias = Math.Max(0, 12.0 - (Math.Abs(c.X - center) + Math.Abs(c.Y - center)));
            double total = difficulty switch
            {
                TetrisAiDifficulty.Easy => atk * 1.0 + def * 0.72 + centerBias + (rng.NextDouble() - 0.5) * 4500,
                TetrisAiDifficulty.Medium => atk * 1.08 + def * 1.02 + centerBias + (rng.NextDouble() - 0.5) * 280,
                _ => atk * 1.12 + def * 1.06 + centerBias
            };
            scored.Add((c.X, c.Y, total));
        }
        scored.Sort((a, b) => b.Score.CompareTo(a.Score));

        if (difficulty == TetrisAiDifficulty.Easy)
        {
            int pick = rng.Next(Math.Min(3, scored.Count));
            return new GomokuMovePlan(scored[pick].X, scored[pick].Y, scored[pick].Score);
        }

        if (difficulty == TetrisAiDifficulty.Medium)
        {
            return new GomokuMovePlan(scored[0].X, scored[0].Y, scored[0].Score);
        }

        // Hard / Master: Alpha-Beta over top pruned candidates
        int maxDepth = difficulty == TetrisAiDifficulty.Master ? 3 : 2;
        int branchWidth = difficulty == TetrisAiDifficulty.Master ? 12 : 10;
        var top = scored.Take(Math.Min(branchWidth, scored.Count)).ToList();

        // Short-circuit obvious forcing win (open-4)
        if (EvaluatePointPattern(board, size, top[0].X, top[0].Y, me) >= ScoreOpenFour)
            return new GomokuMovePlan(top[0].X, top[0].Y, top[0].Score);

        var sw = Stopwatch.StartNew();
        double bestVal = double.NegativeInfinity;
        var bestMove = new GomokuMovePlan(top[0].X, top[0].Y, top[0].Score);

        foreach (var cand in top)
        {
            if (sw.ElapsedMilliseconds > timeLimitMs) break;
            board[cand.Y * size + cand.X] = me;
            double val = AlphaBeta(board, size, maxDepth - 1, double.NegativeInfinity, double.PositiveInfinity,
                isMaximizing: false, me, opp, sw, timeLimitMs);
            board[cand.Y * size + cand.X] = 0;

            // Tie-break with immediate tactical score
            double combined = val + cand.Score * 0.01;
            if (combined > bestVal)
            {
                bestVal = combined;
                bestMove = new GomokuMovePlan(cand.X, cand.Y, combined);
            }
        }

        return bestMove;
    }

    private static double AlphaBeta(
        byte[] board, int size, int depth, double alpha, double beta,
        bool isMaximizing, byte me, byte opp, Stopwatch sw, int timeLimitMs)
    {
        if (depth <= 0 || sw.ElapsedMilliseconds > timeLimitMs)
            return EvaluateBoard(board, size, me, opp);

        var cands = GenerateCandidates(board, size, radius: 1);
        if (cands.Count == 0) return 0;

        byte mover = isMaximizing ? me : opp;
        byte other = isMaximizing ? opp : me;

        var ordered = new List<(int X, int Y, double S)>(cands.Count);
        foreach (var c in cands)
        {
            board[c.Y * size + c.X] = mover;
            bool win = GomokuEngine.HasFiveInARow(board, size, c.X, c.Y, mover);
            board[c.Y * size + c.X] = 0;
            if (win) return isMaximizing ? ScoreFive + depth * 1000 : -ScoreFive - depth * 1000;

            double s = EvaluatePointPattern(board, size, c.X, c.Y, mover) * 1.05
                     + EvaluatePointPattern(board, size, c.X, c.Y, other);
            ordered.Add((c.X, c.Y, s));
        }
        ordered.Sort((a, b) => b.S.CompareTo(a.S));

        int limit = Math.Min(8, ordered.Count);
        if (isMaximizing)
        {
            double value = double.NegativeInfinity;
            for (int i = 0; i < limit; i++)
            {
                if (sw.ElapsedMilliseconds > timeLimitMs) break;
                var m = ordered[i];
                board[m.Y * size + m.X] = me;
                value = Math.Max(value, AlphaBeta(board, size, depth - 1, alpha, beta, false, me, opp, sw, timeLimitMs));
                board[m.Y * size + m.X] = 0;
                alpha = Math.Max(alpha, value);
                if (alpha >= beta) break;
            }
            return value;
        }
        else
        {
            double value = double.PositiveInfinity;
            for (int i = 0; i < limit; i++)
            {
                if (sw.ElapsedMilliseconds > timeLimitMs) break;
                var m = ordered[i];
                board[m.Y * size + m.X] = opp;
                value = Math.Min(value, AlphaBeta(board, size, depth - 1, alpha, beta, true, me, opp, sw, timeLimitMs));
                board[m.Y * size + m.X] = 0;
                beta = Math.Min(beta, value);
                if (alpha >= beta) break;
            }
            return value;
        }
    }

    private static double EvaluateBoard(byte[] board, int size, byte me, byte opp)
    {
        double myScore = 0, oppScore = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                byte st = board[y * size + x];
                if (st == 0) continue;
                foreach (var (dx, dy) in Axes)
                {
                    int px = x - dx, py = y - dy;
                    if (px >= 0 && px < size && py >= 0 && py < size && board[py * size + px] == st)
                        continue;

                    int len = 0;
                    int cx = x, cy = y;
                    while (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == st)
                    {
                        len++;
                        cx += dx;
                        cy += dy;
                    }
                    bool openA = px >= 0 && px < size && py >= 0 && py < size && board[py * size + px] == 0;
                    bool openB = cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == 0;
                    int opens = (openA ? 1 : 0) + (openB ? 1 : 0);
                    double pat = PatternValue(len, opens);
                    if (st == me) myScore += pat;
                    else oppScore += pat;
                }
            }
        }
        return myScore - oppScore * 1.12;
    }

    private static double EvaluatePointPattern(byte[] board, int size, int x, int y, byte stone)
    {
        int rush4 = 0, live3 = 0;
        double sum = 0;

        board[y * size + x] = stone;
        foreach (var (dx, dy) in Axes)
        {
            var (len, opens) = MeasureLine(board, size, x, y, dx, dy, stone);
            if (len >= 5) { board[y * size + x] = 0; return ScoreFive; }
            if (len == 4 && opens == 2) { board[y * size + x] = 0; return ScoreOpenFour; }
            if (len == 4 && opens == 1) rush4++;
            if (len == 3 && opens == 2) live3++;
            sum += PatternValue(len, opens);
        }
        board[y * size + x] = 0;

        if (rush4 >= 2) sum += ScoreDoubleRushFour;
        else if (rush4 >= 1 && live3 >= 1) sum += ScoreRushFourLiveThree;
        else if (live3 >= 2) sum += ScoreDoubleLiveThree;

        return sum;
    }

    private static (int Length, int OpenEnds) MeasureLine(byte[] board, int size, int x, int y, int dx, int dy, byte stone)
    {
        int len = 1;
        int opens = 0;

        int cx = x + dx, cy = y + dy;
        while (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == stone)
        {
            len++;
            cx += dx;
            cy += dy;
        }
        if (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == 0) opens++;

        cx = x - dx; cy = y - dy;
        while (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == stone)
        {
            len++;
            cx -= dx;
            cy -= dy;
        }
        if (cx >= 0 && cx < size && cy >= 0 && cy < size && board[cy * size + cx] == 0) opens++;

        return (len, opens);
    }

    private static double PatternValue(int len, int opens)
    {
        if (len >= 5) return ScoreFive;
        if (opens == 0) return 0;
        return (len, opens) switch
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
