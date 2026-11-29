using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

public sealed record InstanceDirectoryConflict(string ScopeName, string Path, string Message);
public sealed class InstanceDirectoryConflictException : IOException
{
    public IReadOnlyList<InstanceDirectoryConflict> Conflicts { get; }
    public InstanceDirectoryConflictException(IReadOnlyList<InstanceDirectoryConflict> conflicts)
        : base("目录隔离设置与现有数据冲突。请先备份并迁移这些目录；未移动或覆盖现有数据。\n" +
               string.Join("\n", conflicts.Select(item => item.Path + "：" + item.Message))) => Conflicts = conflicts;
}

/// <summary>Preflight first, then create absent owned junctions. Existing folders/unknown links are never replaced.</summary>
public static class InstanceDirectoryRuntime
{
    public const string ManifestFileName = "directory-links.json";
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private sealed class Manifest
    {
        public Manifest() { }
        public int Schema { get; set; } = 1;
        public string RootDirectory { get; set; } = "";
        public Dictionary<string, string> Links { get; set; } = new(StringComparer.Ordinal);
    }
    public static IReadOnlyList<InstanceDirectoryConflict> Check(InstanceDirectoryLayout layout) => Check(layout, new WindowsDirectoryJunction());
    public static void Prepare(InstanceDirectoryLayout layout) => Prepare(layout, new WindowsDirectoryJunction());
    public static IReadOnlyList<InstanceDirectoryLink> GetOwnedLinks(InstanceDirectoryLayout layout) => GetOwnedLinks(layout, new WindowsDirectoryJunction());

    internal static IReadOnlyList<InstanceDirectoryLink> GetOwnedLinks(InstanceDirectoryLayout layout, IInstanceDirectoryLinks links)
    {
        var manifest = ReadManifest(layout);
        var result = new List<InstanceDirectoryLink>();
        foreach (var (name, target) in manifest.Links)
        {
            var path = Path.Combine(layout.VersionDirectory, name);
            var actual = links.Target(path);
            if (actual == null) continue;
            if (!InstanceDirectoryPathSafety.Same(actual, target)) throw new IOException("已登记的目录联接目标发生变化：" + path);
            InstanceDirectoryPathSafety.CheckOrdinaryPath(target);
            result.Add(new(path, target));
        }
        return result.AsReadOnly();
    }

