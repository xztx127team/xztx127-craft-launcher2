namespace XCL2.App.Services;

public sealed record ModMigrationRequest(string SourceModsDirectory, string TargetModsDirectory,
    string MinecraftVersion, string Loader, string LoaderVersion, string? BackupDirectory,
    string RetentionDirectory, string? JavaVersion = null, string? FmlVersion = null);

public enum ModMigrationAction { Replace, Retain }
public sealed record ModMigrationItem(string SourceFile, string ProjectId, string Version,
    ModMigrationAction Action, string Reason, int RequiredDependencyCount);
public sealed record ModMigrationResult(int InstalledCount, int RetainedCount, string? BackupPath,
    string RetentionPath, IReadOnlyList<string> Warnings);
public sealed record ModMigrationDependency(string ProjectId, string? VersionId = null, bool Incompatible = false);
public sealed record ModMigrationArtifact(string Provider, string ProjectId, string VersionId, string Version,
    string FileName, string Url, long Size, IReadOnlyDictionary<string, string> Hashes,
    IReadOnlyList<string> MinecraftVersions, IReadOnlyList<string> Loaders,
    IReadOnlyList<ModMigrationDependency> Dependencies);

/// <summary>Identity must come from an exact content hash, never a filename/name search.</summary>
public interface IModMigrationCatalog
{
    Task<ModMigrationArtifact?> IdentifyAsync(string path, string sha512, string sha1, CancellationToken ct);
    Task<IReadOnlyList<ModMigrationArtifact>> GetCandidatesAsync(string provider, string projectId, ModMigrationRequest target, CancellationToken ct);
    Task<ModMigrationArtifact?> GetVersionAsync(string provider, string projectId, string versionId, CancellationToken ct);
    Task DownloadAsync(ModMigrationArtifact artifact, string destination, CancellationToken ct);
}

public sealed class ModMigrationPlan : IDisposable
{
    public ModMigrationRequest Request { get; }
    public IReadOnlyList<ModMigrationItem> Items { get; internal set; } = Array.Empty<ModMigrationItem>();
    public IReadOnlyList<string> Warnings { get; internal set; } = Array.Empty<string>();
    internal string CacheDirectory { get; }
    internal List<ModMigrationSource> Sources { get; } = new();
    internal Dictionary<string, ModMigrationPrepared> Prepared { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> TargetSnapshot { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    internal bool Disposed { get; private set; }
    internal int DownloadChecks;
    internal ModMigrationPlan(ModMigrationRequest request, string cache) { Request = request; CacheDirectory = cache; }
    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        try { System.IO.Directory.Delete(CacheDirectory, recursive: true); } catch { }
    }
}

internal sealed class ModMigrationSource
{
    internal string RelativePath = "", Sha512 = "", Reason = "", ProjectId = "", Version = "";
    internal long Length;
    internal HashSet<string> Nodes { get; } = new(StringComparer.Ordinal);
    internal bool Ready;
}
internal sealed record ModMigrationPrepared(ModMigrationArtifact Artifact, string CachedPath,
    string Sha512, IReadOnlyList<ModMigrationModule> Modules);
internal sealed record ModMigrationRequirement(string Id, string Range, bool Optional = false);
internal sealed record ModMigrationModule(string Id, string Version, IReadOnlyList<ModMigrationRequirement> Requires,
    IReadOnlyList<string> Provides, IReadOnlyList<string> ReviewReasons);
