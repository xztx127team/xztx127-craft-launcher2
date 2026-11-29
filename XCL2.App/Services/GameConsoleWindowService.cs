using System.Diagnostics;
using System.IO;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services;

public class GameConsoleWindowService
{
    private string? _logFilePath;
    private readonly object _fileLock = new();

    /// <summary>为指定的游戏进程打开一个独立日志窗口，并开始实时镜像它的控制台输出。</summary>
    public void Attach(GameProcessInfo info)
    {
        try
        {
            var logDir = Path.Combine(Path.GetTempPath(), "XCL2-console-logs");
            Directory.CreateDirectory(logDir);
            _logFilePath = Path.Combine(logDir, $"console-{info.Pid}-{DateTime.Now:yyyyMMdd-HHmmss}.log");

            // 先把已有的历史输出一次性写入文件，避免用户打开晚了漏看前面的日志。
            string existing;
            lock (info.OutputBuffer) existing = info.OutputBuffer.ToString();
            File.WriteAllText(_logFilePath, "==== " + Loc.T("Str_Console_GameMirrorHeading", "游戏控制台输出（只读镜像）") + " ====" + Environment.NewLine, Encoding.UTF8);
            if (!string.IsNullOrEmpty(existing))
                AppendToFile(existing);

            using var viewer = Process.Start(WindowsToolLaunch.LogViewer("XCL2 - " + info.VersionId, _logFilePath, 500));

            info.OutputReceived += OnLineReceived;

            info.Exited += (_, _) =>
            {
                AppendToFile("[XCL2] " + Loc.T("Str_Console_GameExited", "游戏进程已退出，该窗口可以关闭了。"));
                info.OutputReceived -= OnLineReceived;
            };
        }
        catch
        {
            // 常见原因：找不到 Windows PowerShell 或系统限制创建新控制台窗口。静默失败，
            // 不影响游戏本身启动，用户依然可以用启动器内的日志面板查看输出。
        }
    }

    private void OnLineReceived(string line) => AppendToFile(line);

    /// <summary>把一行文本追加写入日志文件，独立日志窗口 会自动捕获到新增内容。
    /// 用文件而不是管道做中转，窗口的存活完全独立于我们进程内对象的生命周期。</summary>
    private void AppendToFile(string text)
    {
        if (_logFilePath == null) return;
        try
        {
            lock (_fileLock)
                File.AppendAllText(_logFilePath, text + Environment.NewLine, Encoding.UTF8);
        }
        catch { /* 文件可能被占用或已被清理，忽略，不影响游戏本身 */ }
    }
}
