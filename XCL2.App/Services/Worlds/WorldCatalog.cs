using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services.Worlds;

internal static class WorldCatalog
{
    internal static string[] GameRoots()
        => ConfigService.Active?.Config is { } config ? GameRoots(config) : Array.Empty<string>();

    internal static string[] GameRoots(AppConfig config, CancellationToken cancellationToken = default)
    {
        var roots = new List<string>();
        foreach (var folder in config.Folders.Select(f => f.Path).ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            roots.Add(folder);
            var versions = Path.Combine(folder, "versions");
            try
            {
                if (Directory.Exists(versions))
                {
                    WorldArchiveService.RejectLinks(versions);
                    foreach (var versionDir in Directory.EnumerateDirectories(versions).Take(2000))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try { roots.Add(InstanceDirectoryPaths.CategoryParent(config, folder, Path.GetFileName(versionDir), "saves")); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static IReadOnlyList<WorldArchive> ReadAll(Action<string>? warning = null)
        => WorldArchiveService.Discover(GameRoots(), warning);
    // Background backups may also target a registered server world. Plugin world access remains
    // restricted to configured client saves through RequireKnown below.
    internal static void RequireBackupKnown(string path, IEnumerable<string> serverRoots)
    {
        try { RequireKnown(path); return; }
        catch (UnauthorizedAccessException) { }
        var full = Path.GetFullPath(path);
        if (!serverRoots.Any(root =>
        {
            var server = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            return full.Equals(server, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetDirectoryName(full), server, StringComparison.OrdinalIgnoreCase);
        })) throw new UnauthorizedAccessException("自动备份仅支持已配置的客户端或服务器世界。");
        WorldArchiveService.RejectLinks(full);
        _ = WorldArchiveService.Read(full);
    }
    internal static void RequireKnown(string path)
    {
        var full = Path.GetFullPath(path);
        if (!GameRoots().Any(root => Path.GetDirectoryName(full)?.Equals(Path.GetFullPath(Path.Combine(root, "saves")), StringComparison.OrdinalIgnoreCase) == true))
            throw new UnauthorizedAccessException("插件仅可访问已配置游戏目录中的存档。");
        WorldArchiveService.RejectLinks(full);
    }
}
