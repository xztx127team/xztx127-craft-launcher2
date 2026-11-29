using System.Diagnostics;
using System.Text;
using System.Threading;
using XCL2.App.Services;

namespace XCL2.App.Models;

/// <summary>
/// 一个正在运行（或刚结束）的游戏进程的运行时信息。
/// 由 LauncherService 在启动游戏时创建，供"进程管理"面板展示、关闭、以及日志/崩溃分析读取。
/// </summary>
public class GameProcessInfo
{
    private readonly Process? _process;
    private Func<IntPtr>? _embeddedWindow;
    private Func<bool>? _requestEmbeddedClose;
    private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _sessionExitPublished;
    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public bool IsInProcessJvm => _process == null;
    public Process? DetachedProcess => _process;
    // Never alias the launcher process as a game process: legacy callers must not accidentally kill it.
    public Process Process => _process ?? throw new InvalidOperationException("内嵌 JVM 是宿主内的游戏会话，没有独立 Process。请使用会话 API。");
    public event EventHandler? Exited;
    public Task<int?> ExitTask => _exit.Task;
    public int? ExitCode
    {
        get { if (IsInProcessJvm) return _exit.Task.IsCompletedSuccessfully ? _exit.Task.Result : null; try { return Process.HasExited ? Process.ExitCode : null; } catch { return null; } }
    }
    public IntPtr MainWindowHandle
    {
        get
        {
            if (HasExited) return IntPtr.Zero;
            if (IsInProcessJvm) { try { return _embeddedWindow?.Invoke() ?? IntPtr.Zero; } catch { return IntPtr.Zero; } }
            try { Process.Refresh(); return TouchWindowHandle != IntPtr.Zero ? TouchWindowHandle : Process.MainWindowHandle; }
            catch { return IntPtr.Zero; }
        }
    }
    public long? WorkingSetBytes
    {
        get { if (IsInProcessJvm) return null; try { Process.Refresh(); return Process.WorkingSet64; } catch { return null; } }
    }
    public string VersionId { get; }
    public string AccountLabel { get; }
    public string GameDir { get; }
    /// <summary>按真实版本解析的触控分支；null 表示外部进程或版本信息未知。</summary>
    public bool? UseOriginalTouchInput { get; set; }
    /// <summary>本次启动时的选择，仅用于记录；当前是否允许接管由 TouchModeEnabled 决定。</summary>
    public bool TouchModeRequestedAtLaunch { get; set; }
    private volatile bool _touchModeEnabled;
    /// <summary>当前实例明确启用且尚未关闭触屏模式；键鼠实例、外部发现实例默认不接管。</summary>
    public bool TouchModeEnabled { get => _touchModeEnabled; set => _touchModeEnabled = value; }
    public bool IsExternal { get; init; }
    /// <summary>Opt-in only for built-in Minecraft launches; arbitrary Java and discovered processes stay untouched.</summary>
    internal bool AllowsCustomWindowTitle { get; set; }
    public string SourceLabel => IsInProcessJvm ? "XCL2 · 进程内 JVM" : IsExternal ? "其他启动器 / 外部启动" : "XCL2 · 独立进程";
    public string TouchInputRoute { get; set; } = "键鼠模式：未接管输入";
    public DateTime StartedAt { get; } = DateTime.Now;
    /// <summary>Immutable incident boundary; opening an old notice must not read a later run.</summary>
    public DateTime? ExitedAt { get; private set; }

    /// <summary>外部启动的游戏（其他启动器）已探测到的原生游戏窗口句柄；启动器自己启动的进程为 <see cref="IntPtr.Zero"/>，
    /// 此时由 MainWindowHandle 轮询得到。</summary>
    public IntPtr TouchWindowHandle { get; set; }

    /// <summary>游戏 Java 进程的 stdout+stderr 实时输出，滚动缓冲，供日志面板"游戏日志"Tab 展示。</summary>
    public StringBuilder OutputBuffer { get; } = new();

    public event Action<string>? OutputReceived;
    internal LegacyTouchWorldEvidence TouchWorldEvidence { get; } = new();

