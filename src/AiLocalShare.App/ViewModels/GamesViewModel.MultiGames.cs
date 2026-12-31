using System.Text.Json;
using System.Windows.Input;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Models;
using AiLocalShare.Core.Network;
using WpfColor = System.Windows.Media.Color;

namespace AiLocalShare.App.ViewModels;

public sealed record GameSizeOption(int Size, string Label);
public sealed record GameColorCountOption(int Count, string Label);

public sealed record GomokuStateDto(
    int Size,
    string CellsBase64,
    int CurrentTurn,
    int Winner,
    bool IsDraw,
    int LastX,
    int LastY,
    int[][]? WinLine);

public sealed record GomokuMoveDto(int X, int Y, int Stone);

public sealed record PuyoStateDto(
    int Width, int Height, string CellsBase64,
    int ActivePivot, int ActiveSub, int PivotX, int PivotY, int Rotation, int GhostPivotY, int GhostSubY,
    int Phase, string? FlashBase64, int Score, int ChainsCleared, int MaxChain, int CurrentChain, int Level,
    int PendingGarbage, bool IsGameOver);

public sealed record ColumnsPieceCellDto(int Dx, int Dy, int Gem);

public sealed record ColumnsStateDto(
    int Width, int Height, string CellsBase64,
    int PieceKind, ColumnsPieceCellDto[]? ActiveCells, int ActiveX, int BottomY, int GhostBottomY,
    int Phase, string? FlashBase64, int Score, int GemsCleared, int MaxChain, int CurrentChain, int Level,
    int PendingGarbageRows, bool IsGameOver);

public sealed record GameInviteExtraDto(
    int ColorCount = 4,
    bool EnableMagicGem = true,
    bool HostIsBlack = true,
    int BoardHeight = 13,
    int PieceShapeMode = 0,
    int BoardWidth = 0,
    bool SnakeWrap = false,
    bool SnakePortals = true,
    double SnakeSpeed = 1.20,
    double SnakeTreasureRate = 0.60,
    double SnakeSpecialRate = 1.60,
    int SnakeMode = 0);

