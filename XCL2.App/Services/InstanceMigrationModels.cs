namespace XCL2.App.Services;

public sealed record InstanceMigrationRequest(InstalledVersionChange Change, string? BackupDirectory,
    bool SkipDurableBackup = false, bool CleanModsBeforeTest = true,
    Func<InstanceMigrationStagingContext, CancellationToken, Task>? PrepareUserDataAsync = null);

public sealed record InstanceMigrationStagingContext(string StagedVersionDirectory,
    IReadOnlyDictionary<string, string> SourceDataDirectories,
    IReadOnlyDictionary<string, string> StagedDataDirectories, string RetainedFilesDirectory);

public sealed record InstanceMigrationResult(string TransactionId, string JournalDirectory, string? BackupDirectory,
    string OriginalModsDirectory, string RetainedFilesDirectory, bool Committed = true, bool GameplayVerified = false);

public sealed record InstanceMigrationRecord(string TransactionId, DateTimeOffset CreatedAtUtc, string State,
    string? BackupDirectory, string JournalDirectory, string OriginalModsDirectory,
    bool FilesVerified, bool GameplayVerified, string? RetainedFilesDirectory = null, bool IsCurrent = false,
    string? TargetMinecraftVersion = null, string? TargetLoader = null);

internal sealed class InstanceMigrationJournal
{
    public int SchemaVersion { get; set; } = 1;
    public string TransactionId { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string RootDirectory { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string State { get; set; } = "Staging";
    public bool Committed { get; set; }
    public bool FilesVerified { get; set; }
    public bool ProcessHealthy { get; set; }
    public bool UserConfirmedWorldEntry { get; set; }
    public bool GameplayVerified => ProcessHealthy && UserConfirmedWorldEntry;
    public string? BackupDirectory { get; set; }
    public string SnapshotFingerprint { get; set; } = "";
    public string PreparedFingerprint { get; set; } = "";
    public string OriginalFingerprint { get; set; } = "";
    public Dictionary<string, string> ScopeSnapshots { get; set; } = new(StringComparer.Ordinal);
    public List<string> ExtraFiles { get; set; } = new();
    public List<string> OriginalOwnedLinks { get; set; } = new();
    public string? TargetMinecraftVersion { get; set; }
    public string? TargetLoader { get; set; }
}