    private readonly TaskCompletionSource<bool> _stdoutClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _stderrClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _exitNotificationClaimed;

    /// <summary>用户是否已手动标记该进程为"无响应"，标记后才允许使用"关闭未响应的游戏"按钮。</summary>
    public bool ManuallyMarkedUnresponsive { get; set; }

    /// <summary>是否是启动器/用户主动请求关闭的（点了"关闭游戏"按钮，或"关闭未响应的游戏"）。
    /// 用来区分"用户主动结束游戏"和"游戏自己意外退出/崩溃"——只有后者才需要弹崩溃提示，
    /// 前者是用户自己的操作，不应该被当成崩溃打扰用户。见 <see cref="Close"/>/<see cref="ForceKill"/>。</summary>
    public bool UserRequestedClose { get; private set; }
    public string? CloseError { get; private set; }

    /// <summary>同一个进程的退出只能交给一处 UI 处理。启动阶段和 Exited 事件都可能几乎同时观察到退出，
    /// 用该原子标记保证最多只弹一次退出/崩溃提示。</summary>
    private int _crashDialogPresented;
    internal bool TryClaimCrashDialog() => Interlocked.Exchange(ref _crashDialogPresented, 1) == 0;

    public bool TryClaimExitNotification()
        => Interlocked.Exchange(ref _exitNotificationClaimed, 1) == 0;

    public bool HasExited
    {
        get
        {
            if (IsInProcessJvm) return _exit.Task.IsCompleted;
            try { if (!Process.HasExited) return false; CompleteExit(ExitCode); return true; }
            catch { CompleteExit(null); return true; }
        }
    }

    public int Pid
    {
        get { if (IsInProcessJvm) return Environment.ProcessId; try { return Process.Id; } catch { return -1; } }
    }

    internal static GameProcessInfo CreateInProcess(string versionId, string accountLabel, string gameDir,
        Func<IntPtr> window, Func<bool> requestClose)
        => new(versionId, accountLabel, gameDir, window, requestClose);

    private GameProcessInfo(string versionId, string accountLabel, string gameDir, Func<IntPtr> window, Func<bool> requestClose)
    {
        VersionId = versionId; AccountLabel = accountLabel; GameDir = gameDir;
        _embeddedWindow = window; _requestEmbeddedClose = requestClose;
    }

    internal void AppendEmbeddedLine(string line) => AppendLine(line);
    internal void CompleteEmbeddedExit(int? code)
    {
        _stdoutClosed.TrySetResult(true); _stderrClosed.TrySetResult(true);
        CompleteExit(code);
    }

    private void CompleteExit(int? code)
    {
        if (Interlocked.Exchange(ref _sessionExitPublished, 1) != 0) return;
        var exitedAt = DateTime.Now;
        if (_process != null) { try { exitedAt = _process.ExitTime; } catch { } }
        ExitedAt = exitedAt;
        _exit.TrySetResult(code);
        if (Exited is { } listeners)
            foreach (EventHandler listener in listeners.GetInvocationList())
                try { listener(this, EventArgs.Empty); } catch { }
    }

