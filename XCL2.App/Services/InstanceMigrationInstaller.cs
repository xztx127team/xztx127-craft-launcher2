using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed record InstanceMigrationPreparedGame(string JsonPath, string ClientJar, string NativesDirectory);

internal static class InstanceMigrationInstaller
{
    internal static async Task<InstanceMigrationPreparedGame> BuildAsync(AppConfig config, string buildRoot, string targetId,
        InstalledVersionChange change, IReadOnlyList<JsonObject> originalProfiles, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        using var downloader = DownloadService.CreateFromConfig(config);
        using var loaders = new ClientLoaderInstallService(config);
        var manifest = await downloader.GetVersionManifestAsync(ct);
        var entry = manifest.Versions.FirstOrDefault(item => item.Id == change.MinecraftVersion)
            ?? throw new InvalidOperationException("官方版本清单中没有目标 Minecraft 版本，请刷新后重试。");
        await InstalledVersionMaintenanceService.ValidateChoiceAsync(loaders, change, ct);
        await downloader.InstallVersionAsync(buildRoot, entry, progress, ct);
        var installedId = change.Loader switch
        {
            ServerCoreType.Vanilla => entry.Id,
            ServerCoreType.Fabric => await loaders.InstallFabricClientAsync(buildRoot, entry.Id, change.LoaderVersion!, progress, ct),
            ServerCoreType.LegacyFabric => await loaders.InstallLegacyFabricClientAsync(buildRoot, entry.Id, change.LoaderVersion!, progress, ct),
            ServerCoreType.Quilt => await loaders.InstallQuiltClientAsync(buildRoot, entry.Id, change.LoaderVersion!, progress, ct),
            ServerCoreType.Forge or ServerCoreType.NeoForge => await loaders.InstallForgeOrNeoForgeClientAsync(
                buildRoot, change.Loader, change.LoaderVersion!, change.JavaPath!, progress, ct),
            ServerCoreType.OptiFine => await loaders.InstallOptiFineClientAsync(buildRoot, entry.Id,
                change.OptiFineIdentifier!.Split('|')[0], change.OptiFineIdentifier.Split('|')[1], change.JavaPath!, progress, ct),
            _ => throw new InvalidOperationException("当前迁移工具不支持此加载器类型。")
        };
        ct.ThrowIfCancellationRequested();
        var installed = VersionInfoResolver.Resolve(Path.Combine(buildRoot, "versions", installedId), installedId, null);
        if (change.Loader != ServerCoreType.Vanilla && !string.IsNullOrWhiteSpace(installed.ModLoaderVersion) &&
            installed.ModLoaderVersion != change.LoaderVersion &&
            !(change.Loader == ServerCoreType.Forge && change.LoaderVersion == entry.Id + "-" + installed.ModLoaderVersion))
            throw new InvalidDataException("安装器返回了不同的加载器版本，原实例未修改。");
        var composed = ComponentProfileComposer.Compose(buildRoot, installedId, targetId, entry.Id, change.Loader.ToString(), change.LoaderVersion);
        ComponentProfileCustomization.Preserve(composed.Json, originalProfiles);
        var directory = InstanceMigrationFiles.VersionDirectory(buildRoot, targetId);
        Directory.CreateDirectory(directory);
        var client = InstanceMigrationFiles.Child(directory, targetId + ".jar");
        if (!InstanceMigrationFiles.Same(client, composed.ClientJar)) File.Copy(composed.ClientJar, client, true);
        var json = InstanceMigrationFiles.Child(directory, targetId + ".json");
        InstanceMigrationFiles.WriteJson(json, composed.Json);
        var detail = JsonSerializer.Deserialize<VersionDetail>(composed.Json.ToJsonString()) ?? throw new InvalidDataException("目标描述无效。");
        await downloader.DownloadLibrariesOnlyAsync(buildRoot, detail, progress, ct);
        await downloader.DownloadAssetsOnlyAsync(buildRoot, detail, progress, ct);
        progress?.Report(new ProgressInfo("严格检查暂存游戏文件", 0, 1, targetId));
        var check = await Task.Run(() => new InstanceIntegrityService(new LauncherService()).Check(buildRoot, targetId, IntegrityCheckMode.Strict, ct), ct);
        if (check.HasProblems)
            throw new InvalidDataException("暂存游戏不完整，未覆盖原实例：\n" + string.Join("\n", check.BlockingErrors
                .Concat(check.MissingLibraries).Concat(check.MissingAssets).Take(20)) +
                (check.VersionJsonMissing ? "\n版本描述缺失/无效。" : "") + (check.ClientJarMissing ? "\n客户端主程序缺失/无效。" : ""));
        return new(json, client, Path.Combine(directory, "natives"));
    }
}
