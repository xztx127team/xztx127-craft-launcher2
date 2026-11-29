using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private bool _languageRestartInProgress;

    /// <summary>Use the same guarded close path as updates: save edits, finish backups and preserve detached games.</summary>
    public async Task<bool> RestartLauncherForLanguageAsync()
    {
        Dispatcher.VerifyAccess();
        if (_languageRestartInProgress) return false;
        _languageRestartInProgress = true;
        try
        {
            if (DownloadQueueService.Instance.HasActive)
            {
                ToastService.ShowWarning(LocalizationService.GetString("Str_Lang_RestartBusy"));
                return false;
            }
            var executable = Environment.ProcessPath;
            var assembly = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)
                || LauncherRestartCommand.IsDotnetHost(executable) && (string.IsNullOrWhiteSpace(assembly) || !File.Exists(assembly)))
                throw new FileNotFoundException("The launcher restart executable or entry assembly is unavailable.");
            var start = LauncherRestartCommand.Create(executable, assembly, AppContext.BaseDirectory,
                ConfigService.Config.GuestModeEnabled, Environment.ProcessId);
            // Language was saved by the selector. Do not persist unrelated unsaved settings
            // here, before the normal close path offers Save / Discard / Cancel.
            return await RequestExitForUpdateAsync(() =>
            {
                try
                {
                    using var restarted = Process.Start(start) ?? throw new InvalidOperationException("Launcher restart did not create a process.");
                    _shutdownAfterClose = true;
                }
                catch (Exception ex)
                {
                    ErrorPresenter.LogFallback("Language restart failed", ex);
                    // The owner has already closed; a native message is the remaining error surface.
                    MessageBox.Show(LocalizationService.GetString("Str_Lang_RestartFailed"),
                        LocalizationService.GetString("Str_Lang_RestartTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("Prepare language restart", ex);
            if (!_isWindowClosed && !Dispatcher.HasShutdownStarted)
                await MessageBoxDialog.ShowWarningAsync(LocalizationService.GetString("Str_Lang_RestartFailed"),
                    LocalizationService.GetString("Str_Lang_RestartTitle"));
            return false;
        }
        finally { _languageRestartInProgress = false; }
    }
}
