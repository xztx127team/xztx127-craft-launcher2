using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal static class InProcessJvmService
{
    private static int _attempted;
    private static GameProcessInfo? _activeSession;
    internal static bool HasAttempted => Volatile.Read(ref _attempted) != 0;
    internal static GameProcessInfo? ActiveSession => Volatile.Read(ref _activeSession);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    internal static GameProcessInfo Start(string javaPath, string versionId, string accountLabel, string gameDir,
        IReadOnlyList<string> composedArguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (HasAttempted)
            throw new InvalidOperationException("本启动器进程已经尝试创建过 JVM。内嵌模式不支持第二个 JVM 或销毁后重建；请重启启动器，或选择独立进程模式。");
        var plan = InProcessJvmPolicy.Parse(composedArguments, gameDir);
        var library = InProcessJvmPolicy.FindJvmLibrary(javaPath);
        cancellationToken.ThrowIfCancellationRequested();
        var logDirectory = Path.Combine(gameDir, "logs");
        ArchiveImportSafety.CheckLinks(logDirectory); Directory.CreateDirectory(logDirectory);
        var outputPath = Path.Combine(logDirectory, "xcl2-inprocess-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N") + ".log");
        using (new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
        if (Interlocked.CompareExchange(ref _attempted, 1, 0) != 0)
            throw new InvalidOperationException("本启动器进程已经尝试创建过 JVM。内嵌模式不支持第二个 JVM 或销毁后重建；请重启启动器，或选择独立进程模式。");
        GameProcessInfo? info = null;
        IntPtr Window() => info?.HasExited == true ? IntPtr.Zero : TouchGameWindow.Find(Environment.ProcessId);
        bool RequestClose()
        {
            var window = Window();
            return window != IntPtr.Zero && TouchGameWindow.BelongsTo(window, Environment.ProcessId)
                && TouchGameWindow.Detect(window) != TouchGameBackend.Unknown
                && PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
        info = GameProcessInfo.CreateInProcess(versionId, accountLabel, gameDir, Window, RequestClose);
        Volatile.Write(ref _activeSession, info); // Even middleware throwing after next() cannot hide a live embedded JVM.
        info.AppendEmbeddedLine("[内嵌 JVM] 在启动器进程内加载 JVM；宿主 PID=" + Environment.ProcessId);
        info.AppendEmbeddedLine("[内嵌 JVM] Java 输出文件：" + outputPath);
        info.AppendEmbeddedLine("[内嵌 JVM] 原生工作目录与操作系统环境属于启动器；仅 Java user.dir 和游戏 --gameDir 指向实例目录。");
        var tailStop = new CancellationTokenSource();
        var tail = TailJavaOutputAsync(info, outputPath, tailStop.Token);
        var thread = new Thread(() =>
        {
            InProcessJvmNative? jni = null;
            int exitCode = 0; bool ended = true;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                jni = new InProcessJvmNative(info.AppendEmbeddedLine);
                cancellationToken.ThrowIfCancellationRequested();
                Interlocked.Exchange(ref _attempted, 2); // Irreversible once native loading/creation begins.
                jni.Create(library, plan.VmOptions);
                cancellationToken.ThrowIfCancellationRequested();
                jni.RedirectJavaOutput(outputPath);
                cancellationToken.ThrowIfCancellationRequested();
                info.AppendEmbeddedLine("[内嵌 JVM] JNI_CreateJavaVM 已成功，正在调用游戏 main(String[])。");
                jni.InvokeMain(plan.MainClass, plan.GameArguments);
                info.AppendEmbeddedLine("[内嵌 JVM] main 已返回，等待 JVM 的非守护线程退出。");
            }
            catch (Exception ex)
            {
                exitCode = 1;
                info.AppendEmbeddedLine("[内嵌 JVM] " + ex.GetType().Name + ": " + DiagnosticRedactionService.Sanitize(ex.Message));
            }
            finally
            {
                Interlocked.CompareExchange(ref _attempted, 0, 1); // Cancellation before entering native code is safe to retry.
                if (jni?.HasVm == true)
                {
                    try
                    {
                        var result = jni.Destroy();
                        ended = result == 0;
                        if (!ended) info.AppendEmbeddedLine("[内嵌 JVM] DestroyJavaVM 返回 " + result + "；无法确认游戏会话已经结束，请勿当作安全退出。");
                    }
                    catch (Exception ex) { ended = false; info.AppendEmbeddedLine("[内嵌 JVM] JVM 收尾失败：" + ex.GetType().Name); }
                }
                if (ended)
                {
                    tailStop.Cancel();
                    try { tail.GetAwaiter().GetResult(); } catch { }
                    tailStop.Dispose();
                    info.CompleteEmbeddedExit(exitCode);
                }
            }
        }, 4 * 1024 * 1024) { IsBackground = true, Name = "XCL2 JNI game main" };
        try { thread.Start(); }
        catch
        {
            Interlocked.CompareExchange(ref _attempted, 0, 1);
            tailStop.Cancel();
            _ = tail.ContinueWith(_ => tailStop.Dispose(), TaskScheduler.Default);
            info.CompleteEmbeddedExit(1);
            throw;
        }
        return info;
    }

    private static async Task TailJavaOutputAsync(GameProcessInfo info, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(input, Encoding.UTF8, true);
            while (true)
            {
                string? line;
                while ((line = await reader.ReadLineAsync()) != null) info.AppendEmbeddedLine(line);
                if (cancellationToken.IsCancellationRequested) break;
                try { await Task.Delay(200, cancellationToken); } catch (OperationCanceledException) { }
            }
        }
        catch (Exception ex) { info.AppendEmbeddedLine("[内嵌 JVM] Java 控制台跟踪中断：" + ex.GetType().Name + "；原始日志仍保存在实例 logs 目录。"); }
    }
}
