using System.IO;

namespace XCL2.App.Services;

/// <summary>Same-volume directory swaps with a flushed journal. Recovery retains every displaced tree.</summary>
internal static class InstanceMigrationTransaction
{
    internal static InstanceMigrationJournal Create(string root, string id)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _ = InstanceMigrationFiles.VersionDirectory(root, id);
        var pending = ReadActive(root, id);
        if (pending != null && !IsTerminal(pending.State)) throw new IOException("实例留有未完成的迁移，请先恢复。");
        var journal = new InstanceMigrationJournal { TransactionId = Guid.NewGuid().ToString("N"), VersionId = id,
            RootDirectory = root, CreatedAtUtc = DateTimeOffset.UtcNow };
        var directory = DirectoryFor(journal);
        ArchiveImportSafety.CreateNewDirectory(directory);
        Write(journal);
        InstanceMigrationFiles.WriteJson(ActivePath(root, id), new ActiveRecord { TransactionId = journal.TransactionId });
        return journal;
    }
    internal static string DirectoryFor(InstanceMigrationJournal journal) => InstanceMigrationFiles.TransactionDirectory(journal.RootDirectory, journal.VersionId, journal.TransactionId);
    internal static string Part(InstanceMigrationJournal journal, string name) => InstanceMigrationFiles.Child(DirectoryFor(journal), name);
    internal static string ActivePath(string root, string id) => InstanceMigrationFiles.Child(InstanceMigrationFiles.TransactionsDirectory(root, id), "active.json");
    private sealed class ActiveRecord { public string TransactionId { get; set; } = ""; }
    internal static bool IsTerminal(string state) => state is "Committed" or "Recovered" or "Aborted";
    internal static InstanceMigrationJournal? ReadActive(string root, string id)
    {
        var active = ActivePath(root, id);
        if (Directory.Exists(active)) throw new InvalidDataException("迁移索引被目录占用，不能忽略恢复状态。");
        if (!File.Exists(active)) return null;
        return Read(root, id, InstanceMigrationFiles.ReadJson<ActiveRecord>(active).TransactionId);
    }
    internal static string? ReadCurrentId(string root, string id)
    {
        var path = InstanceMigrationFiles.Child(InstanceMigrationFiles.VersionDirectory(root, id), "xcl/migration-current.json");
        if (Directory.Exists(path)) throw new InvalidDataException("实例来源标记被目录占用。");
        if (!File.Exists(path)) return null;
        var transactionId = InstanceMigrationFiles.ReadJson<ActiveRecord>(path).TransactionId;
        if (!Guid.TryParseExact(transactionId, "N", out _)) throw new InvalidDataException("实例迁移来源标记无效。");
        return transactionId;
    }
    internal static InstanceMigrationJournal Read(string root, string id, string transactionId)
    {
        var directory = InstanceMigrationFiles.TransactionDirectory(root, id, transactionId);
        var journal = InstanceMigrationFiles.ReadJson<InstanceMigrationJournal>(InstanceMigrationFiles.Child(directory, "journal.json"));
        if (string.IsNullOrWhiteSpace(journal.RootDirectory) || journal.SnapshotFingerprint == null || journal.PreparedFingerprint == null || journal.OriginalFingerprint == null ||
            journal.SchemaVersion != 1 || journal.TransactionId != transactionId || journal.VersionId != id ||
            !InstanceMigrationFiles.Same(root, journal.RootDirectory) || journal.ScopeSnapshots == null || journal.OriginalOwnedLinks == null || journal.ExtraFiles == null)
            throw new InvalidDataException("迁移记录与当前实例不匹配，未更改任何文件。");
        if (journal.State is not ("Staging" or "Prepared" or "Committing" or "Committed" or "Recovered" or "Aborted"))
            throw new InvalidDataException("迁移记录状态无效。");
        if ((journal.State == "Committed") != journal.Committed)
            throw new InvalidDataException("迁移提交状态不一致。");
        var allowed = new HashSet<string>(new[] { "mods", "saves", "resourcepacks", "shaderpacks", "config", "screenshots", "logs", "crash-reports", "schematics", "backups" }, StringComparer.Ordinal);
        if (journal.ScopeSnapshots.Any(pair => !allowed.Contains(pair.Key) ||
            pair.Value != "snapshot/scopes/" + pair.Key && pair.Value != "snapshot/version/" + pair.Key) ||
            journal.OriginalOwnedLinks.Any(name => name is not ("mods" or "saves" or "resourcepacks" or "shaderpacks" or "config")) ||
            journal.ExtraFiles.Any(name => name is not ("options.txt" or "optionsof.txt" or "optionsshaders.txt" or "servers.dat" or "servers.dat_old" or "hotbar.nbt" or "usercache.json")))
            throw new InvalidDataException("迁移记录包含未经许可的数据路径。");
        return journal;
    }
    internal static void Write(InstanceMigrationJournal journal)
        => InstanceMigrationFiles.WriteJson(InstanceMigrationFiles.Child(DirectoryFor(journal), "journal.json"), journal);
    internal static HashSet<string> OwnedLinkPaths(InstanceMigrationJournal journal)
    {
        var version = InstanceMigrationFiles.VersionDirectory(journal.RootDirectory, journal.VersionId);
        // Do not resolve the link itself here; an owned link is intentionally skipped by the safe walker.
        return new HashSet<string>(journal.OriginalOwnedLinks.Select(name => Path.GetFullPath(Path.Combine(version, name))), InstanceMigrationFiles.Comparer);
    }
    internal static void MarkPrepared(InstanceMigrationJournal journal, CancellationToken ct)
    {
        var fingerprint = InstanceMigrationFiles.Fingerprint(Part(journal, "snapshot"), ct);
        if (fingerprint == "missing" || journal.SnapshotFingerprint.Length == 0 || fingerprint != journal.SnapshotFingerprint)
            throw new InvalidDataException("原始救援快照已变化或未完成，不能发布。");
        InstanceMigrationFiles.WriteJson(InstanceMigrationFiles.Child(Part(journal, "prepared"), "xcl/migration-current.json"),
            new ActiveRecord { TransactionId = journal.TransactionId });
        journal.PreparedFingerprint = InstanceMigrationFiles.Fingerprint(Part(journal, "prepared"), ct);
        journal.FilesVerified = true; journal.State = "Prepared"; Write(journal);
    }
    internal static void Commit(InstanceMigrationJournal journal, CancellationToken ct, Action<string>? afterMutation = null, Action? validateSources = null)
    {
        var target = InstanceMigrationFiles.VersionDirectory(journal.RootDirectory, journal.VersionId);
        var prepared = Part(journal, "prepared"); var rescue = Part(journal, "rescue");
        if (journal.State != "Prepared" || !journal.FilesVerified) throw new InvalidOperationException("迁移文件尚未验证，不能发布。");
        if (InstanceMigrationFiles.Fingerprint(prepared, ct) != journal.PreparedFingerprint ||
            InstanceMigrationFiles.Fingerprint(Part(journal, "snapshot"), ct) != journal.SnapshotFingerprint)
            throw new InvalidDataException("迁移暂存文件或救援快照已变化，未替换原实例。");
        if (InstanceMigrationFiles.Fingerprint(target, ct, OwnedLinkPaths(journal)) != journal.OriginalFingerprint)
            throw new IOException("原实例在准备期间被外部程序修改，迁移已停止。");
        if (Directory.Exists(rescue) || File.Exists(rescue)) throw new IOException("救援目录已存在，未覆盖。");
        ct.ThrowIfCancellationRequested();
        validateSources?.Invoke();
        ct.ThrowIfCancellationRequested();
        journal.State = "Committing"; Write(journal);
        try
        {
            Directory.Move(target, rescue);
            afterMutation?.Invoke("original-rescued");
            ct.ThrowIfCancellationRequested();
            Directory.Move(prepared, target);
            afterMutation?.Invoke("prepared-published");
            ct.ThrowIfCancellationRequested();
            journal.State = "Committed"; journal.Committed = true; Write(journal);
            // Do not observe cancellation after the durable commit point: the caller must report the real result.
        }
        catch (Exception failure)
        {
            try { Recover(journal.RootDirectory, journal.VersionId); }
            catch (Exception recovery)
            {
                throw new IOException("迁移未完成且自动恢复暂时失败。原文件和恢复日志保留在：" + DirectoryFor(journal),
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }
    internal static bool Recover(string root, string id)
    {
        var journal = ReadActive(root, id);
        if (journal == null || IsTerminal(journal.State)) return false;
        var target = InstanceMigrationFiles.VersionDirectory(root, id);
        var rescue = Part(journal, "rescue");
        if (Directory.Exists(rescue))
        {
            if (journal.State != "Committing" || journal.OriginalFingerprint.Length == 0)
                throw new InvalidDataException("救援目录与迁移状态不一致，不能自动覆盖实例。");
            var skipped = new HashSet<string>(journal.OriginalOwnedLinks.Select(name => Path.GetFullPath(Path.Combine(rescue, name))), InstanceMigrationFiles.Comparer);
            if (InstanceMigrationFiles.Fingerprint(rescue, CancellationToken.None, skipped) != journal.OriginalFingerprint)
                throw new InvalidDataException("救援目录已被修改，不能自动覆盖实例；所有副本仍保留。");
            // Renaming a tree does not traverse its registered junctions. Preserve any new user writes.
            ArchiveImportSafety.CheckLinks(rescue); ArchiveImportSafety.CheckLinks(target);
            if (File.Exists(target)) throw new IOException("实例目录被普通文件占用，无法恢复。救援副本已保留。");
            if (Directory.Exists(target))
                Directory.Move(target, Part(journal, "interrupted-" + Guid.NewGuid().ToString("N")));
            Directory.Move(rescue, target);
            journal.State = "Recovered"; journal.Committed = false; Write(journal); return true;
        }
        if (!Directory.Exists(target)) throw new IOException("原实例和救援目录都不存在，请检查迁移记录后手动恢复；未删除任何快照。");
        if (journal.State == "Committing")
        {
            if (InstanceMigrationFiles.Fingerprint(target, CancellationToken.None, OwnedLinkPaths(journal)) != journal.OriginalFingerprint)
                throw new IOException("提交中断但找不到原实例救援目录，不能猜测恢复状态。文件已保留。");
            journal.State = "Recovered";
        }
        else journal.State = "Aborted";
        journal.Committed = false; Write(journal); return true;
    }
    internal static void AbortIfUnmodified(InstanceMigrationJournal journal)
    {
        var current = Read(journal.RootDirectory, journal.VersionId, journal.TransactionId);
        if (current.State is "Staging" or "Prepared") { current.State = "Aborted"; Write(current); }
    }
}
