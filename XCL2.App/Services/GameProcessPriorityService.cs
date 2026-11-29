using System.Diagnostics;

namespace XCL2.App.Services;

/// <summary>
/// Sets priority only on the standalone Minecraft process created at this boundary.
/// Does not discover existing processes, alter the launcher, or apply to server/JAR tools.
/// </summary>
public static class GameProcessPriorityService
{
    public const string InProcessExplanation = "内嵌 JVM 与启动器共用进程，已跳过游戏进程优先级设置，保持启动器优先级。";

    /// <summary>Strict names only: numeric enum values and RealTime are never accepted.</summary>
    public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "idle" => "Idle",
        "belownormal" => "BelowNormal",
        "normal" => "Normal",
        "abovenormal" => "AboveNormal",
        "high" => "High",
        _ => "Normal"
    };

    internal static ProcessPriorityClass Resolve(string? value) => Normalize(value) switch
    {
        "Idle" => ProcessPriorityClass.Idle,
        "BelowNormal" => ProcessPriorityClass.BelowNormal,
        "AboveNormal" => ProcessPriorityClass.AboveNormal,
        "High" => ProcessPriorityClass.High,
        _ => ProcessPriorityClass.Normal
    };

    internal static bool StartMinecraft(Process process, string? requested)
        => StartMinecraft(new StartedMinecraftProcess(process), requested, LauncherLogService.AppendLine);

    internal static void ReportEmbeddedSkip() => SafeLog(LauncherLogService.AppendLine, InProcessExplanation);

    // The narrow interface lets regression tests exercise ordering, lifecycle races,
    // access denial and diagnostic failures without changing any OS process priority.
    internal interface IMinecraftProcess
    {
        bool Start();
        int Id { get; }
        bool HasExited { get; }
        void SetPriority(ProcessPriorityClass priority);
    }

    private sealed class StartedMinecraftProcess(Process process) : IMinecraftProcess
    {
        public bool Start() => process.Start();
        public int Id => process.Id;
        public bool HasExited => process.HasExited;
        public void SetPriority(ProcessPriorityClass priority) => process.PriorityClass = priority;
    }

    internal static bool StartMinecraft(IMinecraftProcess process, string? requested, Action<string> log)
    {
        // Start failures keep their normal launch semantics. Priority is optional only
        // AFTER this launcher actually creates the child; no PID lookup is ever used.
        if (!process.Start()) return false;
        try
        {
            if (process.Id == Environment.ProcessId)
            {
                SafeLog(log, InProcessExplanation);
                return true;
            }
            if (process.HasExited)
            {
                SafeLog(log, "游戏进程已经退出，已跳过优先级设置。");
                return true;
            }
            var priority = Resolve(requested);
            process.SetPriority(priority);
            SafeLog(log, "已应用 " + Normalize(requested) + "；此设置只影响本次创建的 Minecraft 客户端进程。");
        }
        catch (Exception error)
        {
            // Access denied, an exit race or an unsupported OS must never hide a
            // successfully started game or prevent output/process tracking from starting.
            SafeLog(log, "未能应用 " + Normalize(requested) + "（" + error.GetType().Name +
                "），游戏继续使用系统分配的优先级，不影响本次启动。");
        }
        return true;
    }

    private static void SafeLog(Action<string> log, string message)
    {
        try { log("[游戏进程优先级] " + message); }
        catch { /* A diagnostic sink cannot turn a created process into a failed launch. */ }
    }
}
