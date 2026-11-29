using System.IO;
using System.Text;
using System.Windows;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>Crash handlers only persist locally. Recovery and upload happen after the next healthy startup.</summary>
public static class LauncherCrashRecoveryService
{
    private static string PendingDirectory => Path.Combine(LogShareHistoryService.DirectoryPath, "pending");
    public static string? Capture(Exception? exception, string context)
    {
        try
        {
            Directory.CreateDirectory(PendingDirectory);
            var text = DiagnosticRedactionService.Sanitize($"XCL2 启动器异常\n时间：{DateTimeOffset.Now:O}\n来源：{context}\n\n{exception}");
            var path = Path.Combine(PendingDirectory, $"launcher-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.log");
            File.WriteAllText(path + ".tmp", text, new UTF8Encoding(false)); File.Move(path + ".tmp", path);
            return path;
        }
        catch { return null; /* Must not throw or perform network I/O from an exception handler. */ }
    }
    public static void NotifyPending()
    {
        try
        {
            var count = Directory.Exists(PendingDirectory) ? Directory.EnumerateFiles(PendingDirectory, "launcher-*.log").Count() : 0;
            if (count == 0) return;
            ReminderCenterService.Publish("launcher-pending-logshare", "发现启动器异常记录",
                $"本机保留了 {count} 份异常记录，可预览脱敏内容后上传至 LogShare.CN。", "查看与上传",
                () => { ShowPending(); return Task.CompletedTask; });
        }
        catch { /* Recovery notification must never prevent startup. */ }
    }
    internal static void MarkUploaded(IEnumerable<string> paths)
    {
        var archive = Path.Combine(PendingDirectory, "reviewed"); Directory.CreateDirectory(archive);
        foreach (var file in paths.Where(File.Exists))
            File.Move(file, Path.Combine(archive, Path.GetFileName(file)), true);
        ReminderCenterService.Remove("launcher-pending-logshare");
        NotifyPending();
    }
    public static void ShowPending()
    {
        try
        {
            var files = Directory.Exists(PendingDirectory)
                ? Directory.EnumerateFiles(PendingDirectory, "launcher-*.log").OrderByDescending(File.GetLastWriteTime).Take(8).ToArray()
                : Array.Empty<string>();
            if (files.Length == 0) { ToastService.ShowInfo("没有保留的启动器异常记录。"); return; }
            LogShareUploadDialog.Show(files.Select(path => new DiagnosticExportSource(Path.GetFileName(path),
                DiagnosticRedactionService.ReadTextTail(path))), "启动器异常记录", selected =>
                {
                    MarkUploaded(files.Where(file => selected.Any(entry => entry.Title == Path.GetFileName(file))));
                });
        }
        catch (Exception ex) { ToastService.ShowWarning("读取异常记录失败：" + DiagnosticRedactionService.Sanitize(ex.Message, 1000)); }
    }
}
