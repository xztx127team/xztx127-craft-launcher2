using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Offline, auditable estimates. A cell describes a distinct resource envelope, not a benchmark.</summary>
internal static class GraphicsCompatibilityPolicy
{
    internal sealed record Hardware(long? TotalMemoryMb, long? AvailableMemoryMb, int LogicalProcessors,
        bool Is64Bit, Version? OpenGlVersion = null, Version? VulkanVersion = null, string Evidence = "未检测到图形能力");
    internal sealed record GameBand(string Id, string Range, int BaseHeapMb, Version MinimumOpenGl, int CpuBudget);
    internal sealed record Rule(string Id, int MemoryBand, int CpuBand, int GlBand, GameBand Game,
        int SuggestedHeapMb, int EstimatedLightMods, bool GraphicsCompatible, string Explanation);
    internal sealed record Report(Hardware Hardware, IReadOnlyList<Rule> Matches, string RecommendedRange,
        int EstimatedLightMods, string Summary);

    internal static readonly int[] MemoryLimits = { 2048, 4096, 6144, 8192, 12288, 16384, 24576, int.MaxValue };
    internal static readonly int[] CpuLimits = { 1, 2, 4, 6, 8, int.MaxValue };
    // 0 = unknown, 1 = OpenGL <2, 2 = [2,3.2), 3 = [3.2,4.5), 4 = >=4.5.
    internal static readonly GameBand[] Games = {
        new("legacy", "1.7.10–1.12.2", 1024, new Version(2, 0), 16),
        new("classic", "1.13–1.16.5", 1536, new Version(2, 0), 14),
        new("caves", "1.17–1.18.2", 2048, new Version(3, 2), 12),
        new("modern", "1.19–1.20.4", 2560, new Version(3, 2), 10),
        new("java21", "1.20.5–1.21.x", 3072, new Version(3, 2), 9),
        new("year26", "26.1–26.3", 4096, new Version(3, 2), 8)
    };
    // 8 memory × 6 CPU × 5 observed OpenGL bands × 6 client families = 1,440 actual decision cells.
    internal static IReadOnlyList<Rule> Rules { get; } = BuildRules();
    private static IReadOnlyList<Rule> BuildRules()
    {
        var result = new List<Rule>(1440);
        for (var m = 0; m < MemoryLimits.Length; m++)
        for (var c = 0; c < CpuLimits.Length; c++)
        for (var g = 0; g < 5; g++)
        foreach (var game in Games)
        {
            var ram = Math.Min(MemoryLimits[m], 32768);
            var cores = Math.Min(CpuLimits[c], 16);
            var heap = Math.Clamp((ram - 1536) / 2 / 256 * 256, 512, 12288);
            var compatible = g == 0 || g >= (game.MinimumOpenGl.Major >= 3 ? 3 : 2);
            var mods = compatible ? Math.Max(0, Math.Min((heap - game.BaseHeapMb) / 80, cores * game.CpuBudget)) : 0;
            result.Add(new($"GFX-M{m}-C{c}-G{g}-{game.Id}", m, c, g, game, heap, mods, compatible,
                $"内存档 {m + 1} / 逻辑线程档 {c + 1} / OpenGL 档 {g}；基础堆预算 {game.BaseHeapMb} MB，" +
                $"每个轻量模组按 80 MB 预留、线程预算上限 {cores * game.CpuBudget} 个。" +
                (g == 0 ? "图形能力未知，结果有条件成立。" : compatible ? "已知 OpenGL 版本达到本规则下限；扩展仍需游戏验证。" : "OpenGL 能力低于规则下限。")));
        }
        return result.AsReadOnly();
    }
    private static int Band(long value, int[] limits)
    {
        for (var i = 0; i < limits.Length; i++) if (value <= limits[i]) return i;
        return limits.Length - 1;
    }
    internal static int GlBand(Version? version) => version == null ? 0 : version < new Version(2, 0) ? 1 :
        version < new Version(3, 2) ? 2 : version < new Version(4, 5) ? 3 : 4;
    internal static Report Evaluate(Hardware hardware)
    {
        var ram = Math.Max(512L, hardware.TotalMemoryMb ?? 4096L);
        var mem = Band(ram, MemoryLimits);
        var cpu = Band(Math.Max(1, hardware.LogicalProcessors), CpuLimits);
        var gl = GlBand(hardware.OpenGlVersion);
        var actualBudget = Math.Clamp((ram - 1536) / 2 / 256 * 256, 512, 12288);
        if (hardware.AvailableMemoryMb.HasValue)
            actualBudget = Math.Min(actualBudget, Math.Max(256, hardware.AvailableMemoryMb.Value - 1024));
        if (!hardware.Is64Bit) actualBudget = Math.Min(actualBudget, 1536);
        var matches = Rules.Where(r => r.MemoryBand == mem && r.CpuBand == cpu && r.GlBand == gl)
            .Select(r => r with { SuggestedHeapMb = (int)actualBudget,
                EstimatedLightMods = r.GraphicsCompatible ? Math.Max(0, Math.Min(r.EstimatedLightMods,
                    ((int)actualBudget - r.Game.BaseHeapMb) / 80)) : 0 }).ToArray();
        var best = matches.LastOrDefault(r => r.GraphicsCompatible && r.SuggestedHeapMb >= r.Game.BaseHeapMb &&
            (r.Game.Id != "year26" || (hardware.Is64Bit && hardware.LogicalProcessors >= 4)))
            ?? matches.First();
        var range = best.GraphicsCompatible && best.SuggestedHeapMb >= best.Game.BaseHeapMb
            ? best.Game.Range : "先更新驱动或释放内存，再尝试 1.7.10–1.12.2 的纯净版";
        var summary = $"本地规则库：{Rules.Count:N0} 条参数化规则；本机命中 {matches.Length} 条。\n" +
            $"系统内存：{(hardware.TotalMemoryMb.HasValue ? hardware.TotalMemoryMb + " MB" : "未知")}；" +
            $"可用：{(hardware.AvailableMemoryMb.HasValue ? hardware.AvailableMemoryMb + " MB" : "未知")}；" +
            $"逻辑线程：{hardware.LogicalProcessors}；{(hardware.Is64Bit ? "64" : "32")} 位系统。\n" +
            $"OpenGL：{hardware.OpenGlVersion?.ToString() ?? "未知"}；Vulkan：{hardware.VulkanVersion?.ToString() ?? "未知"}。\n" +
            $"来源：{hardware.Evidence}\n建议先尝试：{range}；游戏堆预算：{actualBudget} MB。\n" +
            $"轻量模组试装预算：0–{best.EstimatedLightMods} 个（估算，不是最大可运行数量）。\n" +
            "模组体量、区块距离、光影和 CPU 单线程性能会显著改变结果；逻辑线程数不能判断 CPU 新旧。" +
            "未实测帧率前不能保证最佳版本或最大模组数。未知图形能力需要先启动纯净版采样。";
        return new(hardware, matches, range, best.EstimatedLightMods, summary);
    }
    internal static Version? ParseOpenGl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        // Require an observed GL field, never interpret a requirement/error sentence as a capability.
        var pattern = @"(?:OpenGL\s+(?:version\s+string|version)\s*[:=]\s*|OpenGL\s*:\s*[^\r\n]*?\bGL\s+(?:version\s+)?|Backend API:\s*(?:[^\r\n]*?\bGL\s+(?:version\s+)?)?)(\d+)\.(\d+)";
        var match = Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(150)).Cast<Match>().LastOrDefault();
        return match != null && int.TryParse(match.Groups[1].Value, out var major) && int.TryParse(match.Groups[2].Value, out var minor)
            ? new Version(major, minor) : null;
    }
    internal static Version? ParseVulkan(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Regex.Match(text, @"Vulkan\s+(?:API\s+)?version\s*[:=]\s*(\d{1,3})\.(\d{1,3})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) && int.TryParse(match.Groups[2].Value, out var minor)
            ? new Version(major, minor) : null;
    }
    internal static bool SupportsBackend(string? version) => TryVersion(version, out var major, out var minor) &&
        (major > 26 || major == 26 && minor >= 2);
    internal static bool RequiresNewBackendCheck(string? version) => TryVersion(version, out var major, out var minor) &&
        (major > 25 || major == 25 && minor >= 2);
    internal static bool Is263(string? version) => TryVersion(version, out var major, out var minor) && major == 26 && minor == 3;
    internal static bool TryVersion(string? version, out int major, out int minor)
    {
        major = minor = 0;
        if (string.IsNullOrWhiteSpace(version)) return false;
        var match = Regex.Match(version, @"^(?<major>\d+)\.(?<minor>\d+)(?:[.\-+]|$)", RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups["major"].Value, out major) && int.TryParse(match.Groups["minor"].Value, out minor);
    }
    internal static Version RequiredOpenGl(string? version)
    {
        if (TryVersion(version, out var major, out var minor) && (major > 1 || minor >= 17)) return new Version(3, 2);
        return new Version(2, 0);
    }
}
