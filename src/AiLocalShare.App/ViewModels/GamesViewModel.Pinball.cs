using System.Text.Json;
using System.Windows.Input;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Network;

namespace AiLocalShare.App.ViewModels;

public sealed record PinballMapOption(PinballMapLayout Map, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record PinballOrientationOption(PinballOrientation Orientation, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record PinballHpOption(int Hp, string Label);

public sealed record PinballInputDto(double TargetX, bool HasTargetX, double MoveDir, bool Smash);

public sealed record PinballFxDto(int Kind, double X, double Y, int PlayerIndex, int Value);

public sealed partial class GamesViewModel
{
    private PinballBreakoutEngine? _pinballEngine;
    private PinballBreakoutAiPlayer? _pinballAi;
    private PinballBreakoutAiPlayer? _pinballAutoPlay;
    private PinballSnapshot? _cachedPinballSnap;
    private PinballSnapshot? _pinballPrevNetSnap;
    private double _pinballNetIntervalSec = 0.032;
    private double _pinballNetRecvTimeSec;
    private uint _lastPinballSyncSeq;
    private int _lastSentPinballBrickHash;
    private int _pinballKeyframeCounter;
    private PinballMapLayout _activePinballMap = PinballMapLayout.NeonMatrix;
    private PinballOrientation _activePinballOrient = PinballOrientation.Vertical;
    private int _activePinballHp = 5;
    private bool _activePinballExtPu = true;
    private int _pinballLocalPlayerIndex; // 0 = Host / Solo (Bottom), 1 = LAN Client (Top mirrored to Bottom/Left)
    private double _pinballSyncAccumMs;
    private double _pinballInputSendAccumMs;
    private double _pinballLocalPredictedX = PinballBreakoutEngine.ArenaWidth * 0.5;
    private bool _pinballHasLocalPredictedX;
    private double _pinballLocalMoveDir;
    private bool _pinballKeyNegHeld;
    private bool _pinballKeyPosHeld;
    private double _pinballLastSentTargetX = -1;
    private double _pinballClientExtrapSec;

    public PinballMapOption[] PinballMapOptions { get; } =
    [
        new(PinballMapLayout.NeonMatrix, "Games.PinballMapMatrix"),
        new(PinballMapLayout.PinballArena, "Games.PinballMapArena"),
        new(PinballMapLayout.TwinFortress, "Games.PinballMapFortress")
    ];

    public PinballOrientationOption[] PinballOrientationOptions { get; } =
    [
        new(PinballOrientation.Vertical, "Games.PinballOrientVertical"),
        new(PinballOrientation.Horizontal, "Games.PinballOrientHorizontal")
    ];

    public PinballHpOption[] PinballHpOptions { get; } =
    [
        new(5, "5 HP"),
        new(7, "7 HP")
    ];

    private PinballMapLayout _selectedPinballMap = PinballMapLayout.NeonMatrix;
    public PinballMapLayout SelectedPinballMap
    {
        get => _selectedPinballMap;
        set { if (SetProperty(ref _selectedPinballMap, value)) RefreshStats(); }
    }

    private PinballOrientation _selectedPinballOrientation = PinballOrientation.Vertical;
    public PinballOrientation SelectedPinballOrientation
    {
        get => _selectedPinballOrientation;
        set => SetProperty(ref _selectedPinballOrientation, value);
    }

    private int _selectedPinballHp = 5;
    public int SelectedPinballHp
    {
        get => _selectedPinballHp;
        set => SetProperty(ref _selectedPinballHp, value >= 7 ? 7 : 5);
    }

    private bool _pinballExtendedPowerUps = true;
    public bool PinballExtendedPowerUps
    {
        get => _pinballExtendedPowerUps;
        set => SetProperty(ref _pinballExtendedPowerUps, value);
    }

    public bool IsPinballSelected => SelectedGameKind == GameKind.PinballBreakout;
    public bool ShowPinballStage => IsInMatch && _activeGameKind == GameKind.PinballBreakout;
    public int PinballLocalPlayerIndex => _pinballLocalPlayerIndex;

    public event Action<PinballEvent>? PinballEventVisual;
    public event Action<int>? PinballPreviewVfxVisual;

    /// <summary>Polls OS hardware cursor &amp; live keyboard state right before physics on every VSync frame.</summary>
    public Func<(bool HasMouseTarget, double CanonicalTargetX, bool HasKeyDir, double ScreenKeyDir)>? PinballHardwareInputPoller { get; set; }

    public PinballSnapshot? GetPinballSnapshot()
    {
        PinballSnapshot? snap;
        PinballSnapshot? prev;
        double recvSec;
        double interval;
        lock (_stateLock)
        {
            snap = _cachedPinballSnap;
            prev = _pinballPrevNetSnap;
            recvSec = _pinballNetRecvTimeSec;
            interval = _pinballNetIntervalSec;
        }
        if (snap is null || !_isPvp || _pinballLocalPlayerIndex == 0)
            return snap;

        // LAN Client: thread-safe dual-snapshot interpolation (30Hz compact delta -> 60/120/144Hz render!)
        // + zero-latency local paddle prediction + capped velocity dead-reckoning
        var topPad = snap.TopPaddle;
        if (_pinballHasLocalPredictedX)
            topPad = topPad with { X = _pinballLocalPredictedX };

        if (snap.HitStopTimer > 0 || snap.IsGameOver)
            return snap with { TopPaddle = topPad };

        double elapsed = Math.Max(0.0, _stopwatch.Elapsed.TotalSeconds - recvSec);
        double iv = Math.Clamp(interval, 0.018, 0.080);
        double t = elapsed / iv;

        // Smooth Host (Bottom) paddle between previous and current packet
        var botPad = snap.BottomPaddle;
        if (prev is not null && t < 1.0)
            botPad = botPad with { X = prev.BottomPaddle.X + (botPad.X - prev.BottomPaddle.X) * Math.Clamp(t, 0.0, 1.0) };

        var balls = new PinballBallState[snap.Balls.Length];
        for (int i = 0; i < snap.Balls.Length; i++)
        {
            var b = snap.Balls[i];
            if (b.StuckToPlayer >= 0) { balls[i] = b; continue; }

            if (prev is not null && t < 1.0)
            {
                bool matched = false;
                for (int j = 0; j < prev.Balls.Length; j++)
                {
                    if (prev.Balls[j].Id == b.Id)
                    {
                        double dx = b.X - prev.Balls[j].X;
                        double dy = b.Y - prev.Balls[j].Y;
                        if (dx * dx + dy * dy < 160 * 160)
                        {
                            double u = Math.Clamp(t, 0.0, 1.0);
                            balls[i] = b with { X = prev.Balls[j].X + dx * u, Y = prev.Balls[j].Y + dy * u };
                            matched = true;
                        }
                        break;
                    }
                }
                if (matched) continue;
            }

            double extrap = Math.Clamp(elapsed - (prev is not null ? iv : 0.0), 0.0, 0.040);
            if (extrap > 0.001)
            {
                double nx = Math.Clamp(b.X + b.Vx * extrap, b.Radius, PinballBreakoutEngine.ArenaWidth - b.Radius);
                double ny = Math.Clamp(b.Y + b.Vy * extrap, b.Radius, PinballBreakoutEngine.ArenaHeight - b.Radius);
                balls[i] = b with { X = nx, Y = ny };
            }
            else
            {
                balls[i] = b;
            }
        }
        return snap with { BottomPaddle = botPad, TopPaddle = topPad, Balls = balls };
    }

    private void BeginPinballMatch(int seed, GameInviteExtraDto extra)
    {
        DetachPinballEvents();
        _pinballEngine = null;
        _pinballAi = null;
        _pinballAutoPlay = null;
        _cachedPinballSnap = null;
        _pinballPrevNetSnap = null;
        _pinballNetIntervalSec = 0.033;
        _pinballNetRecvTimeSec = 0;
        _lastPinballSyncSeq = 0;
        _lastSentPinballBrickHash = int.MinValue;
        _pinballKeyframeCounter = 0;
        _pinballSyncAccumMs = 0;
        _pinballInputSendAccumMs = 0;
        _pinballLocalPredictedX = PinballBreakoutEngine.ArenaWidth * 0.5;
        _pinballHasLocalPredictedX = false;
        _pinballLocalMoveDir = 0;
        _pinballKeyNegHeld = false;
        _pinballKeyPosHeld = false;
        _pinballLastSentTargetX = -1;
        _pinballClientExtrapSec = 0;

        // Host (or Solo) is P0; LAN Recipient/Client is P1
        _pinballLocalPlayerIndex = _isPvp ? (extra.HostIsBlack ? 0 : 1) : 0;

        var map = _isPvp ? (PinballMapLayout)Math.Clamp(extra.PieceShapeMode, 0, 2) : SelectedPinballMap;
        var orient = _isPvp ? (PinballOrientation)Math.Clamp(extra.SnakeMode, 0, 1) : SelectedPinballOrientation;
        int hp = _isPvp && extra.ColorCount >= 5 ? extra.ColorCount : SelectedPinballHp;
        bool extPu = _isPvp ? extra.EnableMagicGem : PinballExtendedPowerUps;

        _activePinballMap = map;
        _activePinballOrient = orient;
        _activePinballHp = hp;
        _activePinballExtPu = extPu;
        SelectedPinballMap = map;
        SelectedPinballOrientation = orient;
        SelectedPinballHp = hp;
        PinballExtendedPowerUps = extPu;

        // Both Host & Client know the exact selected orientation/map so Client renders immediately!
        var cfg = new PinballBreakoutConfig(map, orient, hp, extPu, seed);

        if (!_isPvp || _pinballLocalPlayerIndex == 0)
        {
            _pinballEngine = new PinballBreakoutEngine(cfg)
            {
                HitStopPlayerMask = EnableHitStop ? 1 : 0 // Only local player (P0) Smash triggers brief crisp hit-stop; AI Smash never freezes your screen!
            };
            _pinballEngine.EventOccurred += OnPinballEngineEvent;
            _pinballEngine.GameEnded += OnPinballEngineEnded;
            if (!_isPvp)
            {
                _isAiEnabledInMatch = true;
                _pinballAi = new PinballBreakoutAiPlayer(_activeAiDiff, seed ^ 0x41B9);
            }
            _pinballAutoPlay = new PinballBreakoutAiPlayer(LocalAiPlayDifficulty, seed ^ 0x91C3);
            _cachedPinballSnap = _pinballEngine.CreateSnapshot();
        }
        else
        {
            // LAN Client starts with an identical initial snapshot until Host's 30Hz sync stream arrives
            var previewEng = new PinballBreakoutEngine(cfg);
            _cachedPinballSnap = previewEng.CreateSnapshot();
        }
        OnPropertyChanged(nameof(PinballLocalPlayerIndex));
    }

    private void DetachPinballEvents()
    {
        if (_pinballEngine is not null)
        {
            _pinballEngine.EventOccurred -= OnPinballEngineEvent;
            _pinballEngine.GameEnded -= OnPinballEngineEnded;
        }
    }

    private void TickPinballGame(double deltaMs)
    {
        double dtSec = deltaMs / 1000.0;

        // 0. Poll OS hardware cursor + live keyboard directly on this VSync frame (zero WM_MOUSEMOVE starvation!)
        if (!EnableLocalAiPlay && PinballHardwareInputPoller is not null)
        {
            var poll = PinballHardwareInputPoller();
            if (poll.HasKeyDir)
            {
                double canonicalDir = _pinballLocalPlayerIndex == 0 ? poll.ScreenKeyDir : -poll.ScreenKeyDir;
                _pinballLocalMoveDir = canonicalDir;
                if (_isPvp && _pinballLocalPlayerIndex == 1) _pinballHasLocalPredictedX = false;
                else _pinballEngine?.SetPaddleMoveDir(0, canonicalDir, speedScale: 1.48);
            }
            else if (poll.HasMouseTarget)
            {
                HandlePinballPointerTargetX(poll.CanonicalTargetX);
            }
            else if (!_pinballKeyNegHeld && !_pinballKeyPosHeld && Math.Abs(_pinballLocalMoveDir) > 0.01)
            {
                _pinballLocalMoveDir = 0;
                _pinballEngine?.SetPaddleMoveDir(0, 0);
            }
        }

        // LAN Client side: local paddle prediction + input streaming + extrapolation clock
        if (_isPvp && _pinballLocalPlayerIndex == 1)
        {
            _pinballClientExtrapSec += dtSec;
            if (Math.Abs(_pinballLocalMoveDir) > 0.01)
            {
                _pinballHasLocalPredictedX = true;
                double hw = _cachedPinballSnap?.TopPaddle.HalfWidth ?? PinballBreakoutEngine.BasePaddleHalfW;
                _pinballLocalPredictedX = Math.Clamp(
                    _pinballLocalPredictedX + _pinballLocalMoveDir * (PinballBreakoutEngine.MaxPaddleSpeed * 1.48) * dtSec,
                    hw + 6.0, PinballBreakoutEngine.ArenaWidth - hw - 6.0);
            }
            _pinballInputSendAccumMs += deltaMs;
            if (_pinballInputSendAccumMs >= 33.0)
            {
                _pinballInputSendAccumMs = 0;
                if (Math.Abs(_pinballLocalPredictedX - _pinballLastSentTargetX) > 0.8 || Math.Abs(_pinballLocalMoveDir) > 0.01)
                    SendPinballClientInput(smash: false);
            }
            if (_cachedPinballSnap is { } cs)
            {
                CurrentScore = cs.TopPaddle.Score;
                CurrentLines = cs.TopPaddle.MaxCombo;
                CurrentLevel = cs.Balls.Length;
            }
            return;
        }

        if (_pinballEngine is null) return;
        _pinballEngine.HitStopPlayerMask = EnableHitStop ? 1 : 0;

        if (EnableLocalAiPlay && _pinballAutoPlay is not null)
        {
            _pinballAutoPlay.Difficulty = LocalAiPlayDifficulty;
            _pinballAutoPlay.Update(_pinballEngine, 0, dtSec);
        }

        if (!_isPvp && _pinballAi is not null)
        {
            _pinballAi.Difficulty = _activeAiDiff;
            _pinballAi.Update(_pinballEngine, 1, dtSec);
        }

        _pinballEngine.Tick(dtSec);
        var renderSnap = _pinballEngine.CreateInterpolatedSnapshot();
        _cachedPinballSnap = renderSnap;

        CurrentScore = renderSnap.BottomPaddle.Score;
        CurrentLines = renderSnap.BottomPaddle.MaxCombo;
        CurrentLevel = renderSnap.Balls.Length;

        if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
        {
            _pinballSyncAccumMs += deltaMs;
            double interval = IsBrudpWarning ? 55.0 : 32.0;
            if (_pinballSyncAccumMs >= interval || renderSnap.IsGameOver)
            {
                _pinballSyncAccumMs = 0;
                SendPinballAuthoritativeSnapshot(_pinballEngine.CreateSnapshot());
            }
        }
    }

    public void HandlePinballPointerTargetX(double canonicalX)
    {
        if (_activeGameKind != GameKind.PinballBreakout || SessionState != GameSessionState.Playing || IsPaused || EnableLocalAiPlay)
            return;

        if (_isPvp && _pinballLocalPlayerIndex == 1)
        {
            double hw = _cachedPinballSnap?.TopPaddle.HalfWidth ?? PinballBreakoutEngine.BasePaddleHalfW;
            _pinballLocalPredictedX = Math.Clamp(canonicalX, hw + 6.0, PinballBreakoutEngine.ArenaWidth - hw - 6.0);
            _pinballHasLocalPredictedX = true;
            _pinballLocalMoveDir = 0;
            // Throttled cleanly at 30Hz inside TickPinballGame instead of flooding 60-144 packets/sec!
        }
        else
        {
            // Responsive 2,376 u/s human mouse tracking (AI remains fairly capped at 0.64x-1.08x!)
            _pinballEngine?.SetPaddleTargetX(0, canonicalX, speedScale: 3.6);
        }
    }

    public void HandlePinballPrimaryAction()
    {
        if (_activeGameKind != GameKind.PinballBreakout || SessionState != GameSessionState.Playing || IsPaused || EnableLocalAiPlay)
            return;

        if (_isPvp && _pinballLocalPlayerIndex == 1)
            SendPinballClientInput(smash: true);
        else
            _pinballEngine?.TriggerSmash(0);
    }

    private bool HandlePinballKeyDown(Key key, bool isRepeat)
    {
        if (SessionState != GameSessionState.Playing || IsPaused || EnableLocalAiPlay)
            return false;

        var orient = _cachedPinballSnap?.Orientation ?? SelectedPinballOrientation;
        bool negKey = orient == PinballOrientation.Vertical
            ? key is Key.Left or Key.A
            : key is Key.Up or Key.W;
        bool posKey = orient == PinballOrientation.Vertical
            ? key is Key.Right or Key.D
            : key is Key.Down or Key.S;

        if (negKey)
        {
            _pinballKeyNegHeld = true;
            ApplyPinballKeyboardDir();
            return true;
        }
        if (posKey)
        {
            _pinballKeyPosHeld = true;
            ApplyPinballKeyboardDir();
            return true;
        }
        if (key is Key.Space or Key.Enter && !isRepeat)
        {
            HandlePinballPrimaryAction();
            return true;
        }
        return false;
    }

    private void HandlePinballKeyUp(Key key)
    {
        if (_activeGameKind != GameKind.PinballBreakout) return;
        var orient = _cachedPinballSnap?.Orientation ?? SelectedPinballOrientation;
        bool negKey = orient == PinballOrientation.Vertical
            ? key is Key.Left or Key.A
            : key is Key.Up or Key.W;
        bool posKey = orient == PinballOrientation.Vertical
            ? key is Key.Right or Key.D
            : key is Key.Down or Key.S;

        if (negKey) { _pinballKeyNegHeld = false; ApplyPinballKeyboardDir(); }
        if (posKey) { _pinballKeyPosHeld = false; ApplyPinballKeyboardDir(); }
    }

    private void ApplyPinballKeyboardDir()
    {
        double screenDir = (_pinballKeyPosHeld ? 1.0 : 0.0) - (_pinballKeyNegHeld ? 1.0 : 0.0);
        // Client screen is 180-deg mirrored along paddle axis so flip canonical direction!
        double canonicalDir = _pinballLocalPlayerIndex == 0 ? screenDir : -screenDir;
        _pinballLocalMoveDir = canonicalDir;

        if (_isPvp && _pinballLocalPlayerIndex == 1)
        {
            if (Math.Abs(canonicalDir) > 0.01) _pinballHasLocalPredictedX = false;
            SendPinballClientInput(smash: false);
        }
        else
        {
            _pinballEngine?.SetPaddleMoveDir(0, canonicalDir, speedScale: 1.48);
        }
    }

    private void ResetPinballInput()
    {
        _pinballKeyNegHeld = false;
        _pinballKeyPosHeld = false;
        _pinballLocalMoveDir = 0;
        _pinballEngine?.SetPaddleMoveDir(0, 0);
    }

    private void OnPinballEngineEvent(PinballEvent ev)
    {
        PinballEventVisual?.Invoke(ev);

        // Relay only high-impact spectacle events to LAN Client!
        // BrickBreak is synthesized locally on Client from compact brick-delta removals (eliminates 10+ packet bursts!).
        if (_isPvp && _pinballLocalPlayerIndex == 0 && _activeOpponentId is not null && _activeMatchId is not null)
        {
            if (ev.Kind is PinballEventKind.PerfectSmash or PinballEventKind.MultiBallSurge
                or PinballEventKind.GoalScored or PinballEventKind.ShieldBlock
                or PinballEventKind.PowerUpCollect or PinballEventKind.TurboBumperHit
                or PinballEventKind.BombExplosion or PinballEventKind.PrismSplit
                or PinballEventKind.PortalWarp or PinballEventKind.BrickRegenWave
                or PinballEventKind.VortexSpawn or PinballEventKind.SuddenDeath)
            {
                var dto = new PinballFxDto((int)ev.Kind, Math.Round(ev.X, 1), Math.Round(ev.Y, 1), ev.PlayerIndex, ev.Value);
                _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                {
                    MatchId = _activeMatchId,
                    EventType = "PinballFx",
                    Value = (int)ev.Kind,
                    JsonData = JsonSerializer.Serialize(dto)
                });
            }
        }
    }

    private void OnPinballEngineEnded(int winnerPlayer)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_pinballEngine is not null)
            {
                var snap = _pinballEngine.CreateSnapshot();
                _cachedPinballSnap = snap;
                if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
                    SendPinballAuthoritativeSnapshot(snap);
            }
            bool localWon = winnerPlayer == _pinballLocalPlayerIndex;
            FinishMultiGameMatch(localWon: localWon, isDraw: false);
        });
    }

    private void SendPinballClientInput(bool smash)
    {
        if (!_isPvp || _pinballLocalPlayerIndex != 1 || _activeOpponentId is null || _activeMatchId is null) return;
        _pinballLastSentTargetX = _pinballLocalPredictedX;
        var dto = new PinballInputDto(Math.Round(_pinballLocalPredictedX, 1), _pinballHasLocalPredictedX, _pinballLocalMoveDir, smash);
        _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
        {
            MatchId = _activeMatchId,
            EventType = "PinballInput",
            Value = smash ? 1 : 0,
            JsonData = JsonSerializer.Serialize(dto)
        });
    }

    private void SendPinballAuthoritativeSnapshot(PinballSnapshot snap)
    {
        if (_activeOpponentId is null || _activeMatchId is null) return;
        int bHash = PinballWireCodec.ComputeBrickLayoutHash(snap.Bricks);
        _pinballKeyframeCounter++;
        // Include bricks ONLY when bricks change or every ~1s keyframe -> normal frames are ~220-450 bytes (< 1 UDP MTU)!
        bool includeBricks = bHash != _lastSentPinballBrickHash || _pinballKeyframeCounter >= 30 || snap.IsGameOver;
        if (includeBricks)
        {
            _lastSentPinballBrickHash = bHash;
            _pinballKeyframeCounter = 0;
        }
        var compact = PinballWireCodec.Encode(snap, includeBricks);
        _engine.SendGameStateSync(_activeOpponentId, new GameStateSyncPayload
        {
            MatchId = _activeMatchId,
            Seq = ++_localSyncSeq,
            BoardChanged = includeBricks,
            Width = (int)PinballBreakoutEngine.ArenaWidth,
            Height = (int)PinballBreakoutEngine.ArenaHeight,
            Score = snap.BottomPaddle.Score,
            Lines = snap.BottomPaddle.MaxCombo,
            Level = snap.Balls.Length,
            IsGameOver = snap.IsGameOver,
            ExtraJson = JsonSerializer.Serialize(compact)
        });
    }

    private bool HandlePinballEvent(string peerId, GameEventPayload ge)
    {
        _ = peerId;
        if (ge.EventType == "PinballInput" && _activeGameKind == GameKind.PinballBreakout && _pinballEngine is not null && !string.IsNullOrEmpty(ge.JsonData))
        {
            try
            {
                var inp = JsonSerializer.Deserialize<PinballInputDto>(ge.JsonData);
                if (inp is not null)
                {
                    if (inp.HasTargetX) _pinballEngine.SetPaddleTargetX(1, inp.TargetX, speedScale: 3.6);
                    else _pinballEngine.SetPaddleMoveDir(1, inp.MoveDir, speedScale: 1.48);
                    if (inp.Smash) _pinballEngine.TriggerSmash(1);
                }
            }
            catch { }
            return true;
        }

        if (ge.EventType == "PinballFx" && _activeGameKind == GameKind.PinballBreakout && !string.IsNullOrEmpty(ge.JsonData))
        {
            try
            {
                var fx = JsonSerializer.Deserialize<PinballFxDto>(ge.JsonData);
                if (fx is not null)
                    PinballEventVisual?.Invoke(new PinballEvent((PinballEventKind)fx.Kind, fx.X, fx.Y, fx.PlayerIndex, fx.Value));
            }
            catch { }
            return true;
        }

        return false;
    }

    private bool HandlePinballStateSync(GameStateSyncPayload sync)
    {
        if (_activeGameKind != GameKind.PinballBreakout || string.IsNullOrEmpty(sync.ExtraJson))
            return false;
        try
        {
            // Drop stale / out-of-order UDP packets cleanly to eliminate rubber-band jitter!
            if (sync.Seq > 0 && sync.Seq <= _lastPinballSyncSeq)
                return true;
            _lastPinballSyncSeq = sync.Seq;

            var compact = JsonSerializer.Deserialize<PinballNetFrameDto>(sync.ExtraJson);
            if (compact is null) return true;

            PinballSnapshot? snap;
            List<(double X, double Y, int ColorIdx)>? brokenBricks;
            double nowSec = _stopwatch.Elapsed.TotalSeconds;
            lock (_stateLock)
            {
                var baseSnap = _cachedPinballSnap;
                if (baseSnap is null) return true;
                snap = PinballWireCodec.Decode(compact, baseSnap, out brokenBricks);
                if (_pinballNetRecvTimeSec > 0)
                {
                    double dt = nowSec - _pinballNetRecvTimeSec;
                    if (dt is > 0.008 and < 0.14)
                        _pinballNetIntervalSec = _pinballNetIntervalSec * 0.72 + dt * 0.28;
                }
                _pinballPrevNetSnap = baseSnap;
                _cachedPinballSnap = snap;
                _pinballNetRecvTimeSec = nowSec;
            }

            if (!_pinballHasLocalPredictedX)
                _pinballLocalPredictedX = snap.TopPaddle.X;

            if (brokenBricks is { Count: > 0 })
            {
                var list = brokenBricks;
                _dispatcher.BeginInvoke(() =>
                {
                    for (int i = 0; i < list.Count; i++)
                        PinballEventVisual?.Invoke(new PinballEvent(PinballEventKind.BrickBreak, list[i].X, list[i].Y, 0, list[i].ColorIdx));
                });
            }

            // CRITICAL: Dispatch GameOver onto WPF UI thread (previously ran on network thread & threw silently!)
            if (snap.IsGameOver)
            {
                int winner = snap.WinnerPlayer;
                _dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && _activeGameKind == GameKind.PinballBreakout && SessionState == GameSessionState.Playing)
                    {
                        bool localWon = winner == _pinballLocalPlayerIndex;
                        FinishMultiGameMatch(localWon: localWon, isDraw: false);
                    }
                });
            }
            return true;
        }
        catch { return true; }
    }
}