    public GameProcessInfo(Process process, string versionId, string accountLabel, string gameDir)
    {
        ArgumentNullException.ThrowIfNull(process);
        _process = process;
        // Use the actual OS start time: the wrapper can be created after early JVM output.
        // This also lets diagnostics reject files from a previous run without a wide time tolerance.
        try { StartedAt = process.StartTime; } catch { /* Unstarted test/external handles retain the creation time. */ }
        VersionId = versionId;
        AccountLabel = accountLabel;
        GameDir = gameDir;
        process.Exited += (_, _) => CompleteExit(ExitCode);
        try { process.EnableRaisingEvents = true; if (process.HasExited) CompleteExit(ExitCode); } catch { }

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) { _stdoutClosed.TrySetResult(true); return; }
            AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) { _stderrClosed.TrySetResult(true); return; }
            AppendLine(e.Data);
        };
    }

    private void AppendLine(string? line)
    {
        if (line == null) return;
        lock (OutputBuffer)
        {
            TouchWorldEvidence.Observe(line);
            OutputBuffer.AppendLine(line);
            // 简单的滚动裁剪，避免长时间运行内存无限增长
            if (OutputBuffer.Length > 500_000)
            {
                var remove = OutputBuffer.Length - 400_000;
                // Keep complete lines so exported/AI diagnostics never receive a token
                // suffix whose field name was discarded by the rolling buffer.
                while (remove < OutputBuffer.Length && OutputBuffer[remove - 1] != '\n') remove++;
                OutputBuffer.Remove(0, remove);
            }
        }
        if (OutputReceived is { } listeners)
            foreach (Action<string> listener in listeners.GetInvocationList())
                try { listener(line); } catch { }
    }

    /// <summary>等待重定向的 stdout/stderr 把进程退出前已经写进管道的数据尽量读完。
    /// Process.Exited 可能先于最后几条异步 DataReceived 到达；不等这一小段时间会把“日志还没读完”
    /// 当成“日志只有一半”，甚至错过真正的异常行。</summary>
    public async Task WaitForOutputDrainAsync(TimeSpan timeout)
    {
        try
        {
            var allClosed = Task.WhenAll(_stdoutClosed.Task, _stderrClosed.Task);
            await Task.WhenAny(allClosed, Task.Delay(timeout));
        }
        catch { /* 退出判定不能因为日志收尾失败而中断 */ }
    }

    public string GetOutputSnapshot()
    {
        lock (OutputBuffer) return OutputBuffer.ToString();
    }

    public void BeginReadOutput()
    {
        if (IsInProcessJvm) return; // JVM stream capture is provided by its backend, not redirected host handles.
        try
        {
            Process.BeginOutputReadLine();
            Process.BeginErrorReadLine();
        }
        catch { /* 进程可能已退出 */ }
    }

    /// <summary>正常请求关闭（先尝试优雅关闭主窗口消息，超时后强制结束）。</summary>
    public void Close()
    {
        UserRequestedClose = true;
        CloseError = null;
        if (IsInProcessJvm)
        {
            try
            {
                if (!HasExited && _requestEmbeddedClose?.Invoke() != true)
                    CloseError = "内嵌游戏尚无可关闭窗口，请在游戏内保存并退出；不能单独强杀宿主中的 JVM。";
            }
            catch (Exception ex) { CloseError = "内嵌游戏关闭请求失败：" + ex.Message; }
            return;
        }
        if (Pid == Environment.ProcessId) { CloseError = "禁止把启动器宿主进程当作游戏进程关闭。"; return; }
        try
        {
            if (HasExited) return;
            Process.Refresh();
            if (!Process.CloseMainWindow() || !Process.WaitForExit(3000))
                Process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) { if (!HasExited) CloseError = ex.Message; }
    }

    /// <summary>强制结束进程树（用于"未响应"场景，CloseMainWindow 大概率无效，直接 Kill）。</summary>
    public void ForceKill()
    {
        UserRequestedClose = true;
        CloseError = null;
        if (IsInProcessJvm)
        {
            try { _requestEmbeddedClose?.Invoke(); } catch { }
            CloseError = "内嵌 JVM 不能安全地单独强杀。已尝试请求游戏窗口关闭；结束启动器会一起结束游戏并可能丢失未保存数据。";
            return;
        }
        if (Pid == Environment.ProcessId) { CloseError = "禁止强杀启动器宿主。"; return; }
        try { if (!HasExited) Process.Kill(entireProcessTree: true); }
        catch (Exception ex) { if (!HasExited) CloseError = ex.Message; }
    }

    /// <summary>关闭等待在后台执行，多个游戏并行关闭，不阻塞启动器的界面线程。</summary>
    public Task<bool> CloseAsync(bool force = false) => Task.Run(() =>
    {
        if (force) ForceKill(); else Close();
        try { if (!HasExited) { if (IsInProcessJvm) _exit.Task.Wait(2000); else Process.WaitForExit(2000); } }
        catch (Exception ex) { if (!HasExited) CloseError = ex.Message; }
        if (!HasExited) CloseError ??= "进程仍在运行，可能没有结束它的权限。";
        return HasExited;
    });
}
