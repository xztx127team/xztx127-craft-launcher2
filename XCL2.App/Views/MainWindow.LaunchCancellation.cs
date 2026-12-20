using System.Windows.Input;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private void CompleteLaunchUiState(CancellationTokenSource cancellation)
    {
        // A completed run must never clear a later run entered from an embedded dialog.
        if (!ReferenceEquals(_launchCts, cancellation)) return;
        _launchCts = null;
        _isCancelLaunchState = false;
        // The click timestamp already protects rapid clicks; cleanup must not await a
        // cosmetic cooldown while crash diagnostics offer a retry action.
        _lastLaunchStateSwitchAtUtc = DateTime.UtcNow - LaunchStateSwitchGuard;
        LaunchGameBtn.IsEnabled = true;
        LaunchGameBtnCollapsed.IsEnabled = true;
        SetLaunchButtonContent(cancel: false);
        HideLaunchStatus();
    }

    private void QueueGameProcessExit(GameProcessInfo process, bool exitedDuringStartup)
    {
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
        // Defer presentation until LaunchInternalAsync has returned and its caller
        // has released the launch state. ShowDialog otherwise blocks that cleanup.
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(async () =>
            {
                if (_isWindowClosed) return;
                try { await HandleGameProcessExitAsync(process, exitedDuringStartup); }
                catch (Exception ex) { ErrorPresenter.LogFallback("处理游戏退出诊断失败", ex); }
                finally
                {
                    if (!_isWindowClosed && !Dispatcher.HasShutdownStarted)
                        RefreshSidebar();
                }
            }));
    }

    private void ShowIncompleteLaunchCancellation(GameProcessInfo session)
    {
        ReminderCenterService.Publish("launch-cancel-pending-" + session.SessionId,
            XCL2.App.Services.Loc.T("Str_Legacy_3c401722bf316913", "已请求取消，游戏进程尚未结束"),
            session.CloseError ?? (session.IsInProcessJvm
                ? XCL2.App.Services.Loc.T("Str_Legacy_637730dcd4512a74", "内嵌游戏仍在运行，请在游戏内保存并退出。")
                : XCL2.App.Services.Loc.T("Str_Legacy_b209a91fc67d2581", "结束请求尚未完成。游戏已保留在进程管理中，请查看其当前状态。")),
            XCL2.App.Services.Loc.T("Str_Legacy_239c4c82761053e0", "查看游戏进程"), () =>
            {
                new ProcessManagerWindow(ProcessManager, ProcessManagerWindow.Mode.SelectToClose).ShowDialog();
                return Task.CompletedTask;
            }, kind: ToastService.ToastKind.Warning);
    }

    private bool TryCancelLaunchByEscape(KeyEventArgs e)
    {
        // Only the launcher owns this key. Running games keep their own Esc behaviour,
        // and the existing F3+Esc debug shortcut must never cancel a launch.
        if (!_isCancelLaunchState || _launchCts == null || Keyboard.Modifiers != ModifierKeys.None
            || Keyboard.IsKeyDown(Key.F3)) return false;
        e.Handled = true;
        if (e.IsRepeat) return true;
        HandleCancelLaunchClick();
        // Prompt dismissal keeps its existing dirty-form/operation guards. A cancelled
        // token also prevents a late affirmative result from continuing into process creation.
        if (OverlayDialogService.HasActiveOverlay)
            OverlayDialogService.RequestDismissTopByEscape();
        return true;
    }
}
