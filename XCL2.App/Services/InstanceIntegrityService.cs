using System.IO;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

public class InstanceIntegrityService
{
    public class IntegrityCheckResult
    {
        /// <summary>A version descriptor is actually absent; malformed/ambiguous entry metadata is a separate blocking error.</summary>
        public bool VersionJsonMissing { get; set; }
        public bool ClientJarMissing { get; set; }
        /// <summary>Confirmed missing or unusable files; unavailable inspection evidence never belongs in these lists.</summary>
        public List<string> MissingLibraries { get; set; } = new();
        public List<string> MissingAssets { get; set; } = new();
        public string? ResolvedAssetsRoot { get; set; }
        public List<string> InspectionWarnings { get; set; } = new();
        // Existing report readers can keep using this name. These are warnings, not repairable dependency counts.
        public List<string> InspectionErrors { get => InspectionWarnings; set => InspectionWarnings = value ?? new(); }
        public List<string> BlockingErrors { get; set; } = new();
        public List<string> CheckedPaths { get; set; } = new();
        public bool HasMissingFiles => VersionJsonMissing || ClientJarMissing || MissingLibraries.Count > 0 || MissingAssets.Count > 0;
        public bool HasBlockingErrors => BlockingErrors.Count > 0;
        public bool HasProblems => HasMissingFiles || HasBlockingErrors;
        public VersionDetail? Detail { get; set; }
        public VersionDetail? EffectiveDetail { get; set; }
        public VersionDetail? ClientDetail { get; set; }
        public string? ClientVersionId { get; set; }
    }

    private readonly LauncherService _launcherService;
    public InstanceIntegrityService(LauncherService launcherService) => _launcherService = launcherService;

    public IntegrityCheckResult Check(string minecraftDir, string versionId, IntegrityCheckMode mode, CancellationToken ct = default)
        => Check(minecraftDir, versionId, mode, ct, null);

