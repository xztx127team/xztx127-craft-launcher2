using System.IO;
using System.Text.Json;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Services;

public sealed record MigrationWorldEvidence(bool FreshWorldFile, bool QuickPlayJoined, bool? SeedMatches, string Description);

public sealed class MigrationValidationEvidence
{
    private readonly object _gate = new();
    private bool _integratedServerStarted, _clientJoined, _hasSessionOutput;
    private string? _failure;
    public bool HasSessionOutput { get { lock (_gate) return _hasSessionOutput; } }
    public string? Failure { get { lock (_gate) return _failure; } }
    public bool HasSessionJoinEvidence { get { lock (_gate) return _integratedServerStarted && _clientJoined; } }
    public void ObserveOutput(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.Length > 8192) line = line[..8192];
        static bool Has(string text, string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);
        lock (_gate)
        {
            _hasSessionOutput = true;
            // Avoid interpreting player chat or arbitrary WARN/ERROR lines as a fatal startup failure.
            if (!Has(line, "[CHAT]") && (Has(line, "A fatal error has been detected by the Java Runtime") ||
                Has(line, "---- Minecraft Crash Report ----") || Has(line, "Exception in thread \"main\"") ||
                Has(line, "Failed to start the minecraft server") || Has(line, "[Render thread/FATAL]") ||
                Has(line, "[Client thread/FATAL]") || Has(line, "[Server thread/FATAL]")))
                _failure ??= "本次游戏日志记录了致命错误：" + DiagnosticRedactionService.Sanitize(line, 2000);
            if (Has(line, "Starting integrated minecraft server") || Has(line, "Preparing start region for level") ||
                Has(line, "Preparing start region for dimension")) _integratedServerStarted = true;
            var client = Has(line, "[Render thread/") || Has(line, "[Client thread/");
            if (_integratedServerStarted && client && !Has(line, "[CHAT]") &&
                ((Has(line, "Loaded ") && Has(line, " advancements")) || Has(line, "Joining world"))) _clientJoined = true;
            // Older integrated-server logs do not emit client advancements. This is supporting
            // evidence only; a fresh named save and human world/visual confirmation are still required.
            if (_integratedServerStarted && !Has(line, "[CHAT]") && Has(line, "logged in with entity id")) _clientJoined = true;
        }
    }

    public static MigrationWorldEvidence ReadLocal(MigrationTestWorldPlan plan, DateTimeOffset sessionStarted, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var level = ArchiveImportSafety.Resolve(plan.WorldDirectory, "level.dat");
        var fresh = File.Exists(level) && File.GetLastWriteTimeUtc(level) >= plan.CreatedUtc.UtcDateTime.AddSeconds(-2);
        bool? seedMatches = null; var notes = new List<string>();
        if (fresh)
        {
            try
            {
                var root = NbtDocument.Load(level).Root;
                var data = root.Get("Data") ?? root;
                var name = data.Get("LevelName")?.Text;
                if (name != null && !name.Equals(plan.WorldName, StringComparison.Ordinal))
                { fresh = false; notes.Add("存档内名称与本次 TEST 计划不符。"); }
                var seed = data.Get("WorldGenSettings")?.Get("seed") ?? data.Get("RandomSeed");
                // 26.1 moved world-generation data out of level.dat. Read only recognized tags;
                // an unknown/custom schema requires the user's explicit /seed check.
                if (seed == null)
                {
                    var modern = ArchiveImportSafety.Resolve(plan.WorldDirectory, "data/minecraft/world_gen_settings.dat");
                    if (File.Exists(modern))
                    {
                        var modernRoot = NbtDocument.Load(modern).Root;
                        seed = (modernRoot.Get("data") ?? modernRoot.Get("Data") ?? modernRoot).Get("seed");
                    }
                }
                if (seed is { Type: 1 or 2 or 3 or 4 }) seedMatches = seed.Number == plan.Seed;
                notes.Add(fresh ? "已读取本次新建 TEST 世界的 level.dat。" : "尚未确认目标 TEST 世界。");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { fresh = false; notes.Add("存档正在写入或暂时不可读：" + ex.Message); }
        }
        else notes.Add("尚未发现本次新建 TEST 世界的有效存档。");
        var quickPlayJoined = false;
        var quickPlay = ArchiveImportSafety.Resolve(plan.Target.GameDirectory, plan.QuickPlayLogPath);
        if (File.Exists(quickPlay) && File.GetLastWriteTimeUtc(quickPlay) >= sessionStarted.UtcDateTime.AddSeconds(-2))
        {
            try
            {
                if (new FileInfo(quickPlay).Length > 1024 * 1024) throw new InvalidDataException("Quick Play 日志超过 1 MiB。");
                using var doc = JsonDocument.Parse(File.ReadAllText(quickPlay));
                quickPlayJoined = HasMatchingJoin(doc.RootElement, plan.WorldName, 0);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            { notes.Add("Quick Play 记录暂不可读：" + ex.Message); }
        }
        if (quickPlayJoined) notes.Add("本次 Quick Play 日志记录了进入同名 TEST 世界。");
        notes.Add(seedMatches == true ? "种子与本次随机计划一致。" : seedMatches == false ? "种子与计划不一致。" : "未自动识别种子，请在游戏中使用 /seed 核对。");
        return new(fresh, quickPlayJoined, seedMatches, string.Join("\n", notes));
    }
    private static bool HasMatchingJoin(JsonElement value, string name, int depth)
    {
        if (depth > 8) return false;
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "singleplayer" &&
                value.TryGetProperty("identifier", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == name) return true;
            foreach (var child in value.EnumerateObject()) if (HasMatchingJoin(child.Value, name, depth + 1)) return true;
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var child in value.EnumerateArray()) if (HasMatchingJoin(child, name, depth + 1)) return true;
        return false;
    }
}
