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
        SyncStageConfig(vm);

        vm.LineClearVisual += OnLineClear;
        vm.LockVisual += OnLock;
        vm.AttackBeamVisual += OnAttackBeam;
        vm.GarbageFlashVisual += OnGarbageFlash;
        vm.LevelShiftVisual += OnLevelShift;
        vm.ShiftVisual += OnShiftVisual;
        vm.SkillBannerVisual += OnSkillBannerVisual;
        vm.StageConfigChanged += OnStageConfigChanged;
        vm.FocusStageRequested += OnFocusStageRequested;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void DetachVm(GamesViewModel vm)
    {
        if (!_attached) return;
        _attached = false;
        vm.LineClearVisual -= OnLineClear;
        vm.LockVisual -= OnLock;
        vm.AttackBeamVisual -= OnAttackBeam;
        vm.GarbageFlashVisual -= OnGarbageFlash;
        vm.LevelShiftVisual -= OnLevelShift;
        vm.ShiftVisual -= OnShiftVisual;
        vm.SkillBannerVisual -= OnSkillBannerVisual;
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
    }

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
