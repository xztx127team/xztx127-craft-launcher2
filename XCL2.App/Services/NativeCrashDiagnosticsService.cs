using System.Diagnostics;
using System.IO;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>Non-Java process exit evidence; cannot intercept OS termination, power loss or inaccessible UWP reports.</summary>
public static class NativeCrashDiagnosticsService
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> Watched = new();
    public static void Attach(Process process, string title, bool ownsHandle = false)
    {
        try
        {
            var pid = process.Id;
            if (Watched.TryAdd(pid, 0)) _ = ObserveAsync(process, title, pid, ownsHandle);
            else if (ownsHandle) process.Dispose();
        }
        catch { if (ownsHandle) process.Dispose(); /* An unavailable handle is not evidence of a crash. */ }
    }
    private static async Task ObserveAsync(Process process, string title, int pid, bool ownsHandle)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            var code = process.ExitCode;
            // Native exception NTSTATUS values are strong crash evidence. Generic nonzero
            // wrapper exits and deliberate termination (often 1) are not called crashes.
            if (unchecked((uint)code) is not (0xC0000005u or 0xC000001Du or 0xC0000094u
                or 0xC00000FDu or 0xC0000409u or 0xC0000374u or 0xC0000135u or 0xC0000142u)) return;
            var details = $"进程：{title}\nPID：{pid}\n原生异常退出码：0x{unchecked((uint)code):X8}\n" +
                "未接管此游戏的内部报告格式。请在本设备上传记录中选择其本地崩溃日志，补充更完整的诊断。";
            var advice = CrashAnalyzerService.AnalyzeText("exit code: " + code);
            if (advice.Count > 0) details += "\n\n" + string.Join("\n\n", advice.Select(item => item.Text));
            Publish(title, details, new[] { new DiagnosticExportSource("原生进程退出信息", details) });
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("观察原生游戏退出", ex); }
        finally { Watched.TryRemove(pid, out _); if (ownsHandle) process.Dispose(); }
    }
    public static async Task ObserveServerAsync(ServerProcessInfo info, string directory)
    {
        try
        {
            await info.Process.WaitForExitAsync().ConfigureAwait(false);
            // Let redirected streams flush final crash lines before taking the snapshot.
            await Task.Delay(500).ConfigureAwait(false);
            var code = info.Process.ExitCode;
            string output; lock (info.OutputBuffer) output = info.OutputBuffer.ToString();
            var sources = new List<DiagnosticExportSource> { new("服务器控制台", output) };
            var crashDir = Path.Combine(directory, "crash-reports");
            var reports = Directory.Exists(crashDir)
                ? Directory.EnumerateFiles(crashDir, "*.txt").Where(p => File.GetLastWriteTime(p) >= info.StartedAt.AddSeconds(-2)).Take(4).ToArray()
                : Array.Empty<string>();
            var hard = reports.Length > 0 || output.Contains("A fatal error has been detected by the Java Runtime Environment", StringComparison.OrdinalIgnoreCase)
                || output.Contains("Crash report saved to", StringComparison.OrdinalIgnoreCase);
            if (!hard && (info.UserRequestedClose || code == 0)) return;
            foreach (var path in reports) sources.Add(new(Path.GetFileName(path), DiagnosticRedactionService.ReadTextTail(path)));
            var latest = Path.Combine(directory, "logs", "latest.log");
            if (File.Exists(latest) && File.GetLastWriteTime(latest) >= info.StartedAt.AddSeconds(-2))
                sources.Add(new("服务器 latest.log", DiagnosticRedactionService.ReadTextTail(latest)));
            var detail = $"服务器 {info.DisplayName} 已退出，退出码 {code}。" + (hard ? "检测到本次崩溃报告。" : "非零退出码仅是线索，请结合日志判断。");
            Publish(info.DisplayName + " · 服务器退出诊断", detail, sources);
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("保存服务器退出诊断", ex); }
    }
    private static void Publish(string title, string detail, IEnumerable<DiagnosticExportSource> sources)
    {
        var prepared = DiagnosticsExportService.Prepare(sources.Append(new("启动器会话日志", LauncherLogService.GetBufferedTail())));
        var snapshot = prepared.Select(e => new DiagnosticExportSource(e.Title, e.SanitizedText)).ToArray();
        var pendingPath = LauncherCrashRecoveryService.Capture(new Exception(detail + "\n" + string.Join("\n\n", prepared.Select(e => e.Title + "\n" + e.SanitizedText))), title);
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() => ReminderCenterService.Publish("native-crash-" + Guid.NewGuid().ToString("N"),
            title, detail, "查看与上传", () =>
            {
                LogShareUploadDialog.Show(snapshot, title, _ =>
                {
                    if (pendingPath != null) LauncherCrashRecoveryService.MarkUploaded(new[] { pendingPath });
                });
                return Task.CompletedTask;
            })));
    }
}
