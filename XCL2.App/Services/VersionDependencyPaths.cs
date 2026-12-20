using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>One ordered search plan for integrity checks and the actual Java command.</summary>
internal sealed class VersionDependencyPaths
{
    internal sealed record LibraryFile(string Name, string Path, bool IsValid, IReadOnlyList<string> Candidates, string? Problem, bool IsUnverified = false);
    internal string MinecraftDirectory { get; }
    internal IReadOnlyList<string> Roots { get; }
    internal IReadOnlyList<string> LibraryRoots { get; }
    internal IReadOnlyList<string> AssetRoots { get; }
    internal IReadOnlyList<string> NativeRoots { get; }
    internal VersionInheritanceResolver.Resolution Inheritance { get; }
    private readonly string? _architecture;
    private readonly CancellationToken _cancellationToken;
    internal List<string> SearchErrors { get; } = new();
    internal bool AssetSearchIncomplete { get; private set; }
    internal GraphicsDependencyPolicy.DependencyInspection? NativeInspection { get; private set; }
    internal static string SettingsPath(string versionDirectory) => Path.Combine(versionDirectory, "xcl", "dependency-paths.json");

    internal static IReadOnlyList<string> ReadCustomRoots(string versionDirectory)
    {
        var path = SettingsPath(versionDirectory);
        ArchiveImportSafety.CheckLinks(path);
        if (!File.Exists(path)) return Array.Empty<string>();
        if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("实例依赖搜索目录设置超过 64 KB。");
        return NormalizeRoots(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? new(), checkLinks: false);
    }

    internal static IReadOnlyList<string> NormalizeRoots(IEnumerable<string> values, bool checkLinks = true)
    {
        var roots = values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();
        if (roots.Length > 32) throw new InvalidDataException("最多设置 32 个依赖搜索目录。");
        foreach (var root in roots)
        {
            if (!Path.IsPathFullyQualified(root) || root.StartsWith("\\\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal))
                throw new InvalidDataException("依赖搜索目录必须是完整的本地路径，不能使用网络共享或相对路径。");
            if (checkLinks) ArchiveImportSafety.CheckLinks(root);
        }
        return Distinct(roots.Select(Path.GetFullPath));
    }

    internal static void SaveCustomRoots(string versionDirectory, IEnumerable<string> roots)
    {
        var normalized = NormalizeRoots(roots);
        var path = SettingsPath(versionDirectory);
        ArchiveImportSafety.CheckLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(normalized, new JsonSerializerOptions { WriteIndented = true }));
            ArchiveImportSafety.CheckLinks(path);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal VersionDependencyPaths(string minecraftDirectory, VersionInheritanceResolver.Resolution inheritance, string? architecture, CancellationToken cancellationToken = default)
    {
        _cancellationToken = cancellationToken;
        MinecraftDirectory = Path.GetFullPath(minecraftDirectory);
        Inheritance = inheritance;
        _architecture = architecture;
        IReadOnlyList<string> custom;
        try { custom = ReadCustomRoots(inheritance.Layers[^1].Directory); }
        catch (Exception ex) when (ex is JsonException || ex is IOException && ex is not InvalidDataException || ex is UnauthorizedAccessException)
        {
            SearchErrors.Add("自定义搜索目录设置无法读取，继续检查实例及游戏根目录：" + ex.Message);
            custom = Array.Empty<string>();
        }
        Roots = Distinct(custom.Concat(inheritance.Layers.Reverse().Select(x => x.Directory))
            .Append(inheritance.ClientLayer.Directory).Append(MinecraftDirectory).Concat(LauncherCacheAncestors(MinecraftDirectory)));
        LibraryRoots = Distinct(Roots.SelectMany(root => new[] { Path.Combine(root, "libraries"), Path.Combine(root, ".minecraft", "libraries"), root }));
        AssetRoots = Distinct(Roots.SelectMany(root => new[] { Path.Combine(root, "assets"), Path.Combine(root, ".minecraft", "assets"), root }));
        // Keep the normal client's architecture-specific native directory first unless the user supplied overrides.
        NativeRoots = Distinct(custom.SelectMany(NativesUnder)
            .Concat(NativesUnder(inheritance.ClientLayer.Directory))
            .Concat(Roots.SelectMany(NativesUnder)));
    }

    private static IEnumerable<string> LauncherCacheAncestors(string root)
    {
        // Imported instances commonly live at launcher/instances/name/.minecraft while
        // the launcher keeps shared caches above them. Probe only fixed cache layouts,
        // with bounded ancestry; never recursively search unrelated same-named JARs.
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root));
        for (var depth = 0; depth < 3 && !string.IsNullOrEmpty(parent); depth++)
        {
            if (string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(Path.GetPathRoot(parent)!),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) yield break;
            yield return parent;
            parent = Path.GetDirectoryName(parent);
        }
    }

