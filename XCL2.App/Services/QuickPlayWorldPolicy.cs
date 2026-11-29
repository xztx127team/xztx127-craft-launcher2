using System.IO;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Quick Play opens an existing save. It is not a create-world command.</summary>
internal static class QuickPlayWorldPolicy
{
    internal sealed record Result(bool WorldRequested, bool WorldInjected, bool LogInjected, string? Warning);

    internal static string? NormalizeWorldName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var name = value.Trim();
        if (name.Length > 128 || name.StartsWith("--", StringComparison.Ordinal) || name.Contains('/') || name.Contains('\\'))
            throw new InvalidDataException("默认世界必须填写 saves 中的单个目录名称，不能填写路径或启动参数。");
        ArchiveImportSafety.ValidateRelative(name);
        return name;
    }

    internal static bool Declares(VersionDetail metadata, string argument, string? architecture = null)
    {
        var features = new Dictionary<string, bool>
        {
            ["has_quick_playsupport"] = true, ["is_quick_play_singleplayer"] = true,
            ["is_quick_play_multiplayer"] = false, ["is_quick_play_realms"] = false
        };
        return metadata.Arguments?.Game?.Any(entry =>
        {
            var json = entry is JsonElement value ? value : JsonSerializer.SerializeToElement(entry);
            return (json.ValueKind != JsonValueKind.Object || LaunchArgumentRulePolicy.Allows(json, features, architecture)) && ContainsToken(json, argument);
        }) == true;
    }

    private static bool ContainsToken(JsonElement value, string expected)
    {
        if (value.ValueKind == JsonValueKind.String) return string.Equals(value.GetString(), expected, StringComparison.Ordinal);
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().Any(item => ContainsToken(item, expected));
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty("value", out var tokens) && ContainsToken(tokens, expected);
    }

    internal static Result Apply(List<string> launchArguments, VersionDetail metadata, string? worldName,
        string? quickPlayLogPath, string savesDirectory, string? multiplayerAddress = null, string? architecture = null)
    {
        var name = NormalizeWorldName(worldName);
        if (name != null && !string.IsNullOrWhiteSpace(multiplayerAddress))
            throw new InvalidOperationException("同一次启动不能同时自动进入服务器和单人世界，请只保留一个目标。");
        var warnings = new List<string>(); var worldInjected = false; var logInjected = false;
        if (worldName != null && name == null) Remove(launchArguments, "--quickPlaySingleplayer");
        if (!string.IsNullOrWhiteSpace(quickPlayLogPath))
        {
            // Migration testing must not accidentally open a user's existing save/server through
            // inherited or custom arguments when the test plan asks for manual world creation.
            foreach (var flag in new[] { "--quickPlaySingleplayer", "--quickPlayMultiplayer", "--quickPlayRealms", "--server", "--port" })
                Remove(launchArguments, flag);
        }
        if (name != null)
        {
            Remove(launchArguments, "--quickPlaySingleplayer");
            if (ContainsFlag(launchArguments, "--quickPlayMultiplayer") || ContainsFlag(launchArguments, "--quickPlayRealms") || ContainsFlag(launchArguments, "--server"))
                throw new InvalidOperationException("游戏参数还包含服务器或 Realms 自动进入目标，不能同时指定默认单人世界。");
            if (!Declares(metadata, "--quickPlaySingleplayer", architecture))
                warnings.Add("此版本清单未声明单人世界 Quick Play；请在游戏中手动选择默认世界。");
            else
            {
                var world = ArchiveImportSafety.Resolve(savesDirectory, name);
                var level = ArchiveImportSafety.Resolve(world, "level.dat");
                if (!File.Exists(level)) warnings.Add("默认世界不存在或没有 level.dat；已保留手动选择世界。");
                else { launchArguments.Add("--quickPlaySingleplayer"); launchArguments.Add(name); worldInjected = true; }
            }
        }
        if (!string.IsNullOrWhiteSpace(quickPlayLogPath))
        {
            var relative = quickPlayLogPath.Replace('\\', '/');
            ArchiveImportSafety.ValidateRelative(relative);
            if (!relative.StartsWith("xcl/migration-validation/", StringComparison.Ordinal) || !relative.EndsWith("/quick-play.json", StringComparison.Ordinal))
                throw new InvalidDataException("迁移测试日志必须写入本次测试的独立目录。");
            Remove(launchArguments, "--quickPlayPath");
            if (Declares(metadata, "--quickPlayPath", architecture))
            { launchArguments.Add("--quickPlayPath"); launchArguments.Add(relative); logInjected = true; }
            else warnings.Add("此版本未声明 Quick Play 日志参数；将使用本次游戏输出与新建存档证据辅助人工验证。");
        }
        return new(name != null, worldInjected, logInjected, warnings.Count == 0 ? null : string.Join("\n", warnings));
    }
    private static bool ContainsFlag(IEnumerable<string> arguments, string flag)
        => arguments.Any(value => value.Equals(flag, StringComparison.Ordinal) || value.StartsWith(flag + "=", StringComparison.Ordinal));
    private static void Remove(List<string> arguments, string flag)
    {
        for (var i = arguments.Count - 1; i >= 0; i--)
        {
            if (arguments[i].StartsWith(flag + "=", StringComparison.Ordinal)) { arguments.RemoveAt(i); continue; }
            if (!arguments[i].Equals(flag, StringComparison.Ordinal)) continue;
            if (i + 1 < arguments.Count && !arguments[i + 1].StartsWith("--", StringComparison.Ordinal)) arguments.RemoveAt(i + 1);
            arguments.RemoveAt(i);
        }
    }
}
