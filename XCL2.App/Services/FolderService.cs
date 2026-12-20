using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>
/// .minecraft 多目录管理：添加/切换文件夹，扫描每个文件夹下 versions/ 里的实例。
/// 对应 PCL 的"文件夹列表 -> 当前文件夹 -> 添加已有文件夹"交互。
/// </summary>
public class FolderService
{
    public List<GameVersion> ScanVersions(string minecraftDir, CancellationToken cancellationToken = default)
    {
        var result = EnumerateVersions(minecraftDir, cancellationToken).ToList();
        cancellationToken.ThrowIfCancellationRequested();
        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id));
        return result;
    }

    internal IEnumerable<GameVersion> EnumerateVersions(string minecraftDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var versionsDir = Path.Combine(minecraftDir, "versions");
        if (!Directory.Exists(versionsDir)) yield break;
        var scan = new InstanceScan(minecraftDir, cancellationToken);
        foreach (var dir in Directory.EnumerateDirectories(versionsDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = Path.GetFileName(dir);
            if (!string.IsNullOrEmpty(id) && !id.StartsWith('.')) yield return scan.Inspect(dir, id);
        }
    }

    internal GameVersion? ScanVersion(string minecraftDir, string id)
    {
        VersionInheritanceResolver.ValidateId(id);
        var dir = ResourceDownloadPath.ResolveChild(Path.Combine(minecraftDir, "versions"), id);
        return !id.StartsWith('.') && Directory.Exists(dir) ? new InstanceScan(minecraftDir, default).Inspect(dir, id) : null;
    }

    private sealed class InstanceScan(string root, CancellationToken cancellationToken)
    {
        // The list needs library coordinates for loader detection, never arguments, native
        // rules, artifact URLs or the merged launch classpath for each installed profile.
        private static readonly JsonSerializerOptions ListFields = CreateOptions(includeLibraries: true);
        private static readonly JsonSerializerOptions ParentFields = CreateOptions(includeLibraries: false);
        private readonly Dictionary<string, (long Length, DateTime Modified, VersionDetail? Detail)> _parents = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (long Length, DateTime Modified, long Expected, bool Usable)> _jars = new(StringComparer.OrdinalIgnoreCase);

        private static JsonSerializerOptions CreateOptions(bool includeLibraries)
        {
            var resolver = new DefaultJsonTypeInfoResolver();
            resolver.Modifiers.Add(type =>
            {
                if (type.Type != typeof(VersionDetail) && type.Type != typeof(LibraryEntry) && type.Type != typeof(DownloadArtifact)) return;
                for (var i = type.Properties.Count - 1; i >= 0; i--)
                {
                    var name = type.Properties[i].Name;
                    var keep = type.Type == typeof(VersionDetail)
                        ? name is "id" or "mainClass" or "jar" or "inheritsFrom" or "downloads" ||
                            includeLibraries && name is ("libraries" or "clientVersion" or "xclMinecraftVersion" or "xclComponentLoader" or "xclComponentLoaderVersion")
                        : type.Type == typeof(LibraryEntry) ? name == "name" : name == "size";
                    if (!keep) type.Properties.RemoveAt(i);
                }
            });
            return new JsonSerializerOptions { TypeInfoResolver = resolver };
        }

        private VersionDetail? ReadParent(string path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = new FileInfo(path);
            if (_parents.TryGetValue(path, out var previous) && previous.Length == file.Length && previous.Modified == file.LastWriteTimeUtc)
                return previous.Detail;
            var detail = ReadJson<VersionDetail>(path, ParentFields);
            if (_parents.Count >= 32) _parents.Clear();
            if (file.Length <= 512 * 1024) _parents[path] = (file.Length, file.LastWriteTimeUtc, detail);
            return detail;
        }

        private bool HasUsableClient(string path, long expected)
        {
            ArchiveImportSafety.CheckLinks(path);
            var file = new FileInfo(path);
            if (!file.Exists) return false;
            var length = file.Length;
            var modified = file.LastWriteTimeUtc;
            if (_jars.TryGetValue(path, out var previous) && previous.Length == length &&
                previous.Modified == modified && previous.Expected == expected) return previous.Usable;
            var usable = RequiredFileProbe.IsUsable(path, expected, inspectArchive: true, cancellationToken: cancellationToken);
            if (_jars.Count >= 256) _jars.Clear();
            _jars[path] = (length, modified, expected, usable);
            return usable;
        }

        internal GameVersion Inspect(string dir, string id)
        {
            var version = new GameVersion { Id = id, McVersion = id, FolderPath = dir };
            try
            {
                var jsonPath = ResolveVersionJson(dir, id);
                if (jsonPath != null) ArchiveImportSafety.CheckLinks(jsonPath);
                var detail = jsonPath == null ? null : ReadJson<VersionDetail>(jsonPath, ListFields);
                var info = VersionInfoResolver.Resolve(dir, id, detail ?? new VersionDetail());
                version.McVersion = info.McVersion;
                version.ModLoader = info.ModLoader;
                version.ModLoaderVersion = info.ModLoaderVersion;
                if (detail == null)
                {
                    version.HealthIssue = "缺少有效的版本 JSON 描述";
                    return version;
                }

                var layers = VersionInheritanceResolver.ReadLayers(root, id, ResolveVersionJson, ReadParent, new(id, dir, detail));
                var client = VersionInheritanceResolver.ResolveClientLayer(root, layers, ResolveVersionJson, ReadParent);
                var jar = LauncherService.ResolveClientJar(client);
                if (!layers.Any(layer => !string.IsNullOrWhiteSpace(layer.Detail.MainClass)))
                    version.HealthIssue = "版本描述缺少启动入口 mainClass";
                else if (jar == null)
                    version.HealthIssue = "找不到可确定的客户端 JAR";
                else if (!HasUsableClient(jar, client.Detail.Downloads?.GetValueOrDefault("client")?.Size ?? 0))
                    version.HealthIssue = "客户端 JAR 缺失、截断或损坏";
                else version.IsInstalled = true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
            { version.HealthIssue = ex.Message; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                version.HealthUnknown = true;
                version.HealthIssue = "文件暂时无法读取，请检查目录权限或占用情况：" + ex.Message;
            }
            return version;
        }
    }

    private static T? ReadJson<T>(string path, JsonSerializerOptions? options = null)
    {
        using var stream = File.OpenRead(path);
        Span<byte> prefix = stackalloc byte[4];
        var count = stream.ReadAtLeast(prefix, 4, throwOnEndOfStream: false);
        stream.Position = 0;
        // Retain support for user-edited UTF-16 and UTF-32 manifests with a BOM.
        if (count >= 2 && (prefix[0] == 0xff && prefix[1] == 0xfe || prefix[0] == 0xfe && prefix[1] == 0xff)
            || count == 4 && prefix[0] == 0 && prefix[1] == 0 && prefix[2] == 0xfe && prefix[3] == 0xff)
        {
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), options);
        }
        return JsonSerializer.Deserialize<T>(stream, options);
    }

    internal static string? ResolveVersionJson(string dir, string folderId)
    {
        if (!Directory.Exists(dir)) return null;
        var exact = Path.Combine(dir, $"{folderId}.json");
        if (File.Exists(exact)) return exact;

        string? candidate = null;
        string? matchingId = null;
        var ambiguous = false;
        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                ArchiveImportSafety.CheckLinks(path);
                var identity = ReadJson<ProfileIdentity>(path);
                if (string.IsNullOrWhiteSpace(identity?.Id) ||
                    string.IsNullOrWhiteSpace(identity.MainClass) && string.IsNullOrWhiteSpace(identity.InheritsFrom)) continue;
                if (string.Equals(identity.Id, folderId, StringComparison.OrdinalIgnoreCase))
                {
                    if (matchingId == null || StringComparer.OrdinalIgnoreCase.Compare(path, matchingId) < 0) matchingId = path;
                }
                else if (candidate == null) candidate = path;
                else ambiguous = true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException) { }
        }
        return matchingId ?? (ambiguous ? null : candidate);
    }

    private sealed record ProfileIdentity(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("mainClass")] string? MainClass,
        [property: JsonPropertyName("inheritsFrom")] string? InheritsFrom);

    /// <summary>扫描 &lt;minecraftDir&gt;/saves/ 下的存档名（用于数据包安装时选择目标存档）。</summary>
    public List<string> ScanSaves(string minecraftDir)
    {
        var savesDir = Path.Combine(minecraftDir, "saves");
        if (!Directory.Exists(savesDir)) return new List<string>();
        return Directory.GetDirectories(savesDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .OrderBy(n => n)
            .ToList();
    }

    public GameFolder AddFolder(AppConfig config, string path, string? name = null)
    {
        path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (path.Length == 0 || (path.Length == 2 && path[1] == ':')) path += Path.DirectorySeparatorChar;
        var existing = config.Folders.FirstOrDefault(item => string.Equals(
            Path.GetFullPath(item.Path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        Directory.CreateDirectory(path);
        var folder = new GameFolder { Name = name ?? Path.GetFileName(path.TrimEnd('\\', '/')), Path = path };
        config.Folders.Add(folder);
        return folder;
    }

    public void ImportVersionFolder(string minecraftDir, string sourceFolder, string instanceName)
    {
        if (Plugins.PluginInterceptionRegistry.HasInstanceInterceptors) throw new Plugins.PluginOperationException("AsyncRequired", "请使用异步实例导入。");
        ImportVersionFolderCore(minecraftDir, sourceFolder, instanceName);
    }
    public async Task ImportVersionFolderAsync(string minecraftDir, string sourceFolder, string instanceName, CancellationToken ct = default)
    {
        await Plugins.PluginInterceptionRegistry.ValidateInstanceAsync(minecraftDir, instanceName, "folder-import", ct);
        await Task.Run(() => { ct.ThrowIfCancellationRequested(); ImportVersionFolderCore(minecraftDir, sourceFolder, instanceName, ct); }, ct);
    }
    private void ImportVersionFolderCore(string minecraftDir, string sourceFolder, string instanceName, CancellationToken ct = default)
    {
        var versionsDir = Path.Combine(minecraftDir, "versions");
        ArchiveImportSafety.CheckLinks(versionsDir);
        Directory.CreateDirectory(versionsDir);
        if (instanceName.Contains('/') || instanceName.Contains('\\')) throw new InvalidDataException("实例名不能包含目录路径。");
        var targetDir = ArchiveImportSafety.Resolve(versionsDir, instanceName);
        if (Directory.Exists(targetDir))
            throw new InvalidOperationException($"目标文件夹「{instanceName}」已经存在。");

        ArchiveImportSafety.CheckLinks(sourceFolder);
        if (ResolveVersionJson(sourceFolder, Path.GetFileName(sourceFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))) == null)
            throw new InvalidDataException("源文件夹顶层没有可识别的版本 JSON，未创建实例。");
        CopyVersionDirectoryAtomically(sourceFolder, targetDir, ct);
        Plugins.PluginHostBridge.Current?.NotifyInstanceCreated(minecraftDir, instanceName);
    }

    /// <summary>"导入实例文件"：解压一个打包成 .zip 的实例（可能是"版本 json 直接在压缩包根目录"，
    /// 也可能是"压缩包里包了一层文件夹再放版本 json"这两种常见打包方式），归拢进
    /// &lt;minecraftDir&gt;/versions/&lt;instanceName&gt;。</summary>
    public void ImportVersionZip(string minecraftDir, string zipPath, string instanceName)
    {
        if (Plugins.PluginInterceptionRegistry.HasInstanceInterceptors) throw new Plugins.PluginOperationException("AsyncRequired", "请使用异步实例导入。");
        ImportVersionZipCore(minecraftDir, zipPath, instanceName);
    }
    public async Task ImportVersionZipAsync(string minecraftDir, string zipPath, string instanceName, CancellationToken ct = default)
    {
        await Plugins.PluginInterceptionRegistry.ValidateInstanceAsync(minecraftDir, instanceName, "zip-import", ct);
        await Task.Run(() => { ct.ThrowIfCancellationRequested(); ImportVersionZipCore(minecraftDir, zipPath, instanceName, ct); }, ct);
    }
    private void ImportVersionZipCore(string minecraftDir, string zipPath, string instanceName, CancellationToken ct = default)
    {
        var versionsDir = Path.Combine(minecraftDir, "versions");
        ArchiveImportSafety.CheckLinks(versionsDir);
        Directory.CreateDirectory(versionsDir);
        if (instanceName.Contains('/') || instanceName.Contains('\\')) throw new InvalidDataException("实例名不能包含目录路径。");
        var targetDir = ArchiveImportSafety.Resolve(versionsDir, instanceName);
        if (Directory.Exists(targetDir))
            throw new InvalidOperationException($"目标文件夹「{instanceName}」已经存在。");

        var tempDir = Path.Combine(Path.GetTempPath(), "XCL2_ImportInstance_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            ArchiveImportSafety.CheckLinks(zipPath);
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                ArchiveImportSafety.ValidateArchive(archive, tempDir);
                foreach (var entry in archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)))
                    ArchiveImportSafety.Extract(entry, tempDir, entry.FullName.Replace('\\', '/'), ct);
            }

            // 兼容多层包装及 .minecraft/versions/<版本>，避免元数据被拷到实例的子目录里。
            var sourceDir = tempDir;
            while (ResolveVersionJson(sourceDir, Path.GetFileName(sourceDir)) == null)
            {
                ct.ThrowIfCancellationRequested();
                var minecraftDirInZip = Path.Combine(sourceDir, ".minecraft");
                var versionsDirInZip = Path.Combine(sourceDir, "versions");
                if (Directory.Exists(minecraftDirInZip))
                {
                    sourceDir = minecraftDirInZip;
                    continue;
                }
                if (Directory.Exists(versionsDirInZip))
                {
                    sourceDir = versionsDirInZip;
                    continue;
                }
                var directories = Directory.GetDirectories(sourceDir)
                    .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (directories.Length != 1) break;
                sourceDir = directories[0];
            }

            if (ResolveVersionJson(sourceDir, Path.GetFileName(sourceDir)) == null)
                throw new InvalidOperationException("压缩包里没有找到版本 json 文件，这可能不是一个完整的实例。");

            CopyVersionDirectoryAtomically(sourceDir, targetDir, ct);
            Plugins.PluginHostBridge.Current?.NotifyInstanceCreated(minecraftDir, instanceName);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* 临时文件清理失败不影响导入结果 */ }
        }
    }

    private static void CopyVersionDirectoryAtomically(string sourceDir, string targetDir, CancellationToken ct)
    {
        var source = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var target = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(source, target, comparison) || target.StartsWith(source + Path.DirectorySeparatorChar, comparison))
            throw new InvalidDataException("不能把实例导入到源文件夹内部，未创建实例。");
        var parent = Path.GetDirectoryName(targetDir)!;
        var staging = Path.Combine(parent, ".xcl2-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectoryRecursive(sourceDir, staging, ct);
            ct.ThrowIfCancellationRequested(); ArchiveImportSafety.CheckLinks(targetDir);
            // Directory.Move fails if another importer created the target; never merge into or delete it.
            Directory.Move(staging, targetDir);
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { } }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, CancellationToken ct)
    {
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((sourceDir, targetDir));
        while (pending.TryPop(out var current))
        {
            ct.ThrowIfCancellationRequested();
            ArchiveImportSafety.CheckLinks(current.Source); ArchiveImportSafety.CheckLinks(current.Target);
            Directory.CreateDirectory(current.Target);
            foreach (var file in Directory.GetFiles(current.Source))
            {
                ct.ThrowIfCancellationRequested(); ArchiveImportSafety.CheckLinks(file);
                var destination = ArchiveImportSafety.Resolve(current.Target, Path.GetFileName(file));
                File.Copy(file, destination, overwrite: false);
            }
            foreach (var directory in Directory.GetDirectories(current.Source))
                pending.Push((directory, ArchiveImportSafety.Resolve(current.Target, Path.GetFileName(directory))));
        }
    }
}
