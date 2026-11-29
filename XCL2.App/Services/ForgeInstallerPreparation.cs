using System.IO;
using System.IO.Compression;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Reads the installer's own metadata. Processor execution remains owned by the official installer.</summary>
internal static class ForgeInstallerPreparation
{
    internal sealed record Plan(VersionDetail Profile, string MinecraftVersion, VersionDetail DownloadableLibraries);
    internal sealed record RecoveryTarget(bool NeoForge, string Version);

    internal static RecoveryTarget? FindRecoveryTarget(string minecraftDir, string versionId, string? architecture)
    {
        var resolution = VersionInheritanceResolver.Load(minecraftDir, versionId, FolderService.ResolveVersionJson, architecture);
        var coordinate = resolution.Effective.Libraries.Select(l => l.Name.Split('@', 2)[0].Split(':'))
            .FirstOrDefault(parts => parts.Length >= 3 && (parts[0] == "net.minecraftforge" && parts[1] == "forge" ||
                parts[0] == "net.neoforged" && parts[1] is "neoforge" or "forge"));
        if (coordinate == null) return null;
        var paths = new VersionDependencyPaths(minecraftDir, resolution, architecture);
        var generated = resolution.Effective.Libraries.Where(l => l.IsApplicableToCurrentOs(architecture) &&
            (l.Downloads?.Artifact is { Url.Length: 0 } || l.Downloads == null &&
             l.Name.StartsWith(coordinate[0] + ":" + coordinate[1] + ":", StringComparison.Ordinal)));
        // This runs only during explicit repair. Generated JARs have no remote URL;
        // a truncated archive must be rebuilt by processors, not sent to Maven.
        // Inspecting the ZIP directory does not read or hash the JAR payload.
        if (!generated.Any(l => { var file = paths.ResolveLibrary(l, strict: true); return !file.IsValid && !file.IsUnverified; })) return null;
        VersionInheritanceResolver.ValidateId(coordinate[2]);
        return new(coordinate[0] == "net.neoforged", coordinate[2]);
    }

    internal static Plan Read(string installerPath)
    {
        using var archive = ZipFile.OpenRead(installerPath);
        if (archive.Entries.Count > ArchiveImportSafety.MaximumEntries) throw new InvalidDataException("安装器条目过多。");
        var installEntry = archive.GetEntry("install_profile.json")
            ?? throw new InvalidDataException("安装器缺少 install_profile.json。");
        using var install = JsonDocument.Parse(ArchiveImportSafety.ReadManifest(installEntry));
        var root = install.RootElement;
        VersionDetail profile;
        if (root.TryGetProperty("versionInfo", out var legacy))
            profile = legacy.Deserialize<VersionDetail>() ?? throw new InvalidDataException("安装器版本描述为空。");
        else
        {
            var declaredPath = root.TryGetProperty("json", out var json) ? json.GetString() : "version.json";
            // Official installers use a single leading slash for a classpath resource.
            var relative = (declaredPath ?? "version.json").TrimStart('/');
            ArchiveImportSafety.ValidateRelative(relative);
            var entry = archive.GetEntry(relative) ?? throw new InvalidDataException("安装器未包含声明的版本描述：" + relative);
            profile = JsonSerializer.Deserialize<VersionDetail>(ArchiveImportSafety.ReadManifest(entry))
                ?? throw new InvalidDataException("安装器版本描述为空。");
        }
        VersionInheritanceResolver.ValidateId(profile.Id);
        if (!string.IsNullOrWhiteSpace(profile.InheritsFrom)) VersionInheritanceResolver.ValidateId(profile.InheritsFrom);
        var minecraft = root.TryGetProperty("minecraft", out var modern) ? modern.GetString() : null;
        if (string.IsNullOrWhiteSpace(minecraft) && root.TryGetProperty("install", out var oldInstall) &&
            oldInstall.TryGetProperty("minecraft", out var oldMinecraft)) minecraft = oldMinecraft.GetString();
        minecraft ??= profile.InheritsFrom;
        if (string.IsNullOrWhiteSpace(minecraft))
            throw new InvalidDataException("安装器没有声明原版版本，无法可靠准备必要文件。");
        VersionInheritanceResolver.ValidateId(minecraft);
        var libraries = new List<LibraryEntry>(profile.Libraries);
        if (root.TryGetProperty("libraries", out var dependencies))
            libraries.AddRange(dependencies.Deserialize<List<LibraryEntry>>() ?? new());
        var embeddedCoordinate = root.TryGetProperty("install", out var embeddedInstall) &&
            embeddedInstall.TryGetProperty("path", out var coordinate) ? coordinate.GetString() : null;
        // Empty artifact URLs identify generated outputs (patched clients, slim/extra JARs).
        // Attempting to fetch them from Maven before processors run causes false 404 failures.
        var downloadable = libraries.Where(l => l.Name != embeddedCoordinate && (
            l.Downloads?.Artifact is { } artifact ? !string.IsNullOrWhiteSpace(artifact.Url) :
            !string.IsNullOrWhiteSpace(l.Url) || IsLegacyMojangLibrary(l)))
            .GroupBy(l => l.Downloads?.Artifact?.Path ?? l.GetMavenPath(), StringComparer.Ordinal)
            .Select(g => g.First()).ToList();
        return new(profile, minecraft, new VersionDetail { Id = profile.Id, Libraries = downloadable });
    }

