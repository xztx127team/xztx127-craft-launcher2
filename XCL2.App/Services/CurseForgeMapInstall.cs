using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed record CurseForgeMapInstall(ModpackInstallService.ModpackRequirements Requirements,
    IReadOnlyList<CurseForgeFile> Mods, CurseForgeFile World)
{
    private static readonly string[] Loaders = { "Fabric", "Forge", "NeoForge", "Quilt" };

    internal static string[] SupportedLoaders(CurseForgeFile file) => Loaders.Where(loader =>
        file.GameVersions.Any(tag => tag.Replace(" ", "").Replace("-", "").Equals(loader, StringComparison.OrdinalIgnoreCase))).ToArray();

    private static IEnumerable<int> Required(CurseForgeFile file) =>
        file.Dependencies.Where(dependency => dependency.RelationType == 3).Select(dependency => dependency.ModId);

    internal static async Task<CurseForgeMapInstall> ResolveAsync(CurseForgeService service, CurseForgeFile world,
        string mc, GameVersion? existing, CancellationToken ct)
    {
        var allowed = SupportedLoaders(world);
        var required = Required(world).Distinct().ToArray();
        if (required.Length == 0 && allowed.Length == 0)
            return new(new(world.DisplayName, mc, null, null), Array.Empty<CurseForgeFile>(), world);

        // Resolve metadata only. Do not download any mods until the runtime is complete.
        var choices = allowed.Length > 0 ? allowed : Loaders;
        if (existing != null) choices = choices.Where(l => l.Equals(existing.ModLoader, StringComparison.OrdinalIgnoreCase)).ToArray();
        var cache = new Dictionary<int, List<CurseForgeFile>>();
        foreach (var loader in choices)
        {
            var selected = new Dictionary<int, CurseForgeFile>();
            var pending = new Queue<int>(required);
            bool compatible = true;
            while (pending.TryDequeue(out int project))
            {
                ct.ThrowIfCancellationRequested();
                if (selected.ContainsKey(project)) continue;
                if (project <= 0 || selected.Count >= 1024) throw new InvalidDataException("地图依赖清单无效或过大。");
                if (!cache.TryGetValue(project, out var files))
                    cache[project] = files = await service.GetFilesAsync(project, mc, ct);
                var file = files.Where(f => f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(f.DownloadUrl) && f.GameVersions.Contains(mc)
                        && (SupportedLoaders(f).Contains(loader) ||
                            (loader == "Forge" && SupportedLoaders(f).Length == 0 && Version.TryParse(mc, out var version)
                                && version < new Version(1, 13))))
                    .OrderBy(f => f.ReleaseType).ThenByDescending(f => f.FileDate, StringComparer.Ordinal).FirstOrDefault();
                if (file == null) { compatible = false; break; }
                selected.Add(project, file);
                foreach (var child in Required(file)) pending.Enqueue(child);
            }
            if (compatible) return new(new(world.DisplayName, mc, loader, null), selected.Values.ToList(), world);
        }
        throw new InvalidOperationException($"无法找到兼容 Minecraft {mc} 和所选加载器的全部必需模组，尚未下载地图。");
    }

    internal async Task InstallAsync(CurseForgeService service, string mods, string saves, IProgress<string> progress, CancellationToken ct)
    {
        foreach (var mod in Mods)
        {
            ct.ThrowIfCancellationRequested();
            var target = ResourceDownloadPath.ResolveChild(mods, mod.FileName);
            if (File.Exists(target))
            {
                var sha = mod.Hashes.FirstOrDefault(h => h.Algo == 1)?.Value;
                using var input = File.OpenRead(target);
                if (sha != null && Convert.ToHexString(await System.Security.Cryptography.SHA1.HashDataAsync(input, ct))
                        .Equals(sha, StringComparison.OrdinalIgnoreCase)) continue;
                throw new IOException($"已有同名模组 {mod.FileName}，请新建独立实例以免覆盖。");
            }
            await service.DownloadModAsync(mods, mod, progress, ct, appendCategorySubdir: false);
        }
        await service.DownloadMapAsync(saves, World, progress, ct, appendCategorySubdir: false);
    }
}
