using System.Diagnostics;

namespace AiLocalShare.Core.Games;

public sealed record DarkChessMovePlan(
    DarkChessMove Move,
    int Score,
    string ReasonTag,
    bool IsCannonShot,
    bool IsGiantSlayer);

/// <summary>
/// Grandmaster-grade, strictly fair (zero-cheating) 4-tier Taiwan Dark Chess (Banqi) AI operating ONLY on
/// <see cref="DarkChessPublicState"/> (never reads hidden face-down identities!).
///
/// Combines deep search with 8 authentic Banqi master techniques:
/// 1. Corner/Edge Opening &amp; Guard-Flip (開局搶角忌孤中、大子旁不翻、炮線掩護翻棋)
/// 2. True Null-Move Flip Threat Modeling (翻棋先算對手實戰反擊，絕不棄帥去翻暗棋)
/// 3. Cannon Battery Setup &amp; Screen-Breaking Defense (主動架炮、雙炮連線、拆炮架／雙架擋炮)
/// 4. King-Guard Escort &amp; Pawn-General Hunting (帶刀侍衛護帥、殘兵專獵敵帥)
/// 5. Fork Detection &amp; Escape-Square Pinning (雙吃／捉雙、零逃生格悶殺圍困)
/// 6. Advantage Simplification vs Disadvantage Complication (優勢簡化、劣勢拚翻)
/// 7. Endgame Opposition Parity (殘局搶偶數格逼步 Zugzwang 圍捕)
/// 8. Zero-Alloc Stackalloc Evaluation + Iterative Deepening Negamax + Zobrist TT + Capture Quiescence
/// </summary>
public sealed class DarkChessAiPlayer
{
    private const int Inf = 1_000_000;
    private const int TtSize = 1 << 16;
    private const int TtMask = TtSize - 1;
    private static readonly (int Dx, int Dy)[] OrthoDirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private static readonly ulong[,] ZobristCell = new ulong[32, 16]; // 0=empty, 1=facedown, 2..15=revealed typeIndex+2
    private const ulong ZobristSide = 0xA24BAED4963EE407ul;

    static DarkChessAiPlayer()
    {
        ulong s = 0x7369F89D42E1B9C5ul;
        static ulong Next(ref ulong st)
        {
            st += 0x9E3779B97F4A7C15ul;
            ulong z = st;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return z ^ (z >> 31);
        }
        for (int c = 0; c < 32; c++)
            for (int v = 0; v < 16; v++)
                ZobristCell[c, v] = Next(ref s);
    }

    private struct TtEntry
    {
        public ulong Key;
        public int Score;
        public sbyte Depth;
        public byte Flag; // 1=exact, 2=lower, 3=upper
        public ushort BestMoveCode; // (FromIdx << 6) | ToIdx
    }

    private readonly TtEntry[] _tt = new TtEntry[TtSize];
    private readonly Random _rng = new(8841);
    private long _deadlineTs;
    private bool _timedOut;
    private int _nodes;

    public DarkChessMovePlan? ChooseMove(
        DarkChessPublicState pub,
        TetrisAiDifficulty difficulty,
        CancellationToken ct = default)
    {
        var mySide = pub.CurrentSeat == 0 ? pub.Seat0Side : pub.Seat1Side;

        // Grandmaster Tactic #1 — Opening Flip (開局搶角／邊線):
        // Hard/Master prefers corners (only 2 exposed neighbors -> hard to surround an early General/Advisor!)
        // or near-corner edge squares; Easy picks freely.
        if (mySide == DarkChessSide.None)
        {
            int[] preferred = difficulty >= TetrisAiDifficulty.Hard
                ? [0, 7, 24, 31, 1, 6, 25, 30]   // Corners & wing edges (2-3 exposed sides)
                : [11, 12, 19, 20, 0, 7, 24, 31];
            var open = preferred.Where(i => pub.Cells[i].State == DarkChessCellState.FaceDown).ToList();
            int pick = open.Count > 0 ? open[_rng.Next(open.Count)] : Array.FindIndex(pub.Cells, c => c.State == DarkChessCellState.FaceDown);
            if (pick < 0) return null;
            int px = pick % DarkChessEngine.Cols, py = pick / DarkChessEngine.Cols;
            bool isCorner = (px == 0 || px == 7) && (py == 0 || py == 3);
            return new DarkChessMovePlan(new DarkChessMove(DarkChessAction.Flip, px, py, px, py), 0,
                isCorner ? "🎲 搶角開局" : "🎲 開局翻棋", false, false);
        }

        var cells = (DarkChessPublicCell[])pub.Cells.Clone();
        var hiddenBag = (int[])pub.RemainingHiddenByType.Clone();
        var recentSet = new HashSet<ulong>(pub.RecentStateHashes);
        var oppSide = DarkChessEngine.OpponentOf(mySide);

        var moveAndCaptures = GeneratePublicMoves(cells, mySide);
        var flipSquares = new List<int>(32);
        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
            if (cells[i].State == DarkChessCellState.FaceDown) flipSquares.Add(i);

        if (moveAndCaptures.Count == 0 && flipSquares.Count == 0) return null;

        int totalHidden = 0;
        for (int i = 0; i < 14; i++) totalHidden += hiddenBag[i];

        int maxDepth = difficulty switch
        {
            TetrisAiDifficulty.Easy => 1,
            TetrisAiDifficulty.Medium => 2,
            TetrisAiDifficulty.Hard => 4,
            _ => totalHidden <= 4 ? 6 : 5
        };
        int timeBudgetMs = difficulty switch
        {
            TetrisAiDifficulty.Easy => 25,
            TetrisAiDifficulty.Medium => 75,
            TetrisAiDifficulty.Hard => 170,
            _ => 250
        };
        bool useQuiescence = difficulty >= TetrisAiDifficulty.Hard;
        int qDepth = difficulty == TetrisAiDifficulty.Master ? 5 : 4;

        Array.Clear(_tt);
        _deadlineTs = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * (timeBudgetMs / 1000.0));
        _timedOut = false;
        _nodes = 0;

        int baseEval = EvaluatePublicBoard(cells, hiddenBag, mySide, oppSide, difficulty);

        Span<int> rootMyVals = stackalloc int[8];
        Span<int> rootOppVals = stackalloc int[8];
        ComputeDynamicPieceValues(cells, hiddenBag, mySide, oppSide, rootMyVals, rootOppVals);

