using System.Windows;
using System.Windows.Input;
using AiLocalShare.App.Services;
using AiLocalShare.App.ViewModels;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AiLocalShare.App.Views;

public partial class GamesView : WpfUserControl
{
    private GamesViewModel? _vm;
    private bool _attached;
    private long _lastPinballBrickSfxTick;

    /// <summary>
    /// True when hosted inside the popped-out GameWindow; false for the main-window embedded instance.
    /// Prevents double 60-144 FPS rendering when popped out.
    /// </summary>
    public bool IsPoppedHost { get; set; }

    private static readonly HashSet<string> HighFreqHudProps = new(StringComparer.Ordinal)
    {
        nameof(GamesViewModel.CurrentScore),
        nameof(GamesViewModel.CurrentLines),
        nameof(GamesViewModel.CurrentLevel),
        nameof(GamesViewModel.CurrentCombo),
        nameof(GamesViewModel.CurrentEnergy),
        nameof(GamesViewModel.EnergyLabel),
        nameof(GamesViewModel.ZoneChargeFraction),
        nameof(GamesViewModel.IsZoneReady),
        nameof(GamesViewModel.CanUseClearBottom),
        nameof(GamesViewModel.CanUseSpeedSpike),
        nameof(GamesViewModel.CanUseBlindNext),
        nameof(GamesViewModel.CanUseLockHold),
        nameof(GamesViewModel.HoldPiece),
        nameof(GamesViewModel.Next1),
        nameof(GamesViewModel.Next2),
        nameof(GamesViewModel.Next3),
        nameof(GamesViewModel.AttackSent),
        nameof(GamesViewModel.ShiftsRemaining),
        nameof(GamesViewModel.ShiftButtonText),
        nameof(GamesViewModel.IsShiftAvailable),
        nameof(GamesViewModel.SnakeDx11HudText),
        nameof(GamesViewModel.ActiveMatchRttText),
        nameof(GamesViewModel.StatusMessage),
        nameof(GamesViewModel.RematchButtonText),
        nameof(GamesViewModel.EnableGameAudio),
        nameof(GamesViewModel.AudioToggleLabel)
    };

    private bool ShouldPlayAudio => IsPoppedHost || (_vm is not null && !_vm.IsPoppedOut);

