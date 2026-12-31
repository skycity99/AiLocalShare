using System.Text.Json;
using System.Windows.Input;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Network;
using WpfColor = System.Windows.Media.Color;

namespace AiLocalShare.App.ViewModels;

public sealed record SnakePresetOption(string Id, int Width, int Height, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record SnakeAiCountOption(int Count, string Label)
{
    public override string ToString() => Label;
}

public sealed record Game2048SizeOption(int Size, string Label)
{
    public override string ToString() => Label;
}

public sealed record SnakeRenderScaleOption(double Scale, string Label)
{
    public override string ToString() => Label;
}

public sealed record Game2048StateDto(int Size, int[] Cells, int Score, int MaxTile, int Moves, int PendingIce, bool Reached2048, bool IsGameOver);

public sealed record SnakeActorNetDto(
    int Id, string N, int C, bool H, bool A, byte D, int[] B,
    int Sc, int K, int Co, int L, int ML, float Mp, float St,
    float Mg, float Ov, float Sh, float Fr, float Rm, float Sn, float Inv, float Rf);

public sealed record SnakeNetStateDto(
    int W, int H, bool Wr, bool Go, int Win, float El, int Ps, int Pl, int Ac,
    SnakeActorNetDto[] Sn,
    SnakeTreasure[]? Tr = null,
    SnakePortalPair[]? Po = null,
    int[]? Ob = null);

public sealed partial class GamesViewModel
{
    private SnakeEngine? _snakeEngine;
    private SnakeSnapshot? _cachedSnakeSnap;
    private SnakeDir? _snakeHintDir;
    private double _snakeHintTimer;
    private int _activeSnakeWidth = 80;
    private int _activeSnakeHeight = 45;
    private int _activeSnakeAiCount = 3;
    private bool _activeSnakeWrap;
    private bool _activeSnakePortals = true;
    private int _snakeLocalId = 1;
    private int _snakeRemoteId = 2;
    private readonly int[] _snakeIdByGlobalSlot = [1, 2, 3, 4];
    private uint _lastSnakeSyncSeq;
    private int _lastSnakeWorldHash;
    private long _lastSnakeKeyframeTs;
    private static readonly System.Text.Json.JsonSerializerOptions SnakeNetJsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public int SnakeLocalId => _snakeLocalId;

    private Game2048Engine? _g2048Engine;
    private Game2048Engine? _g2048AiEngine;
    private Game2048AiPlayer? _g2048AiPlayer;
    private Game2048AiPlayer? _g2048AutoPlay;
    private Game2048Snapshot? _cached2048Left;
    private Game2048Snapshot? _cached2048Right;
    private Game2048Snapshot? _remote2048Snap;
    private MoveDir2048? _g2048HintDir;
    private Game2048HintPlan? _g2048HintPlan;
    private int _g2048HintMoves = -1;
    private int _active2048Size = 4;

    public SnakePresetOption[] SnakeBoardPresets { get; } =
    [
        new("80x45", 80, 45, "Games.SnakePreset80x45"),
        new("100x50", 100, 50, "Games.SnakePreset100x50"),
        new("64x36", 64, 36, "Games.SnakePreset64x36"),
        new("60x60", 60, 60, "Games.SnakePreset60x60"),
        new("48x28", 48, 28, "Games.SnakePreset48x28")
    ];

    public SnakeAiCountOption[] SnakeAiCountOptions { get; } =
    [
        new(0, "0 (Solo)"),
        new(1, "1"),
        new(2, "2"),
        new(3, "3"),
        new(4, "4")
    ];

    public Game2048SizeOption[] Game2048SizeOptions { get; } =
    [
        new(4, "4 × 4"),
        new(5, "5 × 5")
    ];

    public SnakeRenderScaleOption[] SnakeRenderScaleOptions { get; } =
    [
        new(0.50, "50%"),
        new(0.67, "67%"),
        new(0.75, "75%"),
        new(1.00, "100%")
    ];

    public bool IsSnakeSelected => SelectedGameKind == GameKind.Snake;
    public bool Is2048Selected => SelectedGameKind == GameKind.Game2048;
    public bool ShowSnakeStage => IsInMatch && _activeGameKind == GameKind.Snake;
    public bool ShowSnakeWpfStage => ShowSnakeStage && !SnakeUseDx11;
    public bool ShowSnakeDx11Stage => ShowSnakeStage && SnakeUseDx11;
    public bool ShowSnakeTools => IsInMatch && _activeGameKind == GameKind.Snake;
    public bool CanAdjustSnakeSpeed => !_isPvp || _snakeLocalId == 1;
    public bool Show2048Stage => IsInMatch && _activeGameKind == GameKind.Game2048;
    public bool Show2048Tools => IsInMatch && _activeGameKind == GameKind.Game2048 && !_isPvp;

    private string _selectedSnakePresetId = "80x45";
    public string SelectedSnakePresetId
    {
        get => _selectedSnakePresetId;
        set { if (SetProperty(ref _selectedSnakePresetId, value)) RefreshStats(); }
    }

    private int _selectedSnakeAiCount = 3;
    public int SelectedSnakeAiCount
    {
        get => _selectedSnakeAiCount;
        set => SetProperty(ref _selectedSnakeAiCount, Math.Clamp(value, 0, 4));
    }

    private bool _snakeWrapWalls;
    public bool SnakeWrapWalls
    {
        get => _snakeWrapWalls;
        set => SetProperty(ref _snakeWrapWalls, value);
    }

    private bool _snakeEnablePortals = true;
    public bool SnakeEnablePortals
    {
        get => _snakeEnablePortals;
        set => SetProperty(ref _snakeEnablePortals, value);
    }

    private bool _snakeUseDx11;
    public bool SnakeUseDx11
    {
        get => _snakeUseDx11;
        set
        {
            if (SetProperty(ref _snakeUseDx11, value))
            {
                OnPropertyChanged(nameof(ShowSnakeWpfStage));
                OnPropertyChanged(nameof(ShowSnakeDx11Stage));
                StageConfigChanged?.Invoke();
            }
        }
    }

    public void ReportDx11Fallback(string reason)
    {
        SnakeUseDx11 = false;
        StatusMessage = $"{LocalizationService.Instance["Games.SnakeDx11Fallback"]} ({reason})";
    }

    private double _selectedSnakeRenderScale = 0.75;
    public double SelectedSnakeRenderScale
    {
        get => _selectedSnakeRenderScale;
        set { if (SetProperty(ref _selectedSnakeRenderScale, value)) StageConfigChanged?.Invoke(); }
    }

    private bool _snakeVSync;
    public bool SnakeVSync
    {
        get => _snakeVSync;
        set { if (SetProperty(ref _snakeVSync, value)) StageConfigChanged?.Invoke(); }
    }

    private string _snakeDx11HudText = "FPS 0";
    public string SnakeDx11HudText
    {
        get => _snakeDx11HudText;
        set => SetProperty(ref _snakeDx11HudText, value);
    }

    private double _selectedSnakeSpeed = 1.20;
    public double SelectedSnakeSpeed
    {
        get => _selectedSnakeSpeed;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.40, 4.00), 2);
            if (SetProperty(ref _selectedSnakeSpeed, clamped))
            {
                OnPropertyChanged(nameof(SelectedSnakeSpeedLabel));
                if (_snakeEngine is not null && (!_isPvp || _snakeLocalId == 1))
                {
                    _snakeEngine.SpeedMultiplier = clamped;
                    if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
                        _engine.SendGameEvent(_activeOpponentId, new GameEventPayload { MatchId = _activeMatchId, EventType = "SnakeSpeed", Value = (int)Math.Round(clamped * 100.0) });
                }
            }
        }
    }
    public string SelectedSnakeSpeedLabel => $"{SelectedSnakeSpeed:0.00}×";

    private double _selectedSnakeTreasureRate = 0.60;
    public double SelectedSnakeTreasureRate
    {
        get => _selectedSnakeTreasureRate;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.20, 2.00), 2);
            if (SetProperty(ref _selectedSnakeTreasureRate, clamped))
            {
                OnPropertyChanged(nameof(SelectedSnakeTreasureRateLabel));
                if (_snakeEngine is not null && (!_isPvp || _snakeLocalId == 1))
                    _snakeEngine.TreasureRateMultiplier = clamped;
            }
        }
    }
    public string SelectedSnakeTreasureRateLabel => $"{Math.Round(SelectedSnakeTreasureRate * 100)}%";

    private double _selectedSnakeSpecialRate = 1.60;
    public double SelectedSnakeSpecialRate
    {
        get => _selectedSnakeSpecialRate;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.20, 5.00), 2);
            if (SetProperty(ref _selectedSnakeSpecialRate, clamped))
            {
                OnPropertyChanged(nameof(SelectedSnakeSpecialRateLabel));
                if (_snakeEngine is not null && (!_isPvp || _snakeLocalId == 1))
                    _snakeEngine.SpecialTreasureRateMultiplier = clamped;
            }
        }
    }
    public string SelectedSnakeSpecialRateLabel => $"{Math.Round(SelectedSnakeSpecialRate * 100)}%";

    private int _selected2048Size = 4;
    public int Selected2048Size
    {
        get => _selected2048Size;
        set { if (SetProperty(ref _selected2048Size, value >= 5 ? 5 : 4)) RefreshStats(); }
    }

    public SnakeDir? SnakeHintDir => _snakeHintDir;
    public MoveDir2048? Game2048HintDir => _g2048HintDir;
    public Game2048HintPlan? Game2048HintPlan => _g2048HintPlan;

    public event Action<SnakeEatEvent>? SnakeEatVisual;
    public event Action<SnakeTreasure>? SnakeExpiredVisual;
    public event Action<SnakeLifeLostEvent>? SnakeLifeLostVisual;
    public event Action<SnakeKillEvent>? SnakeKillVisual;
    public event Action<SnakePortalEvent>? SnakePortalVisual;
    public event Action<SnakePortalMovedEvent>? SnakePortalMovedVisual;
    public event Action<SnakeShockBombEvent>? SnakeShockBombVisual;
    public event Action<SnakePlasmaBeamEvent>? SnakePlasmaBeamVisual;
    public event Action<SnakeTreasureRainEvent>? SnakeTreasureRainVisual;
    public event Action<SnakeRamImpactEvent>? SnakeRamVisual;
    public event Action<int>? SnakePreviewVfxVisual;

    public event Action<bool, Game2048MergeEvent, int>? Game2048MergeVisual;
    public event Action<bool, Game2048MoveAnim>? Game2048MoveAnimVisual;
    public event Action<bool>? Game2048BoardPopVisual;
    public event Action<bool, int, WpfColor>? Game2048AttackBeamVisual;
    public event Action<int>? Game2048PreviewVfxVisual;

    public ICommand Game2048UndoCommand { get; private set; } = null!;
    public ICommand Game2048ShuffleCommand { get; private set; } = null!;

    private void InitSnake2048Commands()
    {
        Game2048UndoCommand = new RelayCommand(_ =>
        {
            if (_g2048Engine is not null && !_isPvp && _g2048Engine.TryUndo())
            {
                _g2048HintMoves = -1;
                _cached2048Left = _g2048Engine.CreateSnapshot();
                Game2048BoardPopVisual?.Invoke(true);
                StageConfigChanged?.Invoke();
            }
        });
        Game2048ShuffleCommand = new RelayCommand(_ =>
        {
            if (_g2048Engine is not null && !_isPvp && _g2048Engine.TryShuffle())
            {
                _g2048HintMoves = -1;
                _cached2048Left = _g2048Engine.CreateSnapshot();
                Game2048BoardPopVisual?.Invoke(true);
                StageConfigChanged?.Invoke();
            }
        });
    }

    public SnakeSnapshot? GetSnakeSnapshot() => _cachedSnakeSnap;
    public Game2048Snapshot? Get2048LeftSnapshot() => _cached2048Left;
    public Game2048Snapshot? Get2048RightSnapshot() => _cached2048Right;

    private SnakeBoardPreset GetSelectedSnakePreset()
        => SnakeConfig.Presets.FirstOrDefault(p => p.Id == SelectedSnakePresetId) ?? SnakeConfig.Presets[0];

    private void BeginSnakeOr2048Match(GameKind kind, int boardWidth, int startLevel, int seed, GameInviteExtraDto extra)
    {
        _snakeEngine?.Stop();
        _snakeEngine = null;
        _cachedSnakeSnap = null;
        _g2048Engine = null; _g2048AiEngine = null; _g2048AiPlayer = null; _g2048AutoPlay = null;
        _cached2048Left = null; _cached2048Right = null; _remote2048Snap = null;
        _snakeHintDir = null; _g2048HintDir = null; _g2048HintPlan = null; _g2048HintMoves = -1;

        if (kind == GameKind.Snake)
        {
            var pre = GetSelectedSnakePreset();
            int hostW = extra.BoardWidth >= 24 ? extra.BoardWidth : boardWidth;
            int hostH = extra.BoardHeight >= 16 ? extra.BoardHeight : pre.Height;
            _activeSnakeWidth = _isPvp ? Math.Clamp(hostW, 24, 120) : pre.Width;
            _activeSnakeHeight = _isPvp ? Math.Clamp(hostH, 16, 70) : pre.Height;
            _activeSnakeWrap = _isPvp ? extra.SnakeWrap : SnakeWrapWalls;
            _activeSnakePortals = _isPvp ? extra.SnakePortals : SnakeEnablePortals;
            double matchSpeed = _isPvp ? Math.Clamp(extra.SnakeSpeed > 0 ? extra.SnakeSpeed : 1.20, 0.40, 4.00) : SelectedSnakeSpeed;
            _lastSnakeSyncSeq = 0;
            _lastSnakeWorldHash = 0;
            _lastSnakeKeyframeTs = 0;

            int humanCount = 0;
            int aiCount = _isPvp ? Math.Clamp(extra.ColorCount, 0, 2) : SelectedSnakeAiCount;
            string[]? playerNames = null;
            Array.Clear(_snakeIdByGlobalSlot);

            if (_isMultiPeerRoom)
            {
                var slots = _room.GetSlotsSnapshot();
                var humanSlots = slots.Where(s => !s.IsAi && s.State == "Ready" && !string.IsNullOrEmpty(s.DeviceId)).OrderBy(s => s.GlobalSlot).ToList();
                var aiSlots = slots.Where(s => s.IsAi && s.State == "Ready").ToList();
                humanCount = Math.Clamp(humanSlots.Count, 1, 4);
                aiCount = Math.Clamp(aiSlots.Count, 0, Math.Max(0, SnakeEngine.MaxTotalSnakes - humanCount));
                playerNames = new string[humanCount];
                for (int i = 0; i < humanCount; i++)
                {
                    _snakeIdByGlobalSlot[humanSlots[i].GlobalSlot] = i + 1;
                    playerNames[i] = string.IsNullOrEmpty(humanSlots[i].DisplayName) ? $"P{humanSlots[i].GlobalSlot + 1}" : humanSlots[i].DisplayName;
                }
                int myGlobal = Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId));
                _snakeLocalId = _snakeIdByGlobalSlot[myGlobal] > 0 ? _snakeIdByGlobalSlot[myGlobal] : 1;
                _snakeRemoteId = _snakeLocalId == 1 ? 2 : 1;
            }
            else
            {
                _snakeLocalId = !_isPvp ? 1 : (extra.HostIsBlack ? 1 : 2);
                _snakeRemoteId = _snakeLocalId == 1 ? 2 : 1;
            }
            _activeSnakeAiCount = aiCount;

            if (_isPvp && _snakeLocalId != 1)
            {
                _selectedSnakeSpeed = matchSpeed;
                OnPropertyChanged(nameof(SelectedSnakeSpeed));
                OnPropertyChanged(nameof(SelectedSnakeSpeedLabel));
            }
            OnPropertyChanged(nameof(CanAdjustSnakeSpeed));
            OnPropertyChanged(nameof(SnakeLocalId));
            _isAiEnabledInMatch = !_isPvp && _activeSnakeAiCount > 0;

            double matchTreasureRate = _isPvp ? Math.Clamp(extra.SnakeTreasureRate > 0 ? extra.SnakeTreasureRate : 0.60, 0.20, 2.00) : SelectedSnakeTreasureRate;
            double matchSpecialRate = _isPvp ? Math.Clamp(extra.SnakeSpecialRate > 0 ? extra.SnakeSpecialRate : 1.60, 0.20, 5.00) : SelectedSnakeSpecialRate;
            var cfg = new SnakeConfig(_activeSnakeWidth, _activeSnakeHeight, _activeSnakeAiCount, _activeSnakeWrap, _activeSnakePortals, startLevel, seed, _isPvp, matchSpeed, HumanLives: 3, HumanCount: humanCount, PlayerNames: playerNames, TreasureRateMultiplier: matchTreasureRate, SpecialTreasureRateMultiplier: matchSpecialRate);
            _snakeEngine = new SnakeEngine(cfg, _activeAiDiff);
            _snakeEngine.TreasureEaten += ev => SnakeEatVisual?.Invoke(ev);
            _snakeEngine.TreasureExpired += tr => SnakeExpiredVisual?.Invoke(tr);
            _snakeEngine.SnakeLifeLost += ev => SnakeLifeLostVisual?.Invoke(ev);
            _snakeEngine.SnakeDied += ev => SnakeKillVisual?.Invoke(ev);
            _snakeEngine.SnakeWarped += ev => SnakePortalVisual?.Invoke(ev);
            _snakeEngine.SnakePortalMoved += ev => SnakePortalMovedVisual?.Invoke(ev);
            _snakeEngine.ShockBombTriggered += ev => SnakeShockBombVisual?.Invoke(ev);
            _snakeEngine.PlasmaBeamFired += ev => SnakePlasmaBeamVisual?.Invoke(ev);
            _snakeEngine.TreasureRainTriggered += ev => SnakeTreasureRainVisual?.Invoke(ev);
            _snakeEngine.SnakeRammed += ev => SnakeRamVisual?.Invoke(ev);
            _snakeEngine.GameEnded += () => _dispatcher.BeginInvoke(() =>
            {
                if (_isMultiPeerRoom && !_isRoomHost) return;
                var snap = _snakeEngine?.CreateSnapshot();
                if (_isMultiPeerRoom && _isRoomHost && snap is not null)
                    SendSnakeStateSnapshot(snap);
                FinishMultiGameMatch(localWon: snap is not null && snap.WinnerSnakeId == _snakeLocalId);
            });
            _cachedSnakeSnap = _snakeEngine.CreateSnapshot();
        }
        else if (kind == GameKind.Game2048)
        {
            _active2048Size = boardWidth >= 5 ? 5 : 4;
            bool battle = _isPvp || _isAiEnabledInMatch;
            var cfg = new Game2048Config(_active2048Size, seed, battle);
            _g2048Engine = new Game2048Engine(cfg);
            _g2048AutoPlay = new Game2048AiPlayer(_g2048Engine, LocalAiPlayDifficulty, seed ^ 0x55);
            _g2048Engine.Merged += ev =>
            {
                Game2048MergeVisual?.Invoke(true, ev, _active2048Size);
            };
            _g2048Engine.MoveAnimated += anim => Game2048MoveAnimVisual?.Invoke(true, anim);
            _g2048Engine.AttackGenerated += atk =>
            {
                if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
                {
                    Game2048AttackBeamVisual?.Invoke(true, atk, WpfColor.FromRgb(0, 224, 255));
                    _engine.SendGameAttack(_activeOpponentId, new GameAttackPayload { MatchId = _activeMatchId, Lines = atk, AccentColorId = 3 });
                }
                else if (_isAiEnabledInMatch && _g2048AiEngine is not null)
                {
                    Game2048AttackBeamVisual?.Invoke(true, atk, WpfColor.FromRgb(0, 224, 255));
                    _g2048AiEngine.ReceiveIceAttack(atk);
                }
            };
            _g2048Engine.Reached2048Triggered += () =>
            {
                if (battle) _dispatcher.BeginInvoke(() => FinishMultiGameMatch(localWon: true));
            };
            _g2048Engine.GameOverTriggered += () => _dispatcher.BeginInvoke(() => FinishMultiGameMatch(localWon: false));

            if (_isAiEnabledInMatch && !_isPvp)
            {
                _g2048AiEngine = new Game2048Engine(cfg with { Seed = seed ^ 0x3377 });
                _g2048AiEngine.Merged += ev => Game2048MergeVisual?.Invoke(false, ev, _active2048Size);
                _g2048AiEngine.MoveAnimated += anim => Game2048MoveAnimVisual?.Invoke(false, anim);
                _g2048AiEngine.AttackGenerated += atk =>
                {
                    if (SessionState == GameSessionState.Playing && atk > 0)
                    {
                        Game2048AttackBeamVisual?.Invoke(false, atk, WpfColor.FromRgb(255, 58, 128));
                        _g2048Engine?.ReceiveIceAttack(atk);
                    }
                };
                _g2048AiEngine.Reached2048Triggered += () => _dispatcher.BeginInvoke(() => FinishMultiGameMatch(localWon: false));
                _g2048AiEngine.GameOverTriggered += () => _dispatcher.BeginInvoke(() => FinishMultiGameMatch(localWon: true));
                _g2048AiPlayer = new Game2048AiPlayer(_g2048AiEngine, _activeAiDiff, seed ^ 0x22);
                _g2048AiPlayer.Reset();
            }

            _remote2048Snap = _isPvp ? new Game2048Snapshot(_active2048Size, new int[_active2048Size * _active2048Size], 0, 0, 0, 0, 0, false, false, false) : null;
            _cached2048Left = _g2048Engine.CreateSnapshot();
            _cached2048Right = _g2048AiEngine?.CreateSnapshot() ?? _remote2048Snap;
        }
    }

    private void TickSnakeOr2048(double deltaMs)
    {
        if (_activeGameKind == GameKind.Snake && _snakeEngine is not null)
        {
            if (_isMultiPeerRoom && !_isRoomHost)
            {
                // Client renders Host-authoritative arena snapshots with smooth timestamp interpolation.
                var remote = _cachedSnakeSnap;
                if (remote is not null)
                {
                    var meC = remote.Snakes.FirstOrDefault(s => s.Id == _snakeLocalId);
                    CurrentScore = meC?.Score ?? remote.PlayerScore;
                    CurrentLines = meC?.Body.Length ?? remote.PlayerLength;
                    CurrentLevel = remote.AliveCount;
                }
                return;
            }

            _snakeEngine.AiDifficulty = _activeAiDiff;
            _snakeEngine.Tick(deltaMs, EnableLocalAiPlay, LocalAiPlayDifficulty);
            var snap = _snakeEngine.CreateSnapshot();
            _cachedSnakeSnap = snap;
            var me = snap.Snakes.FirstOrDefault(s => s.Id == _snakeLocalId);
            CurrentScore = me?.Score ?? snap.PlayerScore;
            CurrentLines = me?.Body.Length ?? snap.PlayerLength;
            CurrentLevel = snap.AliveCount;

            if (_isMultiPeerRoom && _isRoomHost && _activeMatchId is not null)
            {
                _syncAccumulatorMs += deltaMs;
                if (_syncAccumulatorMs >= (IsBrudpWarning ? 80 : 35))
                {
                    _syncAccumulatorMs = 0;
                    SendSnakeStateSnapshot(snap);
                }
            }

            if (ShowAiHint && !snap.IsGameOver)
            {
                _snakeHintTimer -= deltaMs;
                if (_snakeHintTimer <= 0)
                {
                    _snakeHintTimer = 90;
                    _snakeHintDir = _snakeEngine.GetSuggestedDir(_snakeLocalId, TetrisAiDifficulty.Hard);
                    StageConfigChanged?.Invoke();
                }
            }
            else if (_snakeHintDir.HasValue) { _snakeHintDir = null; StageConfigChanged?.Invoke(); }
            return;
        }

        if (_activeGameKind == GameKind.Game2048 && _g2048Engine is not null)
        {
            if (EnableLocalAiPlay && _g2048AutoPlay is not null)
            {
                _g2048AutoPlay.Difficulty = LocalAiPlayDifficulty;
                _g2048AutoPlay.Tick(deltaMs);
            }
            _g2048AiPlayer?.Tick(deltaMs);

            var ls = _g2048Engine.CreateSnapshot();
            var rs = _isAiEnabledInMatch ? _g2048AiEngine?.CreateSnapshot() : _remote2048Snap;
            _cached2048Left = ls;
            _cached2048Right = rs;
            CurrentScore = ls.Score;
            CurrentLines = ls.MaxTile;
            CurrentLevel = ls.Moves;

            if (ShowAiHint && !ls.IsGameOver)
            {
                if (_g2048HintPlan is null || ls.Moves != _g2048HintMoves)
                {
                    _g2048HintMoves = ls.Moves;
                    _g2048HintPlan = Game2048AiPlayer.BuildHintPlan(ls.Cells, ls.Size, TetrisAiDifficulty.Hard, _hintRng);
                    _g2048HintDir = _g2048HintPlan?.BestDir;
                    StageConfigChanged?.Invoke();
                }
            }
            else if (_g2048HintDir.HasValue || _g2048HintPlan is not null)
            {
                _g2048HintDir = null;
                _g2048HintPlan = null;
                StageConfigChanged?.Invoke();
            }

            if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
            {
                _syncAccumulatorMs += deltaMs;
                if (_syncAccumulatorMs >= 110)
                {
                    _syncAccumulatorMs = 0;
                    var dto = new Game2048StateDto(ls.Size, ls.Cells, ls.Score, ls.MaxTile, ls.Moves, ls.PendingIce, ls.Reached2048, ls.IsGameOver);
                    _engine.SendGameStateSync(_activeOpponentId, new GameStateSyncPayload
                    {
                        MatchId = _activeMatchId, Width = ls.Size, Height = ls.Size,
                        Score = ls.Score, Lines = ls.MaxTile, Level = ls.Moves, IsGameOver = ls.IsGameOver,
                        ExtraJson = JsonSerializer.Serialize(dto)
                    });
                }
            }
        }
    }

    private bool HandleSnakeOr2048KeyDown(Key key, bool isRepeat)
    {
        if (_activeGameKind == GameKind.Snake && _snakeEngine is not null)
        {
            SnakeDir? d = key switch
            {
                Key.Up or Key.W => SnakeDir.Up,
                Key.Right or Key.D => SnakeDir.Right,
                Key.Down or Key.S => SnakeDir.Down,
                Key.Left or Key.A => SnakeDir.Left,
                _ => null
            };
            if (d.HasValue)
            {
                if (_isMultiPeerRoom && !_isRoomHost && _activeOpponentId is not null && _activeMatchId is not null)
                {
                    int myGlobal = Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId));
                    _engine.SendGameEvent(_activeOpponentId, new GameEventPayload { MatchId = _activeMatchId, SlotIndex = (byte)myGlobal, EventType = "SnakeDir", Value = (int)d.Value });
                    return true;
                }
                _snakeEngine.QueueDirection(_snakeLocalId, d.Value);
                if (_isPvp && !_isMultiPeerRoom && _activeOpponentId is not null && _activeMatchId is not null)
                    _engine.SendGameEvent(_activeOpponentId, new GameEventPayload { MatchId = _activeMatchId, EventType = "SnakeDir", Value = (int)d.Value });
                return true;
            }
            return false;
        }

        if (_activeGameKind == GameKind.Game2048 && _g2048Engine is not null && !isRepeat)
        {
            MoveDir2048? m = key switch
            {
                Key.Left or Key.A => MoveDir2048.Left,
                Key.Right or Key.D => MoveDir2048.Right,
                Key.Up or Key.W => MoveDir2048.Up,
                Key.Down or Key.S => MoveDir2048.Down,
                _ => null
            };
            if (m.HasValue)
            {
                _g2048Engine.TryMove(m.Value);
                return true;
            }
            if (key == Key.Z && !_isPvp && _g2048Engine.TryUndo()) { Game2048BoardPopVisual?.Invoke(true); return true; }
        }
        return false;
    }

    private static int ComputeSnakeWorldHash(SnakeSnapshot snap)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + snap.Treasures.Length;
            foreach (var t in snap.Treasures)
                h = h * 31 + (t.Id * 397 ^ (t.X << 8) ^ t.Y ^ ((int)t.Kind << 16));
            h = h * 31 + snap.Portals.Length;
            foreach (var p in snap.Portals)
                h = h * 31 + (p.A.X * 131 ^ p.A.Y * 37 ^ p.B.X * 17 ^ p.B.Y ^ p.UsesLeft * 7);
            h = h * 31 + snap.Obstacles.Length;
            foreach (var o in snap.Obstacles)
                h = h * 31 + (o.X * 73 ^ o.Y);
            return h;
        }
    }

    private void SendSnakeStateSnapshot(SnakeSnapshot snap)
    {
        if (_activeMatchId is null) return;
        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        int worldHash = ComputeSnakeWorldHash(snap);
        double secSinceKey = _lastSnakeKeyframeTs <= 0 ? 99 : (nowTs - _lastSnakeKeyframeTs) / (double)System.Diagnostics.Stopwatch.Frequency;
        bool includeWorld = _lastSnakeKeyframeTs == 0 || worldHash != _lastSnakeWorldHash || secSinceKey >= 1.2;
        if (includeWorld)
        {
            _lastSnakeWorldHash = worldHash;
            _lastSnakeKeyframeTs = nowTs;
        }

        var actors = new SnakeActorNetDto[snap.Snakes.Length];
        for (int i = 0; i < snap.Snakes.Length; i++)
        {
            var s = snap.Snakes[i];
            var flat = new int[s.Body.Length * 2];
            for (int b = 0; b < s.Body.Length; b++) { flat[b * 2] = s.Body[b].X; flat[b * 2 + 1] = s.Body[b].Y; }
            actors[i] = new SnakeActorNetDto(
                s.Id, s.Name, s.ColorTheme, s.IsHuman, s.IsAlive, (byte)s.Direction, flat,
                s.Score, s.Kills, s.Combo, s.Lives, s.MaxLives,
                (float)s.MoveProgress, (float)s.StepMs,
                (float)s.MagnetSec, (float)s.OverdriveSec, (float)s.ShieldSec, (float)s.FrostSec,
                (float)s.RamSec, (float)s.StunSec, (float)s.InvincibleSec, (float)s.RespawnFreezeSec);
        }

        int[]? obs = null;
        if (includeWorld && snap.Obstacles.Length > 0)
        {
            obs = new int[snap.Obstacles.Length * 2];
            for (int i = 0; i < snap.Obstacles.Length; i++) { obs[i * 2] = snap.Obstacles[i].X; obs[i * 2 + 1] = snap.Obstacles[i].Y; }
        }

        var net = new SnakeNetStateDto(
            snap.Width, snap.Height, snap.WrapWalls, snap.IsGameOver, snap.WinnerSnakeId,
            (float)snap.ElapsedSec, snap.PlayerScore, snap.PlayerLength, snap.AliveCount,
            actors,
            includeWorld ? snap.Treasures : null,
            includeWorld ? snap.Portals : null,
            obs);

        BroadcastStateSyncPayload(new GameStateSyncPayload
        {
            MatchId = _activeMatchId,
            Seq = ++_localSyncSeq,
            SlotIndex = 0,
            BoardChanged = includeWorld,
            Width = snap.Width,
            Height = snap.Height,
            Score = snap.PlayerScore,
            Lines = snap.PlayerLength,
            Level = snap.AliveCount,
            IsGameOver = snap.IsGameOver,
            ExtraJson = JsonSerializer.Serialize(net, SnakeNetJsonOptions)
        });
    }

    private bool HandleSnakeStateSync(GameStateSyncPayload sync)
    {
        if (_activeGameKind != GameKind.Snake || string.IsNullOrEmpty(sync.ExtraJson)) return false;
        if (sync.Seq > 0 && sync.Seq <= _lastSnakeSyncSeq) return true;
        if (sync.Seq > 0) _lastSnakeSyncSeq = sync.Seq;
        try
        {
            var net = JsonSerializer.Deserialize<SnakeNetStateDto>(sync.ExtraJson, SnakeNetJsonOptions);
            if (net is null) return true;

            var prev = _cachedSnakeSnap;
            var actors = new SnakeActorSnapshot[net.Sn.Length];
            for (int i = 0; i < net.Sn.Length; i++)
            {
                var a = net.Sn[i];
                int nPts = a.B.Length / 2;
                var body = new GridPt[nPts];
                for (int b = 0; b < nPts; b++) body[b] = new GridPt(a.B[b * 2], a.B[b * 2 + 1]);

                // Derive smooth PrevBody locally from the previous snapshot when the head moved continuously (saves ~50% wire size!).
                GridPt[]? prevBody = null;
                var old = prev?.Snakes.FirstOrDefault(x => x.Id == a.Id);
                if (old is not null && old.IsAlive && a.A && old.Body.Length > 0 && body.Length > 0)
                {
                    int dx = Math.Abs(body[0].X - old.Body[0].X);
                    int dy = Math.Abs(body[0].Y - old.Body[0].Y);
                    if (dx + dy == 1)
                    {
                        prevBody = old.Body;
                    }
                    else if (dx + dy == 0 && old.PrevBody is not null)
                    {
                        prevBody = old.PrevBody;
                    }
                }
                prevBody ??= body;

                actors[i] = new SnakeActorSnapshot(
                    a.Id, a.N, a.C, a.H, a.A, (SnakeDir)a.D, body,
                    a.Sc, a.K, a.Co,
                    a.Mg, a.Ov, a.Sh, a.Fr, a.Rm, a.Sn,
                    0, 0, 0, a.L, a.ML, a.Inv, a.Rf,
                    a.Mp, prevBody, a.St > 1 ? a.St : 98.0);
            }

            GridPt[] obstacles;
            if (net.Ob is not null)
            {
                obstacles = new GridPt[net.Ob.Length / 2];
                for (int i = 0; i < obstacles.Length; i++) obstacles[i] = new GridPt(net.Ob[i * 2], net.Ob[i * 2 + 1]);
            }
            else
            {
                obstacles = prev?.Obstacles ?? [];
            }

            var snap = new SnakeSnapshot(
                net.W, net.H, actors,
                net.Tr ?? prev?.Treasures ?? [],
                net.Po ?? prev?.Portals ?? [],
                obstacles,
                net.Wr, net.Go, net.Win, net.El, net.Ps, net.Pl, net.Ac,
                System.Diagnostics.Stopwatch.GetTimestamp());

            _cachedSnakeSnap = snap;
            if (snap.IsGameOver && SessionState == GameSessionState.Playing)
                _dispatcher.BeginInvoke(() => FinishMultiGameMatch(localWon: snap.WinnerSnakeId == _snakeLocalId));
        }
        catch { }
        return true;
    }

    private bool Handle2048StateSync(GameStateSyncPayload sync)
    {
        if (_activeGameKind != GameKind.Game2048 || string.IsNullOrEmpty(sync.ExtraJson)) return false;
        try
        {
            var d = JsonSerializer.Deserialize<Game2048StateDto>(sync.ExtraJson);
            if (d is not null)
            {
                var snap = new Game2048Snapshot(d.Size, d.Cells, d.Score, d.MaxTile, d.Moves, 0, d.PendingIce, d.Reached2048, d.IsGameOver, false);
                lock (_stateLock) { _remote2048Snap = snap; _cached2048Right = snap; }
            }
        }
        catch { }
        return true;
    }
}
