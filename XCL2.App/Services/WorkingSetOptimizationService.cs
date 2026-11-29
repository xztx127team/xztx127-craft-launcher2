using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XCL2.App.Services;

public static class WorkingSetOptimizationService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr process);

    public sealed record Result(int Completed, int Skipped, long AvailableChangeMb)
    {
        public string? Reason { get; init; }
        public string Summary => Reason ?? $"已整理启动器自身工作集，系统可用内存变化 {AvailableChangeMb:+0;-0;0} MB（受其他进程同时活动影响）。未修改游戏堆内存，重新访问页面时可能重新载入。";
    }

    public static Task<Result> RunAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => Run(cancellationToken), cancellationToken);

    public static Result Run(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Gate.Wait(0, cancellationToken))
            return new(0, 1, 0) { Reason = "已有内存整理正在执行。" };
        try
        {
            // An embedded JVM shares our PID. Trimming this process in that mode
            // would page out the running game, so even a manual request must skip it.
            if (InProcessJvmService.ActiveSession is { HasExited: false })
                return new(0, 1, 0) { Reason = "内嵌游戏正在使用启动器进程，本次跳过工作集整理。" };
            if (!OperatingSystem.IsWindows())
                return new(0, 1, 0) { Reason = "当前系统不支持工作集整理。" };
            var before = MemoryOptimizerService.ReadPhysicalMemory()?.AvailableMb;
            using var self = Process.GetCurrentProcess();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Never enumerate/trim unrelated applications or external game processes.
                // EmptyWorkingSet is not a JVM heap optimization or a managed collection.
                if (!EmptyWorkingSet(self.Handle))
                    return new(0, 1, 0) { Reason = "系统未执行启动器工作集整理，本次没有修改其他进程。" };
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
            { return new(0, 1, 0) { Reason = "当前环境无法整理启动器工作集。" }; }
            var after = MemoryOptimizerService.ReadPhysicalMemory()?.AvailableMb;
            return new(1, 0, before.HasValue && after.HasValue ? (long)after.Value - (long)before.Value : 0);
        }
        finally { Gate.Release(); }
    }

    internal static bool ShouldRunScheduled(bool launcherInUse, bool downloadsActive,
        MemoryOptimizerService.PhysicalMemory? memory)
        => !launcherInUse && !downloadsActive && memory is { TotalMb: > 0 } &&
            memory.AvailableMb <= Math.Min(1024UL, memory.TotalMb / 10);
}