        if (difficulty == TetrisAiDifficulty.Easy)
            return ChooseEasyMove(cells, hiddenBag, moveAndCaptures, flipSquares, mySide, oppSide, baseEval, pub.CurrentSeat, recentSet);

        DarkChessMove bestMove = flipSquares.Count > 0
            ? new DarkChessMove(DarkChessAction.Flip, flipSquares[0] % 8, flipSquares[0] / 8, flipSquares[0] % 8, flipSquares[0] / 8)
            : moveAndCaptures[0];
        int bestScore = -Inf;
        string bestReason = "🎲 安全翻棋";
        ushort pvBestCode = 0;

        // Precompute exact Expectimax flip score for every face-down square (including Cannon-reveal & Guard-Flip tactics!)
        int bestFlipIdx = -1;
        int bestFlipDelta = -Inf;
        bool bestFlipIsGuarded = false;
        if (flipSquares.Count > 0)
        {
            foreach (int fi in flipSquares)
            {
                int fx = fi % DarkChessEngine.Cols, fy = fi / DarkChessEngine.Cols;
                int delta = EvaluateFlipExpectedDelta(cells, hiddenBag, totalHidden, fx, fy, mySide, oppSide, difficulty, out bool isGuardFlip);
                if (delta > bestFlipDelta)
                {
                    bestFlipDelta = delta;
                    bestFlipIdx = fi;
                    bestFlipIsGuarded = isGuardFlip;
                }
            }
        }

        int startDepth = difficulty >= TetrisAiDifficulty.Hard ? 2 : maxDepth;

        for (int depth = startDepth; depth <= maxDepth; depth++)
        {
            OrderMoves(moveAndCaptures, cells, rootMyVals, rootOppVals, pvBestCode);

            DarkChessMove iterBest = bestMove;
            int iterScore = -Inf;
            string iterReason = bestReason;
            ushort iterBestCode = pvBestCode;
            int alpha = -Inf, beta = Inf;

            // 1. Evaluate all revealed Move & Capture actions via Negamax + Quiescence
            foreach (var mv in moveAndCaptures)
            {
                int fIdx = DarkChessEngine.CellIndex(mv.FromX, mv.FromY);
                int tIdx = DarkChessEngine.CellIndex(mv.ToX, mv.ToY);
                var savedFrom = cells[fIdx];
                var savedTo = cells[tIdx];

                cells[tIdx] = savedFrom;
                cells[fIdx] = new DarkChessPublicCell(DarkChessCellState.Empty, default);

                ulong nextPosHash = ComputePosHash(cells, 1 - pub.CurrentSeat);
                int sc = -Negamax(cells, hiddenBag, oppSide, mySide, depth - 1, -beta, -alpha,
                    useQuiescence, qDepth, allowNullFlip: true, difficulty, ct);

                // Grandmaster Tactic #6 — Advantage Simplification vs Disadvantage Complication:
                // Ahead in material -> encourage clean trades to simplify into winning endgame!
                // Behind in material -> slight preference against equal trades unless forced.
                if (mv.Action == DarkChessAction.Capture && difficulty >= TetrisAiDifficulty.Hard)
                {
                    if (baseEval > 260) sc += 24;
                    else if (baseEval < -260 && savedTo.Piece.Rank == savedFrom.Piece.Rank) sc -= 18;
                }

                // Penalize oscillating chase loops to avoid 50-ply draw
                if (mv.Action == DarkChessAction.Move && recentSet.Contains(nextPosHash))
                    sc -= (pub.NoProgressPlies >= 20 ? 340 : 145);

                bool formedCannonLock = mv.Action == DarkChessAction.Move && DidFormCannonBattery(cells, mv.ToX, mv.ToY, mySide, oppSide);
                int forkCount = CountDistinctThreatenedEnemies(cells, mySide, oppSide);

                cells[fIdx] = savedFrom;
                cells[tIdx] = savedTo;

                if (_timedOut || ct.IsCancellationRequested) break;

                if (sc > iterScore)
                {
                    iterScore = sc;
                    iterBest = mv;
                    iterBestCode = EncodeMove(fIdx, tIdx);
                    iterReason = BuildActionReason(mv, savedFrom.Piece, savedTo.Piece, baseEval, sc, formedCannonLock, forkCount, totalHidden == 0);
                }
                if (sc > alpha) alpha = sc;
            }

            // 2. Grandmaster Tactic #2 — Evaluate best FaceDown flip against REAL opponent reply (Null-Move Baseline!)
            if (bestFlipIdx >= 0 && !_timedOut && !ct.IsCancellationRequested)
            {
                int nullDepth = Math.Max(1, Math.Min(depth - 1, 3));
                int flipBaseline = -Negamax(cells, hiddenBag, oppSide, mySide, nullDepth, -Inf, Inf,
                    useQuiescence, qDepth, allowNullFlip: false, difficulty, ct);

                if (!_timedOut && !ct.IsCancellationRequested)
                {
                    // Behind in material -> push flipping to hunt comeback pieces; Ahead -> stay focused on revealed kills!
                    int flipTempo = pub.NoProgressPlies >= 20 ? 80
                        : baseEval < -180 ? 42
                        : totalHidden >= 22 ? 22
                        : baseEval > 280 ? -12
                        : 6;
                    int flipScore = flipBaseline + bestFlipDelta + flipTempo;
                    if (flipScore > iterScore)
                    {
                        int fx = bestFlipIdx % DarkChessEngine.Cols, fy = bestFlipIdx / DarkChessEngine.Cols;
                        iterScore = flipScore;
                        iterBest = new DarkChessMove(DarkChessAction.Flip, fx, fy, fx, fy);
                        iterReason = bestFlipIsGuarded ? "🎲 掩護翻棋" : (bestFlipDelta >= 18 ? "🎲 優勢翻棋" : "🎲 安全翻棋");
                    }
                }
            }

            if (!_timedOut && !ct.IsCancellationRequested)
            {
                bestMove = iterBest;
                bestScore = iterScore;
                bestReason = iterReason;
                pvBestCode = iterBestCode;
            }
            else
            {
                break;
            }
        }

        var srcCell = pub.Cells[DarkChessEngine.CellIndex(bestMove.FromX, bestMove.FromY)];
        var dstCell = pub.Cells[DarkChessEngine.CellIndex(bestMove.ToX, bestMove.ToY)];
        bool isCannonShot = bestMove.Action == DarkChessAction.Capture && srcCell.Piece.Rank == DarkChessRank.Cannon;
        bool isGiantSlayer = bestMove.Action == DarkChessAction.Capture && srcCell.Piece.Rank == DarkChessRank.Pawn && dstCell.Piece.Rank == DarkChessRank.General;

