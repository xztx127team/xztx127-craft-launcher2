using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Conservative launch checks. Keep VM ergonomics; do not guess unsupported vendor-specific tuning flags.</summary>
internal static class SafeJvmArgumentPolicy
{
    internal sealed record Result(IReadOnlyList<string> Arguments, IReadOnlyList<string> Notes);
    internal static Result Normalize(IEnumerable<string> source, int? javaMajor, int? javaBits, bool enabled)
    {
        var args = source.ToList();
        var notes = new List<string>();
        if (!enabled) return new(args, notes);
        if (args.Any(a => a.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0))
            throw new InvalidOperationException("JVM 参数包含换行或空字符，请检查自定义参数。");
        foreach (var prefix in new[] { "-Xms", "-Xmx" })
        {
            var indexes = args.Select((a, i) => (a, i)).Where(x => x.a.StartsWith(prefix, StringComparison.Ordinal)).Select(x => x.i).ToArray();
            foreach (var i in indexes.Take(Math.Max(0, indexes.Length - 1)).Reverse()) args.RemoveAt(i);
            if (indexes.Length > 1) notes.Add(prefix + " 重复，保留最后一个显式值。");
        }
        var min = ReadBytes(args.LastOrDefault(a => a.StartsWith("-Xms", StringComparison.Ordinal)), "-Xms");
        var max = ReadBytes(args.LastOrDefault(a => a.StartsWith("-Xmx", StringComparison.Ordinal)), "-Xmx");
        if (min.HasValue && max.HasValue && min > max)
            throw new InvalidOperationException("JVM 初始堆 (-Xms) 大于最大堆 (-Xmx)，请调整实例内存或自定义参数。");
        if (javaBits == 32 && max > 1536L * 1024 * 1024)
            throw new InvalidOperationException("当前 Java 是 32 位，最大堆超过 1536 MB 容易导致无法启动。请选择 64 位 Java 或降低内存。");
        string[] collectors = { "UseSerialGC", "UseParallelGC", "UseG1GC", "UseZGC", "UseShenandoahGC", "UseConcMarkSweepGC", "UseEpsilonGC" };
        var selected = collectors.Where(c => args.LastOrDefault(a => a == "-XX:+" + c || a == "-XX:-" + c) == "-XX:+" + c).ToArray();
        if (selected.Length > 1)
            throw new InvalidOperationException("同时指定了多个垃圾回收器：" + string.Join("、", selected) + "。请选择一个或删除这些参数使用 Java 默认值。");
        if (javaMajor is >= 14 && selected.Contains("UseConcMarkSweepGC"))
            throw new InvalidOperationException("当前 Java 已移除 CMS；请移除 -XX:+UseConcMarkSweepGC，使用默认回收器或选择匹配的旧 Java。");
        if (javaMajor is > 0 and < 9 && args.Any(a => a.StartsWith("--add-opens", StringComparison.Ordinal) || a.StartsWith("--add-exports", StringComparison.Ordinal)))
            throw new InvalidOperationException("Java 8 不支持 --add-opens / --add-exports，请检查模组的 Java 要求。");
        if (javaMajor is >= 8 && javaBits == 64 && selected.Length == 0)
            notes.Add("保留当前 JVM 的默认垃圾回收策略；不注入实验性调优参数。");
        return new(args, notes);
    }
    private static long? ReadBytes(string? token, string prefix)
    {
        if (token == null) return null;
        var match = Regex.Match(token[prefix.Length..], @"^(\d+)([kKmMgG]?)$");
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out var value) || value <= 0)
            throw new InvalidOperationException("无效的 JVM 内存参数：" + token);
        var factor = match.Groups[2].Value.ToLowerInvariant() switch { "k" => 1024L, "m" => 1024L * 1024, "g" => 1024L * 1024 * 1024, _ => 1L };
        try { return checked(value * factor); }
        catch (OverflowException) { throw new InvalidOperationException("JVM 内存参数超出允许范围：" + token); }
    }
}
