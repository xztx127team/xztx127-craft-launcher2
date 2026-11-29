using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XCL2.App.Services;

/// <summary>A materialized private copy. Shared source directories are read only and are never restore targets.</summary>
public static class InstanceDirectorySnapshot
{
    public static void Create(InstanceDirectoryLayout layout, string destination, CancellationToken ct = default, bool modpackOnly = false)
    {
        var conflicts = InstanceDirectoryRuntime.Check(layout);
        if (conflicts.Count != 0) throw new InstanceDirectoryConflictException(conflicts);
        var owned = InstanceDirectoryRuntime.GetOwnedLinks(layout).Select(link => link.RuntimePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        destination = Path.GetFullPath(destination);
        var sources = layout.Scopes.Select(scope => scope.PhysicalPath).Append(layout.VersionDirectory);
        if (InstanceDirectoryPathSafety.Same(layout.GameDirectory, layout.RootDirectory)) sources = sources.Append(layout.RootDirectory);
        foreach (var source in sources)
            if (InstanceDirectoryPathSafety.Same(destination, source) || destination.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, InstanceDirectoryPathSafety.Comparison))
                throw new InvalidDataException("备份临时目录不能放在正在复制的数据目录内。");
        foreach (var scope in layout.Scopes)
        {
            var local = Path.Combine(layout.VersionDirectory, scope.Name);
            if (!InstanceDirectoryPathSafety.Same(local, scope.PhysicalPath) && InstanceDirectoryPathSafety.Attributes(local) != null && !owned.Contains(local))
                throw new IOException("实例内还保留了与当前共享目录同名的本地内容，未静默丢弃或合并；请先整理后备份：" + local);
        }
        ArchiveImportSafety.CreateNewDirectory(destination);
        var entries = 0;
        try
        {
            CopyTree(layout.VersionDirectory, destination, 0, versionRoot: true);
            foreach (var scope in layout.Scopes)
            {
                if (modpackOnly && scope.Name == "saves") continue;
                ct.ThrowIfCancellationRequested();
                var source = layout.DirectoryFor(scope.Name);
                if (Directory.Exists(source)) CopyTree(source, Path.Combine(destination, scope.Name), 0);
            }
            // A completely shared game root also owns options/screenshots and mod-created runtime
            // directories. Copy those top-level entries, excluding launcher/dependency infrastructure.
            if (!modpackOnly && InstanceDirectoryPathSafety.Same(layout.GameDirectory, layout.RootDirectory))
            {
                var excluded = new HashSet<string>(InstanceDirectoryLayout.ScopeNames, StringComparer.OrdinalIgnoreCase)
                { "versions", "libraries", "assets", "xcl", "launcher_profiles.json", "launcher_accounts.json", "launcher_msa_credentials.bin" };
                foreach (var entry in Directory.EnumerateFileSystemEntries(layout.RootDirectory))
                    if (!excluded.Contains(Path.GetFileName(entry))) CopyEntry(entry, Path.Combine(destination, Path.GetFileName(entry)), 0);
            }
            if (!modpackOnly) MakePrivateSettings(destination);
            ct.ThrowIfCancellationRequested();
        }
        catch { try { DeleteWithoutFollowingLinks(destination); } catch { } throw; }

        void CopyTree(string source, string target, int depth, bool versionRoot = false)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > 128) throw new InvalidDataException("快照目录超过 128 层。");
            InstanceDirectoryPathSafety.CheckOrdinaryPath(source);
            Directory.CreateDirectory(target);
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            {
                var name = Path.GetFileName(entry);
                if (versionRoot && modpackOnly && !InstanceDirectoryLayout.ScopeNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                    && !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                if (versionRoot && InstanceDirectoryLayout.ScopeNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    // Effective scopes are copied separately. Unknown links cannot be skipped silently.
                    if (InstanceDirectoryPathSafety.Attributes(entry) is { } attr && (attr & FileAttributes.ReparsePoint) != 0 && !owned.Contains(entry))
                        throw new InvalidDataException("实例包含未登记的目录联接：" + entry);
                    continue;
                }
                if (InstanceDirectoryPathSafety.Same(entry, Path.Combine(layout.VersionDirectory, "xcl", InstanceDirectoryRuntime.ManifestFileName))) continue;
                if (InstanceDirectoryPathSafety.Same(entry, Path.Combine(layout.VersionDirectory, "xcl", ".directory-links.lock"))) continue;
                CopyEntry(entry, Path.Combine(target, name), depth + 1);
            }
        }
        void CopyEntry(string source, string target, int depth)
        {
            ct.ThrowIfCancellationRequested();
            InstanceDirectoryPathSafety.CheckOrdinaryPath(source);
            if (++entries > ArchiveImportSafety.MaximumEntries) throw new InvalidDataException("实例快照超过十万项。");
            if (InstanceDirectoryPathSafety.Attributes(target) != null)
                throw new IOException("共享运行目录与实例目录含同名内容，未合并或覆盖：" + target);
            if ((File.GetAttributes(source) & FileAttributes.Directory) != 0) CopyTree(source, target, depth);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920]; int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0) { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, read); }
            }
        }
    }

    private static void MakePrivateSettings(string destination)
    {
        var settings = InstanceConfigService.GetSettingsPath(destination);
        var json = File.Exists(settings) ? JsonNode.Parse(File.ReadAllText(settings)) as JsonObject : new JsonObject();
        if (json == null) throw new InvalidDataException("实例设置格式无效，无法生成可安全恢复的隔离快照。");
        foreach (var key in json.Select(pair => pair.Key).Where(key => key.Equals("IsolateVersion", StringComparison.OrdinalIgnoreCase)
            || key.Equals("DirectoryIsolation", StringComparison.OrdinalIgnoreCase)).ToArray()) json.Remove(key);
        json["IsolateVersion"] = true;
        json["DirectoryIsolation"] = new JsonObject { ["Mods"] = true, ["Saves"] = true, ["ResourcePacks"] = true, ["ShaderPacks"] = true, ["Config"] = true };
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(destination, "xcl", "snapshot-directory-layout.json"),
            "{\"schema\":1,\"materializedPrivateData\":true,\"sharedSourcesRemainUntouched\":true}");
    }

    internal static void DeleteWithoutFollowingLinks(string directory)
    {
        InstanceDirectoryPathSafety.CheckOrdinaryPath(Path.GetDirectoryName(Path.GetFullPath(directory))!);
        var attributes = InstanceDirectoryPathSafety.Attributes(directory);
        if (attributes == null) return;
        if ((attributes.Value & FileAttributes.Directory) == 0) { File.Delete(directory); return; }
        if ((attributes.Value & FileAttributes.ReparsePoint) != 0) { Directory.Delete(directory, recursive: false); return; }
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory)) DeleteWithoutFollowingLinks(entry);
        Directory.Delete(directory, recursive: false);
    }
}
