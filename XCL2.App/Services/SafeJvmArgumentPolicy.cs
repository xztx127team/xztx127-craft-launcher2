namespace XCL2.App.Services;

/// <summary>Conservative launch checks. Keep VM ergonomics; do not guess unsupported vendor-specific tuning flags.</summary>
internal static class SafeJvmArgumentPolicy
{
    internal sealed record Result(IReadOnlyList<string> Arguments, IReadOnlyList<string> Notes);
    internal static Result Normalize(IEnumerable<string> source, int? javaMajor, int? javaBits, bool enabled)
    {
        var args = source.ToList();
        var notes = new List<string>();
        // Only collapse flags with well-defined last-value semantics. Leave repeatable
        // flags (agents, module opens, exports and class path values) in original order.
        if (enabled)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            int removed = 0;
            for (int i = args.Count - 1; i >= 0; --i)
            {
                var value = args[i];
                string? key = null;
                int split = value.IndexOf('=');
                if (value.StartsWith("-D", StringComparison.Ordinal) && split > 2)
                    key = value[..split];
                else if (value.StartsWith("-Xmx", StringComparison.Ordinal) || value.StartsWith("-XX:MaxHeapSize=", StringComparison.Ordinal))
                    key = "heap.max";
                else if (value.StartsWith("-Xms", StringComparison.Ordinal) || value.StartsWith("-XX:InitialHeapSize=", StringComparison.Ordinal))
                    key = "heap.initial";
                if (key != null && !keys.Add(key)) { args.RemoveAt(i); removed++; }
            }
            if (removed > 0) notes.Add($"已合并 {removed} 个重复的系统属性或堆参数，采用最后一次设置。");
            if (javaMajor >= 14)
            {
                var obsolete = args.RemoveAll(option => option is "-XX:+UseConcMarkSweepGC" or "-XX:-UseConcMarkSweepGC"
                    or "-XX:+UseParNewGC" or "-XX:-UseParNewGC" or "-XX:+CMSParallelRemarkEnabled"
                    or "-XX:+UseCMSInitiatingOccupancyOnly" || option.StartsWith("-XX:CMSInitiatingOccupancyFraction=", StringComparison.Ordinal));
                if (obsolete > 0) notes.Add($"Java {javaMajor} 已移除 CMS，跳过 {obsolete} 个旧参数。");
            }
            if (javaMajor >= 8 && args.RemoveAll(a => a.StartsWith("-XX:PermSize=", StringComparison.Ordinal) ||
                a.StartsWith("-XX:MaxPermSize=", StringComparison.Ordinal)) > 0)
                notes.Add("当前 Java 使用元空间，已忽略永久代大小设置。");
        }
        // 基础堆约束在所有入口都生效，不能随高级调优开关被关闭。
        MemoryLaunchPreviewPolicy.ValidateJavaHeap(args, javaBits);
        if (!enabled) return new(args, notes);
        if (args.Any(a => a.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0))
            throw new InvalidOperationException("JVM 参数包含换行或空字符，请检查自定义参数。");
        string[] collectors = { "UseSerialGC", "UseParallelGC", "UseG1GC", "UseZGC", "UseShenandoahGC", "UseConcMarkSweepGC", "UseEpsilonGC" };
        var selected = collectors.Where(c => args.LastOrDefault(a => a == "-XX:+" + c || a == "-XX:-" + c) == "-XX:+" + c).ToArray();
        if (selected.Length > 1)
            throw new InvalidOperationException("同时指定了多个垃圾回收器：" + string.Join("、", selected) + "。请选择一个或删除这些参数使用 Java 默认值。");
        if (selected.Contains("UseZGC") && (javaMajor is > 0 and < 14 || javaBits == 32))
            throw new InvalidOperationException("Windows 上使用 ZGC 需要兼容的 64 位 Java 14 或更高版本。");
        if (javaMajor is > 0 and < 9 && args.Any(a => a.StartsWith("--add-opens", StringComparison.Ordinal) || a.StartsWith("--add-exports", StringComparison.Ordinal)))
            throw new InvalidOperationException("Java 8 不支持 --add-opens / --add-exports，请检查模组的 Java 要求。");
        if (javaMajor is >= 8 && javaBits == 64 && selected.Length == 0)
            notes.Add("保留当前 JVM 的默认垃圾回收策略；不注入实验性调优参数。");
        return new(args, notes);
    }
}
