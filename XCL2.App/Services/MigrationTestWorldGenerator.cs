using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace XCL2.App.Services;

public sealed record MigrationTestWorldPlan(string SessionId, MigrationValidationRequest Target, string WorldName,
    long Seed, DateTimeOffset CreatedUtc, string WorldDirectory, string SessionDirectory, string QuickPlayLogPath)
{
    public string Instructions => $"请在本次游戏中选择「单人游戏 → 创建新世界」。\n世界名称：{WorldName}\n种子：{Seed}\n建议创造模式、默认世界类型。进入后移动、转动视角并检查方块贴图、光照和声音。\n首次测试由游戏原生界面创建世界；Quick Play 只能打开已有存档。不要打开或修改原有世界。";
}

/// <summary>Creates a random creation plan, not a guessed level.dat. Minecraft itself writes the version's format.</summary>
public static class MigrationTestWorldGenerator
{
    public static MigrationTestWorldPlan Prepare(MigrationValidationRequest target)
    {
        VersionInheritanceResolver.ValidateId(target.VersionId);
        var game = Path.GetFullPath(target.GameDirectory); var saves = Path.GetFullPath(target.SavesDirectory);
        ArchiveImportSafety.CheckLinks(game); ArchiveImportSafety.CheckLinks(saves);
        var id = Guid.NewGuid().ToString("N");
        var name = "XCL2-TEST-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + id[..8];
        var world = ArchiveImportSafety.Resolve(saves, name);
        if (Directory.Exists(world) || File.Exists(world)) throw new IOException("测试世界目录已存在，请重试以生成新名称。");
        var relative = "xcl/migration-validation/" + id;
        var directory = ArchiveImportSafety.Resolve(game, relative);
        ArchiveImportSafety.CreateNewDirectory(directory);
        var seed = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(sizeof(long)));
        var plan = new MigrationTestWorldPlan(id, target, name, seed, DateTimeOffset.UtcNow, world, directory, relative + "/quick-play.json");
        File.WriteAllText(Path.Combine(directory, "creation-plan.json"), JsonSerializer.Serialize(new
        {
            SchemaVersion = 1, plan.SessionId, plan.WorldName, plan.Seed, plan.CreatedUtc,
            Mode = "Manual creation in the game; existing-save Quick Play is not world creation.",
            target.VersionId, plan.WorldDirectory
        }, new JsonSerializerOptions { WriteIndented = true }));
        return plan;
    }
}
