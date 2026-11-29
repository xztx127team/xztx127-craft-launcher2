using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services;

public sealed record InstanceDirectoryScope(string Name, string PhysicalPath, string RuntimePath, bool IsShared);
public sealed record InstanceDirectoryLink(string RuntimePath, string PhysicalPath);

/// <summary>Read-only routing. Mixed profiles use a private working directory, never repoint the shared root.</summary>
public sealed record InstanceDirectoryLayout(string RootDirectory, string VersionDirectory, string GameDirectory,
    bool BulkIsolation, IReadOnlyList<InstanceDirectoryScope> Scopes)
{
    public static IReadOnlyList<string> ScopeNames { get; } = Array.AsReadOnly(new[] { "mods", "saves", "resourcepacks", "shaderpacks", "config" });
    public string DirectoryFor(string name)
    {
        var path = Scopes.First(scope => scope.Name == name).PhysicalPath;
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
        return path;
    }
    public bool HasSharedDirectories => Scopes.Any(scope => scope.IsShared);
    public bool IsMixed => HasSharedDirectories && Scopes.Any(scope => !scope.IsShared);

    public static InstanceDirectoryLayout Resolve(AppConfig cfg, string root, string versionId, InstanceSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        InstanceIsolationPolicy.ValidateVersionId(versionId);
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) throw new InvalidDataException("游戏目录必须是绝对路径。");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var versionDir = Path.Combine(root, "versions", versionId);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(versionDir);
        var settingsPath = InstanceConfigService.GetSettingsPath(versionDir);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(settingsPath);
        var loaded = InstanceConfigService.TryLoad(versionDir);
        if (File.Exists(settingsPath) && loaded == null)
            throw new InvalidDataException("实例设置损坏或无法读取，无法确定实际数据目录；请先恢复 xcl/settings.json，未改用其他目录。");
        settings ??= loaded;
        var bulk = settings?.IsolateVersion ?? (settings?.FollowGlobalIsolationDefault == true ? cfg.IsolateVersionsByDefault : InstanceIsolationPolicy.Resolve(root, versionId,
            cfg.IsolateVersionsByDefault, cfg.VersionIsolationOverrides ?? new Dictionary<string, bool>()));
        var isolated = ScopeNames.ToDictionary(name => name, name => settings?.DirectoryIsolation?.For(name)
            ?? cfg.InstanceDirectoryIsolationDefaults?.For(name) ?? bulk, StringComparer.Ordinal);
        var gameDir = bulk || isolated.Values.Any(value => value) ? versionDir : root;
        var scopes = ScopeNames.Select(name => new InstanceDirectoryScope(name,
            Path.Combine(isolated[name] ? versionDir : root, name), Path.Combine(gameDir, name), !isolated[name])).ToArray();
        return new(root, versionDir, gameDir, bulk, Array.AsReadOnly(scopes));
    }
}

/// <summary>Use physical category paths before launch too; no caller needs a junction to have been prepared.</summary>
public static class InstanceDirectoryPaths
{
    public static string ForCategory(AppConfig config, string root, string? versionId, string category)
    {
        if (!InstanceDirectoryLayout.ScopeNames.Contains(category, StringComparer.Ordinal)) throw new ArgumentOutOfRangeException(nameof(category));
        if (!string.IsNullOrWhiteSpace(versionId)) return InstanceDirectoryLayout.Resolve(config, root, versionId).DirectoryFor(category);
        var path = Path.Combine(Path.GetFullPath(root), category);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
        return path;
    }
    // Legacy category-specific services append the folder name themselves. Do not use this
    // parent as the instance's game directory or as a root for other categories.
    public static string CategoryParent(AppConfig config, string root, string? versionId, string category)
        => Path.GetDirectoryName(ForCategory(config, root, versionId, category))!;
}

internal static class InstanceDirectoryPathSafety
{
    internal static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal static bool Same(string first, string second) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), Comparison);
    internal static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    internal static void CheckOrdinaryPath(string path)
    {
        var chain = new Stack<string>();
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current)) chain.Push(current);
        while (chain.Count > 0)
        {
            var current = chain.Pop();
            var attributes = Attributes(current);
            if (attributes == null) return;
            if ((attributes.Value & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("目录包含未授权的符号链接或目录联接：" + current);
        }
    }
}