    internal static IReadOnlyList<InstanceDirectoryConflict> Check(InstanceDirectoryLayout layout, IInstanceDirectoryLinks links)
    {
        ValidateLayout(layout);
        var manifest = ReadManifest(layout);
        var conflicts = new List<InstanceDirectoryConflict>();
        foreach (var scope in layout.Scopes)
        {
            try
            {
                InstanceDirectoryPathSafety.CheckOrdinaryPath(Path.GetDirectoryName(scope.RuntimePath)!);
                var actual = links.Target(scope.RuntimePath);
                if (InstanceDirectoryPathSafety.Same(scope.RuntimePath, scope.PhysicalPath))
                {
                    if (actual != null) throw new IOException("此目录仍为共享联接，需要先迁移为独立目录。");
                    InstanceDirectoryPathSafety.CheckOrdinaryPath(scope.PhysicalPath);
                    if (InstanceDirectoryPathSafety.Attributes(scope.PhysicalPath) is { } ordinary && (ordinary & FileAttributes.Directory) == 0)
                        throw new IOException("目标为文件，不能作为游戏数据目录。");
                }
                else
                {
                    InstanceDirectoryPathSafety.CheckOrdinaryPath(scope.PhysicalPath);
                    if (InstanceDirectoryPathSafety.Attributes(scope.PhysicalPath) is { } target && (target & FileAttributes.Directory) == 0)
                        throw new IOException("共享目标为文件。");
                    if (actual != null)
                    {
                        if (!manifest.Links.TryGetValue(scope.Name, out var owned) || !InstanceDirectoryPathSafety.Same(owned, scope.PhysicalPath)
                            || !InstanceDirectoryPathSafety.Same(actual, owned)) throw new IOException("现有联接不属于此隔离配置，不能接管。");
                    }
                    else if (InstanceDirectoryPathSafety.Attributes(scope.RuntimePath) != null)
                        throw new IOException("实例目录已存在（即使为空也不会自动替换）；请先迁移数据后再共享。");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            { conflicts.Add(new(scope.Name, scope.RuntimePath, ex.Message)); }
        }
        return conflicts.AsReadOnly();
    }

    internal static void Prepare(InstanceDirectoryLayout layout, IInstanceDirectoryLinks links)
    {
        lock (Gate)
        {
            ValidateLayout(layout);
            var manifestPath = Path.Combine(layout.VersionDirectory, "xcl", ManifestFileName);
            InstanceDirectoryPathSafety.CheckOrdinaryPath(manifestPath);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            var lockPath = Path.Combine(layout.VersionDirectory, "xcl", ".directory-links.lock");
            InstanceDirectoryPathSafety.CheckOrdinaryPath(lockPath);
            using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var conflicts = Check(layout, links);
            if (conflicts.Count != 0) throw new InstanceDirectoryConflictException(conflicts);
            var original = File.Exists(manifestPath) ? File.ReadAllBytes(manifestPath) : null;
            var manifest = ReadManifest(layout);
            var createdLinks = new List<InstanceDirectoryLink>();
            try
            {
                foreach (var scope in layout.Scopes)
                {
                    InstanceDirectoryPathSafety.CheckOrdinaryPath(scope.PhysicalPath);
                    Directory.CreateDirectory(scope.PhysicalPath);
                    InstanceDirectoryPathSafety.CheckOrdinaryPath(scope.PhysicalPath);
                    if (InstanceDirectoryPathSafety.Same(scope.RuntimePath, scope.PhysicalPath) || links.Target(scope.RuntimePath) != null) continue;
                    InstanceDirectoryPathSafety.CheckOrdinaryPath(Path.GetDirectoryName(scope.RuntimePath)!);
                    if (InstanceDirectoryPathSafety.Attributes(scope.RuntimePath) != null) throw new IOException("目录在准备期间被其他程序创建：" + scope.RuntimePath);
                    // Persist intent first. A process crash can then recreate an absent link, never adopt an unknown one.
                    manifest.Links[scope.Name] = scope.PhysicalPath;
                    WriteManifest(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions));
                    links.Create(scope.RuntimePath, scope.PhysicalPath);
                    createdLinks.Add(new(scope.RuntimePath, scope.PhysicalPath));
                    if (links.Target(scope.RuntimePath) is not { } target || !InstanceDirectoryPathSafety.Same(target, scope.PhysicalPath))
                        throw new IOException("目录联接创建后校验失败：" + scope.RuntimePath);
                }
            }
            catch (Exception failure)
            {
                var rollbackErrors = new List<Exception>();
                foreach (var link in createdLinks.AsEnumerable().Reverse())
                {
                    try
                    {
                        var target = links.Target(link.RuntimePath);
                        if (target == null || !InstanceDirectoryPathSafety.Same(target, link.PhysicalPath))
                            throw new IOException("联接已被外部修改，未删除：" + link.RuntimePath);
                        links.Remove(link.RuntimePath);
                    }
                    catch (Exception ex) { rollbackErrors.Add(ex); }
                }
                if (rollbackErrors.Count == 0)
                {
                    try { if (original == null) File.Delete(manifestPath); else WriteManifest(manifestPath, original); }
                    catch (Exception ex) { rollbackErrors.Add(ex); }
                }
                if (rollbackErrors.Count > 0) throw new IOException("目录映射失败，部分联接需人工检查；目标数据未被递归删除。", new AggregateException(new[] { failure }.Concat(rollbackErrors)));
                throw;
            }
        }
    }

    private static Manifest ReadManifest(InstanceDirectoryLayout layout)
    {
        ValidateLayout(layout);
        var path = Path.Combine(layout.VersionDirectory, "xcl", ManifestFileName);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
        if (!File.Exists(path)) return new() { RootDirectory = layout.RootDirectory };
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("目录联接清单过大。");
        Manifest manifest;
        try { manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) ?? throw new JsonException(); }
        catch (JsonException ex) { throw new InvalidDataException("目录联接清单损坏，未接管任何目录。", ex); }
        if (manifest.Schema != 1 || string.IsNullOrWhiteSpace(manifest.RootDirectory) || !Path.IsPathFullyQualified(manifest.RootDirectory)
            || !InstanceDirectoryPathSafety.Same(manifest.RootDirectory, layout.RootDirectory) || manifest.Links == null)
            throw new InvalidDataException("目录联接清单不属于当前游戏根目录。");
        foreach (var (name, target) in manifest.Links)
            if (!InstanceDirectoryLayout.ScopeNames.Contains(name, StringComparer.Ordinal)
                || string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target)
                || !InstanceDirectoryPathSafety.Same(target, Path.Combine(layout.RootDirectory, name)))
                throw new InvalidDataException("目录联接清单包含越界目标。");
        return manifest;
    }
    private static void ValidateLayout(InstanceDirectoryLayout layout)
    {
        if (!Path.IsPathFullyQualified(layout.RootDirectory) || !Path.IsPathFullyQualified(layout.VersionDirectory) || !Path.IsPathFullyQualified(layout.GameDirectory))
            throw new InvalidDataException("实例数据目录必须是绝对路径。");
        InstanceIsolationPolicy.ValidateVersionId(Path.GetFileName(Path.TrimEndingDirectorySeparator(layout.VersionDirectory)));
        InstanceDirectoryPathSafety.CheckOrdinaryPath(layout.RootDirectory);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(layout.VersionDirectory);
        if (!InstanceDirectoryPathSafety.Same(Path.GetDirectoryName(layout.VersionDirectory)!, Path.Combine(layout.RootDirectory, "versions")))
            throw new InvalidDataException("实例目录超出 versions。");
        if (!InstanceDirectoryPathSafety.Same(layout.GameDirectory, layout.RootDirectory) && !InstanceDirectoryPathSafety.Same(layout.GameDirectory, layout.VersionDirectory))
            throw new InvalidDataException("游戏运行目录不属于当前实例。");
        if (layout.Scopes.Count != InstanceDirectoryLayout.ScopeNames.Count || layout.Scopes.Select(scope => scope.Name).Distinct(StringComparer.Ordinal).Count() != layout.Scopes.Count)
            throw new InvalidDataException("游戏目录配置不完整。");
        foreach (var scope in layout.Scopes)
            if (!InstanceDirectoryLayout.ScopeNames.Contains(scope.Name, StringComparer.Ordinal)
                || !InstanceDirectoryPathSafety.Same(scope.RuntimePath, Path.Combine(layout.GameDirectory, scope.Name))
                || !InstanceDirectoryPathSafety.Same(scope.PhysicalPath, Path.Combine(scope.IsShared ? layout.RootDirectory : layout.VersionDirectory, scope.Name)))
                throw new InvalidDataException("游戏数据目录超出允许范围。");
    }
    private static void WriteManifest(string path, byte[] data)
    {
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, data); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