    private IEnumerable<string> NativesUnder(string root)
    {
        var candidates = new List<string> { NativeDirectoryPolicy.Resolve(root, _architecture), Path.Combine(root, "natives"),
            Path.Combine(root, ".minecraft", "natives"), Path.Combine(root, "bin", "natives"), Path.Combine(root, ".minecraft", "bin", "natives") };
        if (_architecture != null) candidates.Add(Path.Combine(root, "java-" + _architecture));
        var aliases = (_architecture ?? MinecraftPlatformRulePolicy.CurrentArchitecture) switch
        { "amd64" => new[] { "amd64", "x64", "x86_64", "64" }, "x86" => new[] { "x86", "i386", "32" },
            "aarch64" => new[] { "aarch64", "arm64" }, "arm" => new[] { "arm", "arm32" }, _ => Array.Empty<string>() };
        foreach (var alias in aliases)
        {
            candidates.Add(Path.Combine(root, "natives", alias));
            candidates.Add(Path.Combine(root, "natives", "windows", alias));
            candidates.Add(Path.Combine(root, "natives-windows-" + alias));
        }
        try
        {
            ArchiveImportSafety.CheckLinks(root);
            if (Directory.Exists(root))
                foreach (var directory in Directory.EnumerateDirectories(root).Take(512))
                {
                    var name = Path.GetFileName(directory);
                    if (name.StartsWith("natives-", StringComparison.OrdinalIgnoreCase) || name.Contains("-natives", StringComparison.OrdinalIgnoreCase))
                        candidates.Add(directory);
                }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { SearchErrors.Add("无法枚举其他启动器的本机库目录 " + root + ": " + ex.Message); }
        candidates.Add(root);
        return candidates;
    }

    private static string[] Distinct(IEnumerable<string> paths) => paths.Select(Path.GetFullPath)
        .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();

    // Some imported profiles retain a launcher-relative artifact path while the shared
    // cache uses the normal Maven layout. Only try paths for this exact coordinate;
    // never substitute a different version or an arbitrary same-named JAR.
    internal static IReadOnlyList<string> LibraryRelativePaths(LibraryEntry library)
    {
        var paths = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            paths.Add(path);
            if (path.Replace('\\', '/').StartsWith("libraries/", StringComparison.OrdinalIgnoreCase))
                paths.Add(path[10..]);
        }
        Add(library.Downloads?.Artifact?.Path);
        Add(library.GetMavenPath());
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private bool MatchesSha1(string path, string expected)
    {
        using var input = File.OpenRead(path);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buffer = new byte[81920]; int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        { _cancellationToken.ThrowIfCancellationRequested(); digest.AppendData(buffer, 0, count); }
        return Convert.ToHexString(digest.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    internal LibraryFile ResolveLibrary(LibraryEntry library, bool strict = false)
    {
        var artifact = library.Downloads?.Artifact;
        var name = library.Name ?? "";
        var relative = !string.IsNullOrWhiteSpace(artifact?.Path) ? artifact.Path! : library.GetMavenPath();
        if (string.IsNullOrWhiteSpace(relative))
            return new(name, "", false, Array.Empty<string>(), "元数据未声明可定位的依赖路径，无法判断文件是否缺失", true);
        var relativePaths = LibraryRelativePaths(library);
        foreach (var path in relativePaths) ArchiveImportSafety.ValidateRelative(path);
        var candidateList = new List<string>(); var incomplete = false;
        foreach (var root in LibraryRoots)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            foreach (var path in relativePaths)
            {
                try { candidateList.Add(ArchiveImportSafety.Resolve(root, path)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { incomplete = true; SearchErrors.Add("跳过不可安全读取的候选目录 " + root + ": " + ex.Message); }
            }
        }
        var candidates = Distinct(candidateList);
        if (candidates.Length == 0) throw new InvalidDataException("没有可以安全读取的依赖搜索目录。");
        string? firstExisting = null, problem = null;
        var readable = new List<string>();
        var modifiedArchives = new List<string>();
        foreach (var candidate in candidates)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(candidate); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                firstExisting ??= candidate;
                if ((attributes & FileAttributes.Directory) != 0) { problem ??= "依赖文件位置被目录占用"; continue; }
                var length = new FileInfo(candidate).Length;
                if (length == 0) { problem ??= "依赖文件为空"; continue; }
                if (artifact?.Size > 0 && length != artifact.Size)
                {
                    problem ??= "文件大小与元数据不一致";
                    // Compatibility patches can replace libraries without updating the
                    // publisher's size. Retain a readable archive as unverified in the
                    // normal launch check; strict inspection still reports the mismatch.
                    if (!strict && candidate.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                        RequiredFileProbe.IsUsable(candidate, inspectArchive: true)) modifiedArchives.Add(candidate);
                    continue;
                }
                readable.Add(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { incomplete = true; SearchErrors.Add("依赖候选无法读取 " + candidate + ": " + ex.Message); }
        }
        if (readable.Count > 0)
        {
            if ((strict || readable.Count > 1) && relative.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var candidate in readable)
                {
                    try
                    {
                        if (!RequiredFileProbe.IsUsable(candidate, artifact?.Size ?? 0, inspectArchive: true)) continue;
                        if (strict && IsHash(artifact?.Sha1) && !MatchesSha1(candidate, artifact!.Sha1))
                        { problem = "SHA-1 与元数据不一致"; continue; }
                        return new(name, candidate, true, candidates, null);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { incomplete = true; SearchErrors.Add("归档目录未能检查 " + candidate + ": " + ex.Message); }
                }
                return new(name, readable[0], false, candidates,
                    incomplete ? "文件存在，但归档目录未能读取" : problem ?? "JAR 的归档目录不完整", incomplete);
            }
            return new(name, readable[0], true, candidates, null);
        }
        if (modifiedArchives.Count > 0)
            return new(name, modifiedArchives[0], false, candidates,
                "现有 JAR 可读取，但大小与元数据不同，可能经过兼容性替换；完整性未验证", true);
        if (firstExisting != null && problem != null) return new(name, firstExisting, false, candidates, problem);
        return new(name, firstExisting ?? candidates[0], false, candidates,
            incomplete ? "部分候选目录无法读取，尚不能确认依赖缺失" : "所有已检查路径中均缺失", incomplete);
    }

    internal string ResolveNatives(bool strict = true)
    {
        NativeInspection = null;
        var architecture = _architecture ?? MinecraftPlatformRulePolicy.CurrentArchitecture;
        var nativeLibraries = Inheritance.Effective.Libraries.Where(lib => lib.IsApplicableToCurrentOs(architecture) &&
            lib.Natives?.ContainsKey("windows") == true).ToArray();
        foreach (var lib in nativeLibraries)
        {
            var key = lib.Natives!["windows"];
            if (string.IsNullOrWhiteSpace(key)) continue;
            key = key.Replace("${arch}", architecture is "x86" or "arm" ? "32" : "64");
            if (lib.Downloads?.Classifiers is { } classifiers && classifiers.TryGetValue(key, out var declared) && !string.IsNullOrWhiteSpace(declared?.Path))
                ArchiveImportSafety.ValidateRelative(declared.Path);
        }
        string? firstCompatible = null, unverifiedCandidate = null, partiallyVerifiedCandidate = null, unreadableCandidate = null;
        GraphicsDependencyPolicy.DependencyInspection? unreadableInspection = null;
        GraphicsDependencyPolicy.DependencyInspection? firstInspection = null, unverifiedInspection = null, partialInspection = null;
        var bestCompared = -1; var bestVerified = -1;
        string Select(string candidate, GraphicsDependencyPolicy.DependencyInspection? inspection)
        {
            NativeInspection = inspection ?? new(Array.Empty<string>(), Array.Empty<string>(), 0);
            return candidate;
        }
        foreach (var path in NativeRoots)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ArchiveImportSafety.CheckLinks(path);
                var directory = NativeDirectoryPolicy.Inspect(path, architecture);
                SearchErrors.AddRange(directory.Warnings);
                if (!directory.HasCompatibleDll)
                {
                    if (directory.HasUnverifiedFiles && unreadableCandidate == null)
                    {
                        unreadableCandidate = path;
                        unreadableInspection = new(Array.Empty<string>(), directory.Warnings, 0);
                    }
                    continue;
                }
                firstCompatible ??= path;
                if (nativeLibraries.Length == 0) return Select(path, null);
                var check = GraphicsDependencyPolicy.InspectNativeClassifiers(Path.Combine(MinecraftDirectory, "libraries"),
                    path, nativeLibraries, architecture, lib => ResolveLibrary(lib, strict: strict).Path, _cancellationToken, strict: strict);
                firstInspection ??= check;
                if (check.MissingDependencies.Count > 0)
                {
                    SearchErrors.Add("本机库候选不完整 " + path + ": " + string.Join("；", check.MissingDependencies.Take(4)));
                    continue;
                }
                if (check.UnverifiedDependencies.Count == 0) return Select(path, check);
                if (check.ComparedNativeClassifiers > 0)
                {
                    if (check.ComparedNativeClassifiers > bestCompared ||
                        check.ComparedNativeClassifiers == bestCompared && check.VerifiedNativeClassifiers > bestVerified)
                    {
                        partiallyVerifiedCandidate = path;
                        partialInspection = check;
                        bestCompared = check.ComparedNativeClassifiers;
                        bestVerified = check.VerifiedNativeClassifiers;
                    }
                }
                else if (unverifiedCandidate == null) { unverifiedCandidate = path; unverifiedInspection = check; }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                SearchErrors.Add("本机库目录无法检查 " + path + ": " + ex.Message);
                if (ex is not InvalidDataException && unreadableCandidate == null)
                {
                    unreadableCandidate = path;
                    unreadableInspection = new(Array.Empty<string>(), new[] { "本机库目录未能读取，不能确认缺失：" + path }, 0);
                }
            }
        }
        // Preserve one coherent directory: do not combine DLLs from different roots. An unknown
        // extraction may be attempted with a warning; a known-bad candidate remains a reported
        // dependency problem when there is no usable alternative, so explicit force can still try it.
        if (partiallyVerifiedCandidate != null) return Select(partiallyVerifiedCandidate, partialInspection);
        if (unverifiedCandidate != null) return Select(unverifiedCandidate, unverifiedInspection);
        if (firstCompatible != null) return Select(firstCompatible, firstInspection);
        if (unreadableCandidate != null) return Select(unreadableCandidate, unreadableInspection);
        var fallback = NativeDirectoryPolicy.Resolve(Inheritance.ClientLayer.Directory, architecture);
        return Select(fallback, nativeLibraries.Length == 0 ? null :
            new(new[] { "解压后的本机库目录缺失或与 Java 架构不匹配（" + architecture + "）：" + fallback }, Array.Empty<string>(), 0));
    }

    internal string ResolveAssets(string indexId, bool strict = true)
    {
        // Java accepts one assets_root. Select one coherent cache; never combine partial caches.
        ArchiveImportSafety.ValidateRelative(indexId + ".json");
        if (indexId.Contains('/') || indexId.Contains('\\')) throw new InvalidDataException("资源索引名称不能包含目录。");
        AssetSearchIncomplete = false;
        var indexCount = AssetRoots.Count(root => File.Exists(Path.Combine(root, "indexes", indexId + ".json")));
        string? best = null; var bestCount = -1; string? firstExisting = null;
        var unsafeRoots = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var root in AssetRoots)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var indexPath = ResourceDownloadPath.ResolveChild(Path.Combine(root, "indexes"), indexId + ".json");
                FileAttributes attributes;
                try { attributes = File.GetAttributes(indexPath); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                firstExisting ??= root;
                if ((attributes & FileAttributes.Directory) != 0) { SearchErrors.Add("资源索引位置被目录占用: " + indexPath); continue; }
                var info = new FileInfo(indexPath);
                if (info.Length is <= 0 or > 16 * 1024 * 1024) { SearchErrors.Add("资源索引为空或超过检查大小上限: " + indexPath); continue; }
                var declared = Inheritance.Effective.AssetIndex;
                if (declared is { Size: > 0 } && declared.Size != info.Length) { SearchErrors.Add("资源索引大小不符: " + indexPath); continue; }
                using var document = JsonDocument.Parse(File.ReadAllText(indexPath));
                if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Object)
                { SearchErrors.Add("资源索引没有可核对的 objects 清单: " + indexPath); continue; }
                var index = document.RootElement.Deserialize<AssetIndexFile>();
                if (index?.Objects == null || index.Objects.Count > 200000) { SearchErrors.Add("资源对象清单未声明或超过检查上限: " + indexPath); continue; }
                if (!strict && indexCount <= 1) return root; // Avoid duplicate object probes for the usual single cache.
                var count = 0; var declaredCount = 0;
                foreach (var obj in index.Objects.Values)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (obj == null || !IsHash(obj.Hash)) { SearchErrors.Add("资源索引存在未能识别的散列条目，未将其当作缺失文件: " + indexPath); continue; }
                    declaredCount++;
                    var path = ArchiveImportSafety.Resolve(root, "objects/" + obj.Hash[..2] + "/" + obj.Hash);
                    try
                    {
                        if ((File.GetAttributes(path) & FileAttributes.Directory) == 0 &&
                            (obj.Size <= 0 || new FileInfo(path).Length == obj.Size)) count++;
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
                if (count > bestCount) { best = root; bestCount = count; }
                if (count == declaredCount && (declaredCount > 0 || index.Objects.Count == 0)) return root;
            }
            catch (InvalidDataException ex)
            {
                unsafeRoots.Add(root);
                SearchErrors.Add("资源候选含有不安全路径 " + root + ": " + ex.Message);
            }
            catch (JsonException ex) { SearchErrors.Add("资源候选索引格式无效 " + root + ": " + ex.Message); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AssetSearchIncomplete = true; SearchErrors.Add("资源候选未能检查 " + root + ": " + ex.Message); }
        }
        var fallback = best ?? (firstExisting != null && !unsafeRoots.Contains(firstExisting) ? firstExisting : null)
            ?? Path.Combine(MinecraftDirectory, "assets");
        if (unsafeRoots.Contains(fallback)) throw new InvalidDataException("可用资源目录包含不安全路径或链接，请选择真实且有效的资源目录。");
        ArchiveImportSafety.CheckLinks(fallback);
        return fallback;
    }

