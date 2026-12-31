using System.Windows;
using System.Windows.Input;
using AiLocalShare.App.ViewModels;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AiLocalShare.App.Views;

public partial class GamesView : WpfUserControl
{
    private GamesViewModel? _vm;
    private bool _attached;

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
        SnakeDx11Stage.SnapshotProvider = vm.GetSnakeSnapshot;
        SnakeDx11Stage.Dx11Unavailable += OnDx11Unavailable;
        Game2048Stage.LeftSnapshotProvider = vm.Get2048LeftSnapshot;
        Game2048Stage.RightSnapshotProvider = vm.Get2048RightSnapshot;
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

        vm.StageConfigChanged += OnStageConfigChanged;
        vm.FocusStageRequested += OnFocusStageRequested;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void DetachVm(GamesViewModel vm)
    {
        if (!_attached) return;
        _attached = false;
        GomokuStage.CellClicked -= vm.HandleGomokuCellClick;
        SnakeDx11Stage.Dx11Unavailable -= OnDx11Unavailable;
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

        vm.StageConfigChanged -= OnStageConfigChanged;
        vm.FocusStageRequested -= OnFocusStageRequested;
        vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void SyncStageConfig(GamesViewModel vm)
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

        SyncSharedBase(GomokuStage, vm);
        GomokuStage.ShowOpponent = false;
        GomokuStage.LocalStone = vm.GomokuLocalStone;
        GomokuStage.CanLocalMove = vm.GomokuCanLocalMove;
        GomokuStage.IsAiThinking = vm.GomokuIsAiThinking;
        GomokuStage.ShowThreatAlerts = vm.ShowGomokuThreatAlerts;
        GomokuStage.AiHintMove = vm.GomokuHintMove;

        SyncSharedBase(PuyoStage, vm);
        PuyoStage.PlayerCount = vm.ActivePuyoParticipantCount;
        PuyoStage.AiHintPlan = vm.PuyoHintPlan;

        SyncSharedBase(ColumnsStage, vm);
        ColumnsStage.PlayerCount = vm.ActiveColumnsParticipantCount;
        ColumnsStage.AiHintPlan = vm.ColumnsHintPlan;

        SyncSharedBase(SnakeStage, vm);
        SnakeStage.ShowOpponent = false;
        SnakeStage.LocalSnakeId = vm.SnakeLocalId;
        SnakeStage.AiHintDir = vm.SnakeHintDir;

        SnakeDx11Stage.RenderScale = vm.SelectedSnakeRenderScale;
        SnakeDx11Stage.VSyncEnabled = vm.SnakeVSync;
        SnakeDx11Stage.TargetFps = vm.SelectedTargetFps;
        SnakeDx11Stage.LocalSnakeId = vm.SnakeLocalId;
        if (vm.ShowSnakeDx11Stage)
        {
            var s = vm.GetSnakeSnapshot();
            var p1 = s?.Snakes.FirstOrDefault(x => x.Id == vm.SnakeLocalId);
            string hearts = p1 is { MaxLives: > 1 } ? new string('♥', Math.Max(0, p1.Lives)) + new string('♡', Math.Max(0, p1.MaxLives - p1.Lives)) : "";
            vm.SnakeDx11HudText = s is null
                ? $"FPS {SnakeDx11Stage.LiveFps}"
                : $"FPS {SnakeDx11Stage.LiveFps} · {hearts} · {p1?.Score ?? s.PlayerScore:N0} · LEN {p1?.Body.Length ?? s.PlayerLength} · ALIVE {s.AliveCount}";
        }

        SyncSharedBase(Game2048Stage, vm);
        Game2048Stage.AiHintDir = vm.Game2048HintDir;
        Game2048Stage.AiHintPlan = vm.Game2048HintPlan;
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

    private void OnGomokuStone(int x, int y, Core.Games.GomokuStone stone, int sz) => GomokuStage.TriggerStonePlaced(x, y, stone, sz);
    private void OnGomokuWin(Core.Games.GomokuCell[] line, Core.Games.GomokuStone winner) => GomokuStage.TriggerWinLaser(line, winner);
    private void OnGomokuPreview(int tier) => GomokuStage.TriggerPreviewVfx(tier);

    private void OnPuyoLock(bool isLeft) => PuyoStage.TriggerLockBounce(isLeft);
    private void OnPuyoHardDrop(bool isLeft, Core.Games.PuyoPairState pair) => PuyoStage.TriggerHardDropSlide(isLeft, pair);
    private void OnPuyoChainPop(bool isLeft, Core.Games.PuyoClearEvent ev, int w, int h) => PuyoStage.TriggerChainPop(isLeft, ev, w, h);
    private void OnPuyoAttackBeam(bool fromLeft, int power, System.Windows.Media.Color color) => PuyoStage.TriggerAttackBeam(fromLeft, power, color);
    private void OnPuyoOffsetClash(System.Windows.Media.Color a, System.Windows.Media.Color b) => PuyoStage.TriggerOffsetClash(a, b);
    private void OnPuyoPreview(int tier) => PuyoStage.TriggerPreviewVfx(tier);
    private void OnPuyoSlotLock(int slot) => PuyoStage.TriggerSlotLockBounce(slot);
    private void OnPuyoSlotChainPop(int slot, Core.Games.PuyoClearEvent ev, int w, int h) => PuyoStage.TriggerSlotChainPop(slot, ev, w, h);
    private void OnPuyoSlotAttackBeam(int fromSlot, int toSlot, int power, System.Windows.Media.Color color) => PuyoStage.TriggerSlotAttackBeam(fromSlot, toSlot, power, color);

    private void OnColumnsCycle(bool isLeft) => ColumnsStage.TriggerCycleRibbon(isLeft);
    private void OnColumnsHardDrop(bool isLeft, Core.Games.ColumnsPieceState act) => ColumnsStage.TriggerHardDropSlide(isLeft, act);
    private void OnColumnsClear(bool isLeft, Core.Games.ColumnsClearEvent ev, int w, int h) => ColumnsStage.TriggerMatchClear(isLeft, ev, w, h);
    private void OnColumnsStoneRise(bool isLeft, int rows) => ColumnsStage.TriggerStoneRise(isLeft, rows);
    private void OnColumnsAttackBeam(bool fromLeft, int rows, System.Windows.Media.Color color) => ColumnsStage.TriggerAttackBeam(fromLeft, rows, color);
    private void OnColumnsPreview(int tier) => ColumnsStage.TriggerPreviewVfx(tier);
    private void OnColumnsSlotClear(int slot, Core.Games.ColumnsClearEvent ev, int w, int h) => ColumnsStage.TriggerSlotMatchClear(slot, ev, w, h);
    private void OnColumnsSlotStoneRise(int slot, int rows) => ColumnsStage.TriggerSlotStoneRise(slot, rows);
    private void OnColumnsSlotAttackBeam(int fromSlot, int toSlot, int rows, System.Windows.Media.Color color) => ColumnsStage.TriggerSlotAttackBeam(fromSlot, toSlot, rows, color);

    private void OnDx11Unavailable(string reason)
    {
        Dispatcher.BeginInvoke(() => _vm?.ReportDx11Fallback(reason));
    }

    private void OnSnakeEat(Core.Games.SnakeEatEvent ev)
    {
        SnakeStage.TriggerEatVfx(ev);
        SnakeDx11Stage.TriggerEatVfx(ev);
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
    }
    private void OnSnakeKill(Core.Games.SnakeKillEvent ev)
    {
        SnakeStage.TriggerKillVfx(ev);
        SnakeDx11Stage.TriggerKillVfx(ev);
    }
    private void OnSnakePortal(Core.Games.SnakePortalEvent ev)
    {
        SnakeStage.TriggerPortalVfx(ev);
        SnakeDx11Stage.TriggerPortalVfx(ev);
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
    }
    private void OnSnakePlasmaBeam(Core.Games.SnakePlasmaBeamEvent ev)
    {
        SnakeStage.TriggerPlasmaBeamVfx(ev);
        SnakeDx11Stage.TriggerPlasmaBeamVfx(ev);
    }
    private void OnSnakeTreasureRain(Core.Games.SnakeTreasureRainEvent ev)
    {
        SnakeStage.TriggerTreasureRainVfx(ev);
        SnakeDx11Stage.TriggerTreasureRainVfx(ev);
    }
    private void OnSnakeRam(Core.Games.SnakeRamImpactEvent ev)
    {
        SnakeStage.TriggerRamImpactVfx(ev);
        SnakeDx11Stage.TriggerRamImpactVfx(ev);
    }
    private void OnSnakePreview(int tier)
    {
        SnakeStage.TriggerPreviewVfx(tier);
        SnakeDx11Stage.TriggerPreviewVfx(tier);
    }

    private void On2048Merge(bool isLeft, Core.Games.Game2048MergeEvent ev, int sz) => Game2048Stage.TriggerMergeVfx(isLeft, ev, sz);
    private void On2048MoveAnim(bool isLeft, Core.Games.Game2048MoveAnim anim) => Game2048Stage.TriggerMoveAnim(isLeft, anim);
    private void On2048BoardPop(bool isLeft) => Game2048Stage.TriggerBoardPop(isLeft);
    private void On2048AttackBeam(bool fromLeft, int power, System.Windows.Media.Color col) => Game2048Stage.TriggerAttackBeam(fromLeft, power, col);
    private void On2048Preview(int tier) => Game2048Stage.TriggerPreviewVfx(tier);

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_vm is not null) SyncStageConfig(_vm);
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
        => NeonStage.TriggerLineClearEffect(isLeft, ev, w, h);

    private void OnLock(bool isLeft, Core.Games.TetrisLockEvent ev)
        => NeonStage.TriggerLockImpact(isLeft, ev);

    private void OnAttackBeam(bool fromLeftToRight, int lines, byte colorId)
        => NeonStage.TriggerAttackBeam(fromLeftToRight, lines, colorId);

    private void OnGarbageFlash(bool isLeft, int lines)
        => NeonStage.TriggerGarbageFlash(isLeft, lines);

    private void OnLevelShift()
        => NeonStage.TriggerLevelShift();

    private void OnShiftVisual(bool isLeft, Core.Games.TetrisShiftEvent ev)
        => NeonStage.TriggerShiftAnimation(isLeft, ev);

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
