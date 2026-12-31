namespace AiLocalShare.Core.Games;

/// <summary>
/// 4-tier realistic AI opponent for Neon Pinball Breakout (Easy / Medium / Hard / Master).
/// Obeys identical paddle physics &amp; speed constraints (no teleporting):
/// - Easy: chases raw ball X without bounce prediction, 64% speed, no Smash, slight jitter
/// - Medium: 1-wall bounce prediction, 82% speed, grabs nearby power-ups, occasional Smash
/// - Hard: multi-wall trajectory solver, multi-ball urgency triage, angled cuts &amp; proactive Smash
/// - Master: precise wall/bumper intercept, cuts away from rival's paddle into open lanes,
///           prioritizes lethal threats &amp; high-value power-ups, times Perfect Smash windows!
/// </summary>
public sealed class PinballBreakoutAiPlayer
{
    private readonly Random _rng;
    private double _reactionTimer;
    private double _cachedTargetX = PinballBreakoutEngine.ArenaWidth * 0.5;
    private double _aimJitter;
    private double _smashDelayTimer;

    public TetrisAiDifficulty Difficulty { get; set; }

    public PinballBreakoutAiPlayer(TetrisAiDifficulty difficulty = TetrisAiDifficulty.Medium, int seed = 0)
    {
        Difficulty = difficulty;
        _rng = new Random(seed != 0 ? seed : Environment.TickCount ^ 0x29B51);
    }

    public void Reset()
    {
        _reactionTimer = 0;
        _cachedTargetX = PinballBreakoutEngine.ArenaWidth * 0.5;
        _aimJitter = 0;
        _smashDelayTimer = 0;
    }

    public void Update(PinballBreakoutEngine engine, int aiPlayerIndex, double dtSec)
    {
        if (engine.IsGameOver || aiPlayerIndex is < 0 or > 1) return;

        var snap = engine.CreateSnapshot();
        var me = aiPlayerIndex == 0 ? snap.BottomPaddle : snap.TopPaddle;
        var rival = aiPlayerIndex == 0 ? snap.TopPaddle : snap.BottomPaddle;

        double speedScale = Difficulty switch
        {
            TetrisAiDifficulty.Easy => 0.64,
            TetrisAiDifficulty.Medium => 0.82,
            TetrisAiDifficulty.Hard => 0.96,
            _ => 1.08
        };

        double reactionPeriod = Difficulty switch
        {
            TetrisAiDifficulty.Easy => 0.14,
            TetrisAiDifficulty.Medium => 0.08,
            TetrisAiDifficulty.Hard => 0.035,
            _ => 0.016
        };

        if (_smashDelayTimer > 0) _smashDelayTimer = Math.Max(0, _smashDelayTimer - dtSec);

        // Release magnet/serve held ball cleanly on Hard/Master with aimed cut!
        for (int i = 0; i < snap.Balls.Length; i++)
        {
            var b = snap.Balls[i];
            if (b.StuckToPlayer == aiPlayerIndex && b.StuckTimer < 0.72)
            {
                // Move slightly to aim away from rival before firing
                double openX = rival.X < PinballBreakoutEngine.ArenaWidth * 0.5
                    ? PinballBreakoutEngine.ArenaWidth * 0.68
                    : PinballBreakoutEngine.ArenaWidth * 0.32;
                engine.SetPaddleTargetX(aiPlayerIndex, openX, speedScale);
                if (Difficulty >= TetrisAiDifficulty.Medium && b.StuckTimer < 0.45)
                    engine.TriggerSmash(aiPlayerIndex);
                return;
            }
        }

        _reactionTimer -= dtSec;
        if (_reactionTimer <= 0)
        {
            _reactionTimer = reactionPeriod;
            ComputeDecision(snap, aiPlayerIndex, in me, in rival, out double desiredX, out bool wantSmash);
            _cachedTargetX = desiredX;
            if (wantSmash && _smashDelayTimer <= 0)
            {
                if (engine.TriggerSmash(aiPlayerIndex))
                    _smashDelayTimer = Difficulty == TetrisAiDifficulty.Master ? 0.65 : 1.1;
            }
        }

        engine.SetPaddleTargetX(aiPlayerIndex, _cachedTargetX, speedScale);
    }

