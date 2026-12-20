using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>不依赖操作系统的 JVM 堆内存计算；系统采样及配置优先级由 MemoryOptimizerService 处理。</summary>
public static class MemoryAllocationPolicy
{
    public const int Maximum32BitHeapMb = 1520;
    public const int MinimumAutomaticHeapBudgetMb = 128;

    public sealed record Options(
        MemoryAllocationMode Mode = MemoryAllocationMode.FixedRange,
        int MinimumMb = 500,
        int MaximumMb = 8192,
        double MinimumPercent = 5,
        double MaximumPercent = 70,
        int? FixedMb = null);

    public sealed record Allocation(int MinimumMb, int MaximumMb);

    public static Options Normalize(Options value)
    {
        var minimum = Math.Clamp(value.MinimumMb, 1, int.MaxValue);
        var maximum = Math.Max(minimum, value.MaximumMb);
        var minimumPercent = double.IsFinite(value.MinimumPercent)
            ? Math.Clamp(value.MinimumPercent, 0.1, 100) : 5;
        var maximumPercent = double.IsFinite(value.MaximumPercent)
            ? Math.Clamp(value.MaximumPercent, minimumPercent, 100) : Math.Max(minimumPercent, 70);
        return value with
        {
            Mode = Enum.IsDefined(value.Mode) ? value.Mode : MemoryAllocationMode.FixedRange,
            MinimumMb = minimum,
            MaximumMb = maximum,
            MinimumPercent = minimumPercent,
            MaximumPercent = maximumPercent,
            FixedMb = value.FixedMb is > 0 ? value.FixedMb : null
        };
    }

    /// <summary>
    /// 按总物理内存计算用户范围或百分比目标；实际启动使用带 availablePhysicalMb 的重载，
    /// 再为当前系统和 JVM 本地内存留出空间。此重载用于没有实时样本的调用方。
    /// </summary>
    public static Allocation Calculate(ulong totalPhysicalMb, Options options)
    {
        if (totalPhysicalMb == 0) throw new ArgumentOutOfRangeException(nameof(totalPhysicalMb));
        var value = Normalize(options);
        var physicalLimit = (int)Math.Min(totalPhysicalMb, (ulong)int.MaxValue);
        if (value.FixedMb is > 0)
        {
            var fixedMb = Math.Clamp(value.FixedMb.Value, 1, physicalLimit);
            return new Allocation(fixedMb, fixedMb);
        }

        int minimum;
        int maximum;
        if (value.Mode == MemoryAllocationMode.TotalPercentage)
        {
            minimum = PercentOf(physicalLimit, value.MinimumPercent);
            maximum = PercentOf(physicalLimit, value.MaximumPercent);
        }
        else
        {
            minimum = Math.Min(value.MinimumMb, physicalLimit);
            maximum = Math.Min(value.MaximumMb, Math.Max(minimum, PercentOf(physicalLimit, 70)));
        }
        maximum = Math.Clamp(maximum, 1, physicalLimit);
        minimum = Math.Clamp(minimum, 1, maximum);
        return new Allocation(minimum, maximum);
    }

    /// <summary>根据当前可用内存约束自动分配，不能为满足用户下限而超过当前预算。</summary>
    public static Allocation Calculate(ulong totalPhysicalMb, ulong availablePhysicalMb, Options options)
    {
        var target = Calculate(totalPhysicalMb, options);
        var budget = AvailableHeapBudgetMb(totalPhysicalMb, availablePhysicalMb);
        var maximum = Math.Min(target.MaximumMb, budget);
        return new Allocation(Math.Min(target.MinimumMb, maximum), maximum);
    }

    public static int AvailableHeapBudgetMb(ulong totalPhysicalMb, ulong availablePhysicalMb)
    {
        if (totalPhysicalMb == 0) throw new ArgumentOutOfRangeException(nameof(totalPhysicalMb));
        var available = Math.Min(totalPhysicalMb, availablePhysicalMb);
        // 非堆内存、线程栈及系统活动也会消耗物理内存。正常情况下预留 256–1024 MB，
        // 内存紧张时最多使用当前剩余内存的一半，不向已经使用中的内存透支。
        var reserve = Math.Clamp(totalPhysicalMb / 10, 256UL, 1024UL);
        var budget = available > reserve * 2 ? available - reserve : available / 2;
        return (int)Math.Clamp(budget, 1UL, (ulong)int.MaxValue);
    }

    private static int PercentOf(int totalMb, double percent)
        => Math.Max(1, (int)Math.Floor(totalMb * (percent / 100.0)));
}
