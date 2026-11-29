using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

namespace XCL2.App.Services;

/// <summary>Checks the complete frame pipeline before allocating native textures and WIC/encoder buffers.</summary>
internal static class CaptureMemoryBudget
{
    internal const long MiB = 1L << 20;
    private const long CaptureOverhead = 16 * MiB;

    internal readonly record struct VideoPlan(Size Output, int PoolFrames, int PendingFrames, long EstimatedBytes);

    internal static int PendingVideoFrames(long outputBytes) =>
        (int)Math.Clamp(96 * MiB / outputBytes, 2, 6);

    internal static long AvailableBytes(int configuredMiB)
    {
        using var process = Process.GetCurrentProcess();
        var available = Math.Max(0, (long)configuredMiB * MiB - process.WorkingSet64);
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status))
        {
            // Other programs, the encoder driver and the CLR also need physical/virtual headroom.
            long physical = (long)Math.Min((ulong)long.MaxValue, status.AvailablePhysical);
            long addressSpace = (long)Math.Min((ulong)long.MaxValue, status.AvailableVirtual);
            available = Math.Min(available, Math.Min(physical - Math.Min(128 * MiB, physical / 4), addressSpace - 32 * MiB));
        }
        return Math.Max(available, 0);
    }

    internal static bool SystemUnderPressure()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status) && status.Load >= 96 && status.AvailablePhysical < 48 * MiB;
    }

    internal static long BgraBytes(Size size)
    {
        long bytes = (long)size.Width * size.Height;
        if (size.Width < 1 || size.Height < 1 || bytes > int.MaxValue / 4)
            throw new InvalidOperationException("所选尺寸超过单帧图像缓冲区上限，请缩小捕获范围。");
        return bytes * 4;
    }

    internal static void Require(long workingBytes, long availableBytes)
    {
        if (workingBytes > availableBytes)
            throw new InvalidOperationException($"该捕获预计至少需要 {(workingBytes + MiB - 1) / MiB} MiB，当前可用预算为 {availableBytes / MiB} MiB。请关闭占用内存的程序、缩小捕获范围或输出尺寸，再重新开始。");
    }

    internal static VideoPlan PlanVideo(Size source, Size requestedOutput, long availableBytes, bool allowSmallerOutput)
    {
        long src = BgraBytes(source), output = BgraBytes(requestedOutput);
        // A WGC readback can hold a software bitmap beside the managed input. Also allow
        // one working render target and one recently retained image beyond the encoder's queue.
        long baseline = CaptureOverhead + 2 * src;
        for (int pending = PendingVideoFrames(output); pending >= 2; pending--)
        {
            long onePool = baseline + src + output * (pending + 2);
            if (availableBytes >= onePool + src) return new(requestedOutput, 2, pending, onePool + src);
            if (availableBytes >= onePool) return new(requestedOutput, 1, pending, onePool);
        }
        long minimumFullSize = baseline + src + 4 * output;
        if (!allowSmallerOutput) Require(minimumFullSize, availableBytes);
        long remaining = availableBytes - baseline - src;
        if (remaining <= 0) Require(minimumFullSize, availableBytes);
        double ratio = Math.Sqrt((double)remaining / (4 * output));
        int Even(double length) => (int)Math.Floor(length / 2) * 2;
        var adjusted = new Size(Even(requestedOutput.Width * ratio), Even(requestedOutput.Height * ratio));
        int minimumEdge = Math.Min(480, Math.Min(requestedOutput.Width, requestedOutput.Height));
        if (Math.Min(adjusted.Width, adjusted.Height) < minimumEdge) Require(minimumFullSize, availableBytes);
        var planned = baseline + src + 4 * BgraBytes(adjusted);
        Require(planned, availableBytes);
        return new(adjusted, 1, 2, planned);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
