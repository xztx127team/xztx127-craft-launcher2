using System.Runtime.CompilerServices;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private readonly ConditionalWeakTable<GameProcessInfo, LauncherService.LaunchOptions> _softwareRetryTargets = new();

    internal bool HasSoftwareRetry(GameProcessInfo process) => _softwareRetryTargets.TryGetValue(process, out _);

    internal async Task RetryWithSoftwareRenderingAsync(GameProcessInfo process, Action closeReport)
    {
        Dispatcher.VerifyAccess();
        if (!_softwareRetryTargets.TryGetValue(process, out var target)) { closeReport(); return; }
        if (_isCancelLaunchState || !LaunchGameBtn.IsEnabled || !process.HasExited ||
            ProcessManager.OwnedRunning.Any(other => InstanceDirectoryPathSafety.Same(other.GameDir, process.GameDir)))
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_GlRetry_Busy", "请先完成当前启动，并关闭此实例正在运行的游戏，然后重试。"));
            return;
        }

        closeReport();
        using var cancellation = new CancellationTokenSource();
        _launchCts = cancellation;
        _isCancelLaunchState = true;
        _lastLaunchStateSwitchAtUtc = DateTime.UtcNow;
        SetLaunchButtonContent(cancel: true);
        try
        {
            await LaunchInternalAsync(this, new RoutedEventArgs(), skipAccountConfirm: true, cancelToken: cancellation.Token,
                sessionStarted: _ => _softwareRetryTargets.Remove(process), retry: target.SnapshotForGraphicsRetry());
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ToastService.ShowInfo(Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("OpenGL software rendering", ex);
            MessageBoxDialog.ShowWarning(Loc.F("Str_GlRetry_Failed", "无法启动软件渲染器。{0}", DiagnosticRedactionService.Sanitize(ex.Message)));
        }
        finally
        {
            HideLaunchStatus();
            _launchCts = null;
            _isCancelLaunchState = false;
            _lastLaunchStateSwitchAtUtc = DateTime.UtcNow;
            SetLaunchButtonContent(cancel: false);
        }
    }
}
