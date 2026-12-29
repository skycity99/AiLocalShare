using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Views;
using AiLocalShare.Core;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;
using WpfApp = System.Windows.Application;

namespace AiLocalShare.App.ViewModels;

public enum GameSessionState
{
    Lobby,
    WaitingInviteResponse,
    Countdown,
    Playing,
    Ended
}

public sealed record GameWidthOption(int Width, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record GameAiDifficultyOption(TetrisAiDifficulty Difficulty, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record GameLayoutOption(GameLayoutRatio Ratio, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record GameVfxPresetOption(GameVfxPreset Preset, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed class GamesViewModel : ObservableObject, IDisposable
{
    private readonly LanMessengerEngine _engine;
    private readonly MainViewModel _host;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _tickTimer;
    private readonly Stopwatch _stopwatch = new();
    private readonly object _stateLock = new();

    private TetrisEngine? _localEngine;
    private TetrisEngine? _aiEngine;
    private TetrisAiPlayer? _aiPlayer;
    private TetrisSnapshot? _remoteSnapshot;
    private TetrisSnapshot? _cachedLocalSnap;
    private TetrisSnapshot? _cachedRightSnap;
    private GameInviteToastWindow? _inviteToast;
    private GameWindow? _poppedWindow;

    private string? _activeMatchId;
    private string? _activeOpponentId;
    private string _activeOpponentName = string.Empty;
    private int _activeBoardWidth = 10;
    private int _activeStartLevel = 1;
    private int _activeSeed;
    private bool _isPvp;
    private bool _isAiEnabledInMatch;
    private TetrisAiDifficulty _activeAiDiff = TetrisAiDifficulty.Medium;
    private bool _matchRecorded;
    private double _lastTickSec;
    private double _countdownRemaining;
    private double _syncAccumulatorMs;
    private double _hitStopRemainingMs;
    private long _pendingStartUnixMs;

    // Keyboard DAS / ARR state
    private bool _keyLeftHeld;
    private bool _keyRightHeld;
    private bool _keyDownHeld;
    private int _horizDir;
    private double _horizRepeatMs;
    private bool _horizDasDone;
    private double _softDropMs;

    private bool _disposed;

    public GameWidthOption[] WidthOptions { get; } =
    [
        new((int)TetrisWidthPreset.Classic, "Games.WidthClassic"),
        new((int)TetrisWidthPreset.Medium, "Games.WidthMedium"),
        new((int)TetrisWidthPreset.Wide, "Games.WidthWide")
    ];

    public GameAiDifficultyOption[] AiDifficultyOptions { get; } =
    [
        new(TetrisAiDifficulty.Easy, "Games.AiEasy"),
        new(TetrisAiDifficulty.Medium, "Games.AiMedium"),
        new(TetrisAiDifficulty.Hard, "Games.AiHard"),
        new(TetrisAiDifficulty.Master, "Games.AiMaster")
    ];

    public GameLayoutOption[] LayoutOptions { get; } =
    [
        new(GameLayoutRatio.Equal, "Games.LayoutEqual"),
        new(GameLayoutRatio.OpponentLarge, "Games.LayoutShrinkLarge"),
        new(GameLayoutRatio.FocusSelf, "Games.LayoutShrinkMedium"),
        new(GameLayoutRatio.CompactOpponent, "Games.LayoutShrinkSmall")
    ];

    public GameVfxPresetOption[] VfxPresetOptions { get; } =
    [
        new(GameVfxPreset.Minimal, "Games.VfxMinimal"),
        new(GameVfxPreset.Standard, "Games.VfxStandard"),
        new(GameVfxPreset.NeonOverdrive, "Games.VfxNeonOverdrive"),
        new(GameVfxPreset.Ultra, "Games.VfxUltra")
    ];

    public ObservableCollection<PeerViewModel> OnlinePeers => _host.Peers;
    public ObservableCollection<GameScoreRecord> RecentScores { get; } = [];

    private GameSessionState _sessionState = GameSessionState.Lobby;
    public GameSessionState SessionState
    {
        get => _sessionState;
        private set
        {
            if (SetProperty(ref _sessionState, value))
            {
                OnPropertyChanged(nameof(IsLobby));
                OnPropertyChanged(nameof(IsInMatch));
                OnPropertyChanged(nameof(IsWaitingInvite));
                OnPropertyChanged(nameof(IsMatchEnded));
                OnPropertyChanged(nameof(ShowOpponentBoard));
                OnPropertyChanged(nameof(ShowPureSoloCard));
            }
        }
    }

    public bool IsLobby => SessionState == GameSessionState.Lobby;
    public bool IsWaitingInvite => SessionState == GameSessionState.WaitingInviteResponse;
    public bool IsInMatch => SessionState is GameSessionState.Countdown or GameSessionState.Playing or GameSessionState.Ended;
    public bool IsMatchEnded => SessionState == GameSessionState.Ended;

    private int _selectedWidth = (int)TetrisWidthPreset.Classic;
    public int SelectedWidth
    {
        get => _selectedWidth;
        set
        {
            int norm = TetrisConfig.NormalizeWidth(value);
            if (SetProperty(ref _selectedWidth, norm))
            {
                // Auto-select FocusSelf when picking Wide (20 cols) so player's own board stays large
                if (norm >= (int)TetrisWidthPreset.Wide && SelectedLayoutRatio == GameLayoutRatio.Equal)
                    SelectedLayoutRatio = GameLayoutRatio.FocusSelf;
                RefreshStats();
            }
        }
    }

    private int _selectedStartLevel = 1;
    public int SelectedStartLevel
    {
        get => _selectedStartLevel;
        set => SetProperty(ref _selectedStartLevel, Math.Clamp(value, 1, 10));
    }

    private bool _enableAiPractice;
    public bool EnableAiPractice
    {
        get => _enableAiPractice;
        set => SetProperty(ref _enableAiPractice, value);
    }

    private TetrisAiDifficulty _selectedAiDifficulty = TetrisAiDifficulty.Medium;
    public TetrisAiDifficulty SelectedAiDifficulty
    {
        get => _selectedAiDifficulty;
        set => SetProperty(ref _selectedAiDifficulty, value);
    }

    private GameLayoutRatio _selectedLayoutRatio = GameLayoutRatio.FocusSelf;
    public GameLayoutRatio SelectedLayoutRatio
    {
        get => _selectedLayoutRatio;
        set
        {
            if (SetProperty(ref _selectedLayoutRatio, value))
            {
                OnPropertyChanged(nameof(IsLayoutEqual));
                OnPropertyChanged(nameof(IsLayoutLarge));
                OnPropertyChanged(nameof(IsLayoutMedium));
                OnPropertyChanged(nameof(IsLayoutSmall));
                StageConfigChanged?.Invoke();
            }
        }
    }

    public bool IsLayoutEqual => SelectedLayoutRatio == GameLayoutRatio.Equal;
    public bool IsLayoutLarge => SelectedLayoutRatio == GameLayoutRatio.OpponentLarge;
    public bool IsLayoutMedium => SelectedLayoutRatio == GameLayoutRatio.FocusSelf;
    public bool IsLayoutSmall => SelectedLayoutRatio == GameLayoutRatio.CompactOpponent;

    private bool _colorCycleEnabled = true;
    public bool ColorCycleEnabled
    {
        get => _colorCycleEnabled;
        set { if (SetProperty(ref _colorCycleEnabled, value)) StageConfigChanged?.Invoke(); }
    }

    private double _colorCycleSpeed = 1.0;
    public double ColorCycleSpeed
    {
        get => _colorCycleSpeed;
        set
        {
            if (SetProperty(ref _colorCycleSpeed, Math.Clamp(Math.Round(value, 1), 0.3, 2.5)))
            {
                OnPropertyChanged(nameof(ColorCycleSpeedLabel));
                StageConfigChanged?.Invoke();
            }
        }
    }

    private bool _reducedFlashing;
    public bool ReducedFlashing
    {
        get => _reducedFlashing;
        set { if (SetProperty(ref _reducedFlashing, value)) StageConfigChanged?.Invoke(); }
    }

    private GameVfxPreset _selectedVfxPreset = GameVfxPreset.NeonOverdrive;
    public GameVfxPreset SelectedVfxPreset
    {
        get => _selectedVfxPreset;
        set
        {
            if (SetProperty(ref _selectedVfxPreset, value))
                ApplyVfxPreset(value);
        }
    }

    private double _vfxIntensity = 1.0;
    public double VfxIntensity
    {
        get => _vfxIntensity;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 2), 0.2, 2.0);
            if (SetProperty(ref _vfxIntensity, clamped))
            {
                OnPropertyChanged(nameof(VfxIntensityLabel));
                StageConfigChanged?.Invoke();
            }
        }
    }
    public string VfxIntensityLabel => $"{(int)Math.Round(VfxIntensity * 100)}%";

    private double _shakeIntensity = 1.0;
    public double ShakeIntensity
    {
        get => _shakeIntensity;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 2), 0.0, 2.0);
            if (SetProperty(ref _shakeIntensity, clamped))
            {
                OnPropertyChanged(nameof(ShakeIntensityLabel));
                StageConfigChanged?.Invoke();
            }
        }
    }
    public string ShakeIntensityLabel => $"{(int)Math.Round(ShakeIntensity * 100)}%";

    public string ColorCycleSpeedLabel => $"{ColorCycleSpeed:0.0}×";

    private bool _enableSweepAndRings = true;
    public bool EnableSweepAndRings
    {
        get => _enableSweepAndRings;
        set { if (SetProperty(ref _enableSweepAndRings, value)) StageConfigChanged?.Invoke(); }
    }

    private bool _enableChromaticSplit = true;
    public bool EnableChromaticSplit
    {
        get => _enableChromaticSplit;
        set { if (SetProperty(ref _enableChromaticSplit, value)) StageConfigChanged?.Invoke(); }
    }

    private bool _enableZAxisShards = true;
    public bool EnableZAxisShards
    {
        get => _enableZAxisShards;
        set { if (SetProperty(ref _enableZAxisShards, value)) StageConfigChanged?.Invoke(); }
    }

    private bool _enableHitStop = true;
    public bool EnableHitStop
    {
        get => _enableHitStop;
        set => SetProperty(ref _enableHitStop, value);
    }

    private void ApplyVfxPreset(GameVfxPreset preset)
    {
        switch (preset)
        {
            case GameVfxPreset.Minimal:
                VfxIntensity = 0.45;
                ShakeIntensity = 0.25;
                EnableSweepAndRings = false;
                EnableChromaticSplit = false;
                EnableZAxisShards = false;
                EnableHitStop = false;
                break;
            case GameVfxPreset.Standard:
                VfxIntensity = 0.85;
                ShakeIntensity = 0.70;
                EnableSweepAndRings = true;
                EnableChromaticSplit = false;
                EnableZAxisShards = false;
                EnableHitStop = true;
                break;
            case GameVfxPreset.NeonOverdrive:
                VfxIntensity = 1.05;
                ShakeIntensity = 1.0;
                EnableSweepAndRings = true;
                EnableChromaticSplit = true;
                EnableZAxisShards = true;
                EnableHitStop = true;
                break;
            case GameVfxPreset.Ultra:
                VfxIntensity = 1.65;
                ShakeIntensity = 1.5;
                EnableSweepAndRings = true;
                EnableChromaticSplit = true;
                EnableZAxisShards = true;
                EnableHitStop = true;
                break;
        }
        StageConfigChanged?.Invoke();
    }

    private PeerViewModel? _selectedOpponentPeer;
    public PeerViewModel? SelectedOpponentPeer
    {
        get => _selectedOpponentPeer;
        set => SetProperty(ref _selectedOpponentPeer, value);
    }

    private string _statusMessage = string.Empty;
    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    private string _centerOverlayText = string.Empty;
    public string CenterOverlayText
    {
        get => _centerOverlayText;
        private set => SetProperty(ref _centerOverlayText, value);
    }

    private string _leftStatusOverlay = string.Empty;
    public string LeftStatusOverlay
    {
        get => _leftStatusOverlay;
        private set => SetProperty(ref _leftStatusOverlay, value);
    }

    private string _rightStatusOverlay = string.Empty;
    public string RightStatusOverlay
    {
        get => _rightStatusOverlay;
        private set => SetProperty(ref _rightStatusOverlay, value);
    }

    private bool _isPoppedOut;
    public bool IsPoppedOut
    {
        get => _isPoppedOut;
        private set => SetProperty(ref _isPoppedOut, value);
    }

    private bool _isPaused;
    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    private bool _rematchSent;
    private bool _rematchReceived;

    private string _rematchButtonText = string.Empty;
    public string RematchButtonText
    {
        get => _rematchButtonText;
        private set => SetProperty(ref _rematchButtonText, value);
    }

    private bool _isBrudpWarning;
    public bool IsBrudpWarning
    {
        get => _isBrudpWarning;
        private set => SetProperty(ref _isBrudpWarning, value);
    }

    private GameStatsSummary _statsSummary = new(0, 0, 0, 0, 0, 0);
    public GameStatsSummary StatsSummary
    {
        get => _statsSummary;
        private set => SetProperty(ref _statsSummary, value);
    }

    // HUD properties for Side Info Card
    private TetrominoKind _holdPiece;
    public TetrominoKind HoldPiece { get => _holdPiece; private set => SetProperty(ref _holdPiece, value); }
    private TetrominoKind _next1;
    public TetrominoKind Next1 { get => _next1; private set => SetProperty(ref _next1, value); }
    private TetrominoKind _next2;
    public TetrominoKind Next2 { get => _next2; private set => SetProperty(ref _next2, value); }
    private TetrominoKind _next3;
    public TetrominoKind Next3 { get => _next3; private set => SetProperty(ref _next3, value); }

    private int _currentScore;
    public int CurrentScore { get => _currentScore; private set => SetProperty(ref _currentScore, value); }
    private int _currentLines;
    public int CurrentLines { get => _currentLines; private set => SetProperty(ref _currentLines, value); }
    private int _currentLevel = 1;
    public int CurrentLevel { get => _currentLevel; private set => SetProperty(ref _currentLevel, value); }
    private int _currentCombo;
    public int CurrentCombo { get => _currentCombo; private set => SetProperty(ref _currentCombo, value); }
    private int _attackSent;
    public int AttackSent { get => _attackSent; private set => SetProperty(ref _attackSent, value); }

    public bool ShowOpponentBoard => IsInMatch && (_isPvp || _isAiEnabledInMatch);
    public bool ShowPureSoloCard => IsInMatch && !_isPvp && !_isAiEnabledInMatch;
    public bool CanPause => SessionState == GameSessionState.Playing && !_isPvp;
    public bool IsPvpMatch => _isPvp;
    public string LocalTitle => _engine.Settings.DisplayName;
    public string OpponentTitle => _isPvp ? _activeOpponentName : (_isAiEnabledInMatch ? $"AI ({GetAiLabel(_activeAiDiff)})" : string.Empty);
    public string OpponentBadge => _isPvp ? "PVP" : (_isAiEnabledInMatch ? "AI" : string.Empty);

    public event Action<bool, TetrisClearedLineEvent, int, int>? LineClearVisual;
    public event Action<bool, TetrisLockEvent>? LockVisual;
    public event Action<bool, int, byte>? AttackBeamVisual;
    public event Action<bool, int>? GarbageFlashVisual;
    public event Action? LevelShiftVisual;
    public event Action? StageConfigChanged;
    public event Action? FocusStageRequested;

    public ICommand StartSoloCommand { get; }
    public ICommand InvitePeerCommand { get; }
    public ICommand CancelInviteCommand { get; }
    public ICommand LeaveMatchCommand { get; }
    public ICommand RematchCommand { get; }
    public ICommand TogglePauseCommand { get; }
    public ICommand PopOutWindowCommand { get; }
    public ICommand SetWidthCommand { get; }
    public ICommand SetLayoutRatioCommand { get; }
    public ICommand TestVfxCommand { get; }
    public ICommand RefreshStatsCommand { get; }

    public GamesViewModel(LanMessengerEngine engine, MainViewModel host)
    {
        _engine = engine;
        _host = host;
        _dispatcher = WpfApp.Current.Dispatcher;

        _tickTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _tickTimer.Tick += OnGameTick;

        StartSoloCommand = new RelayCommand(_ => StartSoloOrAiMatch());
        InvitePeerCommand = new AsyncRelayCommand(p => InvitePeerAsync(p as PeerViewModel ?? SelectedOpponentPeer));
        CancelInviteCommand = new RelayCommand(_ => CancelOutgoingInvite());
        LeaveMatchCommand = new RelayCommand(_ => LeaveCurrentMatch(notifyRemote: true));
        RematchCommand = new RelayCommand(_ => RequestOrStartRematch());
        TogglePauseCommand = new RelayCommand(_ => TogglePause());
        PopOutWindowCommand = new RelayCommand(_ => TogglePopOutWindow());
        SetWidthCommand = new RelayCommand(p =>
        {
            if (p is int w) SelectedWidth = w;
            else if (p is string s && int.TryParse(s, out int pw)) SelectedWidth = pw;
        });
        SetLayoutRatioCommand = new RelayCommand(p =>
        {
            if (p is GameLayoutRatio r) SelectedLayoutRatio = r;
            else if (p is string s && Enum.TryParse<GameLayoutRatio>(s, out var pr)) SelectedLayoutRatio = pr;
        });
        TestVfxCommand = new RelayCommand(p =>
        {
            int lines = p is int n ? n : (p is string s && int.TryParse(s, out int pn) ? pn : 4);
            TriggerPreviewVfx(Math.Clamp(lines, 1, 4));
        });
        RefreshStatsCommand = new RelayCommand(_ => RefreshStats());

        _engine.GameInviteReceived += OnGameInviteReceived;
        _engine.GameAccepted += OnGameAccepted;
        _engine.GameRejected += OnGameRejected;
        _engine.GameStarted += OnGameStarted;
        _engine.GameStateSyncReceived += OnGameStateSyncReceived;
        _engine.GameAttackReceived += OnGameAttackReceived;
        _engine.GameEventReceived += OnGameEventReceived;
        _engine.GameRematchReceived += OnGameRematchReceived;
        _engine.GameLeaveReceived += OnGameLeaveReceived;

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        UpdateRematchButtonLabel();
        RefreshStats();
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(WidthOptions));
        OnPropertyChanged(nameof(AiDifficultyOptions));
        OnPropertyChanged(nameof(LayoutOptions));
        OnPropertyChanged(nameof(VfxPresetOptions));
        OnPropertyChanged(nameof(OpponentTitle));
        UpdateRematchButtonLabel();
    }

    public TetrisSnapshot? GetLocalSnapshot() => _cachedLocalSnap;
    public TetrisSnapshot? GetOpponentSnapshot() => _cachedRightSnap;

    public void RefreshStats()
    {
        try
        {
            StatsSummary = _engine.GetGameStats(nameof(GameKind.Tetris), SelectedWidth);
            var recent = _engine.GetRecentGameScores(nameof(GameKind.Tetris), SelectedWidth, 8);
            RecentScores.Clear();
            foreach (var r in recent) RecentScores.Add(r);
        }
        catch { }
    }

    public void StartSoloOrAiMatch()
    {
        if (_isPvp && IsInMatch)
            LeaveCurrentMatch(notifyRemote: true);

        _isPvp = false;
        _isAiEnabledInMatch = EnableAiPractice;
        _activeAiDiff = SelectedAiDifficulty;
        _activeOpponentId = null;
        _activeOpponentName = string.Empty;
        _activeMatchId = Guid.NewGuid().ToString("N");
        _activeBoardWidth = SelectedWidth;
        _activeStartLevel = SelectedStartLevel;
        _activeSeed = Random.Shared.Next(1, int.MaxValue);
        IsBrudpWarning = false;

        BeginMatch(_activeBoardWidth, 20, _activeStartLevel, _activeSeed, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2600);
    }

    public async Task InvitePeerAsync(PeerViewModel? peer)
    {
        if (peer is null)
        {
            StatusMessage = LocalizationService.Instance["Games.SelectPeerFirst"];
            return;
        }
        if (!peer.IsOnline)
        {
            StatusMessage = LocalizationService.Instance["Games.PeerOffline"];
            return;
        }

        string matchId = Guid.NewGuid().ToString("N");
        int seed = Random.Shared.Next(1, int.MaxValue);
        _activeMatchId = matchId;
        _activeOpponentId = peer.DeviceId;
        _activeOpponentName = peer.EffectiveName;
        _activeBoardWidth = SelectedWidth;
        _activeStartLevel = SelectedStartLevel;
        _activeSeed = seed;
        _isPvp = true;
        _isAiEnabledInMatch = false;
        IsBrudpWarning = peer.TransportMode == TransportMode.UdpBroadcast;

        SessionState = GameSessionState.WaitingInviteResponse;
        StatusMessage = LocalizationService.Instance.Format("Games.WaitingPeer", peer.EffectiveName);

        try
        {
            await _engine.SendGameInviteAsync(peer.DeviceId, new GameInvitePayload
            {
                MatchId = matchId,
                GameKind = nameof(GameKind.Tetris),
                BoardWidth = _activeBoardWidth,
                BoardHeight = 20,
                StartLevel = _activeStartLevel,
                Seed = seed
            });
        }
        catch (Exception ex)
        {
            SessionState = GameSessionState.Lobby;
            StatusMessage = ex.Message;
        }
    }

    private void CancelOutgoingInvite()
    {
        if (SessionState == GameSessionState.WaitingInviteResponse && _activeOpponentId is not null && _activeMatchId is not null)
        {
            _engine.SendGameLeave(_activeOpponentId, new GameLeavePayload { MatchId = _activeMatchId, Reason = "Cancelled" });
        }
        _activeMatchId = null;
        _activeOpponentId = null;
        SessionState = GameSessionState.Lobby;
        StatusMessage = string.Empty;
    }

    private void BeginMatch(int width, int height, int startLevel, int seed, long startUnixMs)
    {
        lock (_stateLock)
        {
            DetachEngineEvents();

            _localEngine = new TetrisEngine(new TetrisConfig(width, height, startLevel, seed));
            _localEngine.LinesCleared += OnLocalLinesCleared;
            _localEngine.PieceLocked += OnLocalPieceLocked;
            _localEngine.AttackGenerated += OnLocalAttackGenerated;
            _localEngine.GarbageApplied += OnLocalGarbageApplied;
            _localEngine.LevelChanged += OnLocalLevelChanged;
            _localEngine.GameOverTriggered += OnLocalGameOver;

            if (_isAiEnabledInMatch && !_isPvp)
            {
                _aiEngine = new TetrisEngine(new TetrisConfig(width, height, startLevel, seed ^ 0x51A7));
                _aiEngine.LinesCleared += OnAiLinesCleared;
                _aiEngine.PieceLocked += OnAiPieceLocked;
                _aiEngine.AttackGenerated += OnAiAttackGenerated;
                _aiEngine.GarbageApplied += OnAiGarbageApplied;
                _aiEngine.GameOverTriggered += OnAiGameOver;
                _aiPlayer = new TetrisAiPlayer(_aiEngine, _activeAiDiff);
                _aiPlayer.Reset();
            }
            else
            {
                _aiEngine = null;
                _aiPlayer = null;
            }

            _remoteSnapshot = _isPvp ? CreateEmptySnapshot(width, height) : null;
            _cachedLocalSnap = _localEngine.CreateSnapshot();
            _cachedRightSnap = _aiEngine?.CreateSnapshot() ?? _remoteSnapshot;
        }

        _matchRecorded = false;
        _rematchSent = false;
        _rematchReceived = false;
        UpdateRematchButtonLabel();
        IsPaused = false;
        LeftStatusOverlay = string.Empty;
        RightStatusOverlay = string.Empty;
        StatusMessage = string.Empty;
        ResetInputState();

        // Auto focus-self ratio when playing wide board vs opponent/AI so own board stays crisp & large
        if ((_isPvp || _isAiEnabledInMatch) && width >= (int)TetrisWidthPreset.Wide && SelectedLayoutRatio == GameLayoutRatio.Equal)
            SelectedLayoutRatio = GameLayoutRatio.FocusSelf;

        _pendingStartUnixMs = startUnixMs;
        double waitSec = Math.Max(0.4, (startUnixMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000.0);
        _countdownRemaining = Math.Min(3.2, waitSec);
        _syncAccumulatorMs = 0;

        OnPropertyChanged(nameof(OpponentTitle));
        OnPropertyChanged(nameof(OpponentBadge));
        OnPropertyChanged(nameof(ShowOpponentBoard));
        OnPropertyChanged(nameof(ShowPureSoloCard));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(IsPvpMatch));

        SessionState = GameSessionState.Countdown;
        SyncHudFromSnapshot(_cachedLocalSnap);
        StageConfigChanged?.Invoke();

        _stopwatch.Restart();
        _lastTickSec = 0;
        _tickTimer.Start();
        FocusStageRequested?.Invoke();
    }

    private void OnGameTick(object? sender, EventArgs e)
    {
        double now = _stopwatch.Elapsed.TotalSeconds;
        double deltaMs = Math.Clamp((now - _lastTickSec) * 1000.0, 0, 80);
        _lastTickSec = now;

        if (SessionState == GameSessionState.Countdown)
        {
            _countdownRemaining -= deltaMs / 1000.0;
            int ceil = (int)Math.Ceiling(_countdownRemaining);
            CenterOverlayText = ceil >= 1 ? ceil.ToString() : "GO!";
            if (_countdownRemaining <= 0)
            {
                CenterOverlayText = string.Empty;
                SessionState = GameSessionState.Playing;
                OnPropertyChanged(nameof(CanPause));
            }
            return;
        }

        if (SessionState != GameSessionState.Playing || IsPaused)
            return;

        if (_hitStopRemainingMs > 0)
        {
            _hitStopRemainingMs = Math.Max(0, _hitStopRemainingMs - deltaMs);
            return;
        }

        ProcessHeldKeys(deltaMs);

        TetrisSnapshot? localSnap;
        TetrisSnapshot? rightSnap;
        lock (_stateLock)
        {
            _localEngine?.Tick(deltaMs);
            _aiPlayer?.Tick(deltaMs);
            localSnap = _localEngine?.CreateSnapshot();
            rightSnap = _isAiEnabledInMatch ? _aiEngine?.CreateSnapshot() : _remoteSnapshot;
            _cachedLocalSnap = localSnap;
            _cachedRightSnap = rightSnap;
        }

        if (localSnap is not null)
            SyncHudFromSnapshot(localSnap);

        // Throttled state sync to remote peer during PvP (slower on BRUDP)
        if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null && localSnap is not null)
        {
            _syncAccumulatorMs += deltaMs;
            double intervalMs = IsBrudpWarning ? 220 : 95;
            if (_syncAccumulatorMs >= intervalMs)
            {
                _syncAccumulatorMs = 0;
                SendLocalSnapshotToRemote(localSnap);
            }
        }
    }

    private void ProcessHeldKeys(double deltaMs)
    {
        if (_localEngine is null || IsPaused || SessionState != GameSessionState.Playing) return;

        if (_horizDir != 0)
        {
            _horizRepeatMs += deltaMs;
            double threshold = _horizDasDone ? 32 : 145;
            if (_horizRepeatMs >= threshold)
            {
                _horizRepeatMs -= threshold;
                _horizDasDone = true;
                _localEngine.TryMove(_horizDir, 0);
            }
        }

        if (_keyDownHeld)
        {
            _softDropMs += deltaMs;
            while (_softDropMs >= 38)
            {
                _softDropMs -= 38;
                _localEngine.TryMove(0, 1, isSoftDrop: true);
            }
        }
    }

    public bool HandleKeyDown(Key key, bool isRepeat)
    {
        if (key == Key.Escape && IsInMatch)
        {
            LeaveCurrentMatch(notifyRemote: true);
            return true;
        }

        if (key == Key.P && CanPause && !isRepeat)
        {
            TogglePause();
            return true;
        }

        if (key == Key.Tab && ShowOpponentBoard && !isRepeat)
        {
            SelectedLayoutRatio = SelectedLayoutRatio switch
            {
                GameLayoutRatio.Equal => GameLayoutRatio.OpponentLarge,
                GameLayoutRatio.OpponentLarge => GameLayoutRatio.FocusSelf,
                GameLayoutRatio.FocusSelf => GameLayoutRatio.CompactOpponent,
                _ => GameLayoutRatio.Equal
            };
            return true;
        }

        if (SessionState != GameSessionState.Playing || IsPaused || _localEngine is null)
            return false;

        switch (key)
        {
            case Key.Left:
            case Key.A:
                if (!isRepeat)
                {
                    _keyLeftHeld = true;
                    _horizDir = -1;
                    _horizRepeatMs = 0;
                    _horizDasDone = false;
                    _localEngine.TryMove(-1, 0);
                }
                return true;
            case Key.Right:
            case Key.D:
                if (!isRepeat)
                {
                    _keyRightHeld = true;
                    _horizDir = 1;
                    _horizRepeatMs = 0;
                    _horizDasDone = false;
                    _localEngine.TryMove(1, 0);
                }
                return true;
            case Key.Down:
            case Key.S:
                if (!isRepeat)
                {
                    _keyDownHeld = true;
                    _softDropMs = 0;
                    _localEngine.TryMove(0, 1, isSoftDrop: true);
                }
                return true;
            case Key.Up:
            case Key.X:
            case Key.W:
                if (!isRepeat) _localEngine.TryRotate(+1);
                return true;
            case Key.Z:
                if (!isRepeat) _localEngine.TryRotate(-1);
                return true;
            case Key.Space:
                if (!isRepeat) _localEngine.HardDrop();
                return true;
            case Key.C:
            case Key.LeftShift:
            case Key.RightShift:
                if (!isRepeat) _localEngine.TryHold();
                return true;
            default:
                return false;
        }
    }

    public void HandleKeyUp(Key key)
    {
        switch (key)
        {
            case Key.Left:
            case Key.A:
                _keyLeftHeld = false;
                if (_keyRightHeld) { _horizDir = 1; _horizRepeatMs = 0; _horizDasDone = false; }
                else _horizDir = 0;
                break;
            case Key.Right:
            case Key.D:
                _keyRightHeld = false;
                if (_keyLeftHeld) { _horizDir = -1; _horizRepeatMs = 0; _horizDasDone = false; }
                else _horizDir = 0;
                break;
            case Key.Down:
            case Key.S:
                _keyDownHeld = false;
                _softDropMs = 0;
                break;
        }
    }

    private void ResetInputState()
    {
        _keyLeftHeld = _keyRightHeld = _keyDownHeld = false;
        _horizDir = 0;
        _horizRepeatMs = 0;
        _horizDasDone = false;
        _softDropMs = 0;
    }

    public void TogglePause()
    {
        if (!CanPause || _localEngine is null) return;
        IsPaused = !IsPaused;
        _localEngine.IsPaused = IsPaused;
        if (_aiEngine is not null) _aiEngine.IsPaused = IsPaused;
        LeftStatusOverlay = IsPaused ? LocalizationService.Instance["Games.Paused"] : string.Empty;
        if (!IsPaused) FocusStageRequested?.Invoke();
    }

    private void OnLocalLinesCleared(TetrisClearedLineEvent ev)
    {
        LineClearVisual?.Invoke(true, ev, _activeBoardWidth, 20);
        if (EnableHitStop && !_isPvp && ev.LineCount >= 2)
        {
            double baseMs = ev.LineCount switch { 2 => 28, 3 => 48, _ => 75 };
            _hitStopRemainingMs = Math.Max(_hitStopRemainingMs, baseMs * Math.Clamp(VfxIntensity, 0.5, 1.35));
        }
        if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
        {
            _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
            {
                MatchId = _activeMatchId,
                EventType = "LineClear",
                Value = ev.LineCount
            });
        }
    }

    private void TriggerPreviewVfx(int lines)
    {
        int w = _activeBoardWidth > 0 ? _activeBoardWidth : SelectedWidth;
        var rows = new int[lines];
        var colors = new byte[lines][];
        int startRow = 12 - lines / 2;
        for (int i = 0; i < lines; i++)
        {
            rows[i] = Math.Clamp(startRow + i, 0, 19);
            colors[i] = new byte[w];
            for (int x = 0; x < w; x++)
                colors[i][x] = (byte)(((x + i) % 7) + 1);
        }
        var ev = new TetrisClearedLineEvent(rows, colors, lines >= 4 ? 2 : Math.Max(0, lines - 1), lines, lines);
        LineClearVisual?.Invoke(true, ev, w, 20);
        if (ShowOpponentBoard && lines >= 1)
            AttackBeamVisual?.Invoke(true, lines, (byte)((lines % 7) + 1));
    }

    private void OnLocalPieceLocked(TetrisLockEvent ev) => LockVisual?.Invoke(true, ev);

    private void OnLocalAttackGenerated(int lines, byte colorId)
    {
        if (_isAiEnabledInMatch && _aiEngine is not null)
        {
            AttackBeamVisual?.Invoke(true, lines, colorId);
            _aiEngine.ReceiveGarbage(lines);
        }
        else if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
        {
            AttackBeamVisual?.Invoke(true, lines, colorId);
            _engine.SendGameAttack(_activeOpponentId, new GameAttackPayload
            {
                MatchId = _activeMatchId,
                Lines = lines,
                AccentColorId = colorId,
                Combo = Math.Max(0, _localEngine?.Combo ?? 0)
            });
        }
    }

    private void OnLocalGarbageApplied(int lines) => GarbageFlashVisual?.Invoke(true, lines);

    private void OnLocalLevelChanged(int newLevel) => LevelShiftVisual?.Invoke();

    private void OnLocalGameOver()
    {
        if (SessionState == GameSessionState.Ended) return;
        _aiEngine?.Stop();
        if (_localEngine is not null)
        {
            _cachedLocalSnap = _localEngine.CreateSnapshot();
            SyncHudFromSnapshot(_cachedLocalSnap);
        }

        if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
        {
            if (_cachedLocalSnap is not null) SendLocalSnapshotToRemote(_cachedLocalSnap);
            _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
            {
                MatchId = _activeMatchId,
                EventType = "GameOver",
                FinalScore = _localEngine?.Score ?? 0,
                FinalLines = _localEngine?.Lines ?? 0
            });
            FinishMatch(localWon: false);
        }
        else if (_isAiEnabledInMatch)
        {
            FinishMatch(localWon: false);
        }
        else
        {
            FinishMatch(localWon: true, isPureSolo: true);
        }
    }

    private void OnAiLinesCleared(TetrisClearedLineEvent ev)
        => LineClearVisual?.Invoke(false, ev, _activeBoardWidth, 20);

    private void OnAiPieceLocked(TetrisLockEvent ev) => LockVisual?.Invoke(false, ev);

    private void OnAiAttackGenerated(int lines, byte colorId)
    {
        AttackBeamVisual?.Invoke(false, lines, colorId);
        _localEngine?.ReceiveGarbage(lines);
    }

    private void OnAiGarbageApplied(int lines) => GarbageFlashVisual?.Invoke(false, lines);

    private void OnAiGameOver()
    {
        if (SessionState == GameSessionState.Ended) return;
        _localEngine?.Stop();
        if (_aiEngine is not null) _cachedRightSnap = _aiEngine.CreateSnapshot();
        FinishMatch(localWon: true);
    }

    private void FinishMatch(bool localWon, bool isPureSolo = false)
    {
        SessionState = GameSessionState.Ended;
        _tickTimer.Stop();
        CenterOverlayText = string.Empty;

        if (isPureSolo)
        {
            LeftStatusOverlay = "GAME OVER";
            RightStatusOverlay = string.Empty;
            StatusMessage = LocalizationService.Instance.Format("Games.SoloFinished", _localEngine?.Score ?? 0, _localEngine?.Lines ?? 0);
        }
        else if (localWon)
        {
            LeftStatusOverlay = LocalizationService.Instance["Games.YouWin"];
            RightStatusOverlay = LocalizationService.Instance["Games.OpponentLose"];
            StatusMessage = LocalizationService.Instance["Games.VictoryBanner"];
        }
        else
        {
            LeftStatusOverlay = LocalizationService.Instance["Games.YouLose"];
            RightStatusOverlay = LocalizationService.Instance["Games.OpponentWin"];
            StatusMessage = LocalizationService.Instance["Games.DefeatBanner"];
        }

        if (!_matchRecorded && _localEngine is not null)
        {
            _matchRecorded = true;
            string mode = _isPvp ? "Pvp" : (_isAiEnabledInMatch ? $"Ai{_activeAiDiff}" : "Solo");
            string? opp = _isPvp ? _activeOpponentName : (_isAiEnabledInMatch ? $"AI-{_activeAiDiff}" : null);
            try
            {
                _engine.RecordGameScore(
                    nameof(GameKind.Tetris),
                    _activeBoardWidth,
                    mode,
                    _localEngine.Score,
                    _localEngine.Lines,
                    _localEngine.Level,
                    !isPureSolo && localWon,
                    opp);
                RefreshStats();
            }
            catch { }
        }

        OnPropertyChanged(nameof(CanPause));
        UpdateRematchButtonLabel();
    }

    private void RequestOrStartRematch()
    {
        if (!_isPvp)
        {
            StartSoloOrAiMatch();
            return;
        }

        if (_activeOpponentId is null || _activeMatchId is null) return;

        if (_rematchReceived)
        {
            long startUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2600;
            _engine.SendGameStartAsync(_activeOpponentId, new GameStartPayload
            {
                MatchId = _activeMatchId,
                GameKind = nameof(GameKind.Tetris),
                BoardWidth = _activeBoardWidth,
                BoardHeight = 20,
                StartLevel = _activeStartLevel,
                Seed = _activeSeed,
                StartUnixMs = startUnix
            }).ConfigureAwait(false);
            BeginMatch(_activeBoardWidth, 20, _activeStartLevel, _activeSeed, startUnix);
            return;
        }

        if (_rematchSent) return;
        _rematchSent = true;
        string nextId = Guid.NewGuid().ToString("N");
        int nextSeed = Random.Shared.Next(1, int.MaxValue);
        _activeMatchId = nextId;
        _activeSeed = nextSeed;
        _engine.SendGameRematch(_activeOpponentId, new GameRematchPayload
        {
            MatchId = nextId,
            NewMatchId = nextId,
            Seed = nextSeed,
            BoardWidth = _activeBoardWidth,
            StartLevel = _activeStartLevel,
            IsAccept = false
        });
        UpdateRematchButtonLabel();
    }

    private void UpdateRematchButtonLabel()
    {
        var loc = LocalizationService.Instance;
        if (!_isPvp)
            RematchButtonText = loc["Games.PlayAgain"];
        else if (_rematchReceived)
            RematchButtonText = loc["Games.AcceptRematch"];
        else if (_rematchSent)
            RematchButtonText = loc["Games.RematchSent"];
        else
            RematchButtonText = loc["Games.Rematch"];
    }

    public void LeaveCurrentMatch(bool notifyRemote)
    {
        if (notifyRemote && _isPvp && _activeOpponentId is not null && _activeMatchId is not null)
        {
            _engine.SendGameLeave(_activeOpponentId, new GameLeavePayload { MatchId = _activeMatchId, Reason = "Left" });
        }

        _tickTimer.Stop();
        lock (_stateLock)
        {
            DetachEngineEvents();
            _localEngine?.Stop();
            _aiEngine?.Stop();
            _localEngine = null;
            _aiEngine = null;
            _aiPlayer = null;
            _remoteSnapshot = null;
            _cachedLocalSnap = null;
            _cachedRightSnap = null;
        }

        _activeMatchId = null;
        _activeOpponentId = null;
        _isPvp = false;
        _isAiEnabledInMatch = false;
        IsPaused = false;
        IsBrudpWarning = false;
        CenterOverlayText = string.Empty;
        LeftStatusOverlay = string.Empty;
        RightStatusOverlay = string.Empty;
        ResetInputState();
        SessionState = GameSessionState.Lobby;
        RefreshStats();
    }

    public void TogglePopOutWindow()
    {
        if (_poppedWindow is not null)
        {
            _poppedWindow.Close();
            return;
        }

        var win = new GameWindow(this);
        _poppedWindow = win;
        IsPoppedOut = true;
        win.Closed += (_, _) =>
        {
            _poppedWindow = null;
            IsPoppedOut = false;
            FocusStageRequested?.Invoke();
        };
        win.Show();
        win.Activate();
    }

    private void SyncHudFromSnapshot(TetrisSnapshot? snap)
    {
        if (snap is null) return;
        CurrentScore = snap.Score;
        CurrentLines = snap.Lines;
        CurrentLevel = snap.Level;
        CurrentCombo = snap.Combo;
        AttackSent = _localEngine?.TotalAttackSent ?? 0;
        HoldPiece = snap.HoldKind;
        Next1 = snap.NextQueue.Length > 0 ? snap.NextQueue[0] : TetrominoKind.None;
        Next2 = snap.NextQueue.Length > 1 ? snap.NextQueue[1] : TetrominoKind.None;
        Next3 = snap.NextQueue.Length > 2 ? snap.NextQueue[2] : TetrominoKind.None;
    }

    private void SendLocalSnapshotToRemote(TetrisSnapshot snap)
    {
        if (_activeOpponentId is null || _activeMatchId is null) return;
        _engine.SendGameStateSync(_activeOpponentId, new GameStateSyncPayload
        {
            MatchId = _activeMatchId,
            Width = snap.Width,
            Height = snap.Height,
            CellsBase64 = Convert.ToBase64String(snap.VisibleCells),
            ActiveKind = (int)(snap.Active?.Kind ?? TetrominoKind.None),
            ActiveRotation = snap.Active?.Rotation ?? 0,
            ActiveX = snap.Active?.X ?? 0,
            ActiveY = snap.Active?.Y ?? 0,
            GhostY = snap.Active?.GhostY ?? 0,
            HoldKind = (int)snap.HoldKind,
            Score = snap.Score,
            Lines = snap.Lines,
            Level = snap.Level,
            Combo = snap.Combo,
            PendingGarbage = snap.PendingGarbage,
            IsGameOver = snap.IsGameOver
        });
    }

    // ==================== Remote Network Handlers ====================

    private void OnGameInviteReceived(string peerId, GameInvitePayload invite)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            var peer = _host.Peers.FirstOrDefault(p => string.Equals(p.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
            string peerName = peer?.EffectiveName ?? peerId;

            if (_isPvp && SessionState is GameSessionState.Playing or GameSessionState.Countdown)
            {
                _engine.SendGameRejectAsync(peerId, new GameRejectPayload { MatchId = invite.MatchId, Reason = "Busy" }).ConfigureAwait(false);
                return;
            }

            _inviteToast?.Close();
            _inviteToast = new GameInviteToastWindow(
                peerName,
                peer?.Initials ?? "PL",
                invite.BoardWidth,
                accept =>
                {
                    _inviteToast = null;
                    if (accept)
                    {
                        _activeMatchId = invite.MatchId;
                        _activeOpponentId = peerId;
                        _activeOpponentName = peerName;
                        _activeBoardWidth = TetrisConfig.NormalizeWidth(invite.BoardWidth);
                        _activeStartLevel = Math.Clamp(invite.StartLevel, 1, 10);
                        _activeSeed = invite.Seed;
                        _isPvp = true;
                        _isAiEnabledInMatch = false;
                        IsBrudpWarning = peer?.TransportMode == TransportMode.UdpBroadcast;
                        _host.CurrentTab = NavTab.Games;

                        _ = _engine.SendGameAcceptAsync(peerId, new GameAcceptPayload
                        {
                            MatchId = invite.MatchId,
                            GameKind = invite.GameKind,
                            BoardWidth = _activeBoardWidth,
                            BoardHeight = invite.BoardHeight,
                            StartLevel = _activeStartLevel,
                            Seed = invite.Seed
                        });
                    }
                    else
                    {
                        _ = _engine.SendGameRejectAsync(peerId, new GameRejectPayload { MatchId = invite.MatchId, Reason = "Declined" });
                    }
                });
            _inviteToast.Show();
        });
    }

    private void OnGameAccepted(string peerId, GameAcceptPayload accept)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            if (!string.Equals(_activeMatchId, accept.MatchId, StringComparison.Ordinal))
                return;

            long startUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2800;
            _ = _engine.SendGameStartAsync(peerId, new GameStartPayload
            {
                MatchId = accept.MatchId,
                GameKind = accept.GameKind,
                BoardWidth = _activeBoardWidth,
                BoardHeight = 20,
                StartLevel = _activeStartLevel,
                Seed = _activeSeed,
                StartUnixMs = startUnix
            });

            BeginMatch(_activeBoardWidth, 20, _activeStartLevel, _activeSeed, startUnix);
        });
    }

    private void OnGameRejected(string peerId, GameRejectPayload reject)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            SessionState = GameSessionState.Lobby;
            _isPvp = false;
            _activeOpponentId = null;
            _activeMatchId = null;
            StatusMessage = reject.Reason == "Busy"
                ? LocalizationService.Instance["Games.PeerBusy"]
                : LocalizationService.Instance["Games.InviteDeclined"];
        });
    }

    private void OnGameStarted(string peerId, GameStartPayload start)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;

            _activeMatchId = start.MatchId;
            _activeBoardWidth = TetrisConfig.NormalizeWidth(start.BoardWidth);
            _activeStartLevel = Math.Clamp(start.StartLevel, 1, 10);
            _activeSeed = start.Seed;
            _isPvp = true;
            _isAiEnabledInMatch = false;
            _host.CurrentTab = NavTab.Games;
            BeginMatch(_activeBoardWidth, start.BoardHeight, _activeStartLevel, _activeSeed, start.StartUnixMs);
        });
    }

    private void OnGameStateSyncReceived(string peerId, GameStateSyncPayload sync)
    {
        if (_disposed || !_isPvp || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
            return;
        if (!string.Equals(_activeMatchId, sync.MatchId, StringComparison.Ordinal))
            return;

        try
        {
            byte[] cells = Convert.FromBase64String(sync.CellsBase64);
            int expected = sync.Width * sync.Height;
            if (cells.Length != expected) return;

            var active = sync.ActiveKind > 0
                ? new ActivePieceState((TetrominoKind)sync.ActiveKind, sync.ActiveRotation, sync.ActiveX, sync.ActiveY, sync.GhostY)
                : null;

            var snap = new TetrisSnapshot(
                sync.Width, sync.Height, cells, active, (TetrominoKind)sync.HoldKind,
                [], sync.Score, sync.Lines, sync.Level, sync.Combo, sync.PendingGarbage, sync.IsGameOver, false);

            lock (_stateLock)
            {
                _remoteSnapshot = snap;
                _cachedRightSnap = snap;
            }
        }
        catch { }
    }

    private void OnGameAttackReceived(string peerId, GameAttackPayload attack)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            if (!string.Equals(_activeMatchId, attack.MatchId, StringComparison.Ordinal))
                return;
            if (SessionState != GameSessionState.Playing || attack.Lines <= 0)
                return;

            AttackBeamVisual?.Invoke(false, attack.Lines, (byte)Math.Clamp(attack.AccentColorId, 1, 7));
            _localEngine?.ReceiveGarbage(attack.Lines);
        });
    }

    private void OnGameEventReceived(string peerId, GameEventPayload ge)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            if (!string.Equals(_activeMatchId, ge.MatchId, StringComparison.Ordinal))
                return;

            if (ge.EventType == "GameOver" && SessionState == GameSessionState.Playing)
            {
                _localEngine?.Stop();
                FinishMatch(localWon: true);
            }
        });
    }

    private void OnGameRematchReceived(string peerId, GameRematchPayload rematch)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;

            _rematchReceived = true;
            _activeMatchId = rematch.NewMatchId;
            _activeSeed = rematch.Seed;
            _activeBoardWidth = TetrisConfig.NormalizeWidth(rematch.BoardWidth);
            _activeStartLevel = Math.Clamp(rematch.StartLevel, 1, 10);
            StatusMessage = LocalizationService.Instance["Games.RematchRequested"];
            UpdateRematchButtonLabel();
        });
    }

    private void OnGameLeaveReceived(string peerId, GameLeavePayload leave)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;

            StatusMessage = LocalizationService.Instance["Games.OpponentLeft"];
            if (SessionState == GameSessionState.Playing)
            {
                _localEngine?.Stop();
                FinishMatch(localWon: true);
            }
            else if (SessionState == GameSessionState.WaitingInviteResponse)
            {
                SessionState = GameSessionState.Lobby;
            }
        });
    }

    private void DetachEngineEvents()
    {
        if (_localEngine is not null)
        {
            _localEngine.LinesCleared -= OnLocalLinesCleared;
            _localEngine.PieceLocked -= OnLocalPieceLocked;
            _localEngine.AttackGenerated -= OnLocalAttackGenerated;
            _localEngine.GarbageApplied -= OnLocalGarbageApplied;
            _localEngine.LevelChanged -= OnLocalLevelChanged;
            _localEngine.GameOverTriggered -= OnLocalGameOver;
        }
        if (_aiEngine is not null)
        {
            _aiEngine.LinesCleared -= OnAiLinesCleared;
            _aiEngine.PieceLocked -= OnAiPieceLocked;
            _aiEngine.AttackGenerated -= OnAiAttackGenerated;
            _aiEngine.GarbageApplied -= OnAiGarbageApplied;
            _aiEngine.GameOverTriggered -= OnAiGameOver;
        }
    }

    private static TetrisSnapshot CreateEmptySnapshot(int width, int height) =>
        new(width, height, new byte[width * height], null, TetrominoKind.None, [], 0, 0, 1, 0, 0, false, false);

    private static string GetAiLabel(TetrisAiDifficulty diff) => diff switch
    {
        TetrisAiDifficulty.Easy => LocalizationService.Instance["Games.AiEasy"],
        TetrisAiDifficulty.Medium => LocalizationService.Instance["Games.AiMedium"],
        TetrisAiDifficulty.Hard => LocalizationService.Instance["Games.AiHard"],
        _ => LocalizationService.Instance["Games.AiMaster"]
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tickTimer.Stop();
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _engine.GameInviteReceived -= OnGameInviteReceived;
        _engine.GameAccepted -= OnGameAccepted;
        _engine.GameRejected -= OnGameRejected;
        _engine.GameStarted -= OnGameStarted;
        _engine.GameStateSyncReceived -= OnGameStateSyncReceived;
        _engine.GameAttackReceived -= OnGameAttackReceived;
        _engine.GameEventReceived -= OnGameEventReceived;
        _engine.GameRematchReceived -= OnGameRematchReceived;
        _engine.GameLeaveReceived -= OnGameLeaveReceived;
        DetachEngineEvents();
        _inviteToast?.Close();
        _poppedWindow?.Close();
    }
}
