using System.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;

namespace XCL2.App.Services;

public static partial class UpdateCheckService
{
    /// <summary>One-use child-process handshake; no arbitrary path or startup action is accepted.</summary>
    public static void RegisterStartupProbe(Window window)
    {
        var transaction = Environment.GetEnvironmentVariable("XCL2_UPDATE_TRANSACTION");
        var token = Environment.GetEnvironmentVariable("XCL2_UPDATE_TOKEN");
        var failedTransaction = Environment.GetEnvironmentVariable("XCL2_UPDATE_FAILED_TRANSACTION");
        Environment.SetEnvironmentVariable("XCL2_UPDATE_TRANSACTION", null);
        Environment.SetEnvironmentVariable("XCL2_UPDATE_TOKEN", null);
        Environment.SetEnvironmentVariable("XCL2_UPDATE_FAILED_TRANSACTION", null);
        static bool ValidTransaction(string? value) => value != null && Regex.IsMatch(value, @"^\d{8}-\d{6}-[a-fA-F0-9]{32}$");
        var shouldAcknowledge = ValidTransaction(transaction) && Guid.TryParseExact(token, "N", out _);
        if (!shouldAcknowledge && !ValidTransaction(failedTransaction)) return;
        EventHandler? rendered = null;
        rendered = (_, _) =>
        {
            window.ContentRendered -= rendered;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                if (!window.IsLoaded || window.Dispatcher.HasShutdownStarted) return;
                if (ValidTransaction(failedTransaction))
                {
                    var log = Path.Combine(UpLogDir, failedTransaction + ".log");
                    ReminderCenterService.Publish("launcher-update-failed-" + failedTransaction,
                        Loc.T("Str_Update_RestoredTitle", "启动器更新未完成"),
                        Loc.T("Str_Update_RestoredMessage", "已保留或恢复原版本。备份仍然保留，可以查看日志后重试更新。") + "\n" + log,
                        Loc.T("Str_Update_OpenLog", "查看更新日志"), () =>
                        {
                            if (File.Exists(log)) Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
                            return Task.CompletedTask;
                        }, kind: ToastService.ToastKind.Warning);
                }
                if (!shouldAcknowledge) return;
                try
                {
                    var directory = Path.Combine(App.DataDir, "_update_temp", transaction!);
                    if (!Directory.Exists(directory)) return;
                    var path = Path.Combine(directory, "startup-ready");
                    LauncherUpdateBundle.RejectLinks(path);
                    var temporary = path + ".tmp-" + Environment.ProcessId;
                    try
                    {
                        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            file.Write(System.Text.Encoding.UTF8.GetBytes(token!));
                            file.Flush(flushToDisk: true);
                        }
                        File.Move(temporary, path); // Publish a complete marker without a reader/writer sharing race.
                    }
                    finally { LauncherUpdatePackage.TryDelete(temporary); }
                }
                catch (Exception ex) { LauncherLogService.AppendLine("[更新启动回执] " + ex.Message); }
            }));
        };
        window.ContentRendered += rendered;
        window.Closed += (_, _) => window.ContentRendered -= rendered;
    }
}
