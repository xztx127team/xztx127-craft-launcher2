using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    /// <summary>运行中的日志问题只登记为警告。合并同一进程的提醒，不抢占游戏窗口。</summary>
    private void StartLiveGameDiagnostics(GameProcessInfo process)
    {
        var gate = new object();
        var pending = false;
        var nextNotice = DateTime.MinValue;
        var stopped = false;
        var latestObserved = "";
        var pollCancellation = new CancellationTokenSource();
        Action<string>? observe = null;
        EventHandler? exited = null;
        EventHandler? closed = null;
        void Stop()
        {
            lock (gate)
            {
                if (stopped) return;
                stopped = true;
                pollCancellation.Cancel();
            }
            if (observe != null) process.OutputReceived -= observe;
            if (exited != null) process.Exited -= exited;
            if (closed != null)
            {
                // Process.Exited normally runs on a worker thread; Window events
                // must be detached on the owning dispatcher even during cleanup.
                if (Dispatcher.CheckAccess()) Closed -= closed;
                else if (!Dispatcher.HasShutdownStarted)
                    _ = Dispatcher.BeginInvoke(new Action(() => Closed -= closed));
            }
        }
        observe = line =>
        {
            if (!GameLogDiagnostics.IsIssueLine(line)) return;
            lock (gate)
            {
                if (stopped) return;
                latestObserved = line;
                if (pending || DateTime.UtcNow < nextNotice) return;
                pending = true;
            }
            _ = PublishLaterAsync();
        };
        async Task PublishLaterAsync()
        {
            try
            {
                await Task.Delay(1800);
                lock (gate) if (stopped) return;
                if (process.HasExited || _isWindowClosed || Dispatcher.HasShutdownStarted) return;
                string observed;
                lock (gate) observed = latestObserved;
                var issues = GameLogDiagnostics.Scan(process.GetOutputSnapshot() + "\n" + observed, 40);
                if (issues.Count == 0) return;
                var description = DiagnosticRedactionService.Sanitize(
                    $"游戏仍在运行；发现 {issues.Count} 类 WARN / ERROR 日志，暂作为警告。\n" +
                    GameLogDiagnostics.Format(issues.Take(1).ToArray(), running: true), 1600);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (process.HasExited || _isWindowClosed) return;
                    ReminderCenterService.Publish($"game-log-{process.Pid}-{process.StartedAt.Ticks}",
                        XCL2.App.Services.Loc.F("Str_Legacy_4b6161ed520e2583", "{0} · 日志警告", (process.VersionId)), description, XCL2.App.Services.Loc.T("Str_Legacy_ad1fafd2eba1eafe", "查看全部与修复建议"),
                        () => { CrashReportDialog.ShowLogWarnings(this, process); return Task.CompletedTask; }, kind: ToastService.ToastKind.Warning);
                });
            }
            catch (Exception ex) { LauncherLogService.AppendLine("[游戏日志监视] " + ex.GetType().Name); }
            finally { lock (gate) { pending = false; nextNotice = DateTime.UtcNow.AddSeconds(30); } }
        }
        exited = (_, _) => Stop();
        closed = (_, _) => Stop();
        process.OutputReceived += observe;
        process.Exited += exited;
        Closed += closed;
        // 订阅前的启动输出也要观察，避免极快产生的告警被遗漏。
        foreach (var line in process.GetOutputSnapshot().Split('\n')) observe(line);
        if (process.HasExited) Stop();
        _ = PollDiskLogAsync();
        async Task PollDiskLogAsync()
        {
            try
            {
                var path = System.IO.Path.Combine(process.GameDir, "logs", "latest.log");
                var lastWrite = DateTime.MinValue;
                while (!pollCancellation.IsCancellationRequested && !process.HasExited)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), pollCancellation.Token);
                    if (GameExitClassifier.ObserveInGameCrash(process))
                    {
                        // Some game versions show their crash inside the game and later exit with code 0.
                        // Save now, while the report still exists; do not require an abnormal process exit.
                        var evidence = GameExitClassifier.GetObservedInGameCrash(process);
                        GameCrashLogService.Capture(process, new GameExitAssessment(GameExitKind.Crash, 0, evidence, false));
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (_isWindowClosed) return;
                            ShowExitDiagnostic(process,
                                Loc.F("Str_Legacy_683db472fd6e3ee0", "{0} · 检测到游戏内崩溃报告", process.VersionId),
                                Loc.T("Str_Legacy_14bdd18f15f1dd15", "已保留当前报告。即使关闭游戏后退出码为 0，也可以查看、分析或上传日志。"),
                                () => CrashReportDialog.Show(this, Loc.T("Str_Legacy_bd918f1097378397", "检测到游戏内生成的崩溃报告；游戏进程可能仍显示报告页面。"), process));
                        });
                    }
                    if (!System.IO.File.Exists(path)) continue;
                    var modified = System.IO.File.GetLastWriteTime(path);
                    if (modified < process.StartedAt || modified > DateTime.Now.AddSeconds(2) || modified == lastWrite) continue;
                    lastWrite = modified;
                    foreach (var line in DiagnosticRedactionService.ReadTextTail(path, 64 * 1024).Split('\n')) observe(line);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { LauncherLogService.AppendLine("[游戏日志监视] 磁盘日志：" + ex.GetType().Name); }
            finally { Stop(); pollCancellation.Dispose(); }
        }
    }

    private void ShowExitDiagnostic(GameProcessInfo process, string title, string description, Action show)
    {
        ReminderCenterService.Remove($"game-log-{process.Pid}-{process.StartedAt.Ticks}");
        PublishGameDiagnostic(process, title, description, show, showToast: false);
        // A crash report can be detected in-game before the same process exits.
        // Preserve the final record in the center without opening a second incident dialog.
        if (process.TryClaimCrashDialog()) show();
    }
}