    internal string ResolveLogging(LoggingClientConfiguration logging, bool strict = true)
    {
        if (logging.File == null) throw new InvalidDataException("日志配置未声明文件。");
        _ = ResourceDownloadPath.ResolveChild(MinecraftDirectory, logging.File.Id); // Validate the declared leaf before considering alternatives.
        string? existing = null;
        foreach (var root in AssetRoots)
        {
            var relativePaths = new List<string>();
            if (IsHash(logging.File.Sha1)) relativePaths.Add("log_configs/" + logging.File.Sha1.ToLowerInvariant() + "/" + logging.File.Id);
            relativePaths.Add("log_configs/" + logging.File.Id);
            foreach (var relative in relativePaths)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var path = ArchiveImportSafety.Resolve(root, relative);
                    if (LauncherLoggingPolicy.IsVerified(path, logging)) return path;
                    if (!strict && existing == null)
                    {
                        using var input = File.OpenRead(path);
                        if (input.Length > 0) existing = path;
                    }
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { SearchErrors.Add("日志配置候选未能读取 " + root + ": " + ex.Message); }
            }
        }
        if (!strict && existing != null)
        {
            SearchErrors.Add("使用现有本地日志配置，摘要与清单不一致或尚未验证：" + existing);
            return existing;
        }
        return LauncherLoggingPolicy.PathFor(MinecraftDirectory, logging);
    }

    internal static bool IsHash(string? hash) => hash is { Length: 40 } && hash.All(Uri.IsHexDigit);
}