    public GamesView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            if (_vm is not null && !_attached)
                AttachVm(_vm);
            NeonStage.Focus();
        };
        Unloaded += (_, _) =>
        {
            if (_vm is not null && _attached)
                DetachVm(_vm);
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null && _attached)
            DetachVm(_vm);

        _vm = DataContext as GamesViewModel;
        if (_vm is not null && IsLoaded)
            AttachVm(_vm);
    }

    private void AttachVm(GamesViewModel vm)
    {
        if (_attached) return;
        _attached = true;
        NeonStage.LeftSnapshotProvider = vm.GetLocalSnapshot;
        NeonStage.RightSnapshotProvider = vm.GetOpponentSnapshot;
        NeonStage.SlotSnapshotProvider = vm.GetTetrisSlotSnapshot;
        NeonStage.SlotTitleProvider = vm.GetTetrisSlotTitle;
        NeonStage.SlotBadgeProvider = vm.GetTetrisSlotBadge;
        NeonStage.SlotOverlayProvider = vm.GetTetrisSlotOverlay;
        GomokuStage.SnapshotProvider = vm.GetGomokuSnapshot;
        PuyoStage.LeftSnapshotProvider = vm.GetPuyoLeftSnapshot;
        PuyoStage.RightSnapshotProvider = vm.GetPuyoRightSnapshot;
        PuyoStage.SlotSnapshotProvider = vm.GetPuyoSlotSnapshot;
        PuyoStage.SlotTitleProvider = vm.GetMultiSlotTitle;
        PuyoStage.SlotBadgeProvider = vm.GetPuyoSlotBadge;
        PuyoStage.SlotOverlayProvider = vm.GetPuyoSlotOverlay;
        ColumnsStage.LeftSnapshotProvider = vm.GetColumnsLeftSnapshot;
        ColumnsStage.RightSnapshotProvider = vm.GetColumnsRightSnapshot;
        ColumnsStage.SlotSnapshotProvider = vm.GetColumnsSlotSnapshot;
        ColumnsStage.SlotTitleProvider = vm.GetMultiSlotTitle;
        ColumnsStage.SlotBadgeProvider = vm.GetColumnsSlotBadge;
        ColumnsStage.SlotOverlayProvider = vm.GetColumnsSlotOverlay;
        SnakeStage.SnapshotProvider = vm.GetSnakeSnapshot;
        SnakeStage.PointerHeadingChanged += OnSnakePointerHeading;
        SnakeDx11Stage.SnapshotProvider = vm.GetSnakeSnapshot;
        SnakeDx11Stage.PointerHeadingChanged += OnSnakePointerHeading;
        SnakeDx11Stage.Dx11Unavailable += OnDx11Unavailable;
        vm.SnakeKeySteerUsed += OnSnakeKeySteerUsed;
        Game2048Stage.LeftSnapshotProvider = vm.Get2048LeftSnapshot;
        Game2048Stage.RightSnapshotProvider = vm.Get2048RightSnapshot;
        Game2048Stage.DirectionTriggered += On2048MouseDirection;
        Game2048Stage.UndoRequested += On2048MouseUndo;
        ReversiStage.SnapshotProvider = vm.GetReversiSnapshot;
        ReversiStage.HoverFlipsProvider = vm.GetReversiHoverFlips;
        ReversiStage.CellClicked += vm.HandleReversiCellClick;
        DarkChessStage.SnapshotProvider = vm.GetDarkChessSnapshot;
        DarkChessStage.LegalMovesProvider = vm.GetDarkChessLegalMovesForCell;
        DarkChessStage.MoveRequested += vm.HandleDarkChessMoveRequest;
        DarkChessStage.BoardScaleChanged += OnDarkChessBoardScaleChanged;
        PinballStage.SnapshotProvider = vm.GetPinballSnapshot;
        PinballStage.PointerTargetXChanged += vm.HandlePinballPointerTargetX;
        PinballStage.PrimaryActionTriggered += vm.HandlePinballPrimaryAction;
        GomokuStage.CellClicked += vm.HandleGomokuCellClick;
        SyncStageConfig(vm);

        vm.LineClearVisual += OnLineClear;
        vm.LockVisual += OnLock;
        vm.AttackBeamVisual += OnAttackBeam;
        vm.GarbageFlashVisual += OnGarbageFlash;
        vm.LevelShiftVisual += OnLevelShift;
        vm.ShiftVisual += OnShiftVisual;
        vm.SkillBannerVisual += OnSkillBannerVisual;
        vm.SlotLineClearVisual += OnSlotLineClear;
        vm.SlotLockVisual += OnSlotLock;
        vm.SlotAttackBeamVisual += OnSlotAttackBeam;
        vm.SlotGarbageFlashVisual += OnSlotGarbageFlash;
        vm.SlotBannerVisual += OnSlotBanner;

        vm.GomokuStoneVisual += OnGomokuStone;
        vm.GomokuWinVisual += OnGomokuWin;
        vm.GomokuPreviewVfxVisual += OnGomokuPreview;

        vm.PuyoLockVisual += OnPuyoLock;
        vm.PuyoHardDropVisual += OnPuyoHardDrop;
        vm.PuyoChainPopVisual += OnPuyoChainPop;
        vm.PuyoAttackBeamVisual += OnPuyoAttackBeam;
        vm.PuyoOffsetClashVisual += OnPuyoOffsetClash;
        vm.PuyoPreviewVfxVisual += OnPuyoPreview;
        vm.PuyoSlotLockVisual += OnPuyoSlotLock;
        vm.PuyoSlotChainPopVisual += OnPuyoSlotChainPop;
        vm.PuyoSlotAttackBeamVisual += OnPuyoSlotAttackBeam;

        vm.ColumnsCycleVisual += OnColumnsCycle;
        vm.ColumnsHardDropVisual += OnColumnsHardDrop;
        vm.ColumnsClearVisual += OnColumnsClear;
        vm.ColumnsStoneRiseVisual += OnColumnsStoneRise;
        vm.ColumnsAttackBeamVisual += OnColumnsAttackBeam;
        vm.ColumnsPreviewVfxVisual += OnColumnsPreview;
        vm.ColumnsSlotClearVisual += OnColumnsSlotClear;
        vm.ColumnsSlotStoneRiseVisual += OnColumnsSlotStoneRise;
        vm.ColumnsSlotAttackBeamVisual += OnColumnsSlotAttackBeam;

        vm.SnakeEatVisual += OnSnakeEat;
        vm.SnakeExpiredVisual += OnSnakeExpired;
        vm.SnakeLifeLostVisual += OnSnakeLifeLost;
        vm.SnakeKillVisual += OnSnakeKill;
        vm.SnakePortalVisual += OnSnakePortal;
        vm.SnakePortalMovedVisual += OnSnakePortalMoved;
        vm.SnakeShockBombVisual += OnSnakeShockBomb;
        vm.SnakePlasmaBeamVisual += OnSnakePlasmaBeam;
        vm.SnakeTreasureRainVisual += OnSnakeTreasureRain;
        vm.SnakeRamVisual += OnSnakeRam;
        vm.SnakePreviewVfxVisual += OnSnakePreview;

        vm.Game2048MergeVisual += On2048Merge;
        vm.Game2048MoveAnimVisual += On2048MoveAnim;
        vm.Game2048BoardPopVisual += On2048BoardPop;
        vm.Game2048AttackBeamVisual += On2048AttackBeam;
        vm.Game2048PreviewVfxVisual += On2048Preview;
        vm.ReversiMoveVisual += OnReversiMove;
        vm.ReversiPassVisual += OnReversiPass;
        vm.ReversiPreviewVfxVisual += OnReversiPreview;
        vm.DarkChessMoveVisual += OnDarkChessMove;
        vm.DarkChessPreviewVfxVisual += OnDarkChessPreview;
        vm.PinballEventVisual += OnPinballEvent;
        vm.PinballPreviewVfxVisual += OnPinballPreview;

        vm.StageConfigChanged += OnStageConfigChanged;
        vm.FocusStageRequested += OnFocusStageRequested;
        vm.VictoryCelebrationVisual += OnVictoryCelebration;
        vm.BoardKoShatterVisual += OnBoardKoShatter;
        vm.RematchPromptVisual += OnRematchPrompt;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void DetachVm(GamesViewModel vm)
    {
        if (!_attached) return;
        _attached = false;
        GomokuStage.CellClicked -= vm.HandleGomokuCellClick;
        ReversiStage.CellClicked -= vm.HandleReversiCellClick;
        DarkChessStage.MoveRequested -= vm.HandleDarkChessMoveRequest;
        DarkChessStage.BoardScaleChanged -= OnDarkChessBoardScaleChanged;
        PinballStage.PointerTargetXChanged -= vm.HandlePinballPointerTargetX;
        PinballStage.PrimaryActionTriggered -= vm.HandlePinballPrimaryAction;
        if (vm.PinballHardwareInputPoller == PinballStage.PollHardwareInput)
            vm.PinballHardwareInputPoller = null;
        Game2048Stage.DirectionTriggered -= On2048MouseDirection;
        Game2048Stage.UndoRequested -= On2048MouseUndo;
        SnakeDx11Stage.Dx11Unavailable -= OnDx11Unavailable;
        SnakeDx11Stage.PointerHeadingChanged -= OnSnakePointerHeading;
        SnakeStage.PointerHeadingChanged -= OnSnakePointerHeading;
        vm.SnakeKeySteerUsed -= OnSnakeKeySteerUsed;
        vm.LineClearVisual -= OnLineClear;
        vm.LockVisual -= OnLock;
        vm.AttackBeamVisual -= OnAttackBeam;
        vm.GarbageFlashVisual -= OnGarbageFlash;
        vm.LevelShiftVisual -= OnLevelShift;
        vm.ShiftVisual -= OnShiftVisual;
        vm.SkillBannerVisual -= OnSkillBannerVisual;
        vm.SlotLineClearVisual -= OnSlotLineClear;
        vm.SlotLockVisual -= OnSlotLock;
        vm.SlotAttackBeamVisual -= OnSlotAttackBeam;
        vm.SlotGarbageFlashVisual -= OnSlotGarbageFlash;
        vm.SlotBannerVisual -= OnSlotBanner;

        vm.GomokuStoneVisual -= OnGomokuStone;
        vm.GomokuWinVisual -= OnGomokuWin;
        vm.GomokuPreviewVfxVisual -= OnGomokuPreview;

        vm.PuyoLockVisual -= OnPuyoLock;
        vm.PuyoHardDropVisual -= OnPuyoHardDrop;
        vm.PuyoChainPopVisual -= OnPuyoChainPop;
        vm.PuyoAttackBeamVisual -= OnPuyoAttackBeam;
        vm.PuyoOffsetClashVisual -= OnPuyoOffsetClash;
        vm.PuyoPreviewVfxVisual -= OnPuyoPreview;
        vm.PuyoSlotLockVisual -= OnPuyoSlotLock;
        vm.PuyoSlotChainPopVisual -= OnPuyoSlotChainPop;
        vm.PuyoSlotAttackBeamVisual -= OnPuyoSlotAttackBeam;

        vm.ColumnsCycleVisual -= OnColumnsCycle;
        vm.ColumnsHardDropVisual -= OnColumnsHardDrop;
        vm.ColumnsClearVisual -= OnColumnsClear;
        vm.ColumnsStoneRiseVisual -= OnColumnsStoneRise;
        vm.ColumnsAttackBeamVisual -= OnColumnsAttackBeam;
        vm.ColumnsPreviewVfxVisual -= OnColumnsPreview;
        vm.ColumnsSlotClearVisual -= OnColumnsSlotClear;
        vm.ColumnsSlotStoneRiseVisual -= OnColumnsSlotStoneRise;
        vm.ColumnsSlotAttackBeamVisual -= OnColumnsSlotAttackBeam;

        vm.SnakeEatVisual -= OnSnakeEat;
        vm.SnakeExpiredVisual -= OnSnakeExpired;
        vm.SnakeLifeLostVisual -= OnSnakeLifeLost;
        vm.SnakeKillVisual -= OnSnakeKill;
        vm.SnakePortalVisual -= OnSnakePortal;
        vm.SnakePortalMovedVisual -= OnSnakePortalMoved;
        vm.SnakeShockBombVisual -= OnSnakeShockBomb;
        vm.SnakePlasmaBeamVisual -= OnSnakePlasmaBeam;
        vm.SnakeTreasureRainVisual -= OnSnakeTreasureRain;
        vm.SnakeRamVisual -= OnSnakeRam;
        vm.SnakePreviewVfxVisual -= OnSnakePreview;

        vm.Game2048MergeVisual -= On2048Merge;
        vm.Game2048MoveAnimVisual -= On2048MoveAnim;
        vm.Game2048BoardPopVisual -= On2048BoardPop;
        vm.Game2048AttackBeamVisual -= On2048AttackBeam;
        vm.Game2048PreviewVfxVisual -= On2048Preview;
        vm.ReversiMoveVisual -= OnReversiMove;
        vm.ReversiPassVisual -= OnReversiPass;
        vm.ReversiPreviewVfxVisual -= OnReversiPreview;
        vm.DarkChessMoveVisual -= OnDarkChessMove;
        vm.DarkChessPreviewVfxVisual -= OnDarkChessPreview;
        vm.PinballEventVisual -= OnPinballEvent;
        vm.PinballPreviewVfxVisual -= OnPinballPreview;

        vm.StageConfigChanged -= OnStageConfigChanged;
        vm.FocusStageRequested -= OnFocusStageRequested;
        vm.VictoryCelebrationVisual -= OnVictoryCelebration;
        vm.BoardKoShatterVisual -= OnBoardKoShatter;
        vm.RematchPromptVisual -= OnRematchPrompt;
        vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void SyncStageConfig(GamesViewModel vm)
    {
        // Pause embedded main-window stage rendering while popped out into GameWindow (eliminates 2x GPU/CPU render load).
        if (!IsPoppedHost && ActiveStageContainer is not null)
        {
            ActiveStageContainer.Visibility = vm.IsPoppedOut ? Visibility.Collapsed : Visibility.Visible;
            if (vm.IsPoppedOut) return;
        }

        if (vm.ShowTetrisStage)
        {
            NeonStage.ShowOpponent = vm.ShowOpponentBoard;
            NeonStage.PlayerCount = vm.ActiveTetrisParticipantCount;
            NeonStage.LayoutRatio = vm.SelectedLayoutRatio;
            NeonStage.LeftTitle = vm.LocalTitle;
            NeonStage.RightTitle = vm.OpponentTitle;
            NeonStage.RightBadge = vm.OpponentBadge;
            NeonStage.CenterOverlayText = vm.CenterOverlayText;
            NeonStage.LeftStatusOverlay = vm.LeftStatusOverlay;
            NeonStage.RightStatusOverlay = vm.RightStatusOverlay;
            NeonStage.ColorCycleEnabled = vm.ColorCycleEnabled;
            NeonStage.ColorCycleSpeed = vm.ColorCycleSpeed;
            NeonStage.ReducedFlashing = vm.ReducedFlashing;
            NeonStage.VfxPreset = vm.SelectedVfxPreset;
            NeonStage.VfxIntensity = vm.VfxIntensity;
            NeonStage.ShakeIntensity = vm.ShakeIntensity;
            NeonStage.EnableSweepAndRings = vm.EnableSweepAndRings;
            NeonStage.EnableChromaticSplit = vm.EnableChromaticSplit;
            NeonStage.EnableZAxisShards = vm.EnableZAxisShards;
            NeonStage.TargetFps = vm.SelectedTargetFps;
            NeonStage.ShowAiHint = vm.ShowAiHint;
            NeonStage.AiHintPlan = vm.AiHintPlan;
            NeonStage.AiHintPieceKind = vm.AiHintPieceKind;
            NeonStage.AiHintSourceActiveKind = vm.AiHintSourceActiveKind;
            NeonStage.AiSuggestHold = vm.AiSuggestHold;
            NeonStage.AiSuggestHoldKind = vm.AiSuggestHoldKind;
            NeonStage.AiSuggestHoldDelta = vm.AiSuggestHoldDelta;
            NeonStage.EnableSkillsUi = vm.EnableSkillsAndZone;
        }
        else if (vm.ShowGomokuStage)
        {
            SyncSharedBase(GomokuStage, vm);
            GomokuStage.ShowOpponent = false;
            GomokuStage.LocalStone = vm.GomokuLocalStone;
            GomokuStage.CanLocalMove = vm.GomokuCanLocalMove;
            GomokuStage.IsAiThinking = vm.GomokuIsAiThinking;
            GomokuStage.ShowThreatAlerts = vm.ShowGomokuThreatAlerts;
            GomokuStage.AiHintMove = vm.GomokuHintMove;
        }
        else if (vm.ShowPuyoStage)
        {
            SyncSharedBase(PuyoStage, vm);
            PuyoStage.PlayerCount = vm.ActivePuyoParticipantCount;
            PuyoStage.AiHintPlan = vm.PuyoHintPlan;
        }
        else if (vm.ShowColumnsStage)
        {
            SyncSharedBase(ColumnsStage, vm);
            ColumnsStage.PlayerCount = vm.ActiveColumnsParticipantCount;
            ColumnsStage.AiHintPlan = vm.ColumnsHintPlan;
        }
        else if (vm.ShowSnakeWpfStage)
        {
            SyncSharedBase(SnakeStage, vm);
            SnakeStage.ShowOpponent = false;
            SnakeStage.LocalSnakeId = vm.SnakeLocalId;
            SnakeStage.AiHintDir = vm.SnakeHintDir;
        }
        else if (vm.ShowSnakeDx11Stage)
        {
            SnakeDx11Stage.RenderScale = vm.SelectedSnakeRenderScale;
            SnakeDx11Stage.VSyncEnabled = vm.SnakeVSync;
            SnakeDx11Stage.TargetFps = vm.SelectedTargetFps;
            SnakeDx11Stage.LocalSnakeId = vm.SnakeLocalId;
        }
        else if (vm.Show2048Stage)
        {
            SyncSharedBase(Game2048Stage, vm);
            Game2048Stage.AiHintDir = vm.Game2048HintDir;
            Game2048Stage.AiHintPlan = vm.Game2048HintPlan;
        }
        else if (vm.ShowReversiStage)
        {
            SyncSharedBase(ReversiStage, vm);
            ReversiStage.ShowOpponent = false;
            ReversiStage.LocalDisc = vm.ReversiLocalDisc;
            ReversiStage.CanLocalMove = vm.ReversiCanLocalMove;
            ReversiStage.IsAiThinking = vm.ReversiIsAiThinking;
            ReversiStage.AiHintMove = vm.ReversiHintMove;
        }
        else if (vm.ShowDarkChessStage)
        {
            SyncSharedBase(DarkChessStage, vm);
            DarkChessStage.ShowOpponent = false;
            DarkChessStage.LocalSeat = vm.DarkChessLocalSeat;
            DarkChessStage.CanLocalMove = vm.DarkChessCanLocalMove;
            DarkChessStage.IsAiThinking = vm.DarkChessIsAiThinking;
            DarkChessStage.ShowThreatAlerts = vm.ShowGomokuThreatAlerts;
            DarkChessStage.BoardScale = vm.DarkChessBoardScale;
            DarkChessStage.AiHintMove = vm.DarkChessHintMove;
        }
        else if (vm.ShowPinballStage)
        {
            SyncSharedBase(PinballStage, vm);
            PinballStage.ShowOpponent = false;
            PinballStage.LocalPlayerIndex = vm.PinballLocalPlayerIndex;
            PinballStage.LocalPlayerName = vm.LocalTitle;
            PinballStage.OpponentPlayerName = vm.OpponentTitle;
            PinballStage.StatusOverlay = !string.IsNullOrEmpty(vm.CenterOverlayText) ? vm.CenterOverlayText : vm.LeftStatusOverlay;
            vm.PinballHardwareInputPoller = PinballStage.PollHardwareInput;
        }
    }

    private static void SyncSharedBase(NeonStageBase stage, GamesViewModel vm)
    {
        stage.ShowOpponent = vm.ShowOpponentBoard;
        stage.LayoutRatio = vm.SelectedLayoutRatio;
        stage.LeftTitle = vm.LocalTitle;
        stage.RightTitle = vm.OpponentTitle;
        stage.RightBadge = vm.OpponentBadge;
        stage.CenterOverlayText = vm.CenterOverlayText;
        stage.LeftStatusOverlay = vm.LeftStatusOverlay;
        stage.RightStatusOverlay = vm.RightStatusOverlay;
        stage.ColorCycleEnabled = vm.ColorCycleEnabled;
        stage.ColorCycleSpeed = vm.ColorCycleSpeed;
        stage.ReducedFlashing = vm.ReducedFlashing;
        stage.VfxPreset = vm.SelectedVfxPreset;
        stage.VfxIntensity = vm.VfxIntensity;
        stage.ShakeIntensity = vm.ShakeIntensity;
        stage.EnableSweepAndRings = vm.EnableSweepAndRings;
        stage.EnableChromaticSplit = vm.EnableChromaticSplit;
        stage.EnableZAxisShards = vm.EnableZAxisShards;
        stage.TargetFps = vm.SelectedTargetFps;
        stage.ShowAiHint = vm.ShowAiHint;
    }

    private void OnVictoryCelebration()
    {
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayVictory();
        if (_vm is null) return;
        if (_vm.ShowTetrisStage) NeonStage.TriggerVictoryCelebration();
        else if (_vm.ShowGomokuStage) GomokuStage.TriggerVictoryCelebration();
        else if (_vm.ShowPuyoStage) PuyoStage.TriggerVictoryCelebration();
        else if (_vm.ShowColumnsStage) ColumnsStage.TriggerVictoryCelebration();
        else if (_vm.ShowSnakeWpfStage) SnakeStage.TriggerVictoryCelebration();
        else if (_vm.Show2048Stage) Game2048Stage.TriggerVictoryCelebration();
        else if (_vm.ShowPinballStage) PinballStage.TriggerVictoryCelebration();
    }

    private void OnBoardKoShatter(int slot)
    {
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayKo();
        if (_vm is null) return;
        if (_vm.ShowTetrisStage) NeonStage.TriggerSlotKoShatter(slot);
        else if (_vm.ShowPuyoStage) PuyoStage.TriggerBoardKoShatter(slot);
        else if (_vm.ShowColumnsStage) ColumnsStage.TriggerBoardKoShatter(slot);
        else if (_vm.Show2048Stage) Game2048Stage.TriggerBoardKoShatter(slot);
    }

    private void OnRematchPrompt()
    {
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }

    private void OnGomokuStone(int x, int y, Core.Games.GomokuStone stone, int sz)
    {
        GomokuStage.TriggerStonePlaced(x, y, stone, sz);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayStoneTap();
    }
    private void OnGomokuWin(Core.Games.GomokuCell[] line, Core.Games.GomokuStone winner)
    {
        GomokuStage.TriggerWinLaser(line, winner);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }
    private void OnGomokuPreview(int tier) => GomokuStage.TriggerPreviewVfx(tier);

    private void OnPuyoLock(bool isLeft)
    {
        PuyoStage.TriggerLockBounce(isLeft);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayLock();
    }
    private void OnPuyoHardDrop(bool isLeft, Core.Games.PuyoPairState pair)
    {
        PuyoStage.TriggerHardDropSlide(isLeft, pair);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayLock(hardDrop: true);
    }
    private void OnPuyoChainPop(bool isLeft, Core.Games.PuyoClearEvent ev, int w, int h)
    {
        PuyoStage.TriggerChainPop(isLeft, ev, w, h);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayClear(ev.ChainNumber - 1, Math.Min(3, ev.ChainNumber));
    }
    private void OnPuyoAttackBeam(bool fromLeft, int power, System.Windows.Media.Color color)
    {
        PuyoStage.TriggerAttackBeam(fromLeft, power, color);
        if (fromLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayAttack();
    }
    private void OnPuyoOffsetClash(System.Windows.Media.Color a, System.Windows.Media.Color b)
    {
        PuyoStage.TriggerOffsetClash(a, b);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }
    private void OnPuyoPreview(int tier) => PuyoStage.TriggerPreviewVfx(tier);
    private void OnPuyoSlotLock(int slot) => PuyoStage.TriggerSlotLockBounce(slot);
    private void OnPuyoSlotChainPop(int slot, Core.Games.PuyoClearEvent ev, int w, int h) => PuyoStage.TriggerSlotChainPop(slot, ev, w, h);
    private void OnPuyoSlotAttackBeam(int fromSlot, int toSlot, int power, System.Windows.Media.Color color) => PuyoStage.TriggerSlotAttackBeam(fromSlot, toSlot, power, color);

    private void OnColumnsCycle(bool isLeft) => ColumnsStage.TriggerCycleRibbon(isLeft);
    private void OnColumnsHardDrop(bool isLeft, Core.Games.ColumnsPieceState act)
    {
        ColumnsStage.TriggerHardDropSlide(isLeft, act);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayLock(hardDrop: true);
    }
    private void OnColumnsClear(bool isLeft, Core.Games.ColumnsClearEvent ev, int w, int h)
    {
        ColumnsStage.TriggerMatchClear(isLeft, ev, w, h);
        if (isLeft && ShouldPlayAudio)
        {
            if (ev.WasMagicGem) GameSynthAudio.Instance.PlaySpecial();
            else GameSynthAudio.Instance.PlayClear(ev.ChainNumber - 1, Math.Min(3, ev.ChainNumber));
        }
    }
    private void OnColumnsStoneRise(bool isLeft, int rows) => ColumnsStage.TriggerStoneRise(isLeft, rows);
    private void OnColumnsAttackBeam(bool fromLeft, int rows, System.Windows.Media.Color color)
    {
        ColumnsStage.TriggerAttackBeam(fromLeft, rows, color);
        if (fromLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayAttack();
    }
    private void OnColumnsPreview(int tier) => ColumnsStage.TriggerPreviewVfx(tier);
    private void OnColumnsSlotClear(int slot, Core.Games.ColumnsClearEvent ev, int w, int h) => ColumnsStage.TriggerSlotMatchClear(slot, ev, w, h);
    private void OnColumnsSlotStoneRise(int slot, int rows) => ColumnsStage.TriggerSlotStoneRise(slot, rows);
    private void OnColumnsSlotAttackBeam(int fromSlot, int toSlot, int rows, System.Windows.Media.Color color) => ColumnsStage.TriggerSlotAttackBeam(fromSlot, toSlot, rows, color);

    private void OnSnakePointerHeading(double headingRad) => _vm?.SetLocalPointerHeading(headingRad);

    private void OnSnakeKeySteerUsed()
    {
        SnakeStage.SuspendPointerSteering();
        SnakeDx11Stage.SuspendPointerSteering();
    }

    private void OnStagePreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_vm is { ShowSnakeDx11Stage: true })
            SnakeDx11Stage.UpdatePointerPosition(e.GetPosition(SnakeDx11Stage));
    }

    private void OnStageMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        SnakeDx11Stage.ClearPointerPosition();
    }

    private void OnDx11Unavailable(string reason)
    {
        Dispatcher.BeginInvoke(() => _vm?.ReportDx11Fallback(reason));
    }

    private void OnSnakeEat(Core.Games.SnakeEatEvent ev)
    {
        SnakeStage.TriggerEatVfx(ev);
        SnakeDx11Stage.TriggerEatVfx(ev);
        if (ShouldPlayAudio && _vm is not null && ev.SnakeId == _vm.SnakeLocalId)
        {
            if (ev.Kind == Core.Games.SnakeTreasureKind.EnergyOrb) GameSynthAudio.Instance.PlayEat(1);
            else if (ev.Kind is Core.Games.SnakeTreasureKind.GoldenStar or Core.Games.SnakeTreasureKind.PrismGem) GameSynthAudio.Instance.PlayEat(3);
            else GameSynthAudio.Instance.PlaySpecial();
        }
    }
    private void OnSnakeExpired(Core.Games.SnakeTreasure tr)
    {
        SnakeStage.TriggerTreasureExpiredVfx(tr);
        SnakeDx11Stage.TriggerTreasureExpiredVfx(tr);
    }
    private void OnSnakeLifeLost(Core.Games.SnakeLifeLostEvent ev)
    {
        SnakeStage.TriggerLifeLostVfx(ev);
        SnakeDx11Stage.TriggerLifeLostVfx(ev);
        if (ShouldPlayAudio && _vm is not null && ev.SnakeId == _vm.SnakeLocalId) GameSynthAudio.Instance.PlayKo();
    }
    private void OnSnakeKill(Core.Games.SnakeKillEvent ev)
    {
        SnakeStage.TriggerKillVfx(ev);
        SnakeDx11Stage.TriggerKillVfx(ev);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayKo();
    }
    private void OnSnakePortal(Core.Games.SnakePortalEvent ev)
    {
        SnakeStage.TriggerPortalVfx(ev);
        SnakeDx11Stage.TriggerPortalVfx(ev);
        if (ShouldPlayAudio && _vm is not null && ev.SnakeId == _vm.SnakeLocalId) GameSynthAudio.Instance.PlayAttack();
    }
    private void OnSnakePortalMoved(Core.Games.SnakePortalMovedEvent ev)
    {
        SnakeStage.TriggerPortalMovedVfx(ev);
        SnakeDx11Stage.TriggerPortalMovedVfx(ev);
    }
    private void OnSnakeShockBomb(Core.Games.SnakeShockBombEvent ev)
    {
        SnakeStage.TriggerShockBombVfx(ev);
        SnakeDx11Stage.TriggerShockBombVfx(ev);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }
    private void OnSnakePlasmaBeam(Core.Games.SnakePlasmaBeamEvent ev)
    {
        SnakeStage.TriggerPlasmaBeamVfx(ev);
        SnakeDx11Stage.TriggerPlasmaBeamVfx(ev);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }
    private void OnSnakeTreasureRain(Core.Games.SnakeTreasureRainEvent ev)
    {
        SnakeStage.TriggerTreasureRainVfx(ev);
        SnakeDx11Stage.TriggerTreasureRainVfx(ev);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayEat(3);
    }
    private void OnSnakeRam(Core.Games.SnakeRamImpactEvent ev)
    {
        SnakeStage.TriggerRamImpactVfx(ev);
        SnakeDx11Stage.TriggerRamImpactVfx(ev);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayLock(hardDrop: true);
    }
    private void OnSnakePreview(int tier)
    {
        SnakeStage.TriggerPreviewVfx(tier);
        SnakeDx11Stage.TriggerPreviewVfx(tier);
    }

    private void On2048MouseDirection(Core.Games.MoveDir2048 dir) => _vm?.TryMove2048(dir);
    private void On2048MouseUndo() => _vm?.TryUndo2048();

    private void On2048Merge(bool isLeft, Core.Games.Game2048MergeEvent ev, int sz)
    {
        Game2048Stage.TriggerMergeVfx(isLeft, ev, sz);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayMerge(ev.MaxTileMerged);
    }
    private void On2048MoveAnim(bool isLeft, Core.Games.Game2048MoveAnim anim) => Game2048Stage.TriggerMoveAnim(isLeft, anim);
    private void On2048BoardPop(bool isLeft) => Game2048Stage.TriggerBoardPop(isLeft);
    private void On2048AttackBeam(bool fromLeft, int power, System.Windows.Media.Color col) => Game2048Stage.TriggerAttackBeam(fromLeft, power, col);
    private void On2048Preview(int tier) => Game2048Stage.TriggerPreviewVfx(tier);

    private void OnReversiMove(Core.Games.ReversiMoveRecord rec)
    {
        ReversiStage.TriggerMoveVfx(rec);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlayDominoFlip(rec.Flipped.Length, rec.IsCorner);
    }
    private void OnReversiPass(Core.Games.ReversiDisc disc)
    {
        ReversiStage.TriggerPassVfx(disc);
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }
    private void OnReversiPreview(int tier) => ReversiStage.TriggerPreviewVfx(tier);

    private void OnDarkChessMove(Core.Games.DarkChessMoveRecord rec)
    {
        DarkChessStage.TriggerMoveVfx(rec);
        if (!ShouldPlayAudio) return;
        if (rec.Action == Core.Games.DarkChessAction.Flip)
            GameSynthAudio.Instance.PlayCardFlip(rec.Piece.Rank >= Core.Games.DarkChessRank.Advisor);
        else if (rec.IsGiantSlayer)
            GameSynthAudio.Instance.PlayGiantSlayer();
        else if (rec.IsCannonShot)
            GameSynthAudio.Instance.PlayCannonShot();
        else if (rec.Action == Core.Games.DarkChessAction.Capture)
            GameSynthAudio.Instance.PlayLock(hardDrop: true);
        else
            GameSynthAudio.Instance.PlayStoneTap();
    }
    private void OnDarkChessPreview(int tier) => DarkChessStage.TriggerPreviewVfx(tier);

    private void OnDarkChessBoardScaleChanged(double scale)
    {
        if (_vm is not null) _vm.DarkChessBoardScale = scale;
    }

    private void OnPinballEvent(Core.Games.PinballEvent ev)
    {
        PinballStage.TriggerPinballEvent(ev);
        if (!ShouldPlayAudio) return;
        switch (ev.Kind)
        {
            case Core.Games.PinballEventKind.PaddleHit:
                GameSynthAudio.Instance.PlayPinballPaddle(ev.Value > 0);
                break;
            case Core.Games.PinballEventKind.BrickBreak:
            {
                long nowMs = Environment.TickCount64;
                if (nowMs - _lastPinballBrickSfxTick >= 28)
                {
                    _lastPinballBrickSfxTick = nowMs;
                    GameSynthAudio.Instance.PlayClear(Math.Min(11, ev.Value), 1);
                }
                break;
            }
            case Core.Games.PinballEventKind.BumperHit:
            case Core.Games.PinballEventKind.SlingshotHit:
                GameSynthAudio.Instance.PlayPinballBumper(Math.Max(1, ev.Value));
                break;
            case Core.Games.PinballEventKind.TurboBumperHit:
                GameSynthAudio.Instance.PlayPinballBumper(Math.Max(5, ev.Value + 4));
                GameSynthAudio.Instance.PlayAttack();
                break;
            case Core.Games.PinballEventKind.BombExplosion:
                GameSynthAudio.Instance.PlayPinballSmash();
                break;
            case Core.Games.PinballEventKind.PrismSplit:
                GameSynthAudio.Instance.PlayPinballChaosSurge(ev.Value);
                break;
            case Core.Games.PinballEventKind.PortalWarp:
                GameSynthAudio.Instance.PlaySpecial();
                break;
            case Core.Games.PinballEventKind.BoostPadHit:
                GameSynthAudio.Instance.PlayPinballPaddle(boosted: true);
                break;
            case Core.Games.PinballEventKind.PerfectSmash:
                GameSynthAudio.Instance.PlayPinballSmash();
                break;
            case Core.Games.PinballEventKind.ShieldBlock:
                GameSynthAudio.Instance.PlayPinballShield();
                break;
            case Core.Games.PinballEventKind.LaserFire:
                GameSynthAudio.Instance.PlayPinballLaser();
                break;
            case Core.Games.PinballEventKind.PowerUpCollect:
                GameSynthAudio.Instance.PlayEat(3);
                break;
            case Core.Games.PinballEventKind.MultiBallSurge:
                GameSynthAudio.Instance.PlayPinballChaosSurge(ev.Value);
                break;
            case Core.Games.PinballEventKind.GoalScored:
                GameSynthAudio.Instance.PlayKo();
                break;
            case Core.Games.PinballEventKind.SuddenDeath:
                GameSynthAudio.Instance.PlaySpecial();
                break;
        }
    }

    private void OnPinballPreview(int tier) => PinballStage.TriggerPreviewVfx(tier);

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (e.PropertyName is not null && HighFreqHudProps.Contains(e.PropertyName))
        {
            // Lightweight DX11 HUD refresh without re-entering SyncStageConfig
            if (e.PropertyName == nameof(GamesViewModel.CurrentScore) && _vm.ShowSnakeDx11Stage && (IsPoppedHost || !_vm.IsPoppedOut))
            {
                var s = _vm.GetSnakeSnapshot();
                var p1 = s?.Snakes.FirstOrDefault(x => x.Id == _vm.SnakeLocalId);
                string hearts = p1 is { MaxLives: > 1 } ? new string('♥', Math.Max(0, p1.Lives)) + new string('♡', Math.Max(0, p1.MaxLives - p1.Lives)) : "";
                _vm.SnakeDx11HudText = s is null
                    ? $"FPS {SnakeDx11Stage.LiveFps}"
                    : $"FPS {SnakeDx11Stage.LiveFps} · {hearts} · {p1?.Score ?? s.PlayerScore:N0} · LEN {p1?.Body.Length ?? s.PlayerLength} · ALIVE {s.AliveCount}";
            }
            return;
        }
        if (e.PropertyName == nameof(GamesViewModel.SessionState) && _vm.SessionState is GameSessionState.Lobby or GameSessionState.Countdown)
        {
            NeonStage.ResetEffects();
            GomokuStage.ResetEffects();
            PuyoStage.ResetEffects();
            ColumnsStage.ResetEffects();
            SnakeStage.ResetEffects();
            Game2048Stage.ResetEffects();
            ReversiStage.ResetEffects();
            DarkChessStage.ResetEffects();
            PinballStage.ResetEffects();
        }
        SyncStageConfig(_vm);
    }

    private void OnStageConfigChanged()
    {
        if (_vm is not null) SyncStageConfig(_vm);
    }

    private void OnFocusStageRequested()
    {
        Dispatcher.BeginInvoke(() =>
        {
            Focus();
            Keyboard.Focus(this);
        });
    }

    private void OnLineClear(bool isLeft, Core.Games.TetrisClearedLineEvent ev, int w, int h)
    {
        NeonStage.TriggerLineClearEffect(isLeft, ev, w, h);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayClear(ev.Combo + ev.LineCount - 1, Math.Min(3, ev.LineCount));
    }

    private void OnLock(bool isLeft, Core.Games.TetrisLockEvent ev)
    {
        NeonStage.TriggerLockImpact(isLeft, ev);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlayLock(ev.WasHardDrop);
    }

    private void OnAttackBeam(bool fromLeftToRight, int lines, byte colorId)
    {
        NeonStage.TriggerAttackBeam(fromLeftToRight, lines, colorId);
        if (fromLeftToRight && ShouldPlayAudio) GameSynthAudio.Instance.PlayAttack();
    }

    private void OnGarbageFlash(bool isLeft, int lines)
        => NeonStage.TriggerGarbageFlash(isLeft, lines);

    private void OnLevelShift()
    {
        NeonStage.TriggerLevelShift();
        if (ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }

    private void OnShiftVisual(bool isLeft, Core.Games.TetrisShiftEvent ev)
    {
        NeonStage.TriggerShiftAnimation(isLeft, ev);
        if (isLeft && ShouldPlayAudio) GameSynthAudio.Instance.PlaySpecial();
    }

    private void OnSkillBannerVisual(bool isLeft, string text, System.Windows.Media.Color color)
        => NeonStage.TriggerSkillBanner(isLeft, text, color);

    private void OnSlotLineClear(int slot, Core.Games.TetrisClearedLineEvent ev, int w, int h)
        => NeonStage.TriggerSlotLineClearEffect(slot, ev, w, h);

    private void OnSlotLock(int slot, Core.Games.TetrisLockEvent ev)
        => NeonStage.TriggerSlotLockImpact(slot, ev);

    private void OnSlotAttackBeam(int fromSlot, int toSlot, int lines, byte colorId)
        => NeonStage.TriggerSlotAttackBeam(fromSlot, toSlot, lines, colorId);

    private void OnSlotGarbageFlash(int slot, int lines)
        => NeonStage.TriggerSlotGarbageFlash(slot, lines);

    private void OnSlotBanner(int slot, string text, System.Windows.Media.Color color)
        => NeonStage.TriggerSlotBanner(slot, text, color);

    private void OnControlPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.IsInMatch && _vm.HandleKeyDown(e.Key, e.IsRepeat))
            e.Handled = true;
    }

    private void OnControlPreviewKeyUp(object sender, WpfKeyEventArgs e)
    {
        _vm?.HandleKeyUp(e.Key);
    }
}
