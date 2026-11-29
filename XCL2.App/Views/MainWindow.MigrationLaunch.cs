using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    /// <summary>Run the normal authenticated/repairable pipeline for a pinned migration target.</summary>
    internal async Task<GameProcessInfo?> LaunchMigrationValidationAsync(MigrationValidationLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        Dispatcher.VerifyAccess();
        if (_isCancelLaunchState || !LaunchGameBtn.IsEnabled)
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_a19853e8fffe7896", "已有启动流程正在进行，请等待它结束后再测试迁移实例。"));
        cancellationToken.ThrowIfCancellationRequested();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        GameProcessInfo? session = null;
        _launchCts = linked;
        _isCancelLaunchState = true;
        _lastLaunchStateSwitchAtUtc = DateTime.UtcNow;
        SetLaunchButtonContent(cancel: true);
        try
        {
            await LaunchInternalAsync(this, new RoutedEventArgs(), false, linked.Token, request, value => session = value);
            return session;
        }
        finally
        {
            HideLaunchStatus();
            _isCancelLaunchState = false;
            _launchCts = null;
            SetLaunchButtonContent(cancel: false);
            _lastLaunchStateSwitchAtUtc = DateTime.UtcNow;
            LaunchGameBtn.IsEnabled = true;
            LaunchGameBtnCollapsed.IsEnabled = true;
        }
    }

    private void CancelCreatedGameLaunch(GameProcessInfo session)
    {
        // A JNI session cannot be killed independently. Keep it registered and monitored even
        // when cancellation races with creation, so exit warnings and process controls still see it.
        ProcessManager.Register(session);
        StartLiveGameDiagnostics(session);
        AttachGameExitMonitor(session);
        session.ForceKill();
        if (!session.HasExited)
            ShowIncompleteLaunchCancellation(session);
        else ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_33b23a4ce3633303", "已取消启动，并已请求结束本次游戏进程。"));
    }

    private void RegisterUntrackedEmbeddedSession(GameProcessInfo? previous, Action<GameProcessInfo>? sessionStarted)
    {
        var active = InProcessJvmService.ActiveSession;
        if (active == null || ReferenceEquals(active, previous) || ProcessManager.Processes.Contains(active)) return;
        // Middleware can fail after next() created the VM. Keep its logs, close warnings and
        // diagnostics visible even though the normal launch return path did not complete.
        ProcessManager.Register(active);
        StartLiveGameDiagnostics(active);
        AttachGameExitMonitor(active);
        sessionStarted?.Invoke(active);
        if (!active.HasExited)
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_93ed364f52617c4a", "启动扩展未完成，但进程内游戏会话已创建并仍在运行。已加入进程管理；退出启动器会一起结束游戏。"));
    }
}