    private static bool IsLegacyMojangLibrary(LibraryEntry library)
        => library.Downloads == null && !string.IsNullOrWhiteSpace(library.Name) &&
           !library.Name.StartsWith("net.minecraftforge:", StringComparison.Ordinal) &&
           !library.Name.StartsWith("net.neoforged:", StringComparison.Ordinal);

    internal static async Task ExtractEmbeddedLibrariesAsync(string installerPath, string minecraftDir, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(installerPath);
        var entries = archive.Entries.Where(e => e.FullName.StartsWith("maven/", StringComparison.Ordinal) &&
            !e.FullName.EndsWith('/')).Select(e => (Entry: e, Relative: e.FullName["maven/".Length..])).ToList();
        var profile = archive.GetEntry("install_profile.json");
        if (profile != null)
        {
            using var document = JsonDocument.Parse(ArchiveImportSafety.ReadManifest(profile));
            if (document.RootElement.TryGetProperty("install", out var legacy) &&
                legacy.TryGetProperty("path", out var coordinate) && legacy.TryGetProperty("filePath", out var file))
            {
                var resource = file.GetString() ?? "";
                ArchiveImportSafety.ValidateRelative(resource);
                var entry = archive.GetEntry(resource) ?? throw new InvalidDataException("旧版安装器缺少内嵌核心：" + resource);
                var relative = new LibraryEntry { Name = coordinate.GetString() ?? "" }.GetMavenPath()
                    ?? throw new InvalidDataException("旧版安装器内嵌核心的 Maven 坐标无效。");
                entries.Add((entry, relative));
            }
        }
        long total = 0;
        foreach (var (entry, relative) in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Length > 512L * 1024 * 1024 || (total += entry.Length) > 1024L * 1024 * 1024)
                throw new InvalidDataException("安装器内嵌 Maven 文件过大。");
            var target = ArchiveImportSafety.Resolve(Path.Combine(minecraftDir, "libraries"), relative);
            using var lease = await DownloadTargetLock.AcquireAsync(target, ct);
            if (RequiredFileProbe.IsUsable(target, entry.Length, relative.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var staging = target + ".extract-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var input = entry.Open())
                await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    await input.CopyToAsync(output, ct);
                ct.ThrowIfCancellationRequested();
                if (new FileInfo(staging).Length != entry.Length) throw new InvalidDataException("内嵌依赖未完整解压。");
                ArchiveImportSafety.CheckLinks(target);
                File.Move(staging, target, true);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
    }
}
