using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;
using AiLocalShare.App.Localization;
using AiLocalShare.App.Services;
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

public sealed record GameFpsOption(int Fps, string? LabelKey = null)
{
    public string Label => LabelKey is not null ? LocalizationService.Instance[LabelKey] : $"{Fps} FPS";
    public override string ToString() => Label;
}

public sealed record GameAiCountOption(int Count, string? LabelKey = null)
{
    public string Label => LabelKey is not null ? LocalizationService.Instance[LabelKey] : $"{Count} AI";
    public override string ToString() => Label;
}

public sealed record GameAttackTargetOption(GameAttackTargetMode Mode, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record GameGarbageModeOption(GameGarbageMode Mode, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record GameRngModeOption(PieceRngMode Mode, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed partial class GamesViewModel : ObservableObject, IDisposable
{
    private readonly LanMessengerEngine _engine;
    private readonly MainViewModel _host;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _tickTimer;
    private readonly Stopwatch _stopwatch = new();
    private readonly object _stateLock = new();

    private const int MaxOpponentSlots = 3;

    private TetrisEngine? _localEngine;
    private TetrisEngine? _aiEngine;
    private TetrisAiPlayer? _aiPlayer;
    private readonly TetrisEngine?[] _aiEngines = new TetrisEngine?[MaxOpponentSlots];
    private readonly TetrisAiPlayer?[] _aiPlayers = new TetrisAiPlayer?[MaxOpponentSlots];
    private readonly TetrisSnapshot?[] _cachedOppSnaps = new TetrisSnapshot?[MaxOpponentSlots];
    private readonly int[] _oppRanks = new int[MaxOpponentSlots];
    private readonly string[] _oppNames = ["AI-1", "AI-2", "AI-3"];
    private readonly Action<TetrisClearedLineEvent>?[] _aiLinesHandlers = new Action<TetrisClearedLineEvent>?[MaxOpponentSlots];
    private readonly Action<TetrisLockEvent>?[] _aiLockHandlers = new Action<TetrisLockEvent>?[MaxOpponentSlots];
    private readonly Action<int, byte>?[] _aiAttackHandlers = new Action<int, byte>?[MaxOpponentSlots];
    private readonly Action<TetrisShiftEvent>?[] _aiShiftHandlers = new Action<TetrisShiftEvent>?[MaxOpponentSlots];
    private readonly Action<int>?[] _aiGarbageHandlers = new Action<int>?[MaxOpponentSlots];
    private readonly Action?[] _aiGameOverHandlers = new Action?[MaxOpponentSlots];
    private int _activeOpponentCount;
    private int _localRank;
    private TetrisAiPlayer? _autoPlayAiPlayer;
    private bool _usedLocalAutoPlay;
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
    private double _shiftFreezeRemainingMs;
    private long _pendingStartUnixMs;
    private readonly Random _hintRng = new(1);
    private AiMovePlan? _aiHintPlan;
    private TetrominoKind _aiHintPieceKind;
    private TetrominoKind _aiHintSourceActiveKind;
    private bool _aiHintCanHoldState;
    private TetrominoKind _aiHintHoldKindState;
    private bool _aiSuggestHold;
    private TetrominoKind _aiSuggestHoldKind;
    private double _aiSuggestHoldDelta;
    private PieceRngMode _activeRngMode = PieceRngMode.DynamicDroughtBoost;
    private bool _activeSkillsEnabled = true;
    private bool _activeSpecialsEnabled = true;
    private bool _activeCascadeEnabled;
    private bool _activePartialClearEnabled;
    private int _activeMaxShiftCharges = 3;

    // Keyboard DAS / ARR state
    private bool _keyLeftHeld;
    private bool _keyRightHeld;
    private int _horizDir;
    private double _horizRepeatMs;
    private bool _horizDasDone;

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

    public GameRngModeOption[] RngModeOptions { get; } =
    [
        new(PieceRngMode.DynamicDroughtBoost, "Games.RngDynamic"),
        new(PieceRngMode.ClassicSevenBag, "Games.RngClassicBag")
    ];

    public GameFpsOption[] TargetFpsOptions { get; } =
    [
        new(30),
        new(60),
        new(90),
        new(120),
        new(144),
        new(0, "Games.FpsUnlimited")
    ];

    public GameAiCountOption[] TetrisAiCountOptions { get; } =
    [
        new(0, "Games.AiCount0"),
        new(1),
        new(2),
        new(3)
    ];

    public GameAttackTargetOption[] AttackTargetOptions { get; } =
    [
        new(GameAttackTargetMode.All, "Games.TargetAll"),
        new(GameAttackTargetMode.RandomAlive, "Games.TargetRandom"),
        new(GameAttackTargetMode.TopScore, "Games.TargetTopScore")
    ];

    public GameGarbageModeOption[] GarbageModeOptions { get; } =
    [
        new(GameGarbageMode.Colored, "Games.GarbageColored"),
        new(GameGarbageMode.Classic, "Games.GarbageClassic")
    ];

    public ObservableCollection<PeerViewModel> OnlinePeers => _host.Peers;
    public ObservableCollection<GameScoreRecord> RecentScores { get; } = [];

    private GameSessionState _sessionState = GameSessionState.Lobby;
    private bool _snakeRenderHooked;
    private TimeSpan _lastSnakeRenderTime = TimeSpan.MinValue;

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
                OnPropertyChanged(nameof(IsRoomWaitingOverlay));
                OnPropertyChanged(nameof(IsLegacyWaitingOverlay));
                OnPropertyChanged(nameof(IsMatchEnded));
                OnPropertyChanged(nameof(ShowOpponentBoard));
                OnPropertyChanged(nameof(ShowPureSoloCard));
                UpdateSnakeRenderClock();
            }
        }
    }

    private void UpdateSnakeRenderClock()
    {
        bool shouldHook = !_disposed
                          && _activeGameKind is GameKind.Tetris or GameKind.Puyo or GameKind.Columns or GameKind.Snake or GameKind.PinballBreakout
                          && SessionState is GameSessionState.Countdown or GameSessionState.Playing
                          && !IsPaused;
        if (shouldHook && !_snakeRenderHooked)
        {
            _tickTimer.Stop();
            _lastTickSec = _stopwatch.Elapsed.TotalSeconds;
            _lastSnakeRenderTime = TimeSpan.MinValue;
            System.Windows.Media.CompositionTarget.Rendering += OnSnakeRenderTick;
            _snakeRenderHooked = true;
        }
        else if (!shouldHook && _snakeRenderHooked)
        {
            System.Windows.Media.CompositionTarget.Rendering -= OnSnakeRenderTick;
            _snakeRenderHooked = false;
            if (!_disposed && !IsPaused && SessionState is GameSessionState.Countdown or GameSessionState.Playing)
                _tickTimer.Start();
        }
    }

    private void OnSnakeRenderTick(object? sender, EventArgs e)
    {
        if (e is System.Windows.Media.RenderingEventArgs re)
        {
            if (re.RenderingTime == _lastSnakeRenderTime) return;
            _lastSnakeRenderTime = re.RenderingTime;
        }
        if (_disposed || _activeGameKind is not (GameKind.Tetris or GameKind.Puyo or GameKind.Columns or GameKind.Snake or GameKind.PinballBreakout) || IsPaused
            || SessionState is not (GameSessionState.Countdown or GameSessionState.Playing))
        {
            UpdateSnakeRenderClock();
            return;
        }
        OnGameTick(sender, e);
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

    private int _selectedTetrisAiCount;
    public int SelectedTetrisAiCount
    {
        get => _selectedTetrisAiCount;
        set
        {
            int c = Math.Clamp(value, 0, MaxOpponentSlots);
            if (SetProperty(ref _selectedTetrisAiCount, c))
            {
                _enableAiPractice = c > 0;
                OnPropertyChanged(nameof(EnableAiPractice));
                OnPropertyChanged(nameof(IsTetrisAiEnabled));
                OnPropertyChanged(nameof(ShowAttackTargetInLobby));
            }
        }
    }

    public bool IsTetrisAiEnabled => _selectedTetrisAiCount > 0;

    private bool _enableAiPractice;
    public bool EnableAiPractice
    {
        get => _enableAiPractice;
        set
        {
            if (SetProperty(ref _enableAiPractice, value))
            {
                if (SelectedGameKind == GameKind.Tetris)
                {
                    int target = value ? Math.Max(1, _selectedTetrisAiCount) : 0;
                    if (SetProperty(ref _selectedTetrisAiCount, target, nameof(SelectedTetrisAiCount)))
                        OnPropertyChanged(nameof(IsTetrisAiEnabled));
                }
            }
        }
    }

    private bool _enableGarbageAttacks = true;
    public bool EnableGarbageAttacks
    {
        get => _enableGarbageAttacks;
        set
        {
            if (SetProperty(ref _enableGarbageAttacks, value))
            {
                OnPropertyChanged(nameof(ShowAttackTargetInLobby));
                OnPropertyChanged(nameof(ShowGarbageModeInLobby));
            }
        }
    }

    private GameGarbageMode _selectedGarbageMode = GameGarbageMode.Colored;
    public GameGarbageMode SelectedGarbageMode
    {
        get => _selectedGarbageMode;
        set => SetProperty(ref _selectedGarbageMode, value);
    }

    private bool _activeGarbageAttacksEnabled = true;
    private GameGarbageMode _activeGarbageMode = GameGarbageMode.Colored;

    public bool ShowAttackTargetInLobby => _enableGarbageAttacks && IsTetrisAiEnabled;
    public bool ShowGarbageModeInLobby => _enableGarbageAttacks && (IsPuyoSelected || IsColumnsSelected);

    private GameAttackTargetMode _selectedAttackTargetMode = GameAttackTargetMode.All;
    public GameAttackTargetMode SelectedAttackTargetMode
    {
        get => _selectedAttackTargetMode;
        set => SetProperty(ref _selectedAttackTargetMode, value);
    }

    public bool ShowAttackTargetSelector => IsInMatch && _activeGameKind is GameKind.Tetris or GameKind.Puyo or GameKind.Columns && (!_isPvp || (_isMultiPeerRoom && _isRoomHost)) && ActiveTetrisParticipantCount >= 3 && _activeGarbageAttacksEnabled;
    public int ActiveTetrisParticipantCount => _isMultiPeerRoom ? Math.Max(2, _room.GetActiveParticipants().Count) : (_isPvp ? 2 : 1 + _activeOpponentCount);
    public int ActivePuyoParticipantCount => _isMultiPeerRoom ? Math.Max(2, _room.GetActiveParticipants().Count) : (_isPvp ? 2 : 1 + _activeOpponentCount);
    public int ActiveColumnsParticipantCount => _isMultiPeerRoom ? Math.Max(2, _room.GetActiveParticipants().Count) : (_isPvp ? 2 : 1 + _activeOpponentCount);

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

    private int _selectedTargetFps = 60;
    public int SelectedTargetFps
    {
        get => _selectedTargetFps;
        set
        {
            int norm = value <= 0 ? 0 : Math.Clamp(value, 15, 240);
            if (SetProperty(ref _selectedTargetFps, norm))
                StageConfigChanged?.Invoke();
        }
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

    public bool EnableGameAudio
    {
        get => GameSynthAudio.Instance.Enabled;
        set
        {
            if (GameSynthAudio.Instance.Enabled != value)
            {
                GameSynthAudio.Instance.Enabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AudioToggleLabel));
            }
        }
    }
    public string AudioToggleLabel => EnableGameAudio ? "🔊 SFX" : "🔇 MUTE";

    // Gameplay Enhancement Settings
    private PieceRngMode _selectedRngMode = PieceRngMode.DynamicDroughtBoost;
    public PieceRngMode SelectedRngMode
    {
        get => _selectedRngMode;
        set => SetProperty(ref _selectedRngMode, value);
    }

    private bool _enableSkillsAndZone = true;
    public bool EnableSkillsAndZone
    {
        get => _enableSkillsAndZone;
        set => SetProperty(ref _enableSkillsAndZone, value);
    }

    private bool _enableSpecialBlocks = true;
    public bool EnableSpecialBlocks
    {
        get => _enableSpecialBlocks;
        set => SetProperty(ref _enableSpecialBlocks, value);
    }

    private bool _enableCascadeGravity;
    public bool EnableCascadeGravity
    {
        get => _enableCascadeGravity;
        set => SetProperty(ref _enableCascadeGravity, value);
    }

    private bool _enablePartialClear;
    public bool EnablePartialClear
    {
        get => _enablePartialClear;
        set => SetProperty(ref _enablePartialClear, value);
    }

    private int _selectedShiftCharges = 3;
    public int SelectedShiftCharges
    {
        get => _selectedShiftCharges;
        set => SetProperty(ref _selectedShiftCharges, Math.Clamp(value, 0, 99));
    }

    private bool _enableLocalAiPlay;
    public bool EnableLocalAiPlay
    {
        get => _enableLocalAiPlay;
        set
        {
            if (SetProperty(ref _enableLocalAiPlay, value))
            {
                if (value && SessionState is GameSessionState.Playing or GameSessionState.Countdown)
                {
                    _usedLocalAutoPlay = true;
                    _autoPlayAiPlayer?.Reset();
                }
                OnPropertyChanged(nameof(LocalTitle));
                StageConfigChanged?.Invoke();
            }
        }
    }

    private TetrisAiDifficulty _localAiPlayDifficulty = TetrisAiDifficulty.Hard;
    public TetrisAiDifficulty LocalAiPlayDifficulty
    {
        get => _localAiPlayDifficulty;
        set
        {
            if (SetProperty(ref _localAiPlayDifficulty, value))
            {
                if (_autoPlayAiPlayer is not null)
                    _autoPlayAiPlayer.Difficulty = value;
                OnPropertyChanged(nameof(LocalTitle));
                StageConfigChanged?.Invoke();
            }
        }
    }

    private bool _showAiHint;
    public bool ShowAiHint
    {
        get => _showAiHint;
        set
        {
            if (SetProperty(ref _showAiHint, value))
            {
                if (value) RecomputeAiHint();
                else ClearAiHint();
                StageConfigChanged?.Invoke();
            }
        }
    }

    public AiMovePlan? AiHintPlan => _aiHintPlan;
    public TetrominoKind AiHintPieceKind => _aiHintPieceKind;
    public TetrominoKind AiHintSourceActiveKind => _aiHintSourceActiveKind;
    public bool AiSuggestHold
    {
        get => _aiSuggestHold;
        private set => SetProperty(ref _aiSuggestHold, value);
    }
    public TetrominoKind AiSuggestHoldKind => _aiSuggestHoldKind;
    public double AiSuggestHoldDelta => _aiSuggestHoldDelta;

    private int _currentEnergy;
    public int CurrentEnergy
    {
        get => _currentEnergy;
        private set
        {
            if (SetProperty(ref _currentEnergy, value))
            {
                OnPropertyChanged(nameof(IsZoneReady));
                OnPropertyChanged(nameof(EnergyLabel));
                OnPropertyChanged(nameof(ZoneChargeFraction));
                OnPropertyChanged(nameof(CanUseClearBottom));
                OnPropertyChanged(nameof(CanUseSpeedSpike));
                OnPropertyChanged(nameof(CanUseBlindNext));
                OnPropertyChanged(nameof(CanUseLockHold));
            }
        }
    }
    public string EnergyLabel => IsZoneActive ? $"ZONE {_localEngine?.ZoneTimeRemainingSec ?? 0:0.0}s" : $"{CurrentEnergy}%";
    public double ZoneChargeFraction => IsZoneActive
        ? Math.Clamp((_localEngine?.ZoneTimeRemainingSec ?? 0) / TetrisEngine.ZoneDurationSec, 0, 1)
        : Math.Clamp(CurrentEnergy / 100.0, 0, 1);
    public bool IsZoneReady => _activeSkillsEnabled && CurrentEnergy >= 100 && !IsZoneActive;
    public bool CanUseClearBottom => _activeSkillsEnabled && CurrentEnergy >= 50 && SessionState == GameSessionState.Playing;
    public bool CanUseSpeedSpike => _activeSkillsEnabled && CurrentEnergy >= 40 && SessionState == GameSessionState.Playing && ShowOpponentBoard;
    public bool CanUseBlindNext => _activeSkillsEnabled && CurrentEnergy >= 35 && SessionState == GameSessionState.Playing && ShowOpponentBoard;
    public bool CanUseLockHold => _activeSkillsEnabled && CurrentEnergy >= 35 && SessionState == GameSessionState.Playing && ShowOpponentBoard;

    private bool _isShiftAvailable = true;
    public bool IsShiftAvailable
    {
        get => _isShiftAvailable;
        private set { if (SetProperty(ref _isShiftAvailable, value)) OnPropertyChanged(nameof(ShiftButtonText)); }
    }

    private int _shiftsRemaining = 3;
    public int ShiftsRemaining
    {
        get => _shiftsRemaining;
        private set
        {
            if (SetProperty(ref _shiftsRemaining, value))
            {
                IsShiftAvailable = value > 0;
                OnPropertyChanged(nameof(ShiftButtonText));
            }
        }
    }

    public string ShiftButtonText
    {
        get
        {
            if (ShiftsRemaining <= 0) return "✓ SHIFT 已用完";
            if (_activeMaxShiftCharges <= 3 && ShiftsRemaining <= 3)
            {
                int filled = ShiftsRemaining;
                int empty = Math.Max(0, _activeMaxShiftCharges - filled);
                return $"SHIFT [Q] {new string('●', filled)}{new string('○', empty)}";
            }
            return $"SHIFT [Q] ×{ShiftsRemaining}";
        }
    }

    private bool _isZoneActive;
    public bool IsZoneActive
    {
        get => _isZoneActive;
        private set { if (SetProperty(ref _isZoneActive, value)) { OnPropertyChanged(nameof(IsZoneReady)); OnPropertyChanged(nameof(EnergyLabel)); } }
    }

    private bool _isNextBlinded;
    public bool IsNextBlinded
    {
        get => _isNextBlinded;
        private set => SetProperty(ref _isNextBlinded, value);
    }

    public bool ShowSkillsToolbar => IsInMatch && _activeGameKind == GameKind.Tetris && _activeSkillsEnabled;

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
        private set
        {
            if (SetProperty(ref _isPaused, value))
                UpdateSnakeRenderClock();
        }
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

    public bool ShowOpponentBoard => IsInMatch && _activeGameKind is not (GameKind.Gomoku or GameKind.Snake or GameKind.Reversi or GameKind.DarkChess or GameKind.PinballBreakout) && (_isPvp || _isAiEnabledInMatch);
    public bool ShowPureSoloCard => IsInMatch && _activeGameKind == GameKind.Tetris && !_isPvp && !_isAiEnabledInMatch;
    public bool CanPause => SessionState == GameSessionState.Playing && !_isPvp && _activeGameKind is not (GameKind.Gomoku or GameKind.Reversi or GameKind.DarkChess);
    public bool IsPvpMatch => _isPvp;
    public string ActiveMatchRttText
    {
        get
        {
            if (!_isPvp) return string.Empty;
            if (_isMultiPeerRoom && _isRoomHost)
            {
                int maxRtt = 0;
                foreach (var s in _room.GetSlotsSnapshot())
                {
                    if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                    {
                        var p = _host.Peers.FirstOrDefault(x => string.Equals(x.DeviceId, s.DeviceId, StringComparison.OrdinalIgnoreCase));
                        if (p is not null && p.Model.RttMs > maxRtt) maxRtt = p.Model.RttMs;
                    }
                }
                return maxRtt > 0 ? $"LAN {maxRtt}ms" : "LAN";
            }
            var peer = _host.Peers.FirstOrDefault(x => string.Equals(x.DeviceId, _activeOpponentId, StringComparison.OrdinalIgnoreCase));
            return peer is not null && peer.Model.RttMs > 0 ? $"LAN {peer.Model.RttMs}ms" : "LAN";
        }
    }
    public string LocalTitle => EnableLocalAiPlay
        ? $"{_engine.Settings.DisplayName}  [AUTO · {GetAiLabel(LocalAiPlayDifficulty)}]"
        : _engine.Settings.DisplayName;
    public string OpponentTitle => _isPvp ? _activeOpponentName : (_isAiEnabledInMatch ? $"AI ({GetAiLabel(_activeAiDiff)})" : string.Empty);
    public string OpponentBadge => _isPvp ? "PVP" : (_isAiEnabledInMatch ? "AI" : string.Empty);

    public event Action<bool, TetrisClearedLineEvent, int, int>? LineClearVisual;
    public event Action<bool, TetrisLockEvent>? LockVisual;
    public event Action<bool, int, byte>? AttackBeamVisual;
    public event Action<bool, int>? GarbageFlashVisual;
    public event Action? LevelShiftVisual;
    public event Action<bool, TetrisShiftEvent>? ShiftVisual;
    public event Action<bool, string, System.Windows.Media.Color>? SkillBannerVisual;
    public event Action<int, TetrisClearedLineEvent, int, int>? SlotLineClearVisual;
    public event Action<int, TetrisLockEvent>? SlotLockVisual;
    public event Action<int, int, int, byte>? SlotAttackBeamVisual;
    public event Action<int, int>? SlotGarbageFlashVisual;
    public event Action<int, TetrisShiftEvent>? SlotShiftVisual;
    public event Action<int, string, System.Windows.Media.Color>? SlotBannerVisual;
    public event Action? StageConfigChanged;
    public event Action? FocusStageRequested;
    public event Action? VictoryCelebrationVisual;
    public event Action<int>? BoardKoShatterVisual;
    public event Action? RematchPromptVisual;

    public bool ShowRematchBanner => IsMatchEnded && _isPvp && (_rematchReceived || _rematchSent);
    public bool IsRematchPromptFromOpponent => IsMatchEnded && _isPvp && _rematchReceived;
    public string RematchBannerTitle => _rematchReceived
        ? LocalizationService.Instance["Games.RematchRequested"]
        : LocalizationService.Instance["Games.RematchSent"];

    public TetrisSnapshot? GetTetrisSlotSnapshot(int slot)
    {
        if (slot == 0) return _cachedLocalSnap;
        if (_isPvp && !_isMultiPeerRoom) return slot == 1 ? _remoteSnapshot : null;
        int idx = slot - 1;
        return idx >= 0 && idx < MaxOpponentSlots ? _cachedOppSnaps[idx] : null;
    }

    public string GetTetrisSlotTitle(int slot)
    {
        if (slot == 0) return LocalTitle;
        if (_isMultiPeerRoom)
        {
            int idx = slot - 1;
            return idx >= 0 && idx < 3 ? _roomOppTitles[idx] : string.Empty;
        }
        if (_isPvp) return slot == 1 ? _activeOpponentName : string.Empty;
        int aIdx = slot - 1;
        if (aIdx < 0 || aIdx >= _activeOpponentCount) return string.Empty;
        return $"{_oppNames[aIdx]} ({GetAiLabel(_activeAiDiff)})";
    }

    public string GetTetrisSlotBadge(int slot)
    {
        if (slot == 0) return _localRank > 0 ? $"#{_localRank}" : string.Empty;
        if (_isMultiPeerRoom)
        {
            int idx = slot - 1;
            if (idx < 0 || idx >= 3) return string.Empty;
            return _oppRanks[idx] > 0 ? $"#{_oppRanks[idx]}" : "PVP";
        }
        if (_isPvp) return slot == 1 ? "PVP" : string.Empty;
        int aIdx = slot - 1;
        if (aIdx < 0 || aIdx >= _activeOpponentCount) return string.Empty;
        return _oppRanks[aIdx] > 0 ? $"#{_oppRanks[aIdx]}" : "AI";
    }

    public string GetTetrisSlotOverlay(int slot)
    {
        if (slot == 0) return LeftStatusOverlay;
        if (_isPvp && !_isMultiPeerRoom) return slot == 1 ? RightStatusOverlay : string.Empty;
        int idx = slot - 1;
        if (idx < 0 || idx >= MaxOpponentSlots) return string.Empty;
        if (_oppRanks[idx] > 0)
            return LocalizationService.Instance.Format("Games.KoRankBadge", _oppRanks[idx]);
        return string.Empty;
    }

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
    public ICommand TriggerShiftCommand { get; }
    public ICommand TriggerZoneCommand { get; }
    public ICommand TriggerSkillCommand { get; }
    public ICommand ToggleAiHintCommand { get; }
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
        InvitePeerCommand = new AsyncRelayCommand(p => InviteSelectedPeersAsync(p as PeerViewModel ?? SelectedOpponentPeer));
        CancelInviteCommand = new RelayCommand(_ => CancelOutgoingInvite());
        InitRoomCommands();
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
        TriggerShiftCommand = new RelayCommand(_ => ExecuteLocalShift());
        TriggerZoneCommand = new RelayCommand(_ => ExecuteLocalZone());
        TriggerSkillCommand = new RelayCommand(p =>
        {
            if (p is GameSkillKind sk) ExecuteLocalSkill(sk);
            else if (p is string s && Enum.TryParse<GameSkillKind>(s, out var parsed)) ExecuteLocalSkill(parsed);
        });
        ToggleAiHintCommand = new RelayCommand(_ => ShowAiHint = !ShowAiHint);
        RefreshStatsCommand = new RelayCommand(_ => RefreshStats());
        InitMultiGameCommands();

        _engine.GameInviteReceived += OnGameInviteReceived;
        _engine.GameAccepted += OnGameAccepted;
        _engine.GameRejected += OnGameRejected;
        _engine.GameStarted += OnGameStarted;
        _engine.GameStateSyncReceived += OnGameStateSyncReceived;
        _engine.GameAttackReceived += OnGameAttackReceived;
        _engine.GameEventReceived += OnGameEventReceived;
        _engine.GameRematchReceived += OnGameRematchReceived;
        _engine.GameLeaveReceived += OnGameLeaveReceived;
        _engine.GameRoomUpdateReceived += OnGameRoomUpdateReceived;
        _engine.PeerUpdated += OnPeerUpdatedForRoom;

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
        OnPropertyChanged(nameof(RngModeOptions));
        OnPropertyChanged(nameof(ColumnsBoardPresets));
        OnPropertyChanged(nameof(ColumnsShapeModes));
        OnPropertyChanged(nameof(GomokuSideOptions));
        OnPropertyChanged(nameof(DarkChessOrderOptions));
        OnPropertyChanged(nameof(SnakeBoardPresets));
        OnPropertyChanged(nameof(OpponentTitle));
        OnPropertyChanged(nameof(SelectedGameTitle));
        OnPropertyChanged(nameof(SelectedGameDesc));
        OnPropertyChanged(nameof(PvpPanelTitle));
        OnPropertyChanged(nameof(PvpPanelHint));
        OnPropertyChanged(nameof(InviteActionButtonText));
        OnPropertyChanged(nameof(ActiveControlsHint));
        OnPropertyChanged(nameof(ActiveControlsMini));
        UpdateRematchButtonLabel();
    }

    public TetrisSnapshot? GetLocalSnapshot() => _cachedLocalSnap;
    public TetrisSnapshot? GetOpponentSnapshot() => _cachedRightSnap;

    public void RefreshStats()
    {
        try
        {
            string gk = SelectedGameKind.ToProtocolName();
            int bw = GetActiveStatsWidth();
            StatsSummary = _engine.GetGameStats(gk, bw);
            var recent = _engine.GetRecentGameScores(gk, bw, 8);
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
        _activeOpponentCount = SelectedGameKind is GameKind.Tetris or GameKind.Puyo or GameKind.Columns
            ? SelectedTetrisAiCount
            : (EnableAiPractice ? 1 : 0);
        _isAiEnabledInMatch = _activeOpponentCount > 0;
        _activeAiDiff = SelectedAiDifficulty;
        _activeOpponentId = null;
        _activeOpponentName = string.Empty;
        _activeMatchId = Guid.NewGuid().ToString("N");
        _activeBoardWidth = SelectedWidth;
        _activeStartLevel = SelectedStartLevel;
        _activeSeed = Random.Shared.Next(1, int.MaxValue);
        _activeRngMode = SelectedRngMode;
        _activeSkillsEnabled = EnableSkillsAndZone;
        _activeSpecialsEnabled = EnableSpecialBlocks;
        _activeCascadeEnabled = EnableCascadeGravity;
        _activePartialClearEnabled = EnablePartialClear && SelectedWidth >= 16;
        _activeMaxShiftCharges = SelectedShiftCharges;
        _activeGarbageAttacksEnabled = EnableGarbageAttacks;
        _activeGarbageMode = SelectedGarbageMode;
        IsBrudpWarning = false;

        if (SelectedGameKind != GameKind.Tetris)
        {
            _activeBoardWidth = GetActiveStatsWidth();
            BeginNewGameMatch(SelectedGameKind, _activeBoardWidth, SelectedStartLevel, _activeSeed, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2400, BuildCurrentExtraJson(forRecipient: false));
            return;
        }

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
        _activeGameKind = SelectedGameKind;
        _activeBoardWidth = GetActiveStatsWidth();
        _activeStartLevel = SelectedStartLevel;
        _activeSeed = seed;
        _activeRngMode = SelectedRngMode;
        _activeSkillsEnabled = EnableSkillsAndZone;
        _activeSpecialsEnabled = EnableSpecialBlocks;
        _activeCascadeEnabled = EnableCascadeGravity;
        _activePartialClearEnabled = EnablePartialClear && SelectedWidth >= 16;
        _activeMaxShiftCharges = SelectedShiftCharges;
        _activeGarbageAttacksEnabled = true;
        _activeGarbageMode = GameGarbageMode.Colored;
        _isPvp = true;
        _isAiEnabledInMatch = false;
        IsBrudpWarning = peer.TransportMode == TransportMode.UdpBroadcast;

        SessionState = GameSessionState.WaitingInviteResponse;
        StatusMessage = LocalizationService.Instance.Format("Games.WaitingPeer", peer.EffectiveName);
        StartInviteTimeoutWatchdog(matchId);

        try
        {
            await _engine.SendGameInviteAsync(peer.DeviceId, new GameInvitePayload
            {
                MatchId = matchId,
                GameKind = SelectedGameKind.ToProtocolName(),
                BoardWidth = _activeBoardWidth,
                BoardHeight = GetActiveBoardHeight(),
                StartLevel = _activeStartLevel,
                Seed = seed,
                RngMode = (int)_activeRngMode,
                EnableSkillsAndZone = _activeSkillsEnabled,
                EnableSpecialBlocks = _activeSpecialsEnabled,
                EnableCascadeGravity = _activeCascadeEnabled,
                EnablePartialClear = _activePartialClearEnabled,
                MaxShiftCharges = _activeMaxShiftCharges,
                ExtraJson = BuildCurrentExtraJson(forRecipient: true)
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
        if (_isMultiPeerRoom)
        {
            foreach (var s in _room.GetSlotsSnapshot())
                if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && _activeMatchId is not null)
                    _engine.SendGameLeave(s.DeviceId, new GameLeavePayload { MatchId = _activeMatchId, RoomId = _activeRoomId, SlotIndex = (byte)s.GlobalSlot, Reason = "Cancelled" });
            ResetMultiPeerRoom();
        }
        else if (SessionState == GameSessionState.WaitingInviteResponse && _activeOpponentId is not null && _activeMatchId is not null)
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
        _activeGameKind = GameKind.Tetris;
        lock (_stateLock)
        {
            DetachEngineEvents();
            DetachMultiGameEvents();
            _gomokuEngine = null;
            _puyoEngine = null; _puyoAiEngine = null; _puyoAiPlayer = null;
            _columnsEngine = null; _columnsAiEngine = null; _columnsAiPlayer = null;
            _snakeEngine?.Stop(); _snakeEngine = null; _cachedSnakeSnap = null;
            _g2048Engine = null; _g2048AiEngine = null; _g2048AiPlayer = null; _g2048AutoPlay = null;
            _cached2048Left = null; _cached2048Right = null; _remote2048Snap = null;

            var cfg = new TetrisConfig(
                width, height, startLevel, seed,
                _activeRngMode, _activeSkillsEnabled, _activeSpecialsEnabled,
                _activeCascadeEnabled, _activePartialClearEnabled, _activeMaxShiftCharges);
            _localEngine = new TetrisEngine(cfg);
            _autoPlayAiPlayer = new TetrisAiPlayer(_localEngine, LocalAiPlayDifficulty);
            _autoPlayAiPlayer.Reset();
            _usedLocalAutoPlay = EnableLocalAiPlay;
            _localEngine.LinesCleared += OnLocalLinesCleared;
            _localEngine.PieceLocked += OnLocalPieceLocked;
            _localEngine.AttackGenerated += OnLocalAttackGenerated;
            _localEngine.SkillAttackTriggered += OnLocalSkillAttackTriggered;
            _localEngine.ShiftTriggered += OnLocalShiftTriggered;
            _localEngine.ZoneStateChanged += OnLocalZoneStateChanged;
            _localEngine.GarbageApplied += OnLocalGarbageApplied;
            _localEngine.LevelChanged += OnLocalLevelChanged;
            _localEngine.BoardChanged += OnLocalBoardChanged;
            _localEngine.GameOverTriggered += OnLocalGameOver;

            Array.Clear(_aiEngines);
            Array.Clear(_aiPlayers);
            Array.Clear(_cachedOppSnaps);
            Array.Clear(_oppRanks);
            _localRank = 0;

            if (_isPvp)
                _activeOpponentCount = 1;

            if (_isAiEnabledInMatch && !_isPvp)
            {
                int count = Math.Clamp(_activeOpponentCount, 1, MaxOpponentSlots);
                for (int i = 0; i < count; i++)
                {
                    int slotIdx = i;
                    int visualSlot = i + 1;
                    var aiCfg = cfg with { Seed = seed ^ (0x51A7 + i * 0x1337) };
                    var eng = new TetrisEngine(aiCfg);
                    Action<TetrisClearedLineEvent> linesH = ev =>
                    {
                        if (slotIdx == 0) LineClearVisual?.Invoke(false, ev, _activeBoardWidth, 20);
                        SlotLineClearVisual?.Invoke(visualSlot, ev, _activeBoardWidth, 20);
                    };
                    Action<TetrisLockEvent> lockH = ev =>
                    {
                        if (slotIdx == 0) LockVisual?.Invoke(false, ev);
                        SlotLockVisual?.Invoke(visualSlot, ev);
                    };
                    Action<int, byte> atkH = (lines, colorId) => RouteAttack(visualSlot, lines, colorId);
                    Action<TetrisShiftEvent> shiftH = ev =>
                    {
                        if (slotIdx == 0) ShiftVisual?.Invoke(false, ev);
                        SlotShiftVisual?.Invoke(visualSlot, ev);
                        SlotBannerVisual?.Invoke(visualSlot, "SHIFT!", System.Windows.Media.Color.FromRgb(0, 245, 255));
                    };
                    Action<int> garbH = lines =>
                    {
                        if (slotIdx == 0) GarbageFlashVisual?.Invoke(false, lines);
                        SlotGarbageFlashVisual?.Invoke(visualSlot, lines);
                    };
                    Action overH = () => OnAiSlotGameOver(slotIdx);

                    eng.LinesCleared += linesH;
                    eng.PieceLocked += lockH;
                    eng.AttackGenerated += atkH;
                    eng.ShiftTriggered += shiftH;
                    eng.GarbageApplied += garbH;
                    eng.GameOverTriggered += overH;

                    _aiEngines[i] = eng;
                    _aiLinesHandlers[i] = linesH;
                    _aiLockHandlers[i] = lockH;
                    _aiAttackHandlers[i] = atkH;
                    _aiShiftHandlers[i] = shiftH;
                    _aiGarbageHandlers[i] = garbH;
                    _aiGameOverHandlers[i] = overH;

                    var aiP = new TetrisAiPlayer(eng, _activeAiDiff, seed ^ (0x2468 + i * 0x9E37), replanStaggerMs: 15 + i * 30);
                    aiP.Reset();
                    _aiPlayers[i] = aiP;
                    _cachedOppSnaps[i] = eng.CreateSnapshot();
                }

                _aiEngine = _aiEngines[0];
                _aiPlayer = _aiPlayers[0];
            }
            else
            {
                _aiEngine = null;
                _aiPlayer = null;
            }

            _remoteSnapshot = _isPvp ? CreateEmptySnapshot(width, height) : null;
            _cachedLocalSnap = _localEngine.CreateSnapshot();
            _cachedRightSnap = _aiEngine?.CreateSnapshot() ?? _remoteSnapshot;
            if (_isPvp)
            {
                int oppCount = _isMultiPeerRoom ? Math.Clamp(_room.GetActiveParticipants().Count - 1, 1, MaxOpponentSlots) : 1;
                for (int i = 0; i < oppCount; i++)
                    _cachedOppSnaps[i] = CreateEmptySnapshot(width, height);
            }
        }

        _shiftFreezeRemainingMs = 0;
        RecomputeAiHint();
        OnPropertyChanged(nameof(ShowSkillsToolbar));
        OnPropertyChanged(nameof(ShowAttackTargetSelector));
        OnPropertyChanged(nameof(ActiveTetrisParticipantCount));

        _matchRecorded = false;
        _rematchSent = false;
        _rematchReceived = false;
        UpdateRematchButtonLabel();
        IsPaused = false;
        LeftStatusOverlay = string.Empty;
        RightStatusOverlay = string.Empty;
        StatusMessage = string.Empty;
        _shiftFreezeRemainingMs = 0;
        ClearAiHint();
        ResetInputState();

        // 3~4 player matches (solo AI or LAN room) default to 1:1 Equal mode so the canvas picks the largest optimal grid/row!
        if (ActiveTetrisParticipantCount >= 3)
            SelectedLayoutRatio = GameLayoutRatio.Equal;
        else if ((_isPvp || _isAiEnabledInMatch) && width >= (int)TetrisWidthPreset.Wide && SelectedLayoutRatio == GameLayoutRatio.Equal)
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
        NotifyActiveStageVisibility();
        SyncHudFromSnapshot(_cachedLocalSnap);
        StageConfigChanged?.Invoke();

        _stopwatch.Restart();
        _lastTickSec = 0;
        if (!_snakeRenderHooked) _tickTimer.Start();
        FocusStageRequested?.Invoke();
    }

    private void OnGameTick(object? sender, EventArgs e)
    {
        // When Snake is active, CompositionTarget.Rendering drives ticks synchronously to eliminate WM_TIMER judder.
        if (_snakeRenderHooked && ReferenceEquals(sender, _tickTimer))
            return;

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

        if (_activeGameKind != GameKind.Tetris)
        {
            TickActiveMultiGame(deltaMs);
            TickHostRoomAiAndBroadcast(deltaMs);
            return;
        }

        // Never globally freeze simulation/AI during attacks; use brief local board shake & flash instead.

        if (_shiftFreezeRemainingMs > 0)
        {
            _shiftFreezeRemainingMs = Math.Max(0, _shiftFreezeRemainingMs - deltaMs);
            // Keep AI ticking smoothly while player watches Shift (never overwrite remote human slots in _isMultiPeerRoom!).
            if (_isAiEnabledInMatch && !_isPvp)
            {
                lock (_stateLock)
                {
                    for (int i = 0; i < _activeOpponentCount; i++)
                    {
                        if (_aiEngines[i] is { IsGameOver: false })
                            _aiPlayers[i]?.Tick(deltaMs);
                        _cachedOppSnaps[i] = _aiEngines[i]?.CreateSnapshot();
                    }
                    _cachedRightSnap = _cachedOppSnaps[0];
                }
            }
            TickHostRoomAiAndBroadcast(deltaMs);
            return;
        }

        ProcessHeldKeys(deltaMs);

        TetrisSnapshot? localSnap;
        TetrisSnapshot? rightSnap;
        lock (_stateLock)
        {
            if (EnableLocalAiPlay && _autoPlayAiPlayer is not null)
                _autoPlayAiPlayer.Tick(deltaMs);
            else
                _localEngine?.Tick(deltaMs);

            if (_isAiEnabledInMatch && !_isPvp)
            {
                for (int i = 0; i < _activeOpponentCount; i++)
                {
                    if (_aiEngines[i] is { IsGameOver: false })
                        _aiPlayers[i]?.Tick(deltaMs);
                    _cachedOppSnaps[i] = _aiEngines[i]?.CreateSnapshot();
                }
                rightSnap = _cachedOppSnaps[0];
            }
            else
            {
                rightSnap = _remoteSnapshot;
                if (_isPvp && !_isMultiPeerRoom) _cachedOppSnaps[0] = _remoteSnapshot;
            }

            localSnap = _localEngine?.CreateSnapshot();
            _cachedLocalSnap = localSnap;
            _cachedRightSnap = rightSnap;
        }

        if (localSnap is not null)
            SyncHudFromSnapshot(localSnap);

        TickHostRoomAiAndBroadcast(deltaMs);

        // Throttled state sync to remote peer(s) during PvP (slower on BRUDP)
        if (_isPvp && (_isMultiPeerRoom || _activeOpponentId is not null) && _activeMatchId is not null && localSnap is not null)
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

        // Soft drop is handled directly inside TetrisEngine.GetEffectiveGravityIntervalMs() for seamless smooth gliding.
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

        if (SessionState != GameSessionState.Playing || IsPaused)
            return false;

        if (_activeGameKind != GameKind.Tetris)
            return HandleMultiGameKeyDown(key, isRepeat);

        if (_localEngine is null)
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
                    _localEngine.SetSoftDrop(true);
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
            case Key.Q:
                if (!isRepeat) ExecuteLocalShift();
                return true;
            case Key.E:
                if (!isRepeat) ExecuteLocalZone();
                return true;
            case Key.H:
                if (!isRepeat) ShowAiHint = !ShowAiHint;
                return true;
            case Key.D1:
            case Key.NumPad1:
                if (!isRepeat) ExecuteLocalSkill(GameSkillKind.ClearBottom);
                return true;
            case Key.D2:
            case Key.NumPad2:
                if (!isRepeat) ExecuteLocalSkill(GameSkillKind.SpeedSpike);
                return true;
            case Key.D3:
            case Key.NumPad3:
                if (!isRepeat) ExecuteLocalSkill(GameSkillKind.BlindNext);
                return true;
            case Key.D4:
            case Key.NumPad4:
                if (!isRepeat) ExecuteLocalSkill(GameSkillKind.LockHold);
                return true;
            default:
                return false;
        }
    }

    public void HandleKeyUp(Key key)
    {
        HandleSnake360KeyUp(key);
        HandlePinballKeyUp(key);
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
                _localEngine?.SetSoftDrop(false);
                _puyoEngine?.SetSoftDrop(false);
                _columnsEngine?.SetSoftDrop(false);
                break;
        }
    }

    private void ResetInputState()
    {
        _keyLeftHeld = _keyRightHeld = false;
        _horizDir = 0;
        _horizRepeatMs = 0;
        _horizDasDone = false;
        _localEngine?.SetSoftDrop(false);
        _puyoEngine?.SetSoftDrop(false);
        _columnsEngine?.SetSoftDrop(false);
        ResetSnake360Input();
        ResetPinballInput();
    }

    public void TogglePause()
    {
        if (!CanPause) return;
        IsPaused = !IsPaused;
        if (IsPaused) ResetInputState();
        if (_localEngine is not null) { _localEngine.IsPaused = IsPaused; _cachedLocalSnap = _localEngine.CreateSnapshot(); }
        for (int i = 0; i < _aiEngines.Length; i++)
        {
            if (_aiEngines[i] is not null)
            {
                _aiEngines[i]!.IsPaused = IsPaused;
                _cachedOppSnaps[i] = _aiEngines[i]!.CreateSnapshot();
            }
        }
        _cachedRightSnap = _isAiEnabledInMatch ? _cachedOppSnaps[0] : _remoteSnapshot;
        if (_puyoEngine is not null) { _puyoEngine.IsPaused = IsPaused; _cachedPuyoLeft = _puyoEngine.CreateSnapshot(); }
        for (int i = 0; i < _puyoAiEngines.Length; i++)
        {
            if (_puyoAiEngines[i] is not null)
            {
                _puyoAiEngines[i]!.IsPaused = IsPaused;
                _cachedPuyoOpps[i] = _puyoAiEngines[i]!.CreateSnapshot();
            }
        }
        _cachedPuyoRight = _isAiEnabledInMatch ? _cachedPuyoOpps[0] : _remotePuyoSnap;
        if (_columnsEngine is not null) { _columnsEngine.IsPaused = IsPaused; _cachedColumnsLeft = _columnsEngine.CreateSnapshot(); }
        for (int i = 0; i < _columnsAiEngines.Length; i++)
        {
            if (_columnsAiEngines[i] is not null)
            {
                _columnsAiEngines[i]!.IsPaused = IsPaused;
                _cachedColumnsOpps[i] = _columnsAiEngines[i]!.CreateSnapshot();
            }
        }
        _cachedColumnsRight = _isAiEnabledInMatch ? _cachedColumnsOpps[0] : _remoteColumnsSnap;
        if (_snakeEngine is not null)
        {
            _snakeEngine.IsPaused = IsPaused;
            _cachedSnakeSnap = _snakeEngine.CreateSnapshot();
        }
        LeftStatusOverlay = IsPaused ? LocalizationService.Instance["Games.Paused"] : string.Empty;
        if (!IsPaused) FocusStageRequested?.Invoke();
    }

    private void ExecuteLocalShift()
    {
        if (SessionState != GameSessionState.Playing || IsPaused || _localEngine is null) return;
        var ev = _localEngine.TryShiftBoard();
        if (ev is null) return;
        _shiftFreezeRemainingMs = 1480;
        _cachedLocalSnap = _localEngine.CreateSnapshot();
        SyncHudFromSnapshot(_cachedLocalSnap);
    }

    private void ExecuteLocalZone()
    {
        if (SessionState != GameSessionState.Playing || IsPaused || _localEngine is null) return;
        _localEngine.TryActivateOrReleaseZone();
        _cachedLocalSnap = _localEngine.CreateSnapshot();
        SyncHudFromSnapshot(_cachedLocalSnap);
    }

    private void ExecuteLocalSkill(GameSkillKind skill)
    {
        if (SessionState != GameSessionState.Playing || IsPaused || _localEngine is null) return;
        if (skill != GameSkillKind.ClearBottom && !ShowOpponentBoard) return;
        _localEngine.TryUseSkill(skill);
        _cachedLocalSnap = _localEngine.CreateSnapshot();
        SyncHudFromSnapshot(_cachedLocalSnap);
    }

    private void OnLocalShiftTriggered(TetrisShiftEvent ev)
    {
        _shiftFreezeRemainingMs = 1480;
        ShiftVisual?.Invoke(true, ev);
        SkillBannerVisual?.Invoke(true, "SHIFT!", System.Windows.Media.Color.FromRgb(0, 245, 255));
        if (_isPvp && _activeMatchId is not null)
        {
            var payload = new GameEventPayload
            {
                MatchId = _activeMatchId,
                SlotIndex = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                EventType = "Shift",
                JsonData = JsonSerializer.Serialize(ev)
            };
            if (_isMultiPeerRoom && _isRoomHost) BroadcastRoomEventToOthers(null, payload);
            else if (_activeOpponentId is not null) _engine.SendGameEvent(_activeOpponentId, payload);
        }
    }

    private void OnAiShiftTriggered(TetrisShiftEvent ev)
    {
        ShiftVisual?.Invoke(false, ev);
        SkillBannerVisual?.Invoke(false, "SHIFT!", System.Windows.Media.Color.FromRgb(0, 245, 255));
    }

    private void OnLocalZoneStateChanged(bool isActive, int banked)
    {
        IsZoneActive = isActive;
        SkillBannerVisual?.Invoke(true, isActive ? "ZONE!" : $"ZONE ×{banked}!", System.Windows.Media.Color.FromRgb(255, 224, 80));
        StageConfigChanged?.Invoke();
    }

    private void OnLocalSkillAttackTriggered(GameSkillKind skill, double durationSec)
    {
        string banner = skill switch
        {
            GameSkillKind.SpeedSpike => "×3 SPEED →",
            GameSkillKind.BlindNext => "BLIND →",
            GameSkillKind.LockHold => "LOCK HOLD →",
            _ => string.Empty
        };
        if (!string.IsNullOrEmpty(banner))
        {
            if (_isAiEnabledInMatch && !_isPvp && _activeGarbageAttacksEnabled)
            {
                SkillBannerVisual?.Invoke(false, banner, System.Windows.Media.Color.FromRgb(255, 90, 120));
                foreach (int tgt in SelectAttackTargets(fromSlot: 0))
                {
                    SlotBannerVisual?.Invoke(tgt, banner, System.Windows.Media.Color.FromRgb(255, 90, 120));
                    _aiEngines[tgt - 1]?.ApplyDebuff(skill, durationSec);
                }
            }
        }

        if (_isPvp && _activeMatchId is not null)
        {
            if (_isMultiPeerRoom && _isRoomHost)
            {
                RouteMultiRoomSkillFromHost(0, skill, durationSec);
            }
            else if (_activeOpponentId is not null)
            {
                _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                {
                    MatchId = _activeMatchId,
                    SlotIndex = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                    EventType = "Skill",
                    Value = (int)skill,
                    DurationSec = durationSec
                });
            }
        }
    }

    private void OnLocalBoardChanged()
    {
        RecomputeAiHint();
    }

    private void ClearAiHint()
    {
        _aiHintPlan = null;
        _aiHintPieceKind = TetrominoKind.None;
        _aiHintSourceActiveKind = TetrominoKind.None;
        _aiHintCanHoldState = false;
        _aiHintHoldKindState = TetrominoKind.None;
        _aiSuggestHoldKind = TetrominoKind.None;
        _aiSuggestHoldDelta = 0;
        if (_aiSuggestHold)
            AiSuggestHold = false;
    }

    private void RecomputeAiHint()
    {
        if (!ShowAiHint || _localEngine is null || _localEngine.IsGameOver || _localEngine.ActiveKind == TetrominoKind.None)
        {
            ClearAiHint();
            StageConfigChanged?.Invoke();
            return;
        }

        // Always clear previous piece's hint before computing fresh recommendation
        ClearAiHint();

        try
        {
            bool canHold = _localEngine.CanHoldNow;
            // Board outline ALWAYS matches the currently falling piece 100% (allowHold: false)!
            var currentPlan = TetrisAiPlayer.ChooseBestMove(_localEngine, TetrisAiDifficulty.Master, _hintRng, allowHold: false, allowErrors: false);
            _aiHintPlan = currentPlan;
            _aiHintSourceActiveKind = _localEngine.ActiveKind;
            _aiHintPieceKind = _localEngine.ActiveKind;
            _aiHintCanHoldState = canHold;
            _aiHintHoldKindState = _localEngine.HoldKind;

            // Separately check if pressing Hold yields a noticeably stronger move
            if (canHold)
            {
                var withHoldPlan = TetrisAiPlayer.ChooseBestMove(_localEngine, TetrisAiDifficulty.Master, _hintRng, allowHold: true, allowErrors: false);
                if (withHoldPlan.UseHold && withHoldPlan.Score > currentPlan.Score + 0.15)
                {
                    _aiSuggestHoldKind = _localEngine.HoldKind != TetrominoKind.None
                        ? _localEngine.HoldKind
                        : _localEngine.GetNextQueue().FirstOrDefault();
                    _aiSuggestHoldDelta = withHoldPlan.Score - currentPlan.Score;
                    AiSuggestHold = true;
                }
            }

            StageConfigChanged?.Invoke();
        }
        catch { }
    }

    private void OnLocalLinesCleared(TetrisClearedLineEvent ev)
    {
        LineClearVisual?.Invoke(true, ev, _activeBoardWidth, 20);
        // Replaced global HitStop freeze with non-blocking local board shake/flash so all boards stay silky smooth.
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
        if (_activeGameKind == GameKind.Gomoku) { GomokuPreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.Puyo) { PuyoPreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.Columns) { ColumnsPreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.Snake) { SnakePreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.Game2048) { Game2048PreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.Reversi) { ReversiPreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.DarkChess) { DarkChessPreviewVfxVisual?.Invoke(lines); return; }
        if (_activeGameKind == GameKind.PinballBreakout) { PinballPreviewVfxVisual?.Invoke(lines); return; }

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

    private void OnLocalPieceLocked(TetrisLockEvent ev)
    {
        LockVisual?.Invoke(true, ev);
        SlotLockVisual?.Invoke(0, ev);
    }

    private List<int> SelectAttackTargets(int fromSlot)
    {
        var alive = new List<int>(4);
        if (fromSlot != 0 && _localEngine is { IsGameOver: false })
            alive.Add(0);
        for (int i = 0; i < _activeOpponentCount; i++)
        {
            int s = i + 1;
            if (s != fromSlot && _aiEngines[i] is { IsGameOver: false })
                alive.Add(s);
        }
        if (alive.Count == 0) return alive;

        switch (SelectedAttackTargetMode)
        {
            case GameAttackTargetMode.RandomAlive:
                return [alive[_hintRng.Next(alive.Count)]];
            case GameAttackTargetMode.TopScore:
            {
                int bestSlot = alive[0];
                int bestScore = int.MinValue;
                foreach (int s in alive)
                {
                    int sc = s == 0 ? (_localEngine?.Score ?? 0) : (_aiEngines[s - 1]?.Score ?? 0);
                    if (sc > bestScore) { bestScore = sc; bestSlot = s; }
                }
                return [bestSlot];
            }
            default:
                return alive;
        }
    }

    private void RouteAttack(int fromSlot, int lines, byte colorId)
    {
        if (lines <= 0 || !_activeGarbageAttacksEnabled) return;
        foreach (int targetSlot in SelectAttackTargets(fromSlot))
        {
            SlotAttackBeamVisual?.Invoke(fromSlot, targetSlot, lines, colorId);
            if (fromSlot == 0 && targetSlot == 1) AttackBeamVisual?.Invoke(true, lines, colorId);
            else if (fromSlot == 1 && targetSlot == 0) AttackBeamVisual?.Invoke(false, lines, colorId);

            if (targetSlot == 0)
                _localEngine?.ReceiveGarbage(lines);
            else
                _aiEngines[targetSlot - 1]?.ReceiveGarbage(lines);
        }
    }

    private void OnLocalAttackGenerated(int lines, byte colorId)
    {
        if (_isAiEnabledInMatch && !_isPvp)
        {
            RouteAttack(fromSlot: 0, lines, colorId);
        }
        else if (_isPvp && _activeMatchId is not null)
        {
            if (_isMultiPeerRoom && _isRoomHost)
            {
                RouteMultiRoomAttackFromHost(0, lines, colorId, Guid.NewGuid().ToString("N"));
            }
            else if (_activeOpponentId is not null)
            {
                if (!_activeGarbageAttacksEnabled) return;
                if (!_isMultiPeerRoom)
                {
                    AttackBeamVisual?.Invoke(true, lines, colorId);
                    SlotAttackBeamVisual?.Invoke(0, 1, lines, colorId);
                }
                _engine.SendGameAttack(_activeOpponentId, new GameAttackPayload
                {
                    MatchId = _activeMatchId,
                    AttackId = Guid.NewGuid().ToString("N"),
                    FromSlot = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                    Lines = lines,
                    AccentColorId = colorId,
                    Combo = Math.Max(0, _localEngine?.Combo ?? 0)
                });
            }
        }
    }

    private void OnLocalGarbageApplied(int lines)
    {
        GarbageFlashVisual?.Invoke(true, lines);
        SlotGarbageFlashVisual?.Invoke(0, lines);
    }

    private void OnLocalLevelChanged(int newLevel) => LevelShiftVisual?.Invoke();

    private int CountAliveParticipants()
    {
        int alive = _localEngine is { IsGameOver: false } ? 1 : 0;
        for (int i = 0; i < _activeOpponentCount; i++)
            if (_aiEngines[i] is { IsGameOver: false }) alive++;
        return alive;
    }

    private void OnLocalGameOver()
    {
        if (SessionState == GameSessionState.Ended) return;
        if (_localEngine is not null)
        {
            _cachedLocalSnap = _localEngine.CreateSnapshot();
            SyncHudFromSnapshot(_cachedLocalSnap);
        }

        if (_isMultiPeerRoom && _activeMatchId is not null)
        {
            if (_cachedLocalSnap is not null) SendLocalSnapshotToRemote(_cachedLocalSnap);
            if (_isRoomHost)
            {
                HandleRoomSlotEliminated(0, "KO");
                if (SessionState != GameSessionState.Ended)
                    LeftStatusOverlay = LocalizationService.Instance.Format("Games.KoRankBadge", Math.Max(1, _localRank));
                return;
            }
            if (_activeOpponentId is not null)
            {
                _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                {
                    MatchId = _activeMatchId,
                    SlotIndex = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                    EventType = "GameOver",
                    FinalScore = _localEngine?.Score ?? 0,
                    FinalLines = _localEngine?.Lines ?? 0
                });
            }
            LeftStatusOverlay = LocalizationService.Instance["Games.YouLose"];
            StageConfigChanged?.Invoke();
            return;
        }

        _localRank = _isPvp ? 2 : Math.Max(1, CountAliveParticipants() + 1);
        for (int i = 0; i < _aiEngines.Length; i++) _aiEngines[i]?.Stop();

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

    private void OnAiSlotGameOver(int slotIdx)
    {
        if (SessionState == GameSessionState.Ended) return;
        if (_oppRanks[slotIdx] == 0)
            _oppRanks[slotIdx] = Math.Max(2, CountAliveParticipants() + 1);
        _cachedOppSnaps[slotIdx] = _aiEngines[slotIdx]?.CreateSnapshot();
        if (slotIdx == 0) _cachedRightSnap = _cachedOppSnaps[0];
        BoardKoShatterVisual?.Invoke(slotIdx + 1);

        bool anyAiAlive = false;
        for (int i = 0; i < _activeOpponentCount; i++)
            if (_aiEngines[i] is { IsGameOver: false }) { anyAiAlive = true; break; }

        if (!anyAiAlive)
        {
            _localRank = 1;
            _localEngine?.Stop();
            FinishMatch(localWon: true);
        }
    }

    private void OnAiLinesCleared(TetrisClearedLineEvent ev)
    {
        LineClearVisual?.Invoke(false, ev, _activeBoardWidth, 20);
        SlotLineClearVisual?.Invoke(1, ev, _activeBoardWidth, 20);
    }

    private void OnAiPieceLocked(TetrisLockEvent ev)
    {
        LockVisual?.Invoke(false, ev);
        SlotLockVisual?.Invoke(1, ev);
    }

    private void OnAiAttackGenerated(int lines, byte colorId) => RouteAttack(1, lines, colorId);

    private void OnAiGarbageApplied(int lines)
    {
        GarbageFlashVisual?.Invoke(false, lines);
        SlotGarbageFlashVisual?.Invoke(1, lines);
    }

    private void OnAiGameOver() => OnAiSlotGameOver(0);

    private void FinishMatch(bool localWon, bool isPureSolo = false)
    {
        SessionState = GameSessionState.Ended;
        CancelInviteTimeoutWatchdog();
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
            LeftStatusOverlay = _activeOpponentCount >= 2
                ? LocalizationService.Instance.Format("Games.WinRankBadge", 1)
                : LocalizationService.Instance["Games.YouWin"];
            RightStatusOverlay = _activeOpponentCount >= 2 && _oppRanks[0] > 0
                ? LocalizationService.Instance.Format("Games.KoRankBadge", _oppRanks[0])
                : LocalizationService.Instance["Games.OpponentLose"];
            StatusMessage = LocalizationService.Instance["Games.VictoryBanner"];
            VictoryCelebrationVisual?.Invoke();
        }
        else
        {
            LeftStatusOverlay = _activeOpponentCount >= 2 && _localRank > 0
                ? LocalizationService.Instance.Format("Games.KoRankBadge", _localRank)
                : LocalizationService.Instance["Games.YouLose"];
            RightStatusOverlay = LocalizationService.Instance["Games.OpponentWin"];
            StatusMessage = LocalizationService.Instance["Games.DefeatBanner"];
            BoardKoShatterVisual?.Invoke(0);
        }

        if (!_matchRecorded && _localEngine is not null)
        {
            _matchRecorded = true;
            string aiTag = _activeOpponentCount > 1 ? $"{_activeOpponentCount}Ai{_activeAiDiff}" : $"Ai{_activeAiDiff}";
            string mode = _isPvp ? (_usedLocalAutoPlay ? "AutoPvp" : "Pvp")
                : (_isAiEnabledInMatch ? (_usedLocalAutoPlay ? $"Auto{aiTag}" : aiTag)
                : (_usedLocalAutoPlay ? "AutoSolo" : "Solo"));
            string? opp = _isPvp ? _activeOpponentName : (_isAiEnabledInMatch ? (_activeOpponentCount > 1 ? $"{_activeOpponentCount}×AI-{_activeAiDiff}" : $"AI-{_activeAiDiff}") : null);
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

        if (_isMultiPeerRoom)
        {
            if (_isRoomHost)
            {
                string nextMatchId = Guid.NewGuid().ToString("N");
                _room.ResetRanksForRematch(nextMatchId);
                _activeMatchId = nextMatchId;
                _activeSeed = Random.Shared.Next(1, int.MaxValue);
                StartMultiPeerRoomMatch();
                return;
            }
            if (_activeOpponentId is null || _rematchSent) return;
            _rematchSent = true;
            _engine.SendGameRematch(_activeOpponentId, new GameRematchPayload
            {
                MatchId = _activeMatchId ?? string.Empty,
                NewMatchId = _activeMatchId ?? string.Empty,
                Seed = _activeSeed,
                BoardWidth = _activeBoardWidth,
                StartLevel = _activeStartLevel,
                IsAccept = false
            });
            UpdateRematchButtonLabel();
            return;
        }

        if (_activeOpponentId is null || _activeMatchId is null) return;

        if (_rematchReceived)
        {
            StartAcceptedRematchNow();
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

    private void StartAcceptedRematchNow()
    {
        if (_activeOpponentId is null || _activeMatchId is null) return;
        if (_activeGameKind == GameKind.Gomoku) GomokuLocalIsBlack = GameMultiplayerPolicy.NextRematchLocalIsBlack(GomokuLocalIsBlack);
        else if (_activeGameKind == GameKind.Reversi) ReversiLocalIsBlack = GameMultiplayerPolicy.NextRematchLocalIsBlack(ReversiLocalIsBlack);
        else if (_activeGameKind == GameKind.DarkChess) DarkChessLocalMovesFirst = GameMultiplayerPolicy.NextRematchLocalIsBlack(DarkChessLocalMovesFirst);
        long startUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2400;
        string extra = BuildCurrentExtraJson(forRecipient: true);
        int bh = _activeGameKind switch { GameKind.Gomoku => _activeBoardWidth, GameKind.Puyo => 12, GameKind.Columns => _activeColumnsHeight, GameKind.Snake => _activeSnakeHeight, GameKind.Game2048 => _active2048Size, GameKind.Reversi => _activeReversiSize, GameKind.DarkChess => DarkChessEngine.Rows, GameKind.PinballBreakout => (int)PinballBreakoutEngine.ArenaHeight, _ => 20 };
        _engine.SendGameStartAsync(_activeOpponentId, new GameStartPayload
        {
            MatchId = _activeMatchId,
            GameKind = _activeGameKind.ToProtocolName(),
            BoardWidth = _activeBoardWidth,
            BoardHeight = bh,
            StartLevel = _activeStartLevel,
            Seed = _activeSeed,
            StartUnixMs = startUnix,
            RngMode = (int)_activeRngMode,
            EnableSkillsAndZone = _activeSkillsEnabled,
            EnableSpecialBlocks = _activeSpecialsEnabled,
            EnableCascadeGravity = _activeCascadeEnabled,
            EnablePartialClear = _activePartialClearEnabled,
            MaxShiftCharges = _activeMaxShiftCharges,
            ExtraJson = extra
        }).ConfigureAwait(false);
        if (_activeGameKind == GameKind.Tetris)
            BeginMatch(_activeBoardWidth, 20, _activeStartLevel, _activeSeed, startUnix);
        else
            BeginNewGameMatch(_activeGameKind, _activeBoardWidth, _activeStartLevel, _activeSeed, startUnix, BuildCurrentExtraJson(forRecipient: false));
    }

    private void UpdateRematchButtonLabel()
    {
        var loc = LocalizationService.Instance;
        if (!_isPvp)
            RematchButtonText = loc["Games.PlayAgain"];
        else if (_isMultiPeerRoom && _isRoomHost)
            RematchButtonText = loc["Games.PlayAgain"];
        else if (_rematchReceived)
            RematchButtonText = loc["Games.AcceptRematch"];
        else if (_rematchSent)
            RematchButtonText = loc["Games.RematchSent"];
        else
            RematchButtonText = loc["Games.Rematch"];

        OnPropertyChanged(nameof(ShowRematchBanner));
        OnPropertyChanged(nameof(IsRematchPromptFromOpponent));
        OnPropertyChanged(nameof(RematchBannerTitle));
    }

    public void LeaveCurrentMatch(bool notifyRemote)
    {
        if (notifyRemote && _isPvp && _activeMatchId is not null)
        {
            if (_isMultiPeerRoom && _isRoomHost)
            {
                foreach (var s in _room.GetSlotsSnapshot())
                    if (s.GlobalSlot > 0 && !s.IsAi && !string.IsNullOrEmpty(s.DeviceId) && s.State is "Ready" or "KO")
                        _engine.SendGameLeave(s.DeviceId, new GameLeavePayload { MatchId = _activeMatchId, RoomId = _activeRoomId, SlotIndex = (byte)s.GlobalSlot, Reason = "Left" });
            }
            else if (_activeOpponentId is not null)
            {
                _engine.SendGameLeave(_activeOpponentId, new GameLeavePayload { MatchId = _activeMatchId, RoomId = _activeRoomId, Reason = "Left" });
            }
        }
        ResetMultiPeerRoom();

        CancelInviteTimeoutWatchdog();
        _tickTimer.Stop();
        lock (_stateLock)
        {
            DetachEngineEvents();
            DetachMultiGameEvents();
            _localEngine?.Stop();
            for (int i = 0; i < _aiEngines.Length; i++) _aiEngines[i]?.Stop();
            _puyoEngine?.Stop();
            for (int i = 0; i < _puyoAiEngines.Length; i++) _puyoAiEngines[i]?.Stop();
            _columnsEngine?.Stop();
            for (int i = 0; i < _columnsAiEngines.Length; i++) _columnsAiEngines[i]?.Stop();
            _snakeEngine?.Stop();
            _localEngine = null;
            _aiEngine = null;
            _aiPlayer = null;
            Array.Clear(_aiEngines);
            Array.Clear(_aiPlayers);
            Array.Clear(_cachedOppSnaps);
            Array.Clear(_oppRanks);
            Array.Clear(_puyoAiEngines);
            Array.Clear(_puyoAiPlayers);
            Array.Clear(_cachedPuyoOpps);
            Array.Clear(_puyoOppRanks);
            Array.Clear(_columnsAiEngines);
            Array.Clear(_columnsAiPlayers);
            Array.Clear(_cachedColumnsOpps);
            Array.Clear(_columnsOppRanks);
            _localRank = 0;
            _activeOpponentCount = 0;
            _gomokuEngine = null;
            _puyoEngine = null; _puyoAiEngine = null; _puyoAiPlayer = null;
            _columnsEngine = null; _columnsAiEngine = null; _columnsAiPlayer = null;
            _snakeEngine = null; _cachedSnakeSnap = null;
            _g2048Engine = null; _g2048AiEngine = null; _g2048AiPlayer = null; _g2048AutoPlay = null;
            _cached2048Left = null; _cached2048Right = null; _remote2048Snap = null;
            _snakeHintDir = null; _g2048HintDir = null; _g2048HintMoves = -1;
            _remoteSnapshot = null;
            _cachedLocalSnap = null;
            _cachedRightSnap = null;
            _cachedGomokuSnap = null;
            _cachedPuyoLeft = null; _cachedPuyoRight = null; _remotePuyoSnap = null;
            _cachedColumnsLeft = null; _cachedColumnsRight = null; _remoteColumnsSnap = null;
        }
        _gomokuThinkToken++;
        _gomokuAiThinking = false;

        _activeMatchId = null;
        _activeOpponentId = null;
        _isPvp = false;
        _isAiEnabledInMatch = false;
        IsPaused = false;
        IsBrudpWarning = false;
        CenterOverlayText = string.Empty;
        LeftStatusOverlay = string.Empty;
        RightStatusOverlay = string.Empty;
        _shiftFreezeRemainingMs = 0;
        ClearAiHint();
        ResetInputState();
        SessionState = GameSessionState.Lobby;
        NotifyActiveStageVisibility();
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
        // Guarantee hint never lags behind active piece or hold-state change
        if (ShowAiHint && _localEngine is not null && !snap.IsGameOver)
        {
            var curActive = snap.Active?.Kind ?? TetrominoKind.None;
            if (curActive != _aiHintSourceActiveKind || _localEngine.CanHoldNow != _aiHintCanHoldState || snap.HoldKind != _aiHintHoldKindState)
                RecomputeAiHint();
        }
        else if (_aiHintPlan.HasValue)
        {
            ClearAiHint();
            StageConfigChanged?.Invoke();
        }

        CurrentScore = snap.Score;
        CurrentLines = snap.Lines;
        CurrentLevel = snap.Level;
        CurrentCombo = snap.Combo;
        CurrentEnergy = snap.Energy;
        ShiftsRemaining = snap.ShiftsRemaining;
        IsZoneActive = snap.IsZoneActive;
        IsNextBlinded = snap.BlindNextSec > 0;
        AttackSent = _localEngine?.TotalAttackSent ?? 0;
        HoldPiece = snap.HoldKind;
        Next1 = snap.NextQueue.Length > 0 ? snap.NextQueue[0] : TetrominoKind.None;
        Next2 = snap.NextQueue.Length > 1 ? snap.NextQueue[1] : TetrominoKind.None;
        Next3 = snap.NextQueue.Length > 2 ? snap.NextQueue[2] : TetrominoKind.None;
    }

    private void SendLocalSnapshotToRemote(TetrisSnapshot snap)
    {
        if (_activeMatchId is null) return;
        SendTetrisDeltaOrFullSync(snap);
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
                        var gk = GameKindHelper.Parse(invite.GameKind);
                        _activeGameKind = gk;
                        _activeMatchId = invite.MatchId;
                        _activeOpponentId = peerId;
                        _activeOpponentName = peerName;
                        _activeBoardWidth = gk == GameKind.Tetris ? TetrisConfig.NormalizeWidth(invite.BoardWidth) : invite.BoardWidth;
                        _activeStartLevel = Math.Clamp(invite.StartLevel, 1, 10);
                        _activeSeed = invite.Seed;
                        _activeGarbageAttacksEnabled = invite.EnableAttacks;
                        _activeGarbageMode = (GameGarbageMode)invite.GarbageMode;
                        if (gk == GameKind.Snake && !string.IsNullOrEmpty(invite.ExtraJson))
                        {
                            var ex = ParseExtra(invite.ExtraJson);
                            if (ex.BoardWidth >= 24) _activeSnakeWidth = Math.Clamp(ex.BoardWidth, 24, 120);
                            if (ex.BoardHeight >= 16) _activeSnakeHeight = Math.Clamp(ex.BoardHeight, 16, 70);
                            _activeSnakeWrap = ex.SnakeWrap;
                            _activeSnakeMode = (SnakeMovementMode)ex.SnakeMode;
                        }
                        _isPvp = true;
                        _isAiEnabledInMatch = false;
                        IsBrudpWarning = peer?.TransportMode == TransportMode.UdpBroadcast;
                        _host.CurrentTab = NavTab.Games;

                        bool isRoomInvite = invite.Slots is { Count: > 0 } && !string.IsNullOrEmpty(invite.RoomId);
                        if (isRoomInvite)
                        {
                            _isMultiPeerRoom = true;
                            _isRoomHost = false;
                            _activeRoomId = invite.RoomId;
                            _room.EnableAttacks = invite.EnableAttacks;
                            _room.AttackTargetMode = (GameAttackTargetMode)invite.AttackTargetMode;
                            _room.GarbageMode = _activeGarbageMode;
                            _room.LoadFromPayload(invite.RoomId!, invite.MatchId, invite.HostDeviceId ?? peerId, isHost: false, invite.Slots!);
                            _room.TryUpdateSlotStateByDevice(_engine.Settings.DeviceId, "Ready", out _);
                            ApplyRoomMetadataToLocalSlots();
                            RefreshRoomSlotsUi();
                            SessionState = GameSessionState.WaitingInviteResponse;
                            NotifyRoomVisibility();
                            UpdateRoomStatusText();
                        }

                        _ = _engine.SendGameAcceptAsync(peerId, new GameAcceptPayload
                        {
                            MatchId = invite.MatchId,
                            RoomId = invite.RoomId,
                            GlobalSlot = invite.GlobalSlot,
                            GameKind = invite.GameKind,
                            BoardWidth = _activeBoardWidth,
                            BoardHeight = invite.BoardHeight,
                            StartLevel = _activeStartLevel,
                            Seed = invite.Seed
                        });
                    }
                    else
                    {
                        _ = _engine.SendGameRejectAsync(peerId, new GameRejectPayload
                        {
                            MatchId = invite.MatchId,
                            RoomId = invite.RoomId,
                            GlobalSlot = invite.GlobalSlot,
                            Reason = "Declined"
                        });
                    }
                },
                invite.GameKind);
            _inviteToast.Show();
        });
    }

    private void OnGameAccepted(string peerId, GameAcceptPayload accept)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp) return;
            if (HandleRoomAccept(peerId, accept)) return;
            if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            if (!string.Equals(_activeMatchId, accept.MatchId, StringComparison.Ordinal))
                return;

            CancelInviteTimeoutWatchdog();
            long startUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2800;
            int bh = _activeGameKind switch { GameKind.Gomoku => _activeBoardWidth, GameKind.Puyo => 12, GameKind.Columns => _activeColumnsHeight, GameKind.Snake => _activeSnakeHeight, GameKind.Game2048 => _active2048Size, GameKind.Reversi => _activeReversiSize, GameKind.DarkChess => DarkChessEngine.Rows, GameKind.PinballBreakout => (int)PinballBreakoutEngine.ArenaHeight, _ => 20 };
            _ = _engine.SendGameStartAsync(peerId, new GameStartPayload
            {
                MatchId = accept.MatchId,
                GameKind = accept.GameKind,
                BoardWidth = _activeBoardWidth,
                BoardHeight = bh,
                StartLevel = _activeStartLevel,
                Seed = _activeSeed,
                StartUnixMs = startUnix,
                RngMode = (int)_activeRngMode,
                EnableSkillsAndZone = _activeSkillsEnabled,
                EnableSpecialBlocks = _activeSpecialsEnabled,
                EnableCascadeGravity = _activeCascadeEnabled,
                EnablePartialClear = _activePartialClearEnabled,
                MaxShiftCharges = _activeMaxShiftCharges,
                ExtraJson = BuildCurrentExtraJson(forRecipient: true)
            });

            if (_activeGameKind == GameKind.Tetris)
                BeginMatch(_activeBoardWidth, 20, _activeStartLevel, _activeSeed, startUnix);
            else
                BeginNewGameMatch(_activeGameKind, _activeBoardWidth, _activeStartLevel, _activeSeed, startUnix, BuildCurrentExtraJson(forRecipient: false));
        });
    }

    private void OnGameRejected(string peerId, GameRejectPayload reject)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (HandleRoomReject(peerId, reject)) return;
            if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;
            CancelInviteTimeoutWatchdog();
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

            var gk = GameKindHelper.Parse(start.GameKind);
            _activeGameKind = gk;
            _activeMatchId = start.MatchId;
            _activeBoardWidth = gk == GameKind.Tetris ? TetrisConfig.NormalizeWidth(start.BoardWidth) : start.BoardWidth;
            _activeStartLevel = Math.Clamp(start.StartLevel, 1, 10);
            _activeSeed = start.Seed;
            _activeRngMode = (PieceRngMode)start.RngMode;
            _activeSkillsEnabled = start.EnableSkillsAndZone;
            _activeSpecialsEnabled = start.EnableSpecialBlocks;
            _activeCascadeEnabled = start.EnableCascadeGravity;
            _activePartialClearEnabled = start.EnablePartialClear;
            _activeMaxShiftCharges = Math.Clamp(start.MaxShiftCharges, 0, 99);
            _activeGarbageAttacksEnabled = start.EnableAttacks;
            _activeGarbageMode = (GameGarbageMode)start.GarbageMode;
            _isPvp = true;
            _isAiEnabledInMatch = false;
            _activeOpponentId = peerId;
            _localSyncSeq = 0;
            _lastSentBoardHash = 0;
            _forceFullBoardSync = true;
            if (start.Slots is { Count: > 0 } && !string.IsNullOrEmpty(start.RoomId))
            {
                _isMultiPeerRoom = true;
                _isRoomHost = false;
                _activeRoomId = start.RoomId;
                _room.EnableAttacks = start.EnableAttacks;
                _room.AttackTargetMode = (GameAttackTargetMode)start.AttackTargetMode;
                _room.GarbageMode = _activeGarbageMode;
                _room.LoadFromPayload(start.RoomId!, start.MatchId, start.HostDeviceId ?? peerId, isHost: false, start.Slots);
                ApplyRoomMetadataToLocalSlots();
                RefreshRoomSlotsUi();
            }
            _host.CurrentTab = NavTab.Games;
            if (gk == GameKind.Tetris)
                BeginMatch(_activeBoardWidth, start.BoardHeight, _activeStartLevel, _activeSeed, start.StartUnixMs);
            else
                BeginNewGameMatch(gk, _activeBoardWidth, _activeStartLevel, _activeSeed, start.StartUnixMs, start.ExtraJson);
        });
    }

    private void OnGameStateSyncReceived(string peerId, GameStateSyncPayload sync)
    {
        if (_disposed || !_isPvp) return;
        if (!string.Equals(_activeMatchId, sync.MatchId, StringComparison.Ordinal))
            return;
        if (_isMultiPeerRoom)
        {
            if (_isRoomHost && _room.FindGlobalSlotByDevice(peerId) <= 0) return;
            if (_isRoomHost) RelaySyncFromHostToOthers(peerId, sync);
        }
        else if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (HandleMultiGameStateSync(sync))
            return;

        if (!_room.TryApplyStateSync(sync, out byte[]? cells, out byte[]? specialCells) || cells is null)
            return;

        try
        {
            int expected = sync.Width * sync.Height;
            if (cells.Length != expected) return;

            byte[]? specials = specialCells is { Length: var spLen } && spLen == expected ? specialCells : null;

            var active = sync.ActiveKind > 0
                ? new ActivePieceState(
                    (TetrominoKind)sync.ActiveKind,
                    sync.ActiveRotation,
                    sync.ActiveX,
                    sync.ActiveY,
                    sync.GhostY,
                    (SpecialCellKind)sync.ActiveSpecialKind,
                    sync.ActiveSpecialCellIndex,
                    sync.FallProgress)
                : null;

            var snap = new TetrisSnapshot(
                sync.Width, sync.Height, cells, active, (TetrominoKind)sync.HoldKind,
                [], sync.Score, sync.Lines, sync.Level, sync.Combo, sync.PendingGarbage, sync.IsGameOver, false,
                specials, sync.Energy, sync.ShiftAvailable, sync.IsZoneActive, sync.ZoneTimeRemainingSec,
                sync.ZoneBankedLines, sync.IsBackToBack, sync.SpeedSpikeSec, sync.BlindNextSec, sync.HoldLockedSec,
                0, sync.ShiftsRemaining,
                sync.GravityIntervalMs > 1 ? sync.GravityIntervalMs : 700.0);

            int localSlot = _isMultiPeerRoom ? _globalToLocalMap[Math.Clamp((int)sync.SlotIndex, 0, 3)] : 1;
            lock (_stateLock)
            {
                if (localSlot == 1)
                {
                    _remoteSnapshot = snap;
                    _cachedRightSnap = snap;
                }
                if (localSlot is >= 1 and <= 3)
                    _cachedOppSnaps[localSlot - 1] = snap;
            }
        }
        catch { }
    }

    private void OnGameAttackReceived(string peerId, GameAttackPayload attack)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp) return;
            if (!string.Equals(_activeMatchId, attack.MatchId, StringComparison.Ordinal))
                return;
            if (SessionState != GameSessionState.Playing || attack.Lines <= 0)
                return;

            if (_isMultiPeerRoom)
            {
                if (_isRoomHost)
                {
                    int fromGlobal = _room.FindGlobalSlotByDevice(peerId);
                    if (fromGlobal <= 0) return;
                    RouteMultiRoomAttackFromHost(fromGlobal, attack.Lines, (byte)attack.AccentColorId, attack.AttackId ?? Guid.NewGuid().ToString("N"));
                    return;
                }
                if (!_room.TryRecordAttackId(attack.AttackId)) return;
                int myGlobal = Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId));
                int fromLocal = _globalToLocalMap[Math.Clamp((int)attack.FromSlot, 0, 3)];
                int tgtLocal = attack.TargetSlot <= 3 ? _globalToLocalMap[attack.TargetSlot] : 0;
                if (fromLocal >= 0 && tgtLocal >= 0)
                {
                    if (_activeGameKind == GameKind.Tetris) SlotAttackBeamVisual?.Invoke(fromLocal, tgtLocal, attack.Lines, (byte)Math.Clamp(attack.AccentColorId, 1, 7));
                    else if (_activeGameKind == GameKind.Puyo) PuyoSlotAttackBeamVisual?.Invoke(fromLocal, tgtLocal, attack.Lines, PuyoAccentColor((byte)attack.AccentColorId));
                    else if (_activeGameKind == GameKind.Columns) ColumnsSlotAttackBeamVisual?.Invoke(fromLocal, tgtLocal, attack.Lines, ColumnsAccentColor((byte)attack.AccentColorId));
                }
                if (attack.TargetSlot == myGlobal)
                    ApplyIncomingAttackLocally(attack.Lines);
                return;
            }

            if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;

            if (_activeGameKind == GameKind.Puyo)
            {
                PuyoAttackBeamVisual?.Invoke(false, attack.Lines, PuyoAccentColor((byte)attack.AccentColorId));
                _puyoEngine?.ReceiveGarbage(attack.Lines);
                return;
            }
            if (_activeGameKind == GameKind.Game2048)
            {
                Game2048AttackBeamVisual?.Invoke(false, attack.Lines, System.Windows.Media.Color.FromRgb(255, 58, 128));
                _g2048Engine?.ReceiveIceAttack(attack.Lines);
                return;
            }

            if (_activeGameKind == GameKind.Columns)
            {
                ColumnsAttackBeamVisual?.Invoke(false, attack.Lines, ColumnsAccentColor((byte)attack.AccentColorId));
                _columnsEngine?.ReceiveGarbageRows(attack.Lines);
                return;
            }

            AttackBeamVisual?.Invoke(false, attack.Lines, (byte)Math.Clamp(attack.AccentColorId, 1, 7));
            _localEngine?.ReceiveGarbage(attack.Lines);
        });
    }

    private void OnGameEventReceived(string peerId, GameEventPayload ge)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp) return;
            if (!string.Equals(_activeMatchId, ge.MatchId, StringComparison.Ordinal))
                return;

            if (_isMultiPeerRoom)
            {
                if (_isRoomHost && ge.EventType == "GameOver")
                {
                    int gSlot = _room.FindGlobalSlotByDevice(peerId);
                    if (gSlot > 0) HandleRoomSlotEliminated(gSlot, "KO");
                    return;
                }
                if (ge.EventType == "KO")
                {
                    int local = _globalToLocalMap[Math.Clamp((int)ge.SlotIndex, 0, 3)];
                    if (local == 0)
                    {
                        _localRank = ge.Rank;
                        if (SessionState == GameSessionState.Playing)
                        {
                            LeftStatusOverlay = $"{LocalizationService.Instance.Format("Games.KoRankBadge", ge.Rank)} · 觀戰中";
                            StatusMessage = LeftStatusOverlay;
                        }
                    }
                    else if (local is >= 1 and <= 3)
                    {
                        _oppRanks[local - 1] = ge.Rank;
                        _puyoOppRanks[local - 1] = ge.Rank;
                        _columnsOppRanks[local - 1] = ge.Rank;
                    }
                    if (local >= 0) BoardKoShatterVisual?.Invoke(local);
                    StageConfigChanged?.Invoke();
                    return;
                }
                if (ge.EventType == "WIN")
                {
                    int myGlobal = Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId));
                    bool iWon = ge.SlotIndex == myGlobal;
                    if (iWon) _localRank = 1;
                    FinishMatchLocalResult(iWon);
                    return;
                }
                if (ge.EventType == "Skill" && SessionState == GameSessionState.Playing)
                {
                    if (_isRoomHost)
                    {
                        int fromGlobal = _room.FindGlobalSlotByDevice(peerId);
                        if (fromGlobal > 0)
                            RouteMultiRoomSkillFromHost(fromGlobal, (GameSkillKind)ge.Value, ge.DurationSec > 0 ? ge.DurationSec : 4.0);
                        return;
                    }
                    int myGlobal = Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId));
                    int tgtLocal = _globalToLocalMap[Math.Clamp((int)ge.SlotIndex, 0, 3)];
                    var sk = (GameSkillKind)ge.Value;
                    string lbl = sk switch
                    {
                        GameSkillKind.SpeedSpike => "×3 SPEED!",
                        GameSkillKind.BlindNext => "BLIND!",
                        GameSkillKind.LockHold => "HOLD LOCKED!",
                        _ => "SKILL!"
                    };
                    if (tgtLocal >= 0) SlotBannerVisual?.Invoke(tgtLocal, lbl, System.Windows.Media.Color.FromRgb(255, 70, 100));
                    if (ge.SlotIndex == myGlobal)
                        _localEngine?.ApplyDebuff(sk, ge.DurationSec > 0 ? ge.DurationSec : 4.0);
                    return;
                }
                if (ge.EventType == "Shift" && !string.IsNullOrEmpty(ge.JsonData))
                {
                    if (_isRoomHost) BroadcastRoomEventToOthers(peerId, ge);
                    try
                    {
                        var shiftEv = JsonSerializer.Deserialize<TetrisShiftEvent>(ge.JsonData);
                        int local = _globalToLocalMap[Math.Clamp((int)ge.SlotIndex, 0, 3)];
                        if (shiftEv is not null && local is >= 1 and <= 3)
                        {
                            if (local == 1) ShiftVisual?.Invoke(false, shiftEv);
                            SlotShiftVisual?.Invoke(local, shiftEv);
                            SlotBannerVisual?.Invoke(local, "SHIFT!", System.Windows.Media.Color.FromRgb(0, 245, 255));
                        }
                    }
                    catch { }
                    return;
                }
            }
            else if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (HandleMultiGameEvent(peerId, ge))
                return;

            if (ge.EventType == "GameOver" && SessionState == GameSessionState.Playing)
            {
                if (_activeGameKind == GameKind.Tetris)
                {
                    _localEngine?.Stop();
                    FinishMatch(localWon: true);
                }
                else
                {
                    _puyoEngine?.Stop();
                    _columnsEngine?.Stop();
                    FinishMultiGameMatch(localWon: true);
                }
            }
            else if (ge.EventType == "Shift" && !string.IsNullOrEmpty(ge.JsonData))
            {
                try
                {
                    var shiftEv = JsonSerializer.Deserialize<TetrisShiftEvent>(ge.JsonData);
                    if (shiftEv is not null)
                    {
                        ShiftVisual?.Invoke(false, shiftEv);
                        SkillBannerVisual?.Invoke(false, "SHIFT!", System.Windows.Media.Color.FromRgb(0, 245, 255));
                    }
                }
                catch { }
            }
            else if (ge.EventType == "Skill" && SessionState == GameSessionState.Playing)
            {
                var sk = (GameSkillKind)ge.Value;
                _localEngine?.ApplyDebuff(sk, ge.DurationSec > 0 ? ge.DurationSec : 4.0);
                SkillBannerVisual?.Invoke(true, sk switch
                {
                    GameSkillKind.SpeedSpike => "×3 SPEED!",
                    GameSkillKind.BlindNext => "BLIND!",
                    GameSkillKind.LockHold => "HOLD LOCKED!",
                    _ => "SKILL!"
                }, System.Windows.Media.Color.FromRgb(255, 70, 100));
            }
        });
    }

    private void OnGameRematchReceived(string peerId, GameRematchPayload rematch)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !_isPvp) return;
            if (_isMultiPeerRoom && _isRoomHost)
            {
                var p = _host.Peers.FirstOrDefault(x => string.Equals(x.DeviceId, peerId, StringComparison.OrdinalIgnoreCase));
                StatusMessage = $"{p?.EffectiveName ?? "Player"}: {LocalizationService.Instance["Games.RematchRequested"]}";
                return;
            }
            if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;

            // Ensure receiver is cleanly in Ended state even if final GameOver frame was dropped
            if (SessionState == GameSessionState.Playing)
            {
                StopAllActiveEngines();
                SessionState = GameSessionState.Ended;
            }

            // Simultaneous rematch tie-breaker: if BOTH players already clicked Rematch,
            // the lexicographically smaller DeviceId automatically launches the new match (0 deadlock!).
            bool bothRequested = _rematchSent;
            _rematchReceived = true;
            _activeMatchId = rematch.NewMatchId;
            _activeSeed = rematch.Seed;
            _activeBoardWidth = _activeGameKind == GameKind.Tetris ? TetrisConfig.NormalizeWidth(rematch.BoardWidth) : rematch.BoardWidth;
            _activeStartLevel = Math.Clamp(rematch.StartLevel, 1, 10);
            StatusMessage = LocalizationService.Instance["Games.RematchRequested"];
            UpdateRematchButtonLabel();
            RematchPromptVisual?.Invoke();

            if (bothRequested && string.Compare(_engine.Settings.DeviceId, peerId, StringComparison.OrdinalIgnoreCase) < 0)
            {
                StartAcceptedRematchNow();
            }
        });
    }

    private void OnGameLeaveReceived(string peerId, GameLeavePayload leave)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;

            if (_isMultiPeerRoom)
            {
                if (!string.IsNullOrEmpty(_activeMatchId) && !string.Equals(_activeMatchId, leave.MatchId, StringComparison.Ordinal))
                    return;
                if (_isRoomHost)
                {
                    int gSlot = _room.FindGlobalSlotByDevice(peerId);
                    if (gSlot <= 0 && leave.SlotIndex is >= 1 and <= 3) gSlot = leave.SlotIndex;
                    if (gSlot <= 0) return;

                    if (SessionState == GameSessionState.WaitingInviteResponse)
                    {
                        var cur = _room.GetSlotsSnapshot()[gSlot];
                        _room.SetSlot(gSlot, cur.DeviceId, cur.DisplayName, isAi: false, 0, "Declined");
                        RefreshRoomSlotsUi();
                        UpdateRoomStatusText();
                        BroadcastRoomUpdate();
                    }
                    else if (SessionState == GameSessionState.Playing)
                    {
                        HandleRoomSlotEliminated(gSlot, "Left");
                    }
                    return;
                }
                // Client: Host cancelled or left the room
                StatusMessage = LocalizationService.Instance["Games.OpponentLeft"];
                LeaveCurrentMatch(notifyRemote: false);
                return;
            }

            if (!string.Equals(_activeOpponentId, peerId, StringComparison.OrdinalIgnoreCase))
                return;

            StatusMessage = LocalizationService.Instance["Games.OpponentLeft"];
            if (SessionState is GameSessionState.Playing or GameSessionState.Countdown)
            {
                StopAllActiveEngines();
                if (_activeGameKind == GameKind.Tetris)
                    FinishMatch(localWon: true);
                else
                    FinishMultiGameMatch(localWon: true);
            }
            else if (SessionState == GameSessionState.WaitingInviteResponse)
            {
                CancelInviteTimeoutWatchdog();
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
            _localEngine.SkillAttackTriggered -= OnLocalSkillAttackTriggered;
            _localEngine.ShiftTriggered -= OnLocalShiftTriggered;
            _localEngine.ZoneStateChanged -= OnLocalZoneStateChanged;
            _localEngine.GarbageApplied -= OnLocalGarbageApplied;
            _localEngine.LevelChanged -= OnLocalLevelChanged;
            _localEngine.BoardChanged -= OnLocalBoardChanged;
            _localEngine.GameOverTriggered -= OnLocalGameOver;
        }
        for (int i = 0; i < _aiEngines.Length; i++)
        {
            var eng = _aiEngines[i];
            if (eng is null) continue;
            if (_aiLinesHandlers[i] is { } h1) eng.LinesCleared -= h1;
            if (_aiLockHandlers[i] is { } h2) eng.PieceLocked -= h2;
            if (_aiAttackHandlers[i] is { } h3) eng.AttackGenerated -= h3;
            if (_aiShiftHandlers[i] is { } h4) eng.ShiftTriggered -= h4;
            if (_aiGarbageHandlers[i] is { } h5) eng.GarbageApplied -= h5;
            if (_aiGameOverHandlers[i] is { } h6) eng.GameOverTriggered -= h6;
            _aiLinesHandlers[i] = null;
            _aiLockHandlers[i] = null;
            _aiAttackHandlers[i] = null;
            _aiShiftHandlers[i] = null;
            _aiGarbageHandlers[i] = null;
            _aiGameOverHandlers[i] = null;
        }
        if (_aiEngine is not null)
        {
            _aiEngine.LinesCleared -= OnAiLinesCleared;
            _aiEngine.PieceLocked -= OnAiPieceLocked;
            _aiEngine.AttackGenerated -= OnAiAttackGenerated;
            _aiEngine.ShiftTriggered -= OnAiShiftTriggered;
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
        CancelInviteTimeoutWatchdog();
        _tickTimer.Stop();
        UpdateSnakeRenderClock();
        GameSynthAudio.Instance.Dispose();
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
        _engine.GameRoomUpdateReceived -= OnGameRoomUpdateReceived;
        _engine.PeerUpdated -= OnPeerUpdatedForRoom;
        DetachEngineEvents();
        _inviteToast?.Close();
        _poppedWindow?.Close();
    }
}