    private void ComputeDecision(
        PinballSnapshot snap,
        int aiPlayer,
        in PinballPaddleState me,
        in PinballPaddleState rival,
        out double targetX,
        out bool wantSmash)
    {
        wantSmash = false;
        double myY = me.Y;
        bool isTop = aiPlayer == 1;

        // 1. Triage all balls by urgency (shortest time to reach our paddle plane)
        int bestBallIdx = -1;
        double bestTime = double.MaxValue;
        double bestInterceptX = PinballBreakoutEngine.ArenaWidth * 0.5;
        bool incomingThreat = false;

        int maxBounces = Difficulty switch
        {
            TetrisAiDifficulty.Easy => 0,
            TetrisAiDifficulty.Medium => 1,
            TetrisAiDifficulty.Hard => 3,
            _ => 5
        };

        for (int i = 0; i < snap.Balls.Length; i++)
        {
            var b = snap.Balls[i];
            if (b.StuckToPlayer >= 0) continue;

            bool headingToMe = isTop ? b.Vy < -10.0 : b.Vy > 10.0;
            if (!headingToMe) continue;

            double distY = Math.Abs(myY - b.Y);
            double tti = distY / Math.Max(40.0, Math.Abs(b.Vy));

            // Prioritize lethal / flaming / giant balls slightly higher
            double urgencyScore = tti * (b.FlameTimer > 0 ? 0.82 : 1.0) * (b.TitanTimer > 0 ? 0.90 : 1.0);
            if (urgencyScore < bestTime)
            {
                bestTime = urgencyScore;
                bestBallIdx = i;
                incomingThreat = true;
                bestInterceptX = PredictInterceptX(in b, myY, maxBounces);
            }
        }

        // 2. If safe (no imminent incoming ball), grab high-value falling power-ups or patrol center!
        if (!incomingThreat || bestTime > 0.72)
        {
            double bestPuX = -1;
            double bestPuDist = double.MaxValue;
            if (Difficulty >= TetrisAiDifficulty.Medium)
            {
                for (int i = 0; i < snap.PowerUps.Length; i++)
                {
                    var pu = snap.PowerUps[i];
                    bool comingToMe = isTop ? pu.Vy < 0 : pu.Vy > 0;
                    if (!comingToMe) continue;
                    double dy = Math.Abs(myY - pu.Y);
                    if (dy < 360.0 && dy < bestPuDist)
                    {
                        bestPuDist = dy;
                        bestPuX = pu.X;
                    }
                }
            }

            if (bestPuX >= 0 && (!incomingThreat || bestTime > 0.95))
            {
                targetX = bestPuX;
                return;
            }
        }

        if (!incomingThreat || bestBallIdx < 0)
        {
            // Patrol midfield smoothly tracking primary ball loosely
            double leadX = snap.Balls.Length > 0 ? snap.Balls[0].X : PinballBreakoutEngine.ArenaWidth * 0.5;
            targetX = PinballBreakoutEngine.ArenaWidth * 0.5 * 0.55 + leadX * 0.45;
            return;
        }

        var threat = snap.Balls[bestBallIdx];

        // 3. Apply tactical offset (cut angle aiming) or human-like jitter by difficulty!
        double offset = 0;
        if (Difficulty == TetrisAiDifficulty.Easy)
        {
            if (_rng.NextDouble() < 0.35)
                _aimJitter = (_rng.NextDouble() - 0.5) * me.HalfWidth * 1.35;
            offset = _aimJitter;
        }
        else if (Difficulty == TetrisAiDifficulty.Medium)
        {
            if (_rng.NextDouble() < 0.25)
                _aimJitter = (_rng.NextDouble() - 0.5) * me.HalfWidth * 0.55;
            offset = _aimJitter;
        }
        else
        {
            // Hard & Master: intentionally hit with the paddle flank that launches the ball
            // AWAY from rival's paddle position (sharp open-lane cut shot!)
            double aimTargetX = rival.X < PinballBreakoutEngine.ArenaWidth * 0.5
                ? PinballBreakoutEngine.ArenaWidth * 0.84
                : PinballBreakoutEngine.ArenaWidth * 0.16;

            // Desired outgoing horizontal direction
            double desiredDx = aimTargetX - bestInterceptX;
            double cutFrac = Math.Clamp(desiredDx / 320.0, -0.68, 0.68);
            // To launch right (+X), ball must strike right half of paddle -> move paddle slightly LEFT of intercept!
            double cutScale = Difficulty == TetrisAiDifficulty.Master ? 0.72 : 0.45;
            offset = -cutFrac * me.HalfWidth * cutScale;
        }

        targetX = bestInterceptX + offset;

        // 4. Perfect Smash decision when ball enters exact arrival window!
        if (Difficulty >= TetrisAiDifficulty.Medium && me.SmashEnergy >= 38.0)
        {
            double distY = Math.Abs(myY - threat.Y);
            double arrivalSec = distY / Math.Max(80.0, Math.Abs(threat.Vy));
            double distX = Math.Abs(me.X - bestInterceptX);
            bool aligned = distX <= me.HalfWidth + threat.Radius * 0.8;

            double smashWindow = Difficulty switch
            {
                TetrisAiDifficulty.Master => 0.135,
                TetrisAiDifficulty.Hard => 0.125,
                _ => 0.11
            };
            double smashProb = Difficulty switch
            {
                TetrisAiDifficulty.Master => 0.92,
                TetrisAiDifficulty.Hard => 0.65,
                _ => 0.28
            };

            if (aligned && arrivalSec <= smashWindow && arrivalSec >= 0.015 && _rng.NextDouble() < smashProb)
                wantSmash = true;
        }
    }

    private static double PredictInterceptX(in PinballBallState b, double targetY, int maxBounces)
    {
        if (maxBounces <= 0 || Math.Abs(b.Vy) < 1e-3)
            return b.X;

        double x = b.X;
        double y = b.Y;
        double vx = b.Vx;
        double vy = b.Vy;
        double r = b.Radius;
        double minX = r;
        double maxX = PinballBreakoutEngine.ArenaWidth - r;

        double tTotal = (targetY - y) / vy;
        if (tTotal <= 0) return x;

        double remaining = tTotal;
        for (int bounce = 0; bounce <= maxBounces && remaining > 1e-4; bounce++)
        {
            if (Math.Abs(vx) < 1e-3) break;
            double wallX = vx > 0 ? maxX : minX;
            double tWall = (wallX - x) / vx;
            if (tWall < 0 || tWall >= remaining)
            {
                x += vx * remaining;
                break;
            }
            x = wallX;
            remaining -= tWall;
            vx = -vx;
        }

        return Math.Clamp(x, minX, maxX);
    }
}
