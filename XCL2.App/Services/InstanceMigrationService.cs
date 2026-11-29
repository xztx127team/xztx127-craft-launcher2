using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using XCL2.App.Models;
using static XCL2.App.Services.InstanceMigrationSnapshot;

namespace XCL2.App.Services;

/// <summary>Copies effective user data privately, builds and verifies elsewhere, then atomically publishes one instance.</summary>
public sealed class InstanceMigrationService
{
    private readonly AppConfig _config;
    public InstanceMigrationService(AppConfig config) => _config = config;
    public async Task<InstanceMigrationResult> ApplyAsync(string root, string id, InstanceMigrationRequest request,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default, Func<Task>? ensureIdle = null, Action? beforeCommit = null)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var target = InstanceMigrationFiles.VersionDirectory(root, id);
        if (!Directory.Exists(target)) throw new DirectoryNotFoundException("要迁移的实例不存在。");
        ValidateBackupChoice(request);
        if (ensureIdle != null) await ensureIdle();
        using var lease = ComponentsOperationLock.AcquireForMigration(root, id);
        if (ensureIdle != null) await ensureIdle();
        ct.ThrowIfCancellationRequested();
        InstanceMigrationTransaction.Recover(root, id);
        ComponentProfileTransaction.Recover(root, id);
        var layout = InstanceDirectoryLayout.Resolve(_config, root, id);
        var conflicts = InstanceDirectoryRuntime.Check(layout);
        if (conflicts.Count > 0) throw new InstanceDirectoryConflictException(conflicts);
        var owned = InstanceDirectoryRuntime.GetOwnedLinks(layout);
        DemandNoAmbiguousInactiveData(layout, owned);
        var originalProfiles = InstalledComponentInventory.ReadProfiles(root, id);
        var inventory = InstalledComponentInventory.FromProfiles(originalProfiles);
        if (InstalledComponentInventory.NeedsCompositeConfirmation(inventory) && !request.Change.ReplaceCompositeComponents)
            throw new InvalidOperationException("当前实例含组合/其他启动组件，请明确确认替换这些组件后迁移。");
        var dependents = InstalledComponentInventory.DirectDependents(root, id);
        if (dependents.Count > 0)
            throw new InvalidOperationException("其他实例仍继承此版本，迁移会影响它们：" + string.Join("、", dependents) + "。请先解除继承，补全文件可使用专用修复入口。");
        var journal = InstanceMigrationTransaction.Create(root, id);
        journal.TargetMinecraftVersion = request.Change.MinecraftVersion; journal.TargetLoader = request.Change.Loader.ToString();
        InstanceMigrationTransaction.Write(journal);
        try
        {
            progress?.Report(new ProgressInfo("保存实际数据目录快照", 0, 1, id));
            var checks = await Task.Run(() => Capture(layout, owned, journal, ct), ct);
            if (!request.SkipDurableBackup)
            {
                progress?.Report(new ProgressInfo("保存到所选备份目录", 0, 1, request.BackupDirectory!));
                await Task.Run(() => SaveDurableBackup(journal, request.BackupDirectory!, layout, ct), ct);
            }
            var prepared = InstanceMigrationTransaction.Part(journal, "prepared");
            await Task.Run(() => MaterializeSnapshot(journal, prepared, ct), ct);
            if (request.CleanModsBeforeTest)
            {
                var mods = InstanceMigrationFiles.Child(prepared, "mods");
                // Only staged copies are removed. The immutable source snapshot remains available after commit.
                if (Directory.Exists(mods)) Directory.Delete(mods, true);
                Directory.CreateDirectory(mods);
            }
            var retained = InstanceMigrationFiles.Child(prepared, "xcl/migration-retained/" + journal.TransactionId);
            Directory.CreateDirectory(retained);
            if (request.PrepareUserDataAsync != null)
            {
                var source = journal.ScopeSnapshots.ToDictionary(pair => pair.Key, pair => InstanceMigrationTransaction.Part(journal, pair.Value), StringComparer.Ordinal);
                var destination = journal.ScopeSnapshots.Keys.ToDictionary(name => name, name => InstanceMigrationFiles.Child(prepared, name), StringComparer.Ordinal);
                await request.PrepareUserDataAsync(new(prepared, source, destination, retained), ct);
            }
            var buildRoot = InstanceMigrationTransaction.Part(journal, "build");
            Directory.CreateDirectory(buildRoot);
            var game = await InstanceMigrationInstaller.BuildAsync(_config, buildRoot, id, request.Change, originalProfiles, progress, ct);
            File.Copy(game.JsonPath, InstanceMigrationFiles.Child(prepared, id + ".json"), true);
            File.Copy(game.ClientJar, InstanceMigrationFiles.Child(prepared, id + ".jar"), true);
            var natives = InstanceMigrationFiles.Child(prepared, "natives");
            if (Directory.Exists(natives)) Directory.Delete(natives, true);
            if (Directory.Exists(game.NativesDirectory))
                await Task.Run(() => InstanceMigrationFiles.CopyDirectory(game.NativesDirectory, natives, ct), ct);
            InstanceMigrationFiles.MakePrivate(prepared);
            // Add content-addressed caches only. A conflicting existing dependency is never overwritten for other instances.
            await Task.Run(() => InstalledVersionMaintenanceService.PublishSharedFiles(buildRoot, root, ct), ct);
            if (ensureIdle != null) await ensureIdle();
            await Task.Run(() => VerifySources(checks, ct), ct);
            DemandSameOwnedLinks(layout, owned);
            await Task.Run(() => InstanceMigrationTransaction.MarkPrepared(journal, ct), ct);
            beforeCommit?.Invoke();
            if (ensureIdle != null) await ensureIdle();
            progress?.Report(new ProgressInfo("发布已校验的实例文件", 0, 1, id));
            await Task.Run(() => InstanceMigrationTransaction.Commit(journal, ct, validateSources: () =>
            { VerifySources(checks, ct); DemandSameOwnedLinks(layout, owned); }), CancellationToken.None);
            // Presentation failures after the durable commit must not be reported as a failed migration.
            try { progress?.Report(new ProgressInfo("文件迁移已提交，等待游戏验证", 1, 1, id)); } catch { }
            return Result(journal);
        }
        catch (Exception failure)
        {
            // Failed installer child processes may still own staging files. Keep the entire transaction directory.
            try { InstanceMigrationTransaction.AbortIfUnmodified(journal); }
            catch (Exception persistence) { throw new IOException("迁移失败，恢复状态无法写入；请保留事务目录。", new AggregateException(failure, persistence)); }
            throw;
        }
    }

    public static async Task RecoverAsync(string root, string id, Func<Task>? ensureIdle = null, CancellationToken ct = default)
    {
        var active = InstanceMigrationTransaction.ReadActive(root, id);
        if (active == null || InstanceMigrationTransaction.IsTerminal(active.State)) return;
        ct.ThrowIfCancellationRequested(); if (ensureIdle != null) await ensureIdle();
        using var lease = ComponentsOperationLock.AcquireForMigration(root, id);
        if (ensureIdle != null) await ensureIdle();
        // Once recovery starts, cancellation must not abandon the original halfway through a rename.
        await Task.Run(() => InstanceMigrationTransaction.Recover(root, id), CancellationToken.None);
    }

    public async Task<InstanceMigrationResult> RollbackAsync(string root, string id, string transactionId,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default, Func<Task>? ensureIdle = null)
    {
        if (ensureIdle != null) await ensureIdle();
        using var lease = ComponentsOperationLock.AcquireForMigration(root, id);
        if (ensureIdle != null) await ensureIdle();
        InstanceMigrationTransaction.Recover(root, id);
        var selected = InstanceMigrationTransaction.Read(root, id, transactionId);
        _ = await Task.Run(() => ResolveSnapshotDirectory(selected, ct), ct);
        var layout = InstanceDirectoryLayout.Resolve(_config, root, id);
        var conflicts = InstanceDirectoryRuntime.Check(layout);
        if (conflicts.Count > 0) throw new InstanceDirectoryConflictException(conflicts);
        var owned = InstanceDirectoryRuntime.GetOwnedLinks(layout);
        DemandNoAmbiguousInactiveData(layout, owned);
        var rollback = InstanceMigrationTransaction.Create(root, id);
        try
        {
            progress?.Report(new ProgressInfo("保留当前状态，以便撤销回滚", 0, 1, id));
            var checks = await Task.Run(() => Capture(layout, owned, rollback, ct), ct);
            await Task.Run(() => MaterializeSnapshot(selected, InstanceMigrationTransaction.Part(rollback, "prepared"), ct), ct);
            var json = ComponentProfileTransaction.FindProfile(InstanceMigrationTransaction.Part(rollback, "prepared"), id)
                ?? throw new InvalidDataException("快照没有唯一的实例描述文件，不能自动回滚。");
            using (var parsed = JsonDocument.Parse(File.ReadAllText(json)))
            {
                if (parsed.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("快照版本描述无效。");
                rollback.TargetMinecraftVersion = parsed.RootElement.TryGetProperty("xclMinecraftVersion", out var mc) ? mc.GetString() : null;
                rollback.TargetLoader = parsed.RootElement.TryGetProperty("xclComponentLoader", out var loader) ? loader.GetString() : null;
            }
            await Task.Run(() => VerifySources(checks, ct), ct);
            DemandSameOwnedLinks(layout, owned);
            if (ensureIdle != null) await ensureIdle();
            await Task.Run(() => InstanceMigrationTransaction.MarkPrepared(rollback, ct), ct);
            if (ensureIdle != null) await ensureIdle();
            progress?.Report(new ProgressInfo("恢复为独立实例，保留迁移后的数据", 0, 1, id));
            await Task.Run(() => InstanceMigrationTransaction.Commit(rollback, ct, validateSources: () =>
            { VerifySources(checks, ct); DemandSameOwnedLinks(layout, owned); }), CancellationToken.None);
            return Result(rollback);
        }
        catch (Exception failure)
        {
            try { InstanceMigrationTransaction.AbortIfUnmodified(rollback); }
            catch (Exception persistence) { throw new IOException("回滚失败，恢复状态无法写入；请保留事务目录。", new AggregateException(failure, persistence)); }
            throw;
        }
    }

    public static IReadOnlyList<InstanceMigrationRecord> ListHistory(string root, string id)
    {
        var parent = InstanceMigrationFiles.TransactionsDirectory(root, id);
        if (!Directory.Exists(parent)) return Array.Empty<InstanceMigrationRecord>();
        var records = new List<InstanceMigrationRecord>();
        string? current = null;
        try { current = InstanceMigrationTransaction.ReadCurrentId(root, id); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        foreach (var directory in Directory.EnumerateDirectories(parent))
        {
            var tx = Path.GetFileName(directory); if (!Guid.TryParseExact(tx, "N", out _)) continue;
            try
            {
                var journal = InstanceMigrationTransaction.Read(root, id, tx);
                records.Add(new(tx, journal.CreatedAtUtc, journal.State, journal.BackupDirectory, directory,
                    SourceMods(journal), journal.FilesVerified, journal.GameplayVerified,
                    InstanceMigrationFiles.Child(InstanceMigrationFiles.VersionDirectory(root, id), "xcl/migration-retained/" + tx),
                    journal.State == "Committed" && current == tx, journal.TargetMinecraftVersion, journal.TargetLoader));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return records.OrderByDescending(item => item.CreatedAtUtc).ToArray();
    }
    public static void RecordVerification(string root, string id, string transactionId, bool processHealthy, bool userConfirmedWorldEntry)
    {
        // A healthy test may intentionally remain running. This read lease prevents replacement
        // while permitting its game session; only the separate journal is written.
        using var lease = ComponentsOperationLock.AcquireForLaunch(root, id);
        var journal = InstanceMigrationTransaction.Read(root, id, transactionId);
        if (journal.State != "Committed" || InstanceMigrationTransaction.ReadCurrentId(root, id) != transactionId)
            throw new InvalidOperationException("只有当前已提交的迁移可以记录游戏验证结果。");
        journal.ProcessHealthy = processHealthy; journal.UserConfirmedWorldEntry = userConfirmedWorldEntry;
        InstanceMigrationTransaction.Write(journal);
    }

    private static InstanceMigrationResult Result(InstanceMigrationJournal journal) => new(journal.TransactionId,
        InstanceMigrationTransaction.DirectoryFor(journal), journal.BackupDirectory, SourceMods(journal),
        InstanceMigrationFiles.Child(InstanceMigrationFiles.VersionDirectory(journal.RootDirectory, journal.VersionId), "xcl/migration-retained/" + journal.TransactionId),
        journal.Committed, journal.GameplayVerified);
    private static string SourceMods(InstanceMigrationJournal journal)
    {
        var relative = journal.ScopeSnapshots.TryGetValue("mods", out var value) ? value : "snapshot/version/mods";
        var local = InstanceMigrationTransaction.Part(journal, relative);
        if (Directory.Exists(local) || string.IsNullOrWhiteSpace(journal.BackupDirectory) || !Path.IsPathFullyQualified(journal.BackupDirectory)) return local;
        return InstanceMigrationFiles.Child(journal.BackupDirectory, relative);
    }
    private static void ValidateBackupChoice(InstanceMigrationRequest request)
    {
        if (!request.SkipDurableBackup && string.IsNullOrWhiteSpace(request.BackupDirectory))
            throw new InvalidOperationException("迁移前必须选择备份目录，或明确选择不保留长期备份。临时恢复副本始终保留。");
        if (!request.SkipDurableBackup && !Path.IsPathFullyQualified(request.BackupDirectory!))
            throw new InvalidDataException("备份目录必须是绝对路径。");
    }
    private static void DemandNoAmbiguousInactiveData(InstanceDirectoryLayout layout, IReadOnlyList<InstanceDirectoryLink> owned)
    {
        var links = new HashSet<string>(owned.Select(link => Path.GetFullPath(link.RuntimePath)), InstanceMigrationFiles.Comparer);
        foreach (var scope in layout.Scopes)
        {
            var privatePath = Path.Combine(layout.VersionDirectory, scope.Name);
            if (!InstanceMigrationFiles.Same(scope.PhysicalPath, privatePath) && !links.Contains(privatePath) &&
                (Directory.Exists(privatePath) || File.Exists(privatePath)))
                throw new IOException("此实例还有未启用的独立数据目录：" + privatePath + "。请先确认隔离配置或另行保留，迁移不会合并覆盖两份数据。");
        }
    }

    private static void DemandSameOwnedLinks(InstanceDirectoryLayout layout, IReadOnlyList<InstanceDirectoryLink> original)
    {
        var current = InstanceDirectoryRuntime.GetOwnedLinks(layout);
        if (current.Count != original.Count || original.Any(link => !current.Any(other =>
            InstanceMigrationFiles.Same(link.RuntimePath, other.RuntimePath) && InstanceMigrationFiles.Same(link.PhysicalPath, other.PhysicalPath))))
            throw new IOException("原实例的共享目录联接在迁移期间发生变化，未发布迁移。");
    }

}