        return new DarkChessMovePlan(bestMove, bestScore, bestReason, isCannonShot, isGiantSlayer);
    }

    private DarkChessMovePlan ChooseEasyMove(
        DarkChessPublicCell[] cells, int[] hiddenBag,
        List<DarkChessMove> moves, List<int> flipSquares,
        DarkChessSide mySide, DarkChessSide oppSide, int baseEval, int currentSeat, HashSet<ulong> recentSet)
    {
        DarkChessMove best = flipSquares.Count > 0
            ? new DarkChessMove(DarkChessAction.Flip, flipSquares[0] % 8, flipSquares[0] / 8, flipSquares[0] % 8, flipSquares[0] / 8)
            : moves[0];
        int bestSc = -Inf;
        string reason = "🎲 翻棋";

        foreach (var mv in moves)
        {
            int fIdx = DarkChessEngine.CellIndex(mv.FromX, mv.FromY);
            int tIdx = DarkChessEngine.CellIndex(mv.ToX, mv.ToY);
            var sf = cells[fIdx]; var st = cells[tIdx];
            cells[tIdx] = sf;
            cells[fIdx] = new DarkChessPublicCell(DarkChessCellState.Empty, default);
            int sc = EvaluatePublicBoard(cells, hiddenBag, mySide, oppSide, TetrisAiDifficulty.Easy) + _rng.Next(-55, 56);
            if (mv.Action == DarkChessAction.Move && recentSet.Contains(ComputePosHash(cells, 1 - currentSeat)))
                sc -= 90;
            cells[fIdx] = sf; cells[tIdx] = st;
            if (sc > bestSc) { bestSc = sc; best = mv; reason = BuildActionReason(mv, sf.Piece, st.Piece, baseEval, sc, false, 0, false); }
        }
        foreach (int fi in flipSquares)
        {
            int sc = baseEval + _rng.Next(-40, 85);
            if (sc > bestSc)
            {
                bestSc = sc;
                best = new DarkChessMove(DarkChessAction.Flip, fi % 8, fi / 8, fi % 8, fi / 8);
                reason = "🎲 翻棋";
            }
        }
        var srcCell = cells[DarkChessEngine.CellIndex(best.FromX, best.FromY)];
        var dstCell = cells[DarkChessEngine.CellIndex(best.ToX, best.ToY)];
        return new DarkChessMovePlan(best, bestSc, reason,
            best.Action == DarkChessAction.Capture && srcCell.Piece.Rank == DarkChessRank.Cannon,
            best.Action == DarkChessAction.Capture && srcCell.Piece.Rank == DarkChessRank.Pawn && dstCell.Piece.Rank == DarkChessRank.General);
    }

    private int Negamax(
        DarkChessPublicCell[] cells, int[] hiddenBag,
        DarkChessSide turnSide, DarkChessSide oppSide,
        int depth, int alpha, int beta,
        bool useQuiescence, int qDepth, bool allowNullFlip, TetrisAiDifficulty diff, CancellationToken ct)
    {
        if ((++_nodes & 511) == 0 && (Stopwatch.GetTimestamp() >= _deadlineTs || ct.IsCancellationRequested))
        {
            _timedOut = true;
            return 0;
        }

        ulong key = ComputeZobrist(cells, turnSide);
        int origAlpha = alpha;
        ref var tt = ref _tt[key & TtMask];
        ushort ttBest = 0;
        if (tt.Flag != 0 && tt.Key == key)
        {
            ttBest = tt.BestMoveCode;
            if (tt.Depth >= depth)
            {
                if (tt.Flag == 1) return tt.Score;
                if (tt.Flag == 2 && tt.Score > alpha) alpha = tt.Score;
                else if (tt.Flag == 3 && tt.Score < beta) beta = tt.Score;
                if (alpha >= beta) return tt.Score;
            }
        }

        if (depth <= 0)
            return useQuiescence
                ? Quiescence(cells, hiddenBag, turnSide, oppSide, alpha, beta, qDepth, diff)
                : EvaluatePublicBoard(cells, hiddenBag, turnSide, oppSide, diff);

        var moves = GeneratePublicMoves(cells, turnSide);
        bool hasFaceDown = HasAnyFaceDown(cells);

        if (moves.Count == 0)
        {
            if (!hasFaceDown) return -90_000 - depth * 100;
            if (allowNullFlip && depth >= 1)
                return -Negamax(cells, hiddenBag, oppSide, turnSide, depth - 1, -beta, -alpha, useQuiescence, qDepth, allowNullFlip: false, diff, ct);
            return EvaluatePublicBoard(cells, hiddenBag, turnSide, oppSide, diff);
        }

        Span<int> myVals = stackalloc int[8];
        Span<int> oppVals = stackalloc int[8];
        ComputeDynamicPieceValues(cells, hiddenBag, turnSide, oppSide, myVals, oppVals);
        OrderMoves(moves, cells, myVals, oppVals, ttBest);

        int best = -Inf;
        ushort bestCode = 0;

        // Model the option to flip a neutral tile via a true reduced null-move reply (preserves threats, forks & Cannon traps!)
        if (hasFaceDown && allowNullFlip)
        {
            int nullDepth = Math.Max(0, depth - 2);
            int passVal = -Negamax(cells, hiddenBag, oppSide, turnSide, nullDepth, -beta, -alpha, useQuiescence, qDepth, allowNullFlip: false, diff, ct) - 8;
            if (_timedOut) return 0;
            if (passVal > best) best = passVal;
            if (passVal > alpha) alpha = passVal;
            if (alpha >= beta) return best;
        }

        for (int i = 0; i < moves.Count; i++)
        {
            var mv = moves[i];
            int fIdx = DarkChessEngine.CellIndex(mv.FromX, mv.FromY);
            int tIdx = DarkChessEngine.CellIndex(mv.ToX, mv.ToY);
            var savedFrom = cells[fIdx];
            var savedTo = cells[tIdx];

            cells[tIdx] = savedFrom;
            cells[fIdx] = new DarkChessPublicCell(DarkChessCellState.Empty, default);

            int val = -Negamax(cells, hiddenBag, oppSide, turnSide, depth - 1, -beta, -alpha,
                useQuiescence, qDepth, allowNullFlip: true, diff, ct);

            cells[fIdx] = savedFrom;
            cells[tIdx] = savedTo;

            if (_timedOut) return 0;
            if (val > best)
            {
                best = val;
                bestCode = EncodeMove(fIdx, tIdx);
            }
            if (val > alpha) alpha = val;
            if (alpha >= beta) break;
        }

        tt.Key = key;
        tt.Score = best;
        tt.Depth = (sbyte)depth;
        tt.BestMoveCode = bestCode;
        tt.Flag = best <= origAlpha ? (byte)3 : best >= beta ? (byte)2 : (byte)1;
        return best;
    }

    private int Quiescence(
        DarkChessPublicCell[] cells, int[] hiddenBag,
        DarkChessSide turnSide, DarkChessSide oppSide,
        int alpha, int beta, int qDepth, TetrisAiDifficulty diff)
    {
        int standPat = EvaluatePublicBoard(cells, hiddenBag, turnSide, oppSide, diff);
        if (standPat >= beta || qDepth <= 0) return standPat;
        if (standPat > alpha) alpha = standPat;

        var captures = GeneratePublicCaptures(cells, turnSide);
        if (captures.Count == 0) return standPat;

        Span<int> myVals = stackalloc int[8];
        Span<int> oppVals = stackalloc int[8];
        ComputeDynamicPieceValues(cells, hiddenBag, turnSide, oppSide, myVals, oppVals);
        OrderMoves(captures, cells, myVals, oppVals, 0);

        for (int i = 0; i < captures.Count; i++)
        {
            var mv = captures[i];
            int fIdx = DarkChessEngine.CellIndex(mv.FromX, mv.FromY);
            int tIdx = DarkChessEngine.CellIndex(mv.ToX, mv.ToY);
            var savedFrom = cells[fIdx];
            var savedTo = cells[tIdx];

            cells[tIdx] = savedFrom;
            cells[fIdx] = new DarkChessPublicCell(DarkChessCellState.Empty, default);

            int val = -Quiescence(cells, hiddenBag, oppSide, turnSide, -beta, -alpha, qDepth - 1, diff);

            cells[fIdx] = savedFrom;
            cells[tIdx] = savedTo;

            if (val >= beta) return beta;
            if (val > alpha) alpha = val;
        }
        return alpha;
    }

    /// <summary>
    /// Grandmaster Expectimax Chance-Node flip evaluator (ZERO cheating — uses only remaining bag distribution!):
    /// - Strictly avoids flipping next to own General/Advisor while unrevealed enemy threats remain
    /// - Strictly avoids flipping in an enemy Cannon's 1-screen sightline
    /// - Rewards "Guard-Flip (掩護翻棋)": flipping in OUR Cannon's 1-screen sightline or next to a friendly
    ///   mid-high piece whose predators are already dead/revealed
    /// - Evaluates enemy Cannon-reveal ambush danger!
    /// </summary>
    private static int EvaluateFlipExpectedDelta(
        DarkChessPublicCell[] cells, int[] hiddenBag, int totalHidden,
        int fx, int fy, DarkChessSide mySide, DarkChessSide oppSide, TetrisAiDifficulty diff,
        out bool isGuardFlip)
    {
        isGuardFlip = false;
        if (totalHidden <= 0) return 0;

        Span<DarkChessPiece> adjMy = stackalloc DarkChessPiece[4];
        Span<DarkChessPiece> adjOpp = stackalloc DarkChessPiece[4];
        int nAdjMy = 0, nAdjOpp = 0;

        for (int d = 0; d < 4; d++)
        {
            int nx = fx + OrthoDirs[d].Dx, ny = fy + OrthoDirs[d].Dy;
            if (nx < 0 || nx >= DarkChessEngine.Cols || ny < 0 || ny >= DarkChessEngine.Rows) continue;
            var nc = cells[DarkChessEngine.CellIndex(nx, ny)];
            if (nc.State != DarkChessCellState.Revealed) continue;
            if (nc.Piece.Side == mySide) adjMy[nAdjMy++] = nc.Piece;
            else if (nc.Piece.Side == oppSide) adjOpp[nAdjOpp++] = nc.Piece;
        }

        bool oppCannonAimsHere = IsAimedByCannon(cells, fx, fy, oppSide);
        bool myCannonAimsHere = IsAimedByCannon(cells, fx, fy, mySide);

        Span<int> myVals = stackalloc int[8];
        Span<int> oppVals = stackalloc int[8];
        ComputeDynamicPieceValues(cells, hiddenBag, mySide, oppSide, myVals, oppVals);

        int maxMyPieceShootableFromHere = FindMaxCannonTargetValueFrom(cells, fx, fy, mySide, myVals);
        int maxOppPieceShootableFromHere = FindMaxCannonTargetValueFrom(cells, fx, fy, oppSide, oppVals);

        double expectedDelta = 0.0;
        double enemyThreatHitsUs = 0.0;

        for (int ti = 0; ti < 14; ti++)
        {
            int cnt = hiddenBag[ti];
            if (cnt <= 0) continue;
            double prob = cnt / (double)totalHidden;
            var cand = DarkChessPiece.FromTypeIndex(ti);

            if (cand.Side == mySide)
            {
                int val = myVals[(int)cand.Rank];
                bool immediatelyDoomed = oppCannonAimsHere;
                if (!immediatelyDoomed)
                {
                    for (int i = 0; i < nAdjOpp; i++)
                        if (adjOpp[i].CanCapture(cand, false)) { immediatelyDoomed = true; break; }
                }

                if (immediatelyDoomed)
                {
                    expectedDelta -= prob * val * 0.98;
                }
                else
                {
                    double threatBonus = 0;
                    if (cand.Rank == DarkChessRank.Cannon)
                    {
                        threatBonus = maxOppPieceShootableFromHere * 0.34;
                    }
                    else
                    {
                        for (int i = 0; i < nAdjOpp; i++)
                            if (cand.CanCapture(adjOpp[i], false))
                                threatBonus = Math.Max(threatBonus, oppVals[(int)adjOpp[i].Rank] * 0.32);
                    }
                    expectedDelta += prob * (10.0 + threatBonus);
                }
            }
            else
            {
                int enemyVal = oppVals[(int)cand.Rank];
                int maxImmediateLoss = 0;
                if (cand.Rank == DarkChessRank.Cannon)
                {
                    maxImmediateLoss = maxMyPieceShootableFromHere;
                }
                else
                {
                    for (int i = 0; i < nAdjMy; i++)
                    {
                        if (cand.CanCapture(adjMy[i], false))
                            maxImmediateLoss = Math.Max(maxImmediateLoss, myVals[(int)adjMy[i].Rank]);
                    }
                }

                if (maxImmediateLoss > 0)
                {
                    double loss = prob * maxImmediateLoss * 1.12;
                    expectedDelta -= loss;
                    enemyThreatHitsUs += loss;
                }
                else
                {
                    bool weThreaten = myCannonAimsHere;
                    if (!weThreaten)
                    {
                        for (int i = 0; i < nAdjMy; i++)
                            if (adjMy[i].CanCapture(cand, false)) { weThreaten = true; break; }
                    }
                    if (weThreaten)
                        expectedDelta += prob * enemyVal * 0.38;
                }
            }
        }

        // Guard-Flip (掩護翻棋) bonus: flipping right inside OUR Cannon's 1-screen kill zone with zero enemy danger!
        if (myCannonAimsHere && !oppCannonAimsHere && enemyThreatHitsUs < 15.0)
        {
            expectedDelta += 28.0;
            isGuardFlip = true;
        }
        // Corner/Edge safety preference when flipping isolated tiles (harder to surround!)
        if (diff >= TetrisAiDifficulty.Hard && nAdjMy == 0 && nAdjOpp == 0)
        {
            bool isCorner = (fx == 0 || fx == 7) && (fy == 0 || fy == 3);
            bool isEdge = fx == 0 || fx == 7 || fy == 0 || fy == 3;
            if (isCorner) expectedDelta += 9.0;
            else if (isEdge) expectedDelta += 4.0;
        }

        return (int)Math.Round(expectedDelta);
    }

    private static int FindMaxCannonTargetValueFrom(DarkChessPublicCell[] cells, int fx, int fy, DarkChessSide targetSide, ReadOnlySpan<int> targetVals)
    {
        int maxVal = 0;
        for (int d = 0; d < 4; d++)
        {
            int dx = OrthoDirs[d].Dx, dy = OrthoDirs[d].Dy;
            int cx = fx + dx, cy = fy + dy;
            bool screen = false;
            while (cx >= 0 && cx < DarkChessEngine.Cols && cy >= 0 && cy < DarkChessEngine.Rows)
            {
                var c = cells[DarkChessEngine.CellIndex(cx, cy)];
                if (c.State != DarkChessCellState.Empty)
                {
                    if (!screen) screen = true;
                    else
                    {
                        if (c.State == DarkChessCellState.Revealed && c.Piece.Side == targetSide)
                            maxVal = Math.Max(maxVal, targetVals[(int)c.Piece.Rank]);
                        break;
                    }
                }
                cx += dx; cy += dy;
            }
        }
        return maxVal;
    }

    /// <summary>
    /// Checks if placing a piece at (px, py) acts as a 1-screen battery for a friendly Cannon aimed at a revealed enemy!
    /// </summary>
    private static bool DidFormCannonBattery(DarkChessPublicCell[] cells, int px, int py, DarkChessSide mySide, DarkChessSide oppSide)
    {
        // Check horizontal (left/right) and vertical (up/down) axes through (px, py)
        for (int axis = 0; axis < 2; axis++)
        {
            int dx = axis == 0 ? 1 : 0;
            int dy = axis == 1 ? 1 : 0;
            var neg = FirstNonEmptyInDir(cells, px, py, -dx, -dy);
            var pos = FirstNonEmptyInDir(cells, px, py, dx, dy);
            if (neg.State == DarkChessCellState.Revealed && pos.State == DarkChessCellState.Revealed)
            {
                if (neg.Piece.Side == mySide && neg.Piece.Rank == DarkChessRank.Cannon && pos.Piece.Side == oppSide) return true;
                if (pos.Piece.Side == mySide && pos.Piece.Rank == DarkChessRank.Cannon && neg.Piece.Side == oppSide) return true;
            }
        }
        return false;
    }

    private static DarkChessPublicCell FirstNonEmptyInDir(DarkChessPublicCell[] cells, int x, int y, int dx, int dy)
    {
        int cx = x + dx, cy = y + dy;
        while (cx >= 0 && cx < DarkChessEngine.Cols && cy >= 0 && cy < DarkChessEngine.Rows)
        {
            var c = cells[DarkChessEngine.CellIndex(cx, cy)];
            if (c.State != DarkChessCellState.Empty) return c;
            cx += dx; cy += dy;
        }
        return default;
    }

    private static int CountDistinctThreatenedEnemies(DarkChessPublicCell[] cells, DarkChessSide mySide, DarkChessSide oppSide)
    {
        uint mask = 0;
        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
        {
            if (cells[i].State != DarkChessCellState.Revealed || cells[i].Piece.Side != mySide) continue;
            int x = i % 8, y = i / 8;
            var p = cells[i].Piece;
            for (int d = 0; d < 4; d++)
            {
                int nx = x + OrthoDirs[d].Dx, ny = y + OrthoDirs[d].Dy;
                if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                int nIdx = ny * 8 + nx;
                if (cells[nIdx].State == DarkChessCellState.Revealed && p.CanCapture(cells[nIdx].Piece, false))
                    mask |= 1u << nIdx;
            }
            if (p.Rank == DarkChessRank.Cannon)
            {
                for (int d = 0; d < 4; d++)
                {
                    int dx = OrthoDirs[d].Dx, dy = OrthoDirs[d].Dy;
                    int cx = x + dx, cy = y + dy;
                    bool screen = false;
                    while (cx >= 0 && cx < 8 && cy >= 0 && cy < 4)
                    {
                        int cIdx = cy * 8 + cx;
                        if (cells[cIdx].State != DarkChessCellState.Empty)
                        {
                            if (!screen) screen = true;
                            else
                            {
                                if (cells[cIdx].State == DarkChessCellState.Revealed && cells[cIdx].Piece.Side == oppSide)
                                    mask |= 1u << cIdx;
                                break;
                            }
                        }
                        cx += dx; cy += dy;
                    }
                }
            }
        }
        return System.Numerics.BitOperations.PopCount(mask);
    }

    /// <summary>
    /// Zero-allocation dynamic material valuation reflecting live General/Pawn/Cannon interplay.
    /// </summary>
    private static void ComputeDynamicPieceValues(
        DarkChessPublicCell[] cells, int[] hiddenBag,
        DarkChessSide mySide, DarkChessSide oppSide,
        Span<int> myVals, Span<int> oppVals)
    {
        myVals[0] = oppVals[0] = 0;
        myVals[1] = oppVals[1] = 60;    // Pawn
        myVals[2] = oppVals[2] = 395;   // Cannon (dominant weapon in Taiwan Banqi)
        myVals[3] = oppVals[3] = 95;    // Horse
        myVals[4] = oppVals[4] = 175;   // Chariot
        myVals[5] = oppVals[5] = 285;   // Elephant
        myVals[6] = oppVals[6] = 570;   // Advisor
        myVals[7] = oppVals[7] = 1080;  // General

        int myBaseIdx = mySide == DarkChessSide.Black ? 7 : 0;
        int oppBaseIdx = oppSide == DarkChessSide.Black ? 7 : 0;

        int myPawns = hiddenBag[myBaseIdx + 0];
        int oppPawns = hiddenBag[oppBaseIdx + 0];
        bool myGeneralAlive = hiddenBag[myBaseIdx + 6] > 0;
        bool oppGeneralAlive = hiddenBag[oppBaseIdx + 6] > 0;
        int totalPiecesOnBoard = 0;

        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
        {
            if (cells[i].State != DarkChessCellState.Empty) totalPiecesOnBoard++;
            if (cells[i].State != DarkChessCellState.Revealed) continue;
            var p = cells[i].Piece;
            if (p.Side == mySide)
            {
                if (p.Rank == DarkChessRank.Pawn) myPawns++;
                else if (p.Rank == DarkChessRank.General) myGeneralAlive = true;
            }
            else if (p.Side == oppSide)
            {
                if (p.Rank == DarkChessRank.Pawn) oppPawns++;
                else if (p.Rank == DarkChessRank.General) oppGeneralAlive = true;
            }
        }

        if (oppGeneralAlive)
            myVals[1] = myPawns <= 1 ? 320 : myPawns == 2 ? 220 : 140;
        if (myGeneralAlive)
            oppVals[1] = oppPawns <= 1 ? 320 : oppPawns == 2 ? 220 : 140;

        if (oppPawns == 0) myVals[7] = 1680;
        if (myPawns == 0) oppVals[7] = 1680;

        if (totalPiecesOnBoard < 10)
        {
            int cannonScale = Math.Max(130, 120 + totalPiecesOnBoard * 27);
            myVals[2] = cannonScale;
            oppVals[2] = cannonScale;
        }
    }

    /// <summary>
    /// Grandmaster tactical &amp; positional evaluation:
    /// Material + Cannon Batteries + Twin-Cannon Synergy + King-Guard Escort + Forks (雙吃) +
    /// Escape-Square Pinning (悶殺) + Center Control + Endgame Opposition Parity (搶偶數格逼步)!
    /// </summary>
    private static int EvaluatePublicBoard(
        DarkChessPublicCell[] cells, int[] hiddenBag,
        DarkChessSide mySide, DarkChessSide oppSide, TetrisAiDifficulty diff)
    {
        Span<int> myVals = stackalloc int[8];
        Span<int> oppVals = stackalloc int[8];
        ComputeDynamicPieceValues(cells, hiddenBag, mySide, oppSide, myVals, oppVals);

        int score = 0;
        int myRevealed = 0, oppRevealed = 0;
        int myRevealedCannons = 0, oppRevealedCannons = 0;
        int faceDown = 0;
        int totalPieces = 0;

        Span<int> myIdx = stackalloc int[16];
        Span<int> oppIdx = stackalloc int[16];

        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
        {
            if (cells[i].State != DarkChessCellState.Empty) totalPieces++;
            if (cells[i].State == DarkChessCellState.FaceDown) { faceDown++; continue; }
            if (cells[i].State != DarkChessCellState.Revealed) continue;
            var p = cells[i].Piece;
            if (p.Side == mySide)
            {
                score += myVals[(int)p.Rank];
                if (p.Rank == DarkChessRank.Cannon) myRevealedCannons++;
                if (myRevealed < 16) myIdx[myRevealed++] = i;
            }
            else if (p.Side == oppSide)
            {
                score -= oppVals[(int)p.Rank];
                if (p.Rank == DarkChessRank.Cannon) oppRevealedCannons++;
                if (oppRevealed < 16) oppIdx[oppRevealed++] = i;
            }
        }

        if (diff < TetrisAiDifficulty.Medium) return score;

        // Twin-Cannon Synergy (雙炮連線控制全盤):
        if (totalPieces >= 8)
        {
            if (myRevealedCannons >= 2) score += 65;
            if (oppRevealedCannons >= 2) score -= 65;
        }

        int myBaseIdx = mySide == DarkChessSide.Black ? 7 : 0;
        int oppBaseIdx = oppSide == DarkChessSide.Black ? 7 : 0;
        bool oppHasPawns = hiddenBag[oppBaseIdx] > 0;
        bool myHasPawns = hiddenBag[myBaseIdx] > 0;
        for (int i = 0; i < oppRevealed; i++) if (cells[oppIdx[i]].Piece.Rank == DarkChessRank.Pawn) { oppHasPawns = true; break; }
        for (int i = 0; i < myRevealed; i++) if (cells[myIdx[i]].Piece.Rank == DarkChessRank.Pawn) { myHasPawns = true; break; }

        // Track distinct threatened enemy pieces for Fork (雙吃) detection!
        uint myThreatMask = 0;
        int topFork1 = 0, topFork2 = 0;

        for (int mi = 0; mi < myRevealed; mi++)
        {
            int idx = myIdx[mi];
            int mx = idx % 8, my = idx / 8;
            var mp = cells[idx].Piece;
            int mVal = myVals[(int)mp.Rank];

            // 1. Cannon threats (defensive & offensive battery!)
            if (IsAimedByCannon(cells, mx, my, oppSide))
                score -= mVal / 3;
            if (mp.Rank == DarkChessRank.Cannon)
            {
                int aimVal = FindMaxCannonTargetValueFrom(cells, mx, my, oppSide, oppVals);
                if (aimVal > 0) score += aimVal / 4;
            }

            // 2. King-Guard Escort (帶刀侍衛護帥): keep an anti-Pawn guard next to General while enemy Pawns live!
            if (mp.Rank == DarkChessRank.General && oppHasPawns)
            {
                bool hasEscort = false;
                for (int d = 0; d < 4; d++)
                {
                    int nx = mx + OrthoDirs[d].Dx, ny = my + OrthoDirs[d].Dy;
                    if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                    var nc = cells[ny * 8 + nx];
                    if (nc.State == DarkChessCellState.Revealed && nc.Piece.Side == mySide
                        && nc.Piece.Rank is DarkChessRank.Advisor or DarkChessRank.Elephant or DarkChessRank.Chariot or DarkChessRank.Horse)
                    { hasEscort = true; break; }
                }
                if (hasEscort) score += 45;
            }
            else if (mp.Rank is DarkChessRank.Advisor or DarkChessRank.Elephant or DarkChessRank.Chariot or DarkChessRank.Cannon)
            {
                // Center control (中腹要道控制) for mobile high pieces
                if (mx is >= 2 and <= 5 && my is 1 or 2) score += 14;
            }

            // 3. Mobility & Escape-Square Pinning (悶殺檢查)
            int safeMoves = 0;
            for (int d = 0; d < 4; d++)
            {
                int nx = mx + OrthoDirs[d].Dx, ny = my + OrthoDirs[d].Dy;
                if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                int nIdx = ny * 8 + nx;
                var nc = cells[nIdx];
                if (nc.State == DarkChessCellState.Empty)
                {
                    safeMoves++;
                }
                else if (nc.State == DarkChessCellState.Revealed && mp.CanCapture(nc.Piece, false))
                {
                    safeMoves++;
                    if ((myThreatMask & (1u << nIdx)) == 0)
                    {
                        myThreatMask |= 1u << nIdx;
                        int tv = oppVals[(int)nc.Piece.Rank];
                        if (tv > topFork1) { topFork2 = topFork1; topFork1 = tv; }
                        else if (tv > topFork2) { topFork2 = tv; }
                    }
                }
            }
            if (safeMoves == 0 && mVal >= 150) score -= mVal / 5;
            else score += safeMoves * 4;

            // 4. Smart Prey Pursuit + Endgame Opposition Parity (殘局搶偶數格逼步 Zugzwang!)
            int bestPursuit = 0;
            for (int oi = 0; oi < oppRevealed; oi++)
            {
                int oidx = oppIdx[oi];
                var op = cells[oidx].Piece;
                if (!mp.CanCapture(op, isCannonJump: false)) continue;
                int ox = oidx % 8, oy = oidx / 8;
                int dist = Math.Abs(mx - ox) + Math.Abs(my - oy);
                // Pawn hunting General gets extra priority!
                int rankBoost = (mp.Rank == DarkChessRank.Pawn && op.Rank == DarkChessRank.General) ? 28 : 0;
                int preyBonus = (11 - dist) * (faceDown == 0 && score > 100 ? 15 : 6)
                    + (oppVals[(int)op.Rank] / (14 + dist * 6)) + rankBoost;
                // Endgame Opposition Parity: forcing even distance (2, 4) puts defender in Zugzwang!
                if (faceDown == 0 && score > 120 && dist is 2 or 4)
                    preyBonus += 24;
                if (preyBonus > bestPursuit) bestPursuit = preyBonus;
            }
            score += bestPursuit;
        }

        // Grandmaster Tactic #5 — Fork Bonus (雙吃加分：同時威脅 2 顆敵子，對手只能救 1 顆!)
        if (diff >= TetrisAiDifficulty.Hard && topFork2 > 0)
            score += topFork2 / 3;

        // Symmetric evaluation on opponent's pieces (trapped enemy bonus, Cannon sightlines, corner herding!)
        for (int oi = 0; oi < oppRevealed; oi++)
        {
            int oidx = oppIdx[oi];
            int ox = oidx % 8, oy = oidx / 8;
            var op = cells[oidx].Piece;
            int oVal = oppVals[(int)op.Rank];

            if (op.Rank == DarkChessRank.Cannon)
            {
                int aimVal = FindMaxCannonTargetValueFrom(cells, ox, oy, mySide, myVals);
                if (aimVal > 0) score -= aimVal / 4;
            }
            if (op.Rank == DarkChessRank.General && myHasPawns)
            {
                for (int d = 0; d < 4; d++)
                {
                    int nx = ox + OrthoDirs[d].Dx, ny = oy + OrthoDirs[d].Dy;
                    if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                    var nc = cells[ny * 8 + nx];
                    if (nc.State == DarkChessCellState.Revealed && nc.Piece.Side == oppSide
                        && nc.Piece.Rank is DarkChessRank.Advisor or DarkChessRank.Elephant or DarkChessRank.Chariot or DarkChessRank.Horse)
                    { score -= 45; break; }
                }
            }

            // Trapped enemy piece bonus (把敵方大子封死在死角 -> 悶殺加分!)
            int oppSafeMoves = 0;
            for (int d = 0; d < 4; d++)
            {
                int nx = ox + OrthoDirs[d].Dx, ny = oy + OrthoDirs[d].Dy;
                if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                var nc = cells[ny * 8 + nx];
                if (nc.State == DarkChessCellState.Empty || (nc.State == DarkChessCellState.Revealed && op.CanCapture(nc.Piece, false)))
                    oppSafeMoves++;
            }
            if (oppSafeMoves == 0 && oVal >= 150) score += oVal / 4;

            if (faceDown == 0 && score > 130)
            {
                int centerDist = Math.Abs(ox * 2 - 7) + Math.Abs(oy * 2 - 3);
                score += centerDist * 8;
            }
        }

        return score;
    }

    private static bool IsAimedByCannon(DarkChessPublicCell[] cells, int tx, int ty, DarkChessSide cannonSide)
    {
        for (int d = 0; d < 4; d++)
        {
            int dx = OrthoDirs[d].Dx, dy = OrthoDirs[d].Dy;
            int cx = tx + dx, cy = ty + dy;
            bool screen = false;
            while (cx >= 0 && cx < DarkChessEngine.Cols && cy >= 0 && cy < DarkChessEngine.Rows)
            {
                var c = cells[DarkChessEngine.CellIndex(cx, cy)];
                if (c.State != DarkChessCellState.Empty)
                {
                    if (!screen) screen = true;
                    else
                    {
                        if (c.State == DarkChessCellState.Revealed && c.Piece.Side == cannonSide && c.Piece.Rank == DarkChessRank.Cannon)
                            return true;
                        break;
                    }
                }
                cx += dx; cy += dy;
            }
        }
        return false;
    }

    private static bool HasAnyFaceDown(DarkChessPublicCell[] cells)
    {
        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
            if (cells[i].State == DarkChessCellState.FaceDown) return true;
        return false;
    }

    private static List<DarkChessMove> GeneratePublicMoves(DarkChessPublicCell[] cells, DarkChessSide side)
    {
        var list = new List<DarkChessMove>(36);
        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
        {
            if (cells[i].State != DarkChessCellState.Revealed || cells[i].Piece.Side != side) continue;
            int x = i % 8, y = i / 8;
            var p = cells[i].Piece;
            for (int d = 0; d < 4; d++)
            {
                int nx = x + OrthoDirs[d].Dx, ny = y + OrthoDirs[d].Dy;
                if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                var nc = cells[ny * 8 + nx];
                if (nc.State == DarkChessCellState.Empty)
                    list.Add(new DarkChessMove(DarkChessAction.Move, x, y, nx, ny));
                else if (nc.State == DarkChessCellState.Revealed && p.CanCapture(nc.Piece, false))
                    list.Add(new DarkChessMove(DarkChessAction.Capture, x, y, nx, ny));
            }
            if (p.Rank == DarkChessRank.Cannon)
                AppendCannonCaptures(cells, x, y, p, list);
        }
        return list;
    }

    private static List<DarkChessMove> GeneratePublicCaptures(DarkChessPublicCell[] cells, DarkChessSide side)
    {
        var list = new List<DarkChessMove>(16);
        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
        {
            if (cells[i].State != DarkChessCellState.Revealed || cells[i].Piece.Side != side) continue;
            int x = i % 8, y = i / 8;
            var p = cells[i].Piece;
            for (int d = 0; d < 4; d++)
            {
                int nx = x + OrthoDirs[d].Dx, ny = y + OrthoDirs[d].Dy;
                if (nx < 0 || nx >= 8 || ny < 0 || ny >= 4) continue;
                var nc = cells[ny * 8 + nx];
                if (nc.State == DarkChessCellState.Revealed && p.CanCapture(nc.Piece, false))
                    list.Add(new DarkChessMove(DarkChessAction.Capture, x, y, nx, ny));
            }
            if (p.Rank == DarkChessRank.Cannon)
                AppendCannonCaptures(cells, x, y, p, list);
        }
        return list;
    }

    private static void AppendCannonCaptures(DarkChessPublicCell[] cells, int x, int y, DarkChessPiece cannon, List<DarkChessMove> list)
    {
        for (int d = 0; d < 4; d++)
        {
            int dx = OrthoDirs[d].Dx, dy = OrthoDirs[d].Dy;
            int cx = x + dx, cy = y + dy;
            bool screen = false;
            while (cx >= 0 && cx < 8 && cy >= 0 && cy < 4)
            {
                var c = cells[cy * 8 + cx];
                if (c.State != DarkChessCellState.Empty)
                {
                    if (!screen) screen = true;
                    else
                    {
                        if (c.State == DarkChessCellState.Revealed && cannon.CanCapture(c.Piece, true))
                            list.Add(new DarkChessMove(DarkChessAction.Capture, x, y, cx, cy));
                        break;
                    }
                }
                cx += dx; cy += dy;
            }
        }
    }

    private static ushort EncodeMove(int fromIdx, int toIdx) => (ushort)((fromIdx << 6) | toIdx);

    private static void OrderMoves(List<DarkChessMove> moves, DarkChessPublicCell[] cells, ReadOnlySpan<int> myVals, ReadOnlySpan<int> oppVals, ushort pvCode)
    {
        int n = moves.Count;
        if (n <= 1) return;
        Span<int> scores = n <= 64 ? stackalloc int[n] : new int[n];
        for (int i = 0; i < n; i++)
        {
            var m = moves[i];
            int fIdx = m.FromY * 8 + m.FromX;
            int tIdx = m.ToY * 8 + m.ToX;
            int sc = EncodeMove(fIdx, tIdx) == pvCode ? 100_000 : 0;
            if (m.Action == DarkChessAction.Capture)
                sc += 10_000 + oppVals[(int)cells[tIdx].Piece.Rank] * 4 - myVals[(int)cells[fIdx].Piece.Rank];
            scores[i] = sc;
        }
        for (int i = 1; i < n; i++)
        {
            var km = moves[i];
            int ks = scores[i];
            int j = i - 1;
            while (j >= 0 && scores[j] < ks)
            {
                moves[j + 1] = moves[j];
                scores[j + 1] = scores[j];
                j--;
            }
            moves[j + 1] = km;
            scores[j + 1] = ks;
        }
    }

    private static ulong ComputeZobrist(DarkChessPublicCell[] cells, DarkChessSide turnSide)
    {
        ulong h = turnSide == DarkChessSide.Black ? ZobristSide : 0ul;
        for (int i = 0; i < DarkChessEngine.TotalCells; i++)
        {
            int v = cells[i].State == DarkChessCellState.Empty ? 0
                : cells[i].State == DarkChessCellState.FaceDown ? 1
                : cells[i].Piece.TypeIndex + 2;
            h ^= ZobristCell[i, v];
        }
        return h;
    }

    private static ulong ComputePosHash(DarkChessPublicCell[] cells, int seat)
    {
        unchecked
        {
            ulong h = (ulong)seat * 0x9E3779B97F4A7C15ul;
            for (int i = 0; i < DarkChessEngine.TotalCells; i++)
            {
                ulong v = (ulong)cells[i].State << 5;
                if (cells[i].State == DarkChessCellState.Revealed) v |= (ulong)(uint)(cells[i].Piece.TypeIndex + 1);
                h = (h * 0x100000001B3ul) ^ (v + (ulong)i * 131ul);
            }
            return h;
        }
    }

    private static string BuildActionReason(
        DarkChessMove mv, DarkChessPiece mover, DarkChessPiece target,
        int baseEval, int newScore, bool formedCannonLock, int forkCount, bool endgame)
    {
        if (mv.Action == DarkChessAction.Capture)
        {
            if (mover.Rank == DarkChessRank.Pawn && target.Rank == DarkChessRank.General) return "⚔ 兵殺帥!";
            if (mover.Rank == DarkChessRank.Cannon) return $"⚡ 飛炮吃{target.GetHanzi()}";
            return $"💥 吃{target.GetHanzi()}";
        }
        if (formedCannonLock) return "🧱 主動架炮";
        if (forkCount >= 2) return "🎯 捉雙壓制";
        if (endgame && newScore > baseEval + 15) return "🔒 逼角圍殺";
        return newScore > baseEval + 40 ? "🛡 護駕避險" : "♟ 戰術進逼";
    }
}
