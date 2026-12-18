using System.Windows;
using AiLocalShare.App.Services;
using AiLocalShare.App.ViewModels;
using AiLocalShare.Core;

namespace AiLocalShare.App.Views;

public partial class WhiteboardWindow : Window
{
    public WhiteboardViewModel ViewModel { get; }

    public WhiteboardWindow(WhiteboardViewModel vm, LanMessengerEngine engine)
    {
        InitializeComponent();
        ViewModel = vm;
        Title = $"互動白板 — {vm.PeerDisplayName}";
        BoardControl.BindWithEngine(vm, engine);

        WindowPlacementHelper.AttachTaskbarSafeMaximize(this);
        WindowPlacementHelper.ClampAndCenterInWorkArea(this, 1120, 740);
    }

    public Task TriggerCaptureAsync(bool regionMode, int countdownSec) =>
        BoardControl.TriggerCaptureAsync(regionMode, countdownSec);
}
