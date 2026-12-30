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
        GomokuStage.SnapshotProvider = vm.GetGomokuSnapshot;
        PuyoStage.LeftSnapshotProvider = vm.GetPuyoLeftSnapshot;
        PuyoStage.RightSnapshotProvider = vm.GetPuyoRightSnapshot;
        ColumnsStage.LeftSnapshotProvider = vm.GetColumnsLeftSnapshot;
        ColumnsStage.RightSnapshotProvider = vm.GetColumnsRightSnapshot;
        GomokuStage.CellClicked += vm.HandleGomokuCellClick;
        SyncStageConfig(vm);

        vm.LineClearVisual += OnLineClear;
        vm.LockVisual += OnLock;
        vm.AttackBeamVisual += OnAttackBeam;
        vm.GarbageFlashVisual += OnGarbageFlash;
        vm.LevelShiftVisual += OnLevelShift;
        vm.ShiftVisual += OnShiftVisual;
        vm.SkillBannerVisual += OnSkillBannerVisual;

        vm.GomokuStoneVisual += OnGomokuStone;
        vm.GomokuWinVisual += OnGomokuWin;
        vm.GomokuPreviewVfxVisual += OnGomokuPreview;

        vm.PuyoLockVisual += OnPuyoLock;
        vm.PuyoChainPopVisual += OnPuyoChainPop;
        vm.PuyoAttackBeamVisual += OnPuyoAttackBeam;
        vm.PuyoOffsetClashVisual += OnPuyoOffsetClash;
        vm.PuyoPreviewVfxVisual += OnPuyoPreview;

        vm.ColumnsCycleVisual += OnColumnsCycle;
        vm.ColumnsClearVisual += OnColumnsClear;
        vm.ColumnsStoneRiseVisual += OnColumnsStoneRise;
        vm.ColumnsAttackBeamVisual += OnColumnsAttackBeam;
        vm.ColumnsPreviewVfxVisual += OnColumnsPreview;

        vm.StageConfigChanged += OnStageConfigChanged;
        vm.FocusStageRequested += OnFocusStageRequested;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void DetachVm(GamesViewModel vm)
    {
        if (!_attached) return;
        _attached = false;
        GomokuStage.CellClicked -= vm.HandleGomokuCellClick;
        vm.LineClearVisual -= OnLineClear;
        vm.LockVisual -= OnLock;
        vm.AttackBeamVisual -= OnAttackBeam;
        vm.GarbageFlashVisual -= OnGarbageFlash;
        vm.LevelShiftVisual -= OnLevelShift;
        vm.ShiftVisual -= OnShiftVisual;
        vm.SkillBannerVisual -= OnSkillBannerVisual;

        vm.GomokuStoneVisual -= OnGomokuStone;
        vm.GomokuWinVisual -= OnGomokuWin;
        vm.GomokuPreviewVfxVisual -= OnGomokuPreview;

        vm.PuyoLockVisual -= OnPuyoLock;
        vm.PuyoChainPopVisual -= OnPuyoChainPop;
        vm.PuyoAttackBeamVisual -= OnPuyoAttackBeam;
        vm.PuyoOffsetClashVisual -= OnPuyoOffsetClash;
        vm.PuyoPreviewVfxVisual -= OnPuyoPreview;

        vm.ColumnsCycleVisual -= OnColumnsCycle;
        vm.ColumnsClearVisual -= OnColumnsClear;
        vm.ColumnsStoneRiseVisual -= OnColumnsStoneRise;
        vm.ColumnsAttackBeamVisual -= OnColumnsAttackBeam;
        vm.ColumnsPreviewVfxVisual -= OnColumnsPreview;

        vm.StageConfigChanged -= OnStageConfigChanged;
        vm.FocusStageRequested -= OnFocusStageRequested;
        vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void SyncStageConfig(GamesViewModel vm)
    {
        NeonStage.ShowOpponent = vm.ShowOpponentBoard;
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
        PuyoStage.AiHintPlan = vm.PuyoHintPlan;

        SyncSharedBase(ColumnsStage, vm);
        ColumnsStage.AiHintPlan = vm.ColumnsHintPlan;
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
        stage.ShowAiHint = vm.ShowAiHint;
    }

    private void OnGomokuStone(int x, int y, Core.Games.GomokuStone stone, int sz) => GomokuStage.TriggerStonePlaced(x, y, stone, sz);
    private void OnGomokuWin(Core.Games.GomokuCell[] line, Core.Games.GomokuStone winner) => GomokuStage.TriggerWinLaser(line, winner);
    private void OnGomokuPreview(int tier) => GomokuStage.TriggerPreviewVfx(tier);

    private void OnPuyoLock(bool isLeft) => PuyoStage.TriggerLockBounce(isLeft);
    private void OnPuyoChainPop(bool isLeft, Core.Games.PuyoClearEvent ev, int w, int h) => PuyoStage.TriggerChainPop(isLeft, ev, w, h);
    private void OnPuyoAttackBeam(bool fromLeft, int power, System.Windows.Media.Color color) => PuyoStage.TriggerAttackBeam(fromLeft, power, color);
    private void OnPuyoOffsetClash(System.Windows.Media.Color a, System.Windows.Media.Color b) => PuyoStage.TriggerOffsetClash(a, b);
    private void OnPuyoPreview(int tier) => PuyoStage.TriggerPreviewVfx(tier);

    private void OnColumnsCycle(bool isLeft) => ColumnsStage.TriggerCycleRibbon(isLeft);
    private void OnColumnsClear(bool isLeft, Core.Games.ColumnsClearEvent ev, int w, int h) => ColumnsStage.TriggerMatchClear(isLeft, ev, w, h);
    private void OnColumnsStoneRise(bool isLeft, int rows) => ColumnsStage.TriggerStoneRise(isLeft, rows);
    private void OnColumnsAttackBeam(bool fromLeft, int rows, System.Windows.Media.Color color) => ColumnsStage.TriggerAttackBeam(fromLeft, rows, color);
    private void OnColumnsPreview(int tier) => ColumnsStage.TriggerPreviewVfx(tier);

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