    public IntegrityCheckResult Check(string minecraftDir, string versionId, IntegrityCheckMode mode, CancellationToken ct, string? architecture)
    {
        ct.ThrowIfCancellationRequested();
        var result = new IntegrityCheckResult();
        VersionInheritanceResolver.Resolution inheritance;
        try { inheritance = VersionInheritanceResolver.Load(minecraftDir, versionId, FolderService.ResolveVersionJson, architecture); }
        catch (FileNotFoundException ex) { result.VersionJsonMissing = true; result.CheckedPaths.Add(ex.Message); return result; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.BlockingErrors.Add("无法确定有效的游戏启动描述：" + ex.Message);
            return result;
        }
        var detail = inheritance.Layers[^1].Detail;
        if (string.IsNullOrEmpty(detail.Id)) detail.Id = versionId;
        result.Detail = detail;
        result.EffectiveDetail = inheritance.Effective;
        if (string.IsNullOrWhiteSpace(inheritance.Effective.MainClass))
        {
            result.BlockingErrors.Add("版本描述没有有效的 mainClass 启动入口；这不是缺少依赖文件，请检查实例配置。");
            return result;
        }
        var client = inheritance.ClientLayer;
        result.ClientDetail = client.Detail;
        result.ClientVersionId = client.VersionId;
        var jarBaseName = string.IsNullOrEmpty(client.Detail.Id) ? client.VersionId : client.Detail.Id;
        string? jar = null;
        try
        {
            jar = LauncherService.ResolveVersionFile(client.Directory, jarBaseName, "jar");
            if (jar == null)
            {
                if (Directory.Exists(client.Directory) && Directory.EnumerateFiles(client.Directory, "*.jar").Any())
                    result.BlockingErrors.Add("实例中存在多个候选 JAR，但无法确定客户端入口；请指定客户端文件或直接执行 JAR。");
                else result.ClientJarMissing = true;
            }
            else
            {
                ArchiveImportSafety.CheckLinks(jar);
                result.ClientJarMissing = !RequiredFileProbe.IsUsable(jar,
                    client.Detail.Downloads?.GetValueOrDefault("client")?.Size ?? 0,
                    inspectArchive: mode == IntegrityCheckMode.Strict);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException or PathTooLongException)
        { result.BlockingErrors.Add("客户端路径无效：" + ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { result.InspectionWarnings.Add("客户端文件未能检查，不代表文件缺失：" + ex.Message); }
        ct.ThrowIfCancellationRequested();
        try
        {
            result.MissingLibraries = _launcherService.CheckMissingLibraries(minecraftDir, versionId, architecture,
                result.CheckedPaths, ct, result.InspectionWarnings, strict: mode == IntegrityCheckMode.Strict);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException or PathTooLongException)
        { result.BlockingErrors.Add("依赖路径或启动声明无效：" + ex.Message); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { result.InspectionWarnings.Add("依赖检查未完成，不代表依赖缺失：" + ex.Message); }
        try
        {
            var paths = new VersionDependencyPaths(minecraftDir, inheritance, architecture, ct);
            if (mode == IntegrityCheckMode.Strict && !result.ClientJarMissing && result.MissingLibraries.Count == 0)
                CheckMainClass(inheritance.Effective, jar, paths, architecture, result, ct);
            var indexId = inheritance.Effective.AssetIndex?.Id ?? inheritance.Effective.Assets;
            if (!string.IsNullOrWhiteSpace(indexId))
            {
                var assetsRoot = paths.ResolveAssets(indexId, strict: mode == IntegrityCheckMode.Strict);
                result.ResolvedAssetsRoot = assetsRoot;
                result.CheckedPaths.AddRange(paths.AssetRoots.Select(path => "资源候选: " + path));
                result.CheckedPaths.Add("选定资源根目录: " + assetsRoot);
                CheckAssets(assetsRoot, inheritance.Effective, mode, result, ct, paths.AssetSearchIncomplete);
            }
            else if (inheritance.Effective.AssetIndex != null)
                result.InspectionWarnings.Add("资源索引没有有效名称，无法根据元数据核对资源文件。");
            result.CheckedPaths.AddRange(inheritance.Layers.Select(layer => "版本继承层: " + layer.Directory));
            result.CheckedPaths.Add("实际客户端: " + (jar ?? client.Directory));
            result.InspectionWarnings.AddRange(paths.SearchErrors);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException or PathTooLongException)
        { result.BlockingErrors.Add("资源路径声明无效：" + ex.Message); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { result.InspectionWarnings.Add("资源检查未完成，不代表资源缺失：" + ex.Message); }
        result.InspectionWarnings = result.InspectionWarnings.Distinct(StringComparer.Ordinal).ToList();
        return result;
    }

    private static void CheckMainClass(VersionDetail detail, string? clientJar, VersionDependencyPaths paths,
        string? architecture, IntegrityCheckResult result, CancellationToken ct)
    {
        var entryName = detail.MainClass!.Replace('.', '/') + ".class";
        var archives = new List<string>();
        if (clientJar != null) archives.Add(clientJar);
        foreach (var library in detail.Libraries.Where(l => l.IsApplicableToCurrentOs(architecture)))
        {
            ct.ThrowIfCancellationRequested();
            if (library.Downloads?.Artifact == null && library.Natives is { Count: > 0 }) continue;
            var resolved = paths.ResolveLibrary(library, strict: false);
            if (resolved.IsUnverified) return; // Incomplete evidence must not become a false absence.
            if (resolved.IsValid && resolved.Path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) archives.Add(resolved.Path);
        }
        foreach (var path in archives.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(path);
                if (archive.GetEntry(entryName) != null) return;
                // A multi-release JAR may contain only versioned entry points.
                if (archive.Entries.Any(e => e.FullName.StartsWith("META-INF/versions/", StringComparison.Ordinal) &&
                    e.FullName.EndsWith("/" + entryName, StringComparison.Ordinal))) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                result.InspectionWarnings.Add("启动入口检查未完成：" + Path.GetFileName(path) + "；" + ex.Message);
                return;
            }
        }
        if (archives.Count > 0)
            result.MissingLibraries.Add("必要 JAR 中未找到声明的启动入口 " + detail.MainClass + "；可能缺少加载器生成的文件，可以补全或跳过本次检查。");
    }

    private static void CheckAssets(string assetsRoot, VersionDetail detail, IntegrityCheckMode mode,
        IntegrityCheckResult result, CancellationToken ct, bool searchIncomplete)
    {
        ct.ThrowIfCancellationRequested();
        var indexId = detail.AssetIndex?.Id ?? detail.Assets;
        if (string.IsNullOrWhiteSpace(indexId)) return;
        var indexPath = ResourceDownloadPath.ResolveChild(Path.Combine(assetsRoot, "indexes"), indexId + ".json");
        void MissingIndex()
        {
            if (detail.AssetIndex == null || searchIncomplete)
                result.InspectionWarnings.Add("未找到可核对的资源索引；旧式资源布局或未能读取的搜索目录不能据此判定资源缺失：" + indexPath);
            else result.MissingAssets.Add("资源索引文件缺失: " + indexPath);
        }
        AssetIndexFile index;
        try
        {
            var attributes = File.GetAttributes(indexPath);
            if ((attributes & FileAttributes.Directory) != 0) { result.MissingAssets.Add("资源索引位置被目录占用: " + indexPath); return; }
            var length = new FileInfo(indexPath).Length;
            if (length == 0) { result.MissingAssets.Add("资源索引文件为空: " + indexPath); return; }
            if (length > 16 * 1024 * 1024) { result.InspectionWarnings.Add("资源索引超过检查大小上限，尚未验证: " + indexPath); return; }
            if (detail.AssetIndex?.Size > 0 && length != detail.AssetIndex.Size)
                result.MissingAssets.Add("资源索引大小不符: " + indexPath);
            if (!string.IsNullOrWhiteSpace(detail.AssetIndex?.Sha1) && !VersionDependencyPaths.IsHash(detail.AssetIndex.Sha1))
                result.InspectionWarnings.Add("资源索引 SHA-1 元数据无效，未将其当成文件损坏: " + indexPath);
            using var document = JsonDocument.Parse(File.ReadAllText(indexPath));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Object)
            { result.InspectionWarnings.Add("资源索引没有可核对的 objects 清单: " + indexPath); return; }
            index = document.RootElement.Deserialize<AssetIndexFile>() ?? new();
            if (index.Objects == null || index.Objects.Count > 200000)
            { result.InspectionWarnings.Add("资源对象清单未声明或超过检查上限: " + indexPath); return; }
        }
        catch (FileNotFoundException) { MissingIndex(); return; }
        catch (DirectoryNotFoundException) { MissingIndex(); return; }
        catch (JsonException ex) { result.MissingAssets.Add("资源索引内容无法解析: " + indexPath + "（" + ex.Message + "）"); return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { result.InspectionWarnings.Add("资源索引未能读取，不代表文件缺失: " + indexPath + "（" + ex.Message + "）"); return; }

        var objectsDir = Path.Combine(assetsRoot, "objects");
        foreach (var (name, obj) in index.Objects)
        {
            ct.ThrowIfCancellationRequested();
            if (obj == null || !VersionDependencyPaths.IsHash(obj.Hash))
            { result.InspectionWarnings.Add("资源条目没有有效散列，无法确定文件路径: " + name); continue; }
            var path = ArchiveImportSafety.Resolve(objectsDir, obj.Hash[..2] + "/" + obj.Hash);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                { result.MissingAssets.Add("资源文件位置被目录占用: " + name); continue; }
                if (obj.Size > 0 && new FileInfo(path).Length != obj.Size)
                    result.MissingAssets.Add("资源文件大小不符: " + name + " (" + obj.Hash + ")");
                // Size omitted by another launcher is unknown, not a declaration that every resource is empty.
            }
            catch (FileNotFoundException) { result.MissingAssets.Add("资源文件缺失: " + name + " (" + obj.Hash + ")"); }
            catch (DirectoryNotFoundException) { result.MissingAssets.Add("资源文件缺失: " + name + " (" + obj.Hash + ")"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { result.InspectionWarnings.Add("资源文件未能检查: " + name + "（" + ex.Message + "）"); }
        }
    }
}