public sealed record ColumnsPresetOption(string Id, int Width, int Height, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record ColumnsShapeModeOption(ColumnsPieceShapeMode Mode, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed record GomokuSideOption(bool IsBlack, string LabelKey)
{
    public string Label => LocalizationService.Instance[LabelKey];
    public override string ToString() => Label;
}

public sealed partial class GamesViewModel
{
    private GomokuEngine? _gomokuEngine;
    private GomokuSnapshot? _cachedGomokuSnap;
    private GomokuStone _gomokuLocalStone = GomokuStone.Black;
    private bool _gomokuAiThinking;
    private int _gomokuThinkToken;
    private GomokuMovePlan? _gomokuHintMove;
    private double _gomokuAiCooldownMs;

    private PuyoEngine? _puyoEngine;
    private PuyoEngine? _puyoAiEngine;
    private PuyoAiPlayer? _puyoAiPlayer;
    private readonly PuyoEngine?[] _puyoAiEngines = new PuyoEngine?[MaxOpponentSlots];
    private readonly PuyoAiPlayer?[] _puyoAiPlayers = new PuyoAiPlayer?[MaxOpponentSlots];
    private readonly PuyoSnapshot?[] _cachedPuyoOpps = new PuyoSnapshot?[MaxOpponentSlots];
    private readonly int[] _puyoOppRanks = new int[MaxOpponentSlots];
    private PuyoAiPlayer? _puyoAutoPlay;
    private PuyoSnapshot? _cachedPuyoLeft;
    private PuyoSnapshot? _cachedPuyoRight;
    private PuyoSnapshot? _remotePuyoSnap;
    private PuyoMovePlan? _puyoHintPlan;
    private int _puyoHintPivotX = -99;
    private PuyoColor _puyoHintColor = PuyoColor.Empty;

    private ColumnsEngine? _columnsEngine;
    private ColumnsEngine? _columnsAiEngine;
    private ColumnsAiPlayer? _columnsAiPlayer;
    private readonly ColumnsEngine?[] _columnsAiEngines = new ColumnsEngine?[MaxOpponentSlots];
    private readonly ColumnsAiPlayer?[] _columnsAiPlayers = new ColumnsAiPlayer?[MaxOpponentSlots];
    private readonly ColumnsSnapshot?[] _cachedColumnsOpps = new ColumnsSnapshot?[MaxOpponentSlots];
    private readonly int[] _columnsOppRanks = new int[MaxOpponentSlots];
    private ColumnsAiPlayer? _columnsAutoPlay;
    private ColumnsSnapshot? _cachedColumnsLeft;
    private ColumnsSnapshot? _cachedColumnsRight;
    private ColumnsSnapshot? _remoteColumnsSnap;
    private ColumnsMovePlan? _columnsHintPlan;
    private ColumnsGem _columnsHintTop = ColumnsGem.Empty;
    private int _columnsHintHash;

    private GameKind _activeGameKind = GameKind.Tetris;
    private int _activeGomokuSize = 15;
    private int _activePuyoColors = 4;
    private int _activeColumnsWidth = 6;
    private int _activeColumnsHeight = 13;
    private int _activeColumnsColors = 6;
    private bool _activeMagicGem = true;
    private ColumnsPieceShapeMode _activeColumnsShapeMode = ColumnsPieceShapeMode.ClassicBar3;

    // Key hold repeat state for Puyo / Columns
    private double _mgHorizMs;
    private bool _mgHorizDas;

    public GameSizeOption[] GomokuSizeOptions { get; } =
    [
        new(13, "13 × 13"),
        new(15, "15 × 15"),
        new(19, "19 × 19")
    ];

    public GameColorCountOption[] PuyoColorOptions { get; } =
    [
        new(4, "4"),
        new(5, "5")
    ];

    public GameColorCountOption[] ColumnsColorOptions { get; } =
    [
        new(5, "5"),
        new(6, "6")
    ];

    public ColumnsPresetOption[] ColumnsBoardPresets { get; } =
    [
        new("6x13", 6, 13, "Games.ColsPresetClassic"),
        new("8x12", 8, 12, "Games.ColsPresetMedium"),
        new("10x10", 10, 10, "Games.ColsPresetSquareS"),
        new("12x12", 12, 12, "Games.ColsPresetSquareL"),
        new("12x10", 12, 10, "Games.ColsPresetWide")
    ];

    public ColumnsShapeModeOption[] ColumnsShapeModes { get; } =
    [
        new(ColumnsPieceShapeMode.ClassicBar3, "Games.ColsShapeBar3"),
        new(ColumnsPieceShapeMode.Square2x2, "Games.ColsShapeSquare2x2"),
        new(ColumnsPieceShapeMode.Mixed, "Games.ColsShapeMixed")
    ];

    public GomokuSideOption[] GomokuSideOptions { get; } =
    [
        new(true, "Games.GomokuBlackFirst"),
        new(false, "Games.GomokuWhiteSecond")
    ];

    private GameKind _selectedGameKind = GameKind.Tetris;
    public GameKind SelectedGameKind
    {
        get => _selectedGameKind;
        set
        {
            if (SetProperty(ref _selectedGameKind, value))
            {
                OnPropertyChanged(nameof(IsTetrisSelected));
                OnPropertyChanged(nameof(IsGomokuSelected));
                OnPropertyChanged(nameof(IsPuyoSelected));
                OnPropertyChanged(nameof(IsColumnsSelected));
                OnPropertyChanged(nameof(IsSnakeSelected));
                OnPropertyChanged(nameof(Is2048Selected));
                OnPropertyChanged(nameof(IsReversiSelected));
                OnPropertyChanged(nameof(IsDarkChessSelected));
                OnPropertyChanged(nameof(IsPinballSelected));
                OnPropertyChanged(nameof(IsMultiAiGameSelected));
                OnPropertyChanged(nameof(IsMultiPeerCapable));
                OnPropertyChanged(nameof(SelectedGameModeBadge));
                OnPropertyChanged(nameof(PvpPanelTitle));
                OnPropertyChanged(nameof(PvpPanelHint));
                OnPropertyChanged(nameof(InviteActionButtonText));
                OnPropertyChanged(nameof(IsFallingGameSelected));
                OnPropertyChanged(nameof(ShowGarbageModeInLobby));
                OnPropertyChanged(nameof(ShowAttackTargetInLobby));
                OnPropertyChanged(nameof(ShowTetrisStage));
                OnPropertyChanged(nameof(ShowGomokuStage));
                OnPropertyChanged(nameof(ShowPuyoStage));
                OnPropertyChanged(nameof(ShowColumnsStage));
                OnPropertyChanged(nameof(ShowSnakeStage));
                OnPropertyChanged(nameof(ShowSnakeWpfStage));
                OnPropertyChanged(nameof(ShowSnakeDx11Stage));
                OnPropertyChanged(nameof(ShowSnakeTools));
                OnPropertyChanged(nameof(Show2048Stage));
                OnPropertyChanged(nameof(Show2048Tools));
                OnPropertyChanged(nameof(ShowReversiStage));
                OnPropertyChanged(nameof(ShowDarkChessStage));
                OnPropertyChanged(nameof(ShowPinballStage));
                OnPropertyChanged(nameof(SelectedGameTitle));
                OnPropertyChanged(nameof(SelectedGameDesc));
                OnPropertyChanged(nameof(ActiveControlsHint));
                OnPropertyChanged(nameof(ActiveControlsMini));
                OnPropertyChanged(nameof(ShowSkillsToolbar));
                OnPropertyChanged(nameof(ShowShiftButton));
                RefreshStats();
            }
        }
    }

    public bool IsTetrisSelected => SelectedGameKind == GameKind.Tetris;
    public bool IsGomokuSelected => SelectedGameKind == GameKind.Gomoku;
    public bool IsPuyoSelected => SelectedGameKind == GameKind.Puyo;
    public bool IsColumnsSelected => SelectedGameKind == GameKind.Columns;
    public bool IsMultiAiGameSelected => SelectedGameKind is GameKind.Tetris or GameKind.Puyo or GameKind.Columns;
    public bool IsMultiPeerCapable => GameMultiplayerPolicy.SupportsMultiPeerRoom(SelectedGameKind);
    public string SelectedGameModeBadge => IsMultiPeerCapable ? "1P / VS AI / 2–4P LAN" : "1P / VS AI / 2P LAN";
    public string PvpPanelTitle => LocalizationService.Instance[IsMultiPeerCapable ? "Games.PvpMultiTitle" : "Games.PvpTitle"];
    public string PvpPanelHint => SelectedGameKind switch
    {
        GameKind.Gomoku => LocalizationService.Instance["Games.GomokuPvpHint"],
        GameKind.Game2048 => LocalizationService.Instance["Games.Game2048PvpHint"],
        GameKind.Reversi => LocalizationService.Instance["Games.ReversiPvpHint"],
        GameKind.DarkChess => LocalizationService.Instance["Games.DarkChessPvpHint"],
        GameKind.PinballBreakout => LocalizationService.Instance["Games.PinballPvpHint"],
        GameKind.Snake => LocalizationService.Instance["Games.SnakePvpHint"],
        _ => LocalizationService.Instance["Games.PvpMultiHint"]
    };
    public string InviteActionButtonText => LocalizationService.Instance[IsMultiPeerCapable ? "Games.CreateRoom" : "Games.Send1v1Invite"];
    public bool IsFallingGameSelected => SelectedGameKind is not (GameKind.Gomoku or GameKind.Reversi or GameKind.DarkChess or GameKind.PinballBreakout);

    public bool ShowTetrisStage => IsInMatch && _activeGameKind == GameKind.Tetris;
    public bool ShowGomokuStage => IsInMatch && _activeGameKind == GameKind.Gomoku;
    public bool ShowPuyoStage => IsInMatch && _activeGameKind == GameKind.Puyo;
    public bool ShowColumnsStage => IsInMatch && _activeGameKind == GameKind.Columns;
    private bool _showGomokuThreatAlerts = true;
    public bool ShowGomokuThreatAlerts
    {
        get => _showGomokuThreatAlerts;
        set
        {
            if (SetProperty(ref _showGomokuThreatAlerts, value))
                StageConfigChanged?.Invoke();
        }
    }

    public bool ShowGomokuUndo => IsInMatch && _activeGameKind is GameKind.Gomoku or GameKind.Reversi or GameKind.DarkChess && !_isPvp;
    public bool ShowGomokuThreatToggle => IsInMatch && _activeGameKind is GameKind.Gomoku or GameKind.DarkChess;
    public bool ShowLiveOpponentAiSelector => IsInMatch && !_isPvp && _isAiEnabledInMatch;
    public bool ShowShiftButton => IsInMatch && _activeGameKind == GameKind.Tetris;

    public TetrisAiDifficulty LiveOpponentAiDifficulty
    {
        get => _activeAiDiff;
        set
        {
            if (_activeAiDiff != value)
            {
                _activeAiDiff = value;
                if (_aiPlayer is not null) _aiPlayer.Difficulty = value;
                for (int i = 0; i < _aiPlayers.Length; i++)
                    if (_aiPlayers[i] is not null) _aiPlayers[i]!.Difficulty = value;
                if (_puyoAiPlayer is not null) _puyoAiPlayer.Difficulty = value;
                for (int i = 0; i < _puyoAiPlayers.Length; i++)
                    if (_puyoAiPlayers[i] is not null) _puyoAiPlayers[i]!.Difficulty = value;
                if (_columnsAiPlayer is not null) _columnsAiPlayer.Difficulty = value;
                for (int i = 0; i < _columnsAiPlayers.Length; i++)
                    if (_columnsAiPlayers[i] is not null) _columnsAiPlayers[i]!.Difficulty = value;
                if (_snakeEngine is not null) _snakeEngine.AiDifficulty = value;
                if (_g2048AiPlayer is not null) _g2048AiPlayer.Difficulty = value;
                if (_pinballAi is not null) _pinballAi.Difficulty = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(OpponentTitle));
                StageConfigChanged?.Invoke();
            }
        }
    }

    public string SelectedGameTitle => SelectedGameKind switch
    {
        GameKind.Gomoku => LocalizationService.Instance["Games.CardGomokuTitle"],
        GameKind.Puyo => LocalizationService.Instance["Games.CardPuyoTitle"],
        GameKind.Columns => LocalizationService.Instance["Games.CardColumnsTitle"],
        GameKind.Snake => LocalizationService.Instance["Games.CardSnakeTitle"],
        GameKind.Game2048 => LocalizationService.Instance["Games.Card2048Title"],
        GameKind.Reversi => LocalizationService.Instance["Games.CardReversiTitle"],
        GameKind.DarkChess => LocalizationService.Instance["Games.CardDarkChessTitle"],
        GameKind.PinballBreakout => LocalizationService.Instance["Games.CardPinballTitle"],
        _ => LocalizationService.Instance["Games.CardTetrisTitle"]
    };

    public string SelectedGameDesc => SelectedGameKind switch
    {
        GameKind.Gomoku => LocalizationService.Instance["Games.GomokuDesc"],
        GameKind.Puyo => LocalizationService.Instance["Games.PuyoDesc"],
        GameKind.Columns => LocalizationService.Instance["Games.ColumnsDesc"],
        GameKind.Snake => LocalizationService.Instance["Games.SnakeDesc"],
        GameKind.Game2048 => LocalizationService.Instance["Games.Game2048Desc"],
        GameKind.Reversi => LocalizationService.Instance["Games.ReversiDesc"],
        GameKind.DarkChess => LocalizationService.Instance["Games.DarkChessDesc"],
        GameKind.PinballBreakout => LocalizationService.Instance["Games.PinballDesc"],
        _ => LocalizationService.Instance["Games.TetrisDesc"]
    };

    public string ActiveControlsHint => SelectedGameKind switch
    {
        GameKind.Gomoku => LocalizationService.Instance["Games.GomokuControlsHint"],
        GameKind.Puyo => LocalizationService.Instance["Games.PuyoControlsHint"],
        GameKind.Columns => LocalizationService.Instance["Games.ColumnsControlsHint"],
        GameKind.Snake => LocalizationService.Instance["Games.SnakeControlsHint"],
        GameKind.Game2048 => LocalizationService.Instance["Games.Game2048ControlsHint"],
        GameKind.Reversi => LocalizationService.Instance["Games.ReversiControlsHint"],
        GameKind.DarkChess => LocalizationService.Instance["Games.DarkChessControlsHint"],
        GameKind.PinballBreakout => LocalizationService.Instance["Games.PinballControlsHint"],
        _ => LocalizationService.Instance["Games.ControlsHint"]
    };

    public string ActiveControlsMini => _activeGameKind switch
    {
        GameKind.Gomoku => LocalizationService.Instance["Games.GomokuControlsMini"],
        GameKind.Puyo => LocalizationService.Instance["Games.PuyoControlsMini"],
        GameKind.Columns => LocalizationService.Instance["Games.ColumnsControlsMini"],
        _ => LocalizationService.Instance["Games.ControlsMini"]
    };

    private int _selectedGomokuSize = 15;
    public int SelectedGomokuSize
    {
        get => _selectedGomokuSize;
        set { if (SetProperty(ref _selectedGomokuSize, GomokuConfig.NormalizeSize(value))) RefreshStats(); }
    }

    private int _selectedPuyoColors = 4;
    public int SelectedPuyoColors
    {
        get => _selectedPuyoColors;
        set => SetProperty(ref _selectedPuyoColors, Math.Clamp(value, 4, 5));
    }

    private int _selectedColumnsColors = 6;
    public int SelectedColumnsColors
    {
        get => _selectedColumnsColors;
        set => SetProperty(ref _selectedColumnsColors, Math.Clamp(value, 5, 6));
    }

    private bool _gomokuVsAiSolo = true;
    public bool GomokuVsAiSolo
    {
        get => _gomokuVsAiSolo;
        set => SetProperty(ref _gomokuVsAiSolo, value);
    }

    private bool _gomokuLocalIsBlack = true;
    public bool GomokuLocalIsBlack
    {
        get => _gomokuLocalIsBlack;
        set => SetProperty(ref _gomokuLocalIsBlack, value);
    }

    private string _selectedColumnsPresetId = "6x13";
    public string SelectedColumnsPresetId
    {
        get => _selectedColumnsPresetId;
        set
        {
            if (SetProperty(ref _selectedColumnsPresetId, value))
                RefreshStats();
        }
    }

    private ColumnsPieceShapeMode _selectedColumnsShapeMode = ColumnsPieceShapeMode.ClassicBar3;
    public ColumnsPieceShapeMode SelectedColumnsShapeMode
    {
        get => _selectedColumnsShapeMode;
        set => SetProperty(ref _selectedColumnsShapeMode, value);
    }

    private ColumnsBoardPreset GetSelectedColumnsPreset()
        => ColumnsConfig.Presets.FirstOrDefault(p => p.Id == SelectedColumnsPresetId) ?? ColumnsConfig.Presets[0];

    private bool _enableMagicGem = true;
    public bool EnableMagicGem
    {
        get => _enableMagicGem;
        set => SetProperty(ref _enableMagicGem, value);
    }

    public GomokuStone GomokuLocalStone => _gomokuLocalStone;
    public bool GomokuCanLocalMove => _activeGameKind == GameKind.Gomoku && SessionState == GameSessionState.Playing && !IsPaused
        && _gomokuEngine is not null && !_gomokuEngine.IsGameOver
        && !EnableLocalAiPlay
        && (!_isPvp && (!_isAiEnabledInMatch || _gomokuEngine.CurrentTurn == _gomokuLocalStone)
            || (_isPvp && _gomokuEngine.CurrentTurn == _gomokuLocalStone));
    public bool GomokuIsAiThinking => _gomokuAiThinking;
    public GomokuMovePlan? GomokuHintMove => _gomokuHintMove;
    public PuyoMovePlan? PuyoHintPlan => _puyoHintPlan;
    public ColumnsMovePlan? ColumnsHintPlan => _columnsHintPlan;

    // Multi-game visual events
    public event Action<int, int, GomokuStone, int>? GomokuStoneVisual;
    public event Action<GomokuCell[], GomokuStone>? GomokuWinVisual;
    public event Action<int>? GomokuPreviewVfxVisual;

    public event Action<bool>? PuyoLockVisual;
    public event Action<bool, PuyoPairState>? PuyoHardDropVisual;
    public event Action<bool, PuyoClearEvent, int, int>? PuyoChainPopVisual;
    public event Action<bool, int, WpfColor>? PuyoAttackBeamVisual;
    public event Action<WpfColor, WpfColor>? PuyoOffsetClashVisual;
    public event Action<int>? PuyoPreviewVfxVisual;
    public event Action<int>? PuyoSlotLockVisual;
    public event Action<int, PuyoClearEvent, int, int>? PuyoSlotChainPopVisual;
    public event Action<int, int, int, WpfColor>? PuyoSlotAttackBeamVisual;

    public event Action<bool>? ColumnsCycleVisual;
    public event Action<bool, ColumnsPieceState>? ColumnsHardDropVisual;
    public event Action<bool, ColumnsClearEvent, int, int>? ColumnsClearVisual;
    public event Action<bool, int>? ColumnsStoneRiseVisual;
    public event Action<bool, int, WpfColor>? ColumnsAttackBeamVisual;
    public event Action<int>? ColumnsPreviewVfxVisual;
    public event Action<int, ColumnsClearEvent, int, int>? ColumnsSlotClearVisual;
    public event Action<int, int>? ColumnsSlotStoneRiseVisual;
    public event Action<int, int, int, WpfColor>? ColumnsSlotAttackBeamVisual;

    public ICommand SelectGameCommand { get; private set; } = null!;
    public ICommand GomokuUndoCommand { get; private set; } = null!;

    private void InitMultiGameCommands()
    {
        SelectGameCommand = new RelayCommand(p =>
        {
            if (p is GameKind gk) SelectedGameKind = gk;
            else if (p is string s && Enum.TryParse<GameKind>(s, true, out var parsed)) SelectedGameKind = parsed;
        });
        GomokuUndoCommand = new RelayCommand(_ => ExecuteGomokuUndo());
        InitSnake2048Commands();
    }

    public GomokuSnapshot? GetGomokuSnapshot() => _cachedGomokuSnap;
    public PuyoSnapshot? GetPuyoLeftSnapshot() => _cachedPuyoLeft;
    public PuyoSnapshot? GetPuyoRightSnapshot() => _cachedPuyoRight;
    public ColumnsSnapshot? GetColumnsLeftSnapshot() => _cachedColumnsLeft;
    public ColumnsSnapshot? GetColumnsRightSnapshot() => _cachedColumnsRight;

    public PuyoSnapshot? GetPuyoSlotSnapshot(int slot)
    {
        if (slot == 0) return _cachedPuyoLeft;
        if (_isPvp && !_isMultiPeerRoom) return slot == 1 ? _remotePuyoSnap : null;
        int idx = slot - 1;
        return idx >= 0 && idx < MaxOpponentSlots ? _cachedPuyoOpps[idx] : null;
    }

    public ColumnsSnapshot? GetColumnsSlotSnapshot(int slot)
    {
        if (slot == 0) return _cachedColumnsLeft;
        if (_isPvp && !_isMultiPeerRoom) return slot == 1 ? _remoteColumnsSnap : null;
        int idx = slot - 1;
        return idx >= 0 && idx < MaxOpponentSlots ? _cachedColumnsOpps[idx] : null;
    }

    public string GetMultiSlotTitle(int slot)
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

    public string GetPuyoSlotBadge(int slot)
    {
        if (slot == 0) return _localRank > 0 ? $"#{_localRank}" : string.Empty;
        if (_isMultiPeerRoom)
        {
            int idx = slot - 1;
            if (idx < 0 || idx >= 3) return string.Empty;
            return _puyoOppRanks[idx] > 0 ? $"#{_puyoOppRanks[idx]}" : "PVP";
        }
        if (_isPvp) return slot == 1 ? "PVP" : string.Empty;
        int aIdx = slot - 1;
        if (aIdx < 0 || aIdx >= _activeOpponentCount) return string.Empty;
        return _puyoOppRanks[aIdx] > 0 ? $"#{_puyoOppRanks[aIdx]}" : "AI";
    }

    public string GetPuyoSlotOverlay(int slot)
    {
        if (slot == 0) return LeftStatusOverlay;
        if (_isPvp && !_isMultiPeerRoom) return slot == 1 ? RightStatusOverlay : string.Empty;
        int idx = slot - 1;
        if (idx < 0 || idx >= MaxOpponentSlots) return string.Empty;
        return _puyoOppRanks[idx] > 0 ? LocalizationService.Instance.Format("Games.KoRankBadge", _puyoOppRanks[idx]) : string.Empty;
    }

    public string GetColumnsSlotBadge(int slot)
    {
        if (slot == 0) return _localRank > 0 ? $"#{_localRank}" : string.Empty;
        if (_isMultiPeerRoom)
        {
            int idx = slot - 1;
            if (idx < 0 || idx >= 3) return string.Empty;
            return _columnsOppRanks[idx] > 0 ? $"#{_columnsOppRanks[idx]}" : "PVP";
        }
        if (_isPvp) return slot == 1 ? "PVP" : string.Empty;
        int aIdx = slot - 1;
        if (aIdx < 0 || aIdx >= _activeOpponentCount) return string.Empty;
        return _columnsOppRanks[aIdx] > 0 ? $"#{_columnsOppRanks[aIdx]}" : "AI";
    }

    public string GetColumnsSlotOverlay(int slot)
    {
        if (slot == 0) return LeftStatusOverlay;
        if (_isPvp && !_isMultiPeerRoom) return slot == 1 ? RightStatusOverlay : string.Empty;
        int idx = slot - 1;
        if (idx < 0 || idx >= MaxOpponentSlots) return string.Empty;
        return _columnsOppRanks[idx] > 0 ? LocalizationService.Instance.Format("Games.KoRankBadge", _columnsOppRanks[idx]) : string.Empty;
    }

    private int GetActiveStatsWidth() => SelectedGameKind switch
    {
        GameKind.Gomoku => SelectedGomokuSize,
        GameKind.Puyo => 6,
        GameKind.Columns => GetSelectedColumnsPreset().Width,
        GameKind.Snake => GetSelectedSnakePreset().Width,
        GameKind.Game2048 => Selected2048Size,
        GameKind.Reversi => SelectedReversiSize,
        GameKind.DarkChess => DarkChessEngine.Cols,
        GameKind.PinballBreakout => (int)SelectedPinballMap + 1,
        _ => SelectedWidth
    };

    private int GetActiveBoardHeight() => SelectedGameKind switch
    {
        GameKind.Gomoku => SelectedGomokuSize,
        GameKind.Puyo => 12,
        GameKind.Columns => GetSelectedColumnsPreset().Height,
        GameKind.Snake => GetSelectedSnakePreset().Height,
        GameKind.Game2048 => Selected2048Size,
        GameKind.Reversi => SelectedReversiSize,
        GameKind.DarkChess => DarkChessEngine.Rows,
        GameKind.PinballBreakout => (int)PinballBreakoutEngine.ArenaHeight,
        _ => 20
    };

    private void NotifyActiveStageVisibility()
    {
        OnPropertyChanged(nameof(ShowTetrisStage));
        OnPropertyChanged(nameof(ShowGomokuStage));
        OnPropertyChanged(nameof(ShowPuyoStage));
        OnPropertyChanged(nameof(ShowColumnsStage));
        OnPropertyChanged(nameof(ShowSnakeStage));
        OnPropertyChanged(nameof(ShowSnakeWpfStage));
        OnPropertyChanged(nameof(ShowSnakeDx11Stage));
        OnPropertyChanged(nameof(ShowSnakeTools));
        OnPropertyChanged(nameof(Show2048Stage));
        OnPropertyChanged(nameof(Show2048Tools));
        OnPropertyChanged(nameof(ShowReversiStage));
        OnPropertyChanged(nameof(ShowDarkChessStage));
        OnPropertyChanged(nameof(ShowPinballStage));
        OnPropertyChanged(nameof(ShowGomokuUndo));
        OnPropertyChanged(nameof(ShowGomokuThreatToggle));
        OnPropertyChanged(nameof(ShowLiveOpponentAiSelector));
        OnPropertyChanged(nameof(LiveOpponentAiDifficulty));
        OnPropertyChanged(nameof(ShowShiftButton));
        OnPropertyChanged(nameof(ShowSkillsToolbar));
        OnPropertyChanged(nameof(ActiveControlsMini));
        OnPropertyChanged(nameof(ShowOpponentBoard));
        OnPropertyChanged(nameof(ShowPureSoloCard));
    }

    private void BeginNewGameMatch(GameKind kind, int boardWidth, int startLevel, int seed, long startUnixMs, string? extraJson = null)
    {
        _activeGameKind = kind;
        var extra = ParseExtra(extraJson);

        lock (_stateLock)
        {
            DetachMultiGameEvents();
            _localEngine = null;
            _aiEngine = null;
            _aiPlayer = null;
            _gomokuEngine = null;
            _puyoEngine = null;
            _puyoAiEngine = null;
            _puyoAiPlayer = null;
            _puyoAutoPlay = null;
            _columnsEngine = null;
            _columnsAiEngine = null;
            _columnsAiPlayer = null;
            _columnsAutoPlay = null;

            _gomokuHintMove = null;
            _puyoHintPlan = null;
            _columnsHintPlan = null;
            _gomokuAiThinking = false;
            _gomokuThinkToken++;

            if (kind == GameKind.Gomoku)
            {
                _activeGomokuSize = GomokuConfig.NormalizeSize(boardWidth);
                // In 1P mode default to VS AI unless user explicitly selected local 2P hot-seat!
                if (!_isPvp) _isAiEnabledInMatch = GomokuVsAiSolo;
                _gomokuLocalStone = _isPvp
                    ? (extra.HostIsBlack ? GomokuStone.Black : GomokuStone.White)
                    : (GomokuLocalIsBlack ? GomokuStone.Black : GomokuStone.White);
                _gomokuEngine = new GomokuEngine(new GomokuConfig(_activeGomokuSize, seed, _gomokuLocalStone == GomokuStone.Black));
                _gomokuEngine.MovePlaced += OnGomokuMovePlaced;
                _gomokuEngine.GameEnded += OnGomokuGameEnded;
                _cachedGomokuSnap = _gomokuEngine.CreateSnapshot();
                _gomokuAiCooldownMs = _gomokuLocalStone == GomokuStone.White ? 550 : 380;
            }
            else if (kind == GameKind.Puyo)
            {
                Array.Clear(_puyoAiEngines);
                Array.Clear(_puyoAiPlayers);
                Array.Clear(_cachedPuyoOpps);
                Array.Clear(_puyoOppRanks);
                _localRank = 0;
                if (_isPvp) _activeOpponentCount = 1;

                _activePuyoColors = Math.Clamp(extra.ColorCount, 4, 5);
                var cfg = new PuyoConfig(6, 12, _activePuyoColors, startLevel, seed, _activeGarbageMode);
                _puyoEngine = new PuyoEngine(cfg);
                _puyoAutoPlay = new PuyoAiPlayer(_puyoEngine, LocalAiPlayDifficulty, seed ^ 0x99);
                _puyoEngine.PairLocked += _ => { PuyoLockVisual?.Invoke(true); PuyoSlotLockVisual?.Invoke(0); };
                _puyoEngine.ChainPopped += OnPuyoLocalChainPopped;
                _puyoEngine.AttackGenerated += OnPuyoLocalAttack;
                _puyoEngine.GarbageOffset += _ => PuyoOffsetClashVisual?.Invoke(WpfColor.FromRgb(0, 224, 255), WpfColor.FromRgb(255, 65, 165));
                _puyoEngine.GameOverTriggered += () => _dispatcher.BeginInvoke(OnPuyoLocalGameOver);

                if (_isAiEnabledInMatch && !_isPvp)
                {
                    int count = Math.Clamp(_activeOpponentCount, 1, MaxOpponentSlots);
                    for (int i = 0; i < count; i++)
                    {
                        int slotIdx = i;
                        int visualSlot = i + 1;
                        var eng = new PuyoEngine(cfg with { Seed = seed ^ (0x41B7 + i * 0x1735) });
                        eng.PairLocked += _ => { if (slotIdx == 0) PuyoLockVisual?.Invoke(false); PuyoSlotLockVisual?.Invoke(visualSlot); };
                        eng.ChainPopped += ev => { if (slotIdx == 0) PuyoChainPopVisual?.Invoke(false, ev, 6, 12); PuyoSlotChainPopVisual?.Invoke(visualSlot, ev, 6, 12); };
                        eng.AttackGenerated += (atk, c) =>
                        {
                            if (SessionState == GameSessionState.Playing && atk > 0)
                                RoutePuyoAttack(visualSlot, atk, c);
                        };
                        eng.GameOverTriggered += () => _dispatcher.BeginInvoke(() => OnPuyoAiGameOver(slotIdx));
                        var aiP = new PuyoAiPlayer(eng, _activeAiDiff, seed ^ (0x17 + i * 0x9E37), initialStaggerMs: i * 85);
                        aiP.Reset();
                        _puyoAiEngines[i] = eng;
                        _puyoAiPlayers[i] = aiP;
                        _cachedPuyoOpps[i] = eng.CreateSnapshot();
                    }
                    _puyoAiEngine = _puyoAiEngines[0];
                    _puyoAiPlayer = _puyoAiPlayers[0];
                }

                _remotePuyoSnap = _isPvp ? new PuyoSnapshot(6, 12, new byte[72], null, [], PuyoPhase.Falling, null, 0, 0, 0, 0, startLevel, 0, false, false) : null;
                _cachedPuyoLeft = _puyoEngine.CreateSnapshot();
                _cachedPuyoRight = _puyoAiEngine?.CreateSnapshot() ?? _remotePuyoSnap;
                if (_isPvp)
                {
                    int oppCount = _isMultiPeerRoom ? Math.Clamp(_room.GetActiveParticipants().Count - 1, 1, MaxOpponentSlots) : 1;
                    for (int i = 0; i < oppCount; i++)
                        _cachedPuyoOpps[i] = new PuyoSnapshot(6, 12, new byte[72], null, [], PuyoPhase.Falling, null, 0, 0, 0, 0, startLevel, 0, false, false);
                }
            }
            else if (kind is GameKind.Snake or GameKind.Game2048)
            {
                BeginSnakeOr2048Match(kind, boardWidth, startLevel, seed, extra);
            }
            else if (kind is GameKind.Reversi or GameKind.DarkChess)
            {
                BeginBoardGameMatch(kind, boardWidth, seed, extra);
            }
            else if (kind == GameKind.PinballBreakout)
            {
                BeginPinballMatch(seed, extra);
            }
            else if (kind == GameKind.Columns)
            {
                Array.Clear(_columnsAiEngines);
                Array.Clear(_columnsAiPlayers);
                Array.Clear(_cachedColumnsOpps);
                Array.Clear(_columnsOppRanks);
                _localRank = 0;
                if (_isPvp) _activeOpponentCount = 1;

                _activeColumnsWidth = Math.Clamp(boardWidth, 6, 14);
                _activeColumnsHeight = Math.Clamp(extra.BoardHeight > 0 ? extra.BoardHeight : GetSelectedColumnsPreset().Height, 8, 16);
                _activeColumnsColors = Math.Clamp(extra.ColorCount, 5, 6);
                _activeMagicGem = extra.EnableMagicGem;
                _activeColumnsShapeMode = (ColumnsPieceShapeMode)extra.PieceShapeMode;
                var cfg = new ColumnsConfig(_activeColumnsWidth, _activeColumnsHeight, _activeColumnsColors, startLevel, seed, _activeMagicGem, _activeColumnsShapeMode, _activeGarbageMode);
                _columnsEngine = new ColumnsEngine(cfg);
                _columnsAutoPlay = new ColumnsAiPlayer(_columnsEngine, LocalAiPlayDifficulty, seed ^ 0x77);
                _columnsEngine.PieceCycled += _ => ColumnsCycleVisual?.Invoke(true);
                _columnsEngine.MatchCleared += OnColumnsLocalMatchCleared;
                _columnsEngine.AttackGenerated += OnColumnsLocalAttack;
                _columnsEngine.GarbageRowsRisen += rows => { ColumnsStoneRiseVisual?.Invoke(true, rows); ColumnsSlotStoneRiseVisual?.Invoke(0, rows); };
                _columnsEngine.GameOverTriggered += () => _dispatcher.BeginInvoke(OnColumnsLocalGameOver);

                if (_isAiEnabledInMatch && !_isPvp)
                {
                    int count = Math.Clamp(_activeOpponentCount, 1, MaxOpponentSlots);
                    for (int i = 0; i < count; i++)
                    {
                        int slotIdx = i;
                        int visualSlot = i + 1;
                        var eng = new ColumnsEngine(cfg with { Seed = seed ^ (0x62C9 + i * 0x1B93) });
                        eng.MatchCleared += ev => { if (slotIdx == 0) ColumnsClearVisual?.Invoke(false, ev, _activeColumnsWidth, _activeColumnsHeight); ColumnsSlotClearVisual?.Invoke(visualSlot, ev, _activeColumnsWidth, _activeColumnsHeight); };
                        eng.GarbageRowsRisen += rows => { if (slotIdx == 0) ColumnsStoneRiseVisual?.Invoke(false, rows); ColumnsSlotStoneRiseVisual?.Invoke(visualSlot, rows); };
                        eng.AttackGenerated += (rows, c) =>
                        {
                            if (SessionState == GameSessionState.Playing && rows > 0)
                                RouteColumnsAttack(visualSlot, rows, c);
                        };
                        eng.GameOverTriggered += () => _dispatcher.BeginInvoke(() => OnColumnsAiGameOver(slotIdx));
                        var aiP = new ColumnsAiPlayer(eng, _activeAiDiff, seed ^ (0x29 + i * 0x9E37), initialStaggerMs: i * 85);
                        aiP.Reset();
                        _columnsAiEngines[i] = eng;
                        _columnsAiPlayers[i] = aiP;
                        _cachedColumnsOpps[i] = eng.CreateSnapshot();
                    }
                    _columnsAiEngine = _columnsAiEngines[0];
                    _columnsAiPlayer = _columnsAiPlayers[0];
                }

                _remoteColumnsSnap = _isPvp ? new ColumnsSnapshot(_activeColumnsWidth, _activeColumnsHeight, new byte[_activeColumnsWidth * _activeColumnsHeight], null, [], ColumnsPhase.Falling, null, 0, 0, 0, 0, startLevel, 0, false, false) : null;
                _cachedColumnsLeft = _columnsEngine.CreateSnapshot();
                _cachedColumnsRight = _columnsAiEngine?.CreateSnapshot() ?? _remoteColumnsSnap;
                if (_isPvp)
                {
                    int oppCount = _isMultiPeerRoom ? Math.Clamp(_room.GetActiveParticipants().Count - 1, 1, MaxOpponentSlots) : 1;
                    for (int i = 0; i < oppCount; i++)
                        _cachedColumnsOpps[i] = new ColumnsSnapshot(_activeColumnsWidth, _activeColumnsHeight, new byte[_activeColumnsWidth * _activeColumnsHeight], null, [], ColumnsPhase.Falling, null, 0, 0, 0, 0, startLevel, 0, false, false);
                }
            }
        }

        // 3~4 player Puyo / Columns (solo AI or LAN room) default to 1:1 Equal mode so the canvas picks the largest optimal grid/row!
        if ((kind == GameKind.Puyo && ActivePuyoParticipantCount >= 3) || (kind == GameKind.Columns && ActiveColumnsParticipantCount >= 3))
            SelectedLayoutRatio = GameLayoutRatio.Equal;

        OnPropertyChanged(nameof(ShowAttackTargetSelector));
        OnPropertyChanged(nameof(ActivePuyoParticipantCount));
        OnPropertyChanged(nameof(ActiveColumnsParticipantCount));

        _usedLocalAutoPlay = EnableLocalAiPlay;
        _matchRecorded = false;
        _rematchSent = false;
        _rematchReceived = false;
        UpdateRematchButtonLabel();
        IsPaused = false;
        LeftStatusOverlay = string.Empty;
        RightStatusOverlay = string.Empty;
        StatusMessage = string.Empty;
        ResetInputState();

        double waitSec = Math.Max(0.4, (startUnixMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000.0);
        _countdownRemaining = kind is GameKind.Gomoku or GameKind.Reversi or GameKind.DarkChess ? 0.85 : Math.Min(3.0, waitSec);
        _syncAccumulatorMs = 0;

        OnPropertyChanged(nameof(OpponentTitle));
        OnPropertyChanged(nameof(OpponentBadge));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(IsPvpMatch));

        SessionState = GameSessionState.Countdown;
        NotifyActiveStageVisibility();
        StageConfigChanged?.Invoke();

        _stopwatch.Restart();
        _lastTickSec = 0;
        if (!_snakeRenderHooked) _tickTimer.Start();
        FocusStageRequested?.Invoke();
    }

    private void TickActiveMultiGame(double deltaMs)
    {
        if (_activeGameKind is GameKind.Snake or GameKind.Game2048)
        {
            TickSnakeOr2048(deltaMs);
            return;
        }
        if (_activeGameKind is GameKind.Reversi or GameKind.DarkChess)
        {
            TickBoardGame(deltaMs);
            return;
        }
        if (_activeGameKind == GameKind.PinballBreakout)
        {
            TickPinballGame(deltaMs);
            return;
        }

        if (_activeGameKind == GameKind.Gomoku && _gomokuEngine is not null)
        {
            if (!_gomokuEngine.IsGameOver)
            {
                bool isAiTurn = (!_isPvp && _isAiEnabledInMatch && _gomokuEngine.CurrentTurn != _gomokuLocalStone)
                    || EnableLocalAiPlay;

                if (isAiTurn && !_gomokuAiThinking)
                {
                    _gomokuAiCooldownMs -= deltaMs;
                    if (_gomokuAiCooldownMs <= 0)
                        RunGomokuAiAsync(_gomokuEngine.CurrentTurn, EnableLocalAiPlay && _gomokuEngine.CurrentTurn == _gomokuLocalStone ? LocalAiPlayDifficulty : _activeAiDiff);
                }
                else if (ShowAiHint && _gomokuHintMove is null && !_gomokuAiThinking && GomokuCanLocalMove)
                {
                    var board = _gomokuEngine.CloneRawBoard();
                    int sz = _gomokuEngine.Size;
                    var turn = _gomokuEngine.CurrentTurn;
                    int tok = _gomokuThinkToken;
                    _ = Task.Run(() =>
                    {
                        var move = GomokuAiPlayer.ChooseBestMove(board, sz, turn, TetrisAiDifficulty.Hard, new Random(tok + 1), 160);
                        _dispatcher.BeginInvoke(() =>
                        {
                            if (tok == _gomokuThinkToken && _gomokuEngine is not null && !_gomokuEngine.IsGameOver)
                            {
                                _gomokuHintMove = move;
                                StageConfigChanged?.Invoke();
                            }
                        });
                    });
                }
            }
            _cachedGomokuSnap = _gomokuEngine.CreateSnapshot();
            CurrentScore = _gomokuEngine.MoveCount;
            CurrentLines = 0;
            CurrentLevel = _gomokuEngine.Size;
            return;
        }

        if (_activeGameKind == GameKind.Puyo && _puyoEngine is not null)
        {
            ProcessMultiGameHeldKeys(deltaMs);
            PuyoSnapshot? ls, rs;
            lock (_stateLock)
            {
                if (EnableLocalAiPlay && _puyoAutoPlay is not null)
                {
                    _puyoAutoPlay.Difficulty = LocalAiPlayDifficulty;
                    _puyoAutoPlay.Tick(deltaMs);
                }
                else _puyoEngine.Tick(deltaMs);

                if (_isAiEnabledInMatch && !_isPvp)
                {
                    for (int i = 0; i < _activeOpponentCount; i++)
                    {
                        if (_puyoAiEngines[i] is { IsGameOver: false })
                            _puyoAiPlayers[i]?.Tick(deltaMs);
                        _cachedPuyoOpps[i] = _puyoAiEngines[i]?.CreateSnapshot();
                    }
                    rs = _cachedPuyoOpps[0];
                }
                else
                {
                    rs = _remotePuyoSnap;
                    if (_isPvp && !_isMultiPeerRoom) _cachedPuyoOpps[0] = _remotePuyoSnap;
                }
                ls = _puyoEngine.CreateSnapshot();
                _cachedPuyoLeft = ls;
                _cachedPuyoRight = rs;
            }
            if (ls is not null)
            {
                CurrentScore = ls.Score;
                CurrentLines = ls.ChainsCleared;
                CurrentLevel = ls.Level;
                if (ShowAiHint && ls.Active is { } act && !ls.IsGameOver)
                {
                    if (_puyoHintPlan is null || act.PivotX != _puyoHintPivotX || act.PivotColor != _puyoHintColor)
                    {
                        _puyoHintPivotX = act.PivotX;
                        _puyoHintColor = act.PivotColor;
                        _puyoHintPlan = PuyoAiPlayer.ChooseBestMove(_puyoEngine, TetrisAiDifficulty.Hard, _hintRng);
                        StageConfigChanged?.Invoke();
                    }
                }
                else if (_puyoHintPlan is not null) { _puyoHintPlan = null; StageConfigChanged?.Invoke(); }

                if (_isPvp && (_isMultiPeerRoom || _activeOpponentId is not null) && _activeMatchId is not null)
                {
                    _syncAccumulatorMs += deltaMs;
                    if (_syncAccumulatorMs >= (IsBrudpWarning ? 220 : 95))
                    {
                        _syncAccumulatorMs = 0;
                        SendPuyoSnapshot(ls);
                    }
                }
            }
            return;
        }

        if (_activeGameKind == GameKind.Columns && _columnsEngine is not null)
        {
            ProcessMultiGameHeldKeys(deltaMs);
            ColumnsSnapshot? ls, rs;
            lock (_stateLock)
            {
                if (EnableLocalAiPlay && _columnsAutoPlay is not null)
                {
                    _columnsAutoPlay.Difficulty = LocalAiPlayDifficulty;
                    _columnsAutoPlay.Tick(deltaMs);
                }
                else _columnsEngine.Tick(deltaMs);

                if (_isAiEnabledInMatch && !_isPvp)
                {
                    for (int i = 0; i < _activeOpponentCount; i++)
                    {
                        if (_columnsAiEngines[i] is { IsGameOver: false })
                            _columnsAiPlayers[i]?.Tick(deltaMs);
                        _cachedColumnsOpps[i] = _columnsAiEngines[i]?.CreateSnapshot();
                    }
                    rs = _cachedColumnsOpps[0];
                }
                else
                {
                    rs = _remoteColumnsSnap;
                    if (_isPvp && !_isMultiPeerRoom) _cachedColumnsOpps[0] = _remoteColumnsSnap;
                }
                ls = _columnsEngine.CreateSnapshot();
                _cachedColumnsLeft = ls;
                _cachedColumnsRight = rs;
            }
            if (ls is not null)
            {
                CurrentScore = ls.Score;
                CurrentLines = ls.GemsCleared;
                CurrentLevel = ls.Level;
                if (ShowAiHint && ls.Active is { } act && !ls.IsGameOver)
                {
                    int h = HashCode.Combine(act.Kind, _columnsEngine.ActiveRotation, act.X, act.Cells.Length, act.Cells.Length > 0 ? act.Cells[0].Gem : ColumnsGem.Empty, act.Cells.Length > 1 ? act.Cells[1].Gem : ColumnsGem.Empty);
                    if (_columnsHintPlan is null || h != _columnsHintHash)
                    {
                        _columnsHintHash = h;
                        _columnsHintTop = act.Cells.Length > 0 ? act.Cells[0].Gem : ColumnsGem.Empty;
                        _columnsHintPlan = ColumnsAiPlayer.ChooseBestMove(_columnsEngine, TetrisAiDifficulty.Hard, _hintRng);
                        StageConfigChanged?.Invoke();
                    }
                }
                else if (_columnsHintPlan is not null) { _columnsHintPlan = null; StageConfigChanged?.Invoke(); }

                if (_isPvp && (_isMultiPeerRoom || _activeOpponentId is not null) && _activeMatchId is not null)
                {
                    _syncAccumulatorMs += deltaMs;
                    if (_syncAccumulatorMs >= (IsBrudpWarning ? 220 : 95))
                    {
                        _syncAccumulatorMs = 0;
                        SendColumnsSnapshot(ls);
                    }
                }
            }
        }
    }

    private void ProcessMultiGameHeldKeys(double deltaMs)
    {
        if (IsPaused || SessionState != GameSessionState.Playing) return;
        if (_horizDir != 0)
        {
            _mgHorizMs += deltaMs;
            double th = _mgHorizDas ? 45 : 150;
            if (_mgHorizMs >= th)
            {
                _mgHorizMs -= th;
                _mgHorizDas = true;
                if (_activeGameKind == GameKind.Puyo) _puyoEngine?.TryMove(_horizDir, 0);
                else if (_activeGameKind == GameKind.Columns) _columnsEngine?.TryMove(_horizDir, 0);
            }
        }
        // Soft drop is handled directly inside PuyoEngine/ColumnsEngine.GetEffectiveGravityIntervalMs() for seamless smooth gliding.
    }

    private bool HandleMultiGameKeyDown(Key key, bool isRepeat)
    {
        if (key == Key.H && !isRepeat) { ShowAiHint = !ShowAiHint; return true; }
        if (_activeGameKind is GameKind.Snake or GameKind.Game2048)
            return SessionState == GameSessionState.Playing && !IsPaused && HandleSnakeOr2048KeyDown(key, isRepeat);
        if (_activeGameKind == GameKind.PinballBreakout)
            return HandlePinballKeyDown(key, isRepeat);
        if (_activeGameKind is GameKind.Gomoku or GameKind.Reversi or GameKind.DarkChess)
        {
            if (key == Key.Z && !isRepeat && !_isPvp)
            {
                ExecuteGomokuUndo();
                return true;
            }
            return false;
        }
        if (SessionState != GameSessionState.Playing || IsPaused) return false;

        switch (key)
        {
            case Key.Left:
            case Key.A:
                if (!isRepeat)
                {
                    _keyLeftHeld = true; _horizDir = -1; _mgHorizMs = 0; _mgHorizDas = false;
                    if (_activeGameKind == GameKind.Puyo) _puyoEngine?.TryMove(-1, 0);
                    else _columnsEngine?.TryMove(-1, 0);
                }
                return true;
            case Key.Right:
            case Key.D:
                if (!isRepeat)
                {
                    _keyRightHeld = true; _horizDir = 1; _mgHorizMs = 0; _mgHorizDas = false;
                    if (_activeGameKind == GameKind.Puyo) _puyoEngine?.TryMove(1, 0);
                    else _columnsEngine?.TryMove(1, 0);
                }
                return true;
            case Key.Down:
            case Key.S:
                if (!isRepeat)
                {
                    if (_activeGameKind == GameKind.Puyo) _puyoEngine?.SetSoftDrop(true);
                    else _columnsEngine?.SetSoftDrop(true);
                }
                return true;
            case Key.Up:
            case Key.X:
            case Key.W:
                if (!isRepeat)
                {
                    if (_activeGameKind == GameKind.Puyo) _puyoEngine?.TryRotate(+1);
                    else _columnsEngine?.TryRotate(+1);
                }
                return true;
            case Key.Z:
                if (!isRepeat)
                {
                    if (_activeGameKind == GameKind.Puyo) _puyoEngine?.TryRotate(-1);
                    else _columnsEngine?.TryRotate(-1);
                }
                return true;
            case Key.C:
            case Key.LeftShift:
            case Key.RightShift:
                if (!isRepeat && _activeGameKind == GameKind.Columns)
                {
                    _columnsEngine?.TryCycle(+1);
                    return true;
                }
                return false;
            case Key.Space:
                if (!isRepeat)
                {
                    if (_activeGameKind == GameKind.Puyo)
                    {
                        var prePair = _puyoEngine?.CreateSnapshot().Active;
                        if (prePair is not null) PuyoHardDropVisual?.Invoke(true, prePair);
                        _puyoEngine?.HardDrop();
                    }
                    else
                    {
                        var preAct = _columnsEngine?.CreateSnapshot().Active;
                        if (preAct is not null) ColumnsHardDropVisual?.Invoke(true, preAct);
                        _columnsEngine?.HardDrop();
                    }
                }
                return true;
            default:
                return false;
        }
    }

    public void HandleGomokuCellClick(int x, int y)
    {
        if (!GomokuCanLocalMove || _gomokuEngine is null) return;
        GomokuStone? expected = (_isPvp || _isAiEnabledInMatch) ? _gomokuLocalStone : null;
        if (_gomokuEngine.TryPlace(x, y, expected))
        {
            _gomokuHintMove = null;
            _gomokuThinkToken++;
            _gomokuAiCooldownMs = 340;
            if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
            {
                _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                {
                    MatchId = _activeMatchId,
                    EventType = "GomokuMove",
                    JsonData = JsonSerializer.Serialize(new GomokuMoveDto(x, y, (int)_gomokuLocalStone))
                });
            }
            OnPropertyChanged(nameof(GomokuCanLocalMove));
            OnPropertyChanged(nameof(GomokuIsAiThinking));
            StageConfigChanged?.Invoke();
        }
    }

    private void ExecuteGomokuUndo()
    {
        if (_activeGameKind is GameKind.Reversi or GameKind.DarkChess)
        {
            ExecuteBoardGameUndo();
            return;
        }
        if (_activeGameKind != GameKind.Gomoku || _isPvp || _gomokuEngine is null || _gomokuEngine.MoveCount == 0) return;
        _gomokuThinkToken++;
        _gomokuAiThinking = false;
        _gomokuHintMove = null;
        _gomokuEngine.UndoLast(_isAiEnabledInMatch ? 2 : 1);
        _cachedGomokuSnap = _gomokuEngine.CreateSnapshot();
        if (SessionState == GameSessionState.Ended)
        {
            SessionState = GameSessionState.Playing;
            LeftStatusOverlay = string.Empty;
        }
        StageConfigChanged?.Invoke();
    }

    private void RunGomokuAiAsync(GomokuStone turn, TetrisAiDifficulty diff)
    {
        if (_gomokuEngine is null || _gomokuEngine.IsGameOver) return;
        _gomokuAiThinking = true;
        int tok = ++_gomokuThinkToken;
        var board = _gomokuEngine.CloneRawBoard();
        int sz = _gomokuEngine.Size;
        StageConfigChanged?.Invoke();

        _ = Task.Run(() =>
        {
            int timeMs = diff == TetrisAiDifficulty.Master ? 420 : 250;
            var plan = GomokuAiPlayer.ChooseBestMove(board, sz, turn, diff, new Random(Environment.TickCount ^ tok), timeMs);
            _dispatcher.BeginInvoke(() =>
            {
                if (tok != _gomokuThinkToken || _gomokuEngine is null || _gomokuEngine.IsGameOver || SessionState != GameSessionState.Playing)
                {
                    _gomokuAiThinking = false;
                    return;
                }
                _gomokuAiThinking = false;
                _gomokuHintMove = null;
                _gomokuEngine.TryPlace(plan.X, plan.Y, turn);
                _gomokuAiCooldownMs = 360;
                if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null && turn == _gomokuLocalStone)
                {
                    _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                    {
                        MatchId = _activeMatchId,
                        EventType = "GomokuMove",
                        JsonData = JsonSerializer.Serialize(new GomokuMoveDto(plan.X, plan.Y, (int)turn))
                    });
                }
                StageConfigChanged?.Invoke();
            });
        });
    }

    private void OnGomokuMovePlaced(GomokuMoveRecord rec)
    {
        _cachedGomokuSnap = _gomokuEngine?.CreateSnapshot();
        GomokuStoneVisual?.Invoke(rec.X, rec.Y, rec.Stone, _gomokuEngine?.Size ?? 15);
    }

    private void OnGomokuGameEnded(GomokuStone winner, GomokuCell[] winLine)
    {
        _cachedGomokuSnap = _gomokuEngine?.CreateSnapshot();
        if (winLine.Length >= 5)
            GomokuWinVisual?.Invoke(winLine, winner);
        bool localWon = winner == _gomokuLocalStone;
        _dispatcher.BeginInvoke(() => FinishMultiGameMatch(localWon, isDraw: winner == GomokuStone.Empty));
    }

    private List<int> SelectPuyoTargets(int fromSlot)
    {
        var alive = new List<int>(4);
        if (fromSlot != 0 && _puyoEngine is { IsGameOver: false }) alive.Add(0);
        for (int i = 0; i < _activeOpponentCount; i++)
            if (i + 1 != fromSlot && _puyoAiEngines[i] is { IsGameOver: false }) alive.Add(i + 1);
        return PickTargetsByMode(alive, s => s == 0 ? (_puyoEngine?.Score ?? 0) : (_puyoAiEngines[s - 1]?.Score ?? 0));
    }

    private List<int> SelectColumnsTargets(int fromSlot)
    {
        var alive = new List<int>(4);
        if (fromSlot != 0 && _columnsEngine is { IsGameOver: false }) alive.Add(0);
        for (int i = 0; i < _activeOpponentCount; i++)
            if (i + 1 != fromSlot && _columnsAiEngines[i] is { IsGameOver: false }) alive.Add(i + 1);
        return PickTargetsByMode(alive, s => s == 0 ? (_columnsEngine?.Score ?? 0) : (_columnsAiEngines[s - 1]?.Score ?? 0));
    }

    private List<int> PickTargetsByMode(List<int> alive, Func<int, int> getScore)
    {
        if (alive.Count == 0) return alive;
        return SelectedAttackTargetMode switch
        {
            GameAttackTargetMode.RandomAlive => [alive[_hintRng.Next(alive.Count)]],
            GameAttackTargetMode.TopScore => [alive.OrderByDescending(getScore).First()],
            _ => alive
        };
    }

    private void RoutePuyoAttack(int fromSlot, int atk, byte colorId)
    {
        if (atk <= 0 || !_activeGarbageAttacksEnabled) return;
        var col = PuyoAccentColor(colorId);
        foreach (int tgt in SelectPuyoTargets(fromSlot))
        {
            PuyoSlotAttackBeamVisual?.Invoke(fromSlot, tgt, atk, col);
            if (fromSlot == 0 && tgt == 1) PuyoAttackBeamVisual?.Invoke(true, atk, col);
            else if (fromSlot == 1 && tgt == 0) PuyoAttackBeamVisual?.Invoke(false, atk, col);
            if (tgt == 0) _puyoEngine?.ReceiveGarbage(atk);
            else _puyoAiEngines[tgt - 1]?.ReceiveGarbage(atk);
        }
    }

    private void RouteColumnsAttack(int fromSlot, int rows, byte colorId)
    {
        if (rows <= 0 || !_activeGarbageAttacksEnabled) return;
        var col = ColumnsAccentColor(colorId);
        foreach (int tgt in SelectColumnsTargets(fromSlot))
        {
            ColumnsSlotAttackBeamVisual?.Invoke(fromSlot, tgt, rows, col);
            if (fromSlot == 0 && tgt == 1) ColumnsAttackBeamVisual?.Invoke(true, rows, col);
            else if (fromSlot == 1 && tgt == 0) ColumnsAttackBeamVisual?.Invoke(false, rows, col);
            if (tgt == 0) _columnsEngine?.ReceiveGarbageRows(rows);
            else _columnsAiEngines[tgt - 1]?.ReceiveGarbageRows(rows);
        }
    }

    private void OnPuyoLocalGameOver()
    {
        if (SessionState == GameSessionState.Ended) return;
        if (_isMultiPeerRoom && _activeMatchId is not null)
        {
            if (_cachedPuyoLeft is not null) SendPuyoSnapshot(_cachedPuyoLeft);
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
                    FinalScore = _puyoEngine?.Score ?? 0,
                    FinalLines = _puyoEngine?.ChainsCleared ?? 0
                });
            }
            LeftStatusOverlay = LocalizationService.Instance["Games.YouLose"];
            StageConfigChanged?.Invoke();
            return;
        }
        int alive = 0;
        for (int i = 0; i < _activeOpponentCount; i++) if (_puyoAiEngines[i] is { IsGameOver: false }) alive++;
        _localRank = _isPvp ? 2 : Math.Max(1, alive + 1);
        for (int i = 0; i < _puyoAiEngines.Length; i++) _puyoAiEngines[i]?.Stop();
        FinishMultiGameMatch(localWon: false);
    }

    private void OnPuyoAiGameOver(int slotIdx)
    {
        if (SessionState == GameSessionState.Ended) return;
        if (_puyoOppRanks[slotIdx] == 0)
        {
            int alive = _puyoEngine is { IsGameOver: false } ? 1 : 0;
            for (int i = 0; i < _activeOpponentCount; i++) if (_puyoAiEngines[i] is { IsGameOver: false }) alive++;
            _puyoOppRanks[slotIdx] = Math.Max(2, alive + 1);
        }
        _cachedPuyoOpps[slotIdx] = _puyoAiEngines[slotIdx]?.CreateSnapshot();
        if (slotIdx == 0) _cachedPuyoRight = _cachedPuyoOpps[0];
        BoardKoShatterVisual?.Invoke(slotIdx + 1);
        bool anyAlive = false;
        for (int i = 0; i < _activeOpponentCount; i++) if (_puyoAiEngines[i] is { IsGameOver: false }) { anyAlive = true; break; }
        if (!anyAlive) { _localRank = 1; _puyoEngine?.Stop(); FinishMultiGameMatch(localWon: true); }
    }

    private void OnColumnsLocalGameOver()
    {
        if (SessionState == GameSessionState.Ended) return;
        if (_isMultiPeerRoom && _activeMatchId is not null)
        {
            if (_cachedColumnsLeft is not null) SendColumnsSnapshot(_cachedColumnsLeft);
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
                    FinalScore = _columnsEngine?.Score ?? 0,
                    FinalLines = _columnsEngine?.GemsCleared ?? 0
                });
            }
            LeftStatusOverlay = LocalizationService.Instance["Games.YouLose"];
            StageConfigChanged?.Invoke();
            return;
        }
        int alive = 0;
        for (int i = 0; i < _activeOpponentCount; i++) if (_columnsAiEngines[i] is { IsGameOver: false }) alive++;
        _localRank = _isPvp ? 2 : Math.Max(1, alive + 1);
        for (int i = 0; i < _columnsAiEngines.Length; i++) _columnsAiEngines[i]?.Stop();
        FinishMultiGameMatch(localWon: false);
    }

    private void OnColumnsAiGameOver(int slotIdx)
    {
        if (SessionState == GameSessionState.Ended) return;
        if (_columnsOppRanks[slotIdx] == 0)
        {
            int alive = _columnsEngine is { IsGameOver: false } ? 1 : 0;
            for (int i = 0; i < _activeOpponentCount; i++) if (_columnsAiEngines[i] is { IsGameOver: false }) alive++;
            _columnsOppRanks[slotIdx] = Math.Max(2, alive + 1);
        }
        _cachedColumnsOpps[slotIdx] = _columnsAiEngines[slotIdx]?.CreateSnapshot();
        if (slotIdx == 0) _cachedColumnsRight = _cachedColumnsOpps[0];
        BoardKoShatterVisual?.Invoke(slotIdx + 1);
        bool anyAlive = false;
        for (int i = 0; i < _activeOpponentCount; i++) if (_columnsAiEngines[i] is { IsGameOver: false }) { anyAlive = true; break; }
        if (!anyAlive) { _localRank = 1; _columnsEngine?.Stop(); FinishMultiGameMatch(localWon: true); }
    }

    private void OnPuyoLocalChainPopped(PuyoClearEvent ev)
    {
        PuyoChainPopVisual?.Invoke(true, ev, 6, 12);
        PuyoSlotChainPopVisual?.Invoke(0, ev, 6, 12);
        if (_isPvp && _activeMatchId is not null)
        {
            var payload = new GameEventPayload
            {
                MatchId = _activeMatchId,
                SlotIndex = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                EventType = "PuyoPop",
                Value = ev.ChainNumber,
                FinalScore = ev.ClearedCount
            };
            if (_isMultiPeerRoom && _isRoomHost) BroadcastRoomEventToOthers(null, payload);
            else if (_activeOpponentId is not null) _engine.SendGameEvent(_activeOpponentId, payload);
        }
    }

    private void OnPuyoLocalAttack(int atk, byte colorId)
    {
        if (_isPvp && _activeMatchId is not null)
        {
            if (_isMultiPeerRoom && _isRoomHost)
            {
                RouteMultiRoomAttackFromHost(0, atk, colorId, Guid.NewGuid().ToString("N"));
            }
            else if (_activeOpponentId is not null)
            {
                if (!_activeGarbageAttacksEnabled) return;
                if (!_isMultiPeerRoom)
                {
                    PuyoAttackBeamVisual?.Invoke(true, atk, PuyoAccentColor(colorId));
                    PuyoSlotAttackBeamVisual?.Invoke(0, 1, atk, PuyoAccentColor(colorId));
                }
                _engine.SendGameAttack(_activeOpponentId, new GameAttackPayload
                {
                    MatchId = _activeMatchId,
                    AttackId = Guid.NewGuid().ToString("N"),
                    FromSlot = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                    Lines = atk,
                    AccentColorId = colorId
                });
            }
        }
        else if (_isAiEnabledInMatch)
        {
            RoutePuyoAttack(0, atk, colorId);
        }
    }

    private void OnColumnsLocalMatchCleared(ColumnsClearEvent ev)
    {
        ColumnsClearVisual?.Invoke(true, ev, _activeColumnsWidth, _activeColumnsHeight);
        ColumnsSlotClearVisual?.Invoke(0, ev, _activeColumnsWidth, _activeColumnsHeight);
        if (_isPvp && _activeMatchId is not null)
        {
            var payload = new GameEventPayload
            {
                MatchId = _activeMatchId,
                SlotIndex = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                EventType = "ColumnsClear",
                Value = ev.ChainNumber,
                FinalScore = ev.ClearedCount,
                JsonData = JsonSerializer.Serialize(ev.MatchLines)
            };
            if (_isMultiPeerRoom && _isRoomHost) BroadcastRoomEventToOthers(null, payload);
            else if (_activeOpponentId is not null) _engine.SendGameEvent(_activeOpponentId, payload);
        }
    }

    private void OnColumnsLocalAttack(int rows, byte colorId)
    {
        if (_isPvp && _activeMatchId is not null)
        {
            if (_isMultiPeerRoom && _isRoomHost)
            {
                RouteMultiRoomAttackFromHost(0, rows, colorId, Guid.NewGuid().ToString("N"));
            }
            else if (_activeOpponentId is not null)
            {
                if (!_activeGarbageAttacksEnabled) return;
                if (!_isMultiPeerRoom)
                {
                    ColumnsAttackBeamVisual?.Invoke(true, rows, ColumnsAccentColor(colorId));
                    ColumnsSlotAttackBeamVisual?.Invoke(0, 1, rows, ColumnsAccentColor(colorId));
                }
                _engine.SendGameAttack(_activeOpponentId, new GameAttackPayload
                {
                    MatchId = _activeMatchId,
                    AttackId = Guid.NewGuid().ToString("N"),
                    FromSlot = (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)),
                    Lines = rows,
                    AccentColorId = colorId
                });
            }
        }
        else if (_isAiEnabledInMatch)
        {
            RouteColumnsAttack(0, rows, colorId);
        }
    }

    private void FinishMultiGameMatch(bool localWon, bool isDraw = false)
    {
        if (SessionState == GameSessionState.Ended) return;
        _tickTimer.Stop();
        _gomokuThinkToken++;
        _gomokuAiThinking = false;
        SessionState = GameSessionState.Ended;

        if (_isPvp && !localWon && !isDraw && _activeOpponentId is not null && _activeMatchId is not null)
        {
            _engine.SendGameEvent(_activeOpponentId, new GameEventPayload { MatchId = _activeMatchId, EventType = "GameOver", FinalScore = CurrentScore, FinalLines = CurrentLines });
        }

        bool isPureSolo = !_isPvp && !_isAiEnabledInMatch && _activeGameKind is not (GameKind.Gomoku or GameKind.Reversi or GameKind.DarkChess);
        if (isDraw)
        {
            LeftStatusOverlay = "DRAW";
            StatusMessage = LocalizationService.Instance["Games.DrawBanner"];
        }
        else if (isPureSolo)
        {
            LeftStatusOverlay = "GAME OVER";
            StatusMessage = LocalizationService.Instance.Format("Games.SoloFinished", CurrentScore, CurrentLines);
        }
        else if (localWon)
        {
            LeftStatusOverlay = _activeOpponentCount >= 2
                ? LocalizationService.Instance.Format("Games.WinRankBadge", 1)
                : LocalizationService.Instance["Games.YouWin"];
            RightStatusOverlay = LocalizationService.Instance["Games.OpponentLose"];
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

        if (!_matchRecorded)
        {
            _matchRecorded = true;
            string aiTag = _activeOpponentCount > 1 ? $"{_activeOpponentCount}Ai{_activeAiDiff}" : $"Ai{_activeAiDiff}";
            string mode = _isPvp ? (_usedLocalAutoPlay ? "AutoPvp" : "Pvp")
                : (_isAiEnabledInMatch ? (_usedLocalAutoPlay ? $"Auto{aiTag}" : aiTag) : "Solo");
            string? opp = _isPvp ? _activeOpponentName : (_isAiEnabledInMatch ? (_activeOpponentCount > 1 ? $"{_activeOpponentCount}×AI-{_activeAiDiff}" : $"AI-{_activeAiDiff}") : null);
            int widthKey = _activeGameKind switch
            {
                GameKind.Gomoku => _activeGomokuSize,
                GameKind.Columns => _activeColumnsWidth,
                GameKind.Snake => _activeSnakeWidth,
                GameKind.Game2048 => _active2048Size,
                GameKind.Reversi => _activeReversiSize,
                GameKind.DarkChess => DarkChessEngine.Cols,
                GameKind.PinballBreakout => (int)(_cachedPinballSnap?.Map ?? SelectedPinballMap) + 1,
                _ => 6
            };
            try
            {
                _engine.RecordGameScore(_activeGameKind.ToProtocolName(), widthKey, mode, CurrentScore, CurrentLines, CurrentLevel, !isPureSolo && localWon && !isDraw, opp);
                RefreshStats();
            }
            catch { }
        }

        OnPropertyChanged(nameof(CanPause));
        UpdateRematchButtonLabel();
    }

    private void SendPuyoSnapshot(PuyoSnapshot s)
        => SendPuyoSnapshotForSlot(s, (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)), isAi: false, aiIdx: 0);

    private void SendColumnsSnapshot(ColumnsSnapshot s)
        => SendColumnsSnapshotForSlot(s, (byte)Math.Max(0, _room.FindGlobalSlotByDevice(_engine.Settings.DeviceId)), isAi: false, aiIdx: 0);

    private bool HandleMultiGameStateSync(GameStateSyncPayload sync)
    {
        if (_activeGameKind == GameKind.Tetris || string.IsNullOrEmpty(sync.ExtraJson)) return false;
        if (HandleSnakeStateSync(sync)) return true;
        if (Handle2048StateSync(sync)) return true;
        if (HandleBoardGameStateSync(sync)) return true;
        if (HandlePinballStateSync(sync)) return true;
        try
        {
            if (_activeGameKind == GameKind.Puyo)
            {
                var d = JsonSerializer.Deserialize<PuyoStateDto>(sync.ExtraJson);
                if (d is null) return true;
                byte[]? cells = null;
                if (!string.IsNullOrEmpty(sync.CellsBase64) || sync.Seq > 0)
                {
                    if (!_room.TryApplyStateSync(sync, out cells, out _) || cells is null) return true;
                }
                else
                {
                    cells = Convert.FromBase64String(d.CellsBase64);
                }
                bool[]? flash = string.IsNullOrEmpty(d.FlashBase64) ? null : Convert.FromBase64String(d.FlashBase64).Select(x => x != 0).ToArray();
                var act = d.ActivePivot > 0 ? new PuyoPairState((PuyoColor)d.ActivePivot, (PuyoColor)d.ActiveSub, d.PivotX, d.PivotY, d.Rotation, d.GhostPivotY, d.GhostSubY, sync.FallProgress) : null;
                var snap = new PuyoSnapshot(d.Width, d.Height, cells, act, [], (PuyoPhase)d.Phase, flash, d.Score, d.ChainsCleared, d.MaxChain, d.CurrentChain, d.Level, d.PendingGarbage, d.IsGameOver, false, sync.GravityIntervalMs > 1 ? sync.GravityIntervalMs : 680.0);
                int localSlot = _isMultiPeerRoom ? _globalToLocalMap[Math.Clamp((int)sync.SlotIndex, 0, 3)] : 1;
                lock (_stateLock)
                {
                    if (localSlot == 1) { _remotePuyoSnap = snap; _cachedPuyoRight = snap; }
                    if (localSlot is >= 1 and <= 3) _cachedPuyoOpps[localSlot - 1] = snap;
                }
                return true;
            }
            if (_activeGameKind == GameKind.Columns)
            {
                var d = JsonSerializer.Deserialize<ColumnsStateDto>(sync.ExtraJson);
                if (d is null) return true;
                byte[]? cells = null;
                if (!string.IsNullOrEmpty(sync.CellsBase64) || sync.Seq > 0)
                {
                    if (!_room.TryApplyStateSync(sync, out cells, out _) || cells is null) return true;
                }
                else
                {
                    cells = Convert.FromBase64String(d.CellsBase64);
                }
                bool[]? flash = string.IsNullOrEmpty(d.FlashBase64) ? null : Convert.FromBase64String(d.FlashBase64).Select(x => x != 0).ToArray();
                ColumnsPieceState? act = d.ActiveCells is { Length: > 0 }
                    ? new ColumnsPieceState((ColumnsPieceKind)d.PieceKind,
                        d.ActiveCells.Select(c => new ColumnsPieceCell(c.Dx, c.Dy, (ColumnsGem)c.Gem)).ToArray(),
                        d.ActiveX, d.BottomY, d.GhostBottomY, sync.FallProgress)
                    : null;
                var snap = new ColumnsSnapshot(d.Width, d.Height, cells, act, [], (ColumnsPhase)d.Phase, flash, d.Score, d.GemsCleared, d.MaxChain, d.CurrentChain, d.Level, d.PendingGarbageRows, d.IsGameOver, false, sync.GravityIntervalMs > 1 ? sync.GravityIntervalMs : 690.0);
                int localSlot = _isMultiPeerRoom ? _globalToLocalMap[Math.Clamp((int)sync.SlotIndex, 0, 3)] : 1;
                lock (_stateLock)
                {
                    if (localSlot == 1) { _remoteColumnsSnap = snap; _cachedColumnsRight = snap; }
                    if (localSlot is >= 1 and <= 3) _cachedColumnsOpps[localSlot - 1] = snap;
                }
                return true;
            }
        }
        catch { }
        return true;
    }

    private bool HandleMultiGameEvent(string peerId, GameEventPayload ge)
    {
        if (HandleBoardGameEvent(peerId, ge)) return true;
        if (HandlePinballEvent(peerId, ge)) return true;
        if (ge.EventType == "GomokuMove" && _activeGameKind == GameKind.Gomoku && _gomokuEngine is not null && !string.IsNullOrEmpty(ge.JsonData))
        {
            try
            {
                var m = JsonSerializer.Deserialize<GomokuMoveDto>(ge.JsonData);
                if (m is not null) _gomokuEngine.TryPlace(m.X, m.Y, (GomokuStone)m.Stone);
                StageConfigChanged?.Invoke();
            }
            catch { }
            return true;
        }
        if (ge.EventType == "Reached2048" && _activeGameKind == GameKind.Game2048 && SessionState == GameSessionState.Playing)
        {
            FinishMultiGameMatch(localWon: false);
            return true;
        }
        if (ge.EventType == "PuyoPop" && _activeGameKind == GameKind.Puyo)
        {
            if (_isMultiPeerRoom && _isRoomHost) BroadcastRoomEventToOthers(peerId, ge);
            int localSlot = _isMultiPeerRoom ? _globalToLocalMap[Math.Clamp((int)ge.SlotIndex, 0, 3)] : 1;
            var ev = new PuyoClearEvent(ge.Value, ge.FinalScore, 0, 0, 0, []);
            if (localSlot == 1) PuyoChainPopVisual?.Invoke(false, ev, 6, 12);
            if (localSlot is >= 1 and <= 3) PuyoSlotChainPopVisual?.Invoke(localSlot, ev, 6, 12);
            return true;
        }
        if (ge.EventType == "SnakeDir" && _activeGameKind == GameKind.Snake && _snakeEngine is not null)
        {
            int targetSnakeId = _snakeRemoteId;
            if (_isMultiPeerRoom && _isRoomHost)
            {
                int gSlot = ge.SlotIndex;
                if (gSlot is >= 0 and <= 3 && _snakeIdByGlobalSlot[gSlot] > 0)
                    targetSnakeId = _snakeIdByGlobalSlot[gSlot];
            }
            _snakeEngine.QueueDirection(targetSnakeId, (SnakeDir)ge.Value);
            return true;
        }
        if (ge.EventType == "SnakeHeading" && _activeGameKind == GameKind.Snake && _snakeEngine is not null)
        {
            int targetSnakeId = _snakeRemoteId;
            if (_isMultiPeerRoom && _isRoomHost)
            {
                int gSlot = ge.SlotIndex;
                if (gSlot is >= 0 and <= 3 && _snakeIdByGlobalSlot[gSlot] > 0)
                    targetSnakeId = _snakeIdByGlobalSlot[gSlot];
            }
            _snakeEngine.SetTargetHeading(targetSnakeId, ge.Value / 1000.0);
            return true;
        }
        if (ge.EventType == "SnakeSteer" && _activeGameKind == GameKind.Snake && _snakeEngine is not null)
        {
            int targetSnakeId = _snakeRemoteId;
            if (_isMultiPeerRoom && _isRoomHost)
            {
                int gSlot = ge.SlotIndex;
                if (gSlot is >= 0 and <= 3 && _snakeIdByGlobalSlot[gSlot] > 0)
                    targetSnakeId = _snakeIdByGlobalSlot[gSlot];
            }
            _snakeEngine.SetRudderSteer(targetSnakeId, ge.Value);
            return true;
        }
        if (ge.EventType == "SnakeSpeed" && _activeGameKind == GameKind.Snake && _snakeEngine is not null)
        {
            double synced = Math.Clamp(ge.Value / 100.0, 0.40, 4.00);
            _snakeEngine.SpeedMultiplier = synced;
            _selectedSnakeSpeed = synced;
            OnPropertyChanged(nameof(SelectedSnakeSpeed));
            OnPropertyChanged(nameof(SelectedSnakeSpeedLabel));
            return true;
        }
        if (ge.EventType == "ColumnsClear" && _activeGameKind == GameKind.Columns)
        {
            if (_isMultiPeerRoom && _isRoomHost) BroadcastRoomEventToOthers(peerId, ge);
            ColumnsMatchLine[] lines = [];
            if (!string.IsNullOrEmpty(ge.JsonData))
            {
                try { lines = JsonSerializer.Deserialize<ColumnsMatchLine[]>(ge.JsonData) ?? []; } catch { }
            }
            int localSlot = _isMultiPeerRoom ? _globalToLocalMap[Math.Clamp((int)ge.SlotIndex, 0, 3)] : 1;
            var ev = new ColumnsClearEvent(ge.Value, ge.FinalScore, 0, 0, false, (0, 0), lines, []);
            if (localSlot == 1) ColumnsClearVisual?.Invoke(false, ev, _activeColumnsWidth, _activeColumnsHeight);
            if (localSlot is >= 1 and <= 3) ColumnsSlotClearVisual?.Invoke(localSlot, ev, _activeColumnsWidth, _activeColumnsHeight);
            return true;
        }
        return false;
    }

    private void DetachMultiGameEvents()
    {
        DetachBoardGameEvents();
        DetachPinballEvents();
        if (_gomokuEngine is not null)
        {
            _gomokuEngine.MovePlaced -= OnGomokuMovePlaced;
            _gomokuEngine.GameEnded -= OnGomokuGameEnded;
        }
        if (_puyoEngine is not null)
        {
            _puyoEngine.ChainPopped -= OnPuyoLocalChainPopped;
            _puyoEngine.AttackGenerated -= OnPuyoLocalAttack;
        }
        if (_columnsEngine is not null)
        {
            _columnsEngine.MatchCleared -= OnColumnsLocalMatchCleared;
            _columnsEngine.AttackGenerated -= OnColumnsLocalAttack;
        }
    }

    private string BuildCurrentExtraJson(bool forRecipient) => _activeGameKind switch
    {
        GameKind.Gomoku => JsonSerializer.Serialize(new GameInviteExtraDto(HostIsBlack: GameMultiplayerPolicy.ResolveGomokuExtraHostIsBlack(GomokuLocalIsBlack, forRecipient))),
        GameKind.Puyo => JsonSerializer.Serialize(new GameInviteExtraDto(ColorCount: SelectedPuyoColors, BoardHeight: 12)),
        GameKind.Columns => JsonSerializer.Serialize(new GameInviteExtraDto(
            ColorCount: SelectedColumnsColors,
            EnableMagicGem: EnableMagicGem,
            BoardHeight: GetSelectedColumnsPreset().Height,
            PieceShapeMode: (int)SelectedColumnsShapeMode)),
        GameKind.Snake => JsonSerializer.Serialize(new GameInviteExtraDto(
            ColorCount: SelectedSnakeAiCount,
            HostIsBlack: !forRecipient,
            BoardHeight: GetSelectedSnakePreset().Height,
            BoardWidth: GetSelectedSnakePreset().Width,
            SnakeWrap: SnakeWrapWalls,
            SnakePortals: SnakeEnablePortals,
            SnakeSpeed: SelectedSnakeSpeed,
            SnakeTreasureRate: SelectedSnakeTreasureRate,
            SnakeSpecialRate: SelectedSnakeSpecialRate,
            SnakeMode: (int)SelectedSnakeMovementMode)),
        GameKind.Game2048 => JsonSerializer.Serialize(new GameInviteExtraDto(BoardHeight: Selected2048Size)),
        GameKind.Reversi => JsonSerializer.Serialize(new GameInviteExtraDto(
            HostIsBlack: GameMultiplayerPolicy.ResolveGomokuExtraHostIsBlack(ReversiLocalIsBlack, forRecipient),
            BoardWidth: SelectedReversiSize,
            BoardHeight: SelectedReversiSize)),
        GameKind.DarkChess => JsonSerializer.Serialize(new GameInviteExtraDto(
            HostIsBlack: GameMultiplayerPolicy.ResolveGomokuExtraHostIsBlack(DarkChessLocalMovesFirst, forRecipient),
            BoardWidth: DarkChessEngine.Cols,
            BoardHeight: DarkChessEngine.Rows)),
        GameKind.PinballBreakout => JsonSerializer.Serialize(new GameInviteExtraDto(
            ColorCount: SelectedPinballHp,
            EnableMagicGem: PinballExtendedPowerUps,
            HostIsBlack: !forRecipient,
            PieceShapeMode: (int)SelectedPinballMap,
            SnakeMode: (int)SelectedPinballOrientation,
            BoardWidth: (int)PinballBreakoutEngine.ArenaWidth,
            BoardHeight: (int)PinballBreakoutEngine.ArenaHeight)),
        _ => string.Empty
    };

    private static GameInviteExtraDto ParseExtra(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new GameInviteExtraDto();
        try { return JsonSerializer.Deserialize<GameInviteExtraDto>(json) ?? new GameInviteExtraDto(); }
        catch { return new GameInviteExtraDto(); }
    }

    private static WpfColor PuyoAccentColor(byte c) => c switch
    {
        1 => WpfColor.FromRgb(255, 52, 92),
        2 => WpfColor.FromRgb(48, 255, 96),
        3 => WpfColor.FromRgb(0, 198, 255),
        4 => WpfColor.FromRgb(255, 214, 18),
        _ => WpfColor.FromRgb(220, 62, 255)
    };

    private static WpfColor ColumnsAccentColor(byte c) => c switch
    {
        1 => WpfColor.FromRgb(255, 48, 96),
        2 => WpfColor.FromRgb(42, 130, 255),
        3 => WpfColor.FromRgb(38, 245, 118),
        4 => WpfColor.FromRgb(255, 212, 24),
        5 => WpfColor.FromRgb(215, 58, 255),
        _ => WpfColor.FromRgb(0, 232, 245)
    };
}
