using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private bool _launcherRestartInProgress;

    public Task<bool> RestartLauncherForLanguageAsync() => RestartLauncherAsync(enterGuest: false);

    /// <summary>Save edits, finish backups and preserve detached games through the normal close path.</summary>
    private async Task<bool> RestartLauncherAsync(bool enterGuest)
    {
        Dispatcher.VerifyAccess();
        if (_launcherRestartInProgress || _updateExitCompletion != null || _isWindowClosed) return false;
        _launcherRestartInProgress = true;
        string title = enterGuest ? Loc.T("Str_Home_Toggle_GuestMode", "访客模式")
            : LocalizationService.GetString("Str_Lang_RestartTitle");
        string Failure(Exception ex) => enterGuest
            ? Loc.F("Str_Legacy_f88f1f3da525cc9b", "访客模式需要重启启动器，但重启失败：{0}", ex.Message)
            : LocalizationService.GetString("Str_Lang_RestartFailed");
        try
        {
            if (DownloadQueueService.Instance.HasActive)
            {
                ToastService.ShowWarning(enterGuest
                    ? Loc.T("Str_Guest_RestartBusy", "请先完成或取消下载任务，再重启进入访客模式。")
                    : LocalizationService.GetString("Str_Lang_RestartBusy"));
                return false;
            }
            var executable = Environment.ProcessPath;
            var assembly = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)
                || LauncherRestartCommand.IsDotnetHost(executable) && (string.IsNullOrWhiteSpace(assembly) || !File.Exists(assembly)))
                throw new FileNotFoundException("The launcher restart executable or entry assembly is unavailable.");
            var start = LauncherRestartCommand.Create(executable, assembly, AppContext.BaseDirectory,
                enterGuest || ConfigService.Config.GuestModeEnabled, Environment.ProcessId);
            if (enterGuest && await OverlayDialogService.ShowModalAsync(new GuestRestartDialog(),
                    dismissOnBackgroundClick: false, dismissOnEsc: false, forceVisible: true) != true)
                return false;

            if (_updateExitCompletion != null || _isWindowClosed) return false;
            return await RequestExitForUpdateAsync(() =>
            {
                try
                {
                    using var restarted = Process.Start(start) ?? throw new InvalidOperationException("Launcher restart did not create a process.");
                    _shutdownAfterClose = true;
                }
                catch (Exception ex)
                {
                    ErrorPresenter.LogFallback("Launcher restart failed", ex);
                    // The main window has already closed.
                    MessageBox.Show(Failure(ex), title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("Prepare launcher restart", ex);
            if (!_isWindowClosed && !Dispatcher.HasShutdownStarted)
                await MessageBoxDialog.ShowWarningAsync(Failure(ex), title);
            return false;
        }
        finally { _launcherRestartInProgress = false; }
    }
}
