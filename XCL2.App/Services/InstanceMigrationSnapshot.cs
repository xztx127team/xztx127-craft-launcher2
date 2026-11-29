using System.IO;
using System.Security.Cryptography;

namespace XCL2.App.Services;

/// <summary>Immutable snapshots of resolved physical user data; all restores materialize private copies.</summary>
internal static class InstanceMigrationSnapshot
{
    internal sealed record SourceCheck(string Path, string Hash, bool IsFile, IReadOnlySet<string>? SkippedLinks = null);
    private static readonly string[] ExtraNames = { "options.txt", "optionsof.txt", "optionsshaders.txt", "servers.dat", "servers.dat_old", "hotbar.nbt", "usercache.json" };

    private static readonly string[] ExtraDirectories = { "screenshots", "logs", "crash-reports", "schematics", "backups" };

    internal static IReadOnlyList<SourceCheck> Capture(InstanceDirectoryLayout layout,
        IReadOnlyList<InstanceDirectoryLink> owned, InstanceMigrationJournal journal, CancellationToken ct)
    {
        var skipped = new HashSet<string>(owned.Select(link => Path.GetFullPath(link.RuntimePath)), InstanceMigrationFiles.Comparer);
        journal.OriginalOwnedLinks = owned.Select(link => Path.GetFileName(link.RuntimePath)).ToList();
        journal.OriginalFingerprint = InstanceMigrationFiles.Fingerprint(layout.VersionDirectory, ct, skipped);
        var snapshot = InstanceMigrationTransaction.Part(journal, "snapshot");
        var versionCopy = InstanceMigrationFiles.Child(snapshot, "version");
        Directory.CreateDirectory(snapshot);
        InstanceMigrationFiles.CopyDirectory(layout.VersionDirectory, versionCopy, ct, skipped);
        if (InstanceMigrationFiles.Fingerprint(versionCopy, ct) != journal.OriginalFingerprint)
            throw new IOException("实例文件在快照期间发生变化，未替换原实例。");
        var checks = new List<SourceCheck> { new(layout.VersionDirectory, journal.OriginalFingerprint, false, skipped) };
        void CaptureScope(string name, string source)
        {
            var privatePath = Path.Combine(layout.VersionDirectory, name);
            if (InstanceMigrationFiles.Same(source, privatePath))
            {
                var destination = InstanceMigrationFiles.Child(versionCopy, name);
                if (File.Exists(destination)) throw new IOException("运行时数据目录被文件占用：" + source);
                Directory.CreateDirectory(destination);
                journal.ScopeSnapshots[name] = "snapshot/version/" + name;
                return;
            }
            // Two physical data sources with the same runtime name cannot be merged implicitly.
            if (Directory.Exists(Path.Combine(versionCopy, name)) || File.Exists(Path.Combine(versionCopy, name)))
                throw new IOException("共享数据与实例内同名数据同时存在：" + name + "。请先确定使用哪份数据，迁移不会覆盖合并。");
            var hash = InstanceMigrationFiles.Fingerprint(source, ct);
            if (File.Exists(source)) throw new IOException("运行时数据目录被文件占用：" + source);
            var relative = "snapshot/scopes/" + name;
            var copy = InstanceMigrationTransaction.Part(journal, relative);
            InstanceMigrationFiles.CopyDirectory(source, copy, ct);
            if (hash != "missing" && InstanceMigrationFiles.Fingerprint(copy, ct) != hash)
                throw new IOException("数据目录在快照期间发生变化：" + source);
            checks.Add(new(source, hash, false));
            journal.ScopeSnapshots[name] = relative;
        }
        foreach (var scope in layout.Scopes) CaptureScope(scope.Name, scope.PhysicalPath);
        foreach (var name in ExtraDirectories)
        {
            var source = Path.Combine(layout.GameDirectory, name);
            // Record missing directories too: concurrent creation must stop the commit rather than be lost.
            CaptureScope(name, source);
        }
        if (!InstanceMigrationFiles.Same(layout.GameDirectory, layout.VersionDirectory))
        {
            foreach (var name in ExtraNames)
            {
                var source = Path.Combine(layout.GameDirectory, name);
                var hash = FileFingerprint(source, ct);
                checks.Add(new(source, hash, true));
                var existing = InstanceMigrationFiles.Child(versionCopy, name);
                if (File.Exists(existing) || Directory.Exists(existing))
                    throw new IOException("共享运行配置与实例内同名配置冲突：" + name + "。请先保留并确认两份配置。");
                if (hash == "missing") continue;
                var destination = InstanceMigrationTransaction.Part(journal, "snapshot/extra/" + name);
                CopyFile(source, destination, ct);
                if (FileFingerprint(destination, ct) != hash) throw new IOException("运行配置在快照期间发生变化：" + source);
                journal.ExtraFiles.Add(name);
            }
        }
        VerifySources(checks, ct);
        journal.SnapshotFingerprint = InstanceMigrationFiles.Fingerprint(snapshot, ct);
        InstanceMigrationTransaction.Write(journal);
        return checks;
    }

    internal static void MaterializeSnapshot(InstanceMigrationJournal journal, string destination, CancellationToken ct)
    {
        var snapshot = ResolveSnapshotDirectory(journal, ct);
        InstanceMigrationFiles.CopyDirectory(InstanceMigrationFiles.Child(snapshot, "version"), destination, ct);
        foreach (var pair in journal.ScopeSnapshots)
        {
            var target = InstanceMigrationFiles.Child(destination, pair.Key);
            if (pair.Value == "snapshot/version/" + pair.Key) { Directory.CreateDirectory(target); continue; }
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException("快照同时包含两份同名运行目录，不能自动合并：" + pair.Key);
            InstanceMigrationFiles.CopyDirectory(InstanceMigrationFiles.Child(snapshot, pair.Value["snapshot/".Length..]), target, ct);
        }
        foreach (var name in journal.ExtraFiles)
            CopyFile(InstanceMigrationFiles.Child(snapshot, "extra/" + name), InstanceMigrationFiles.Child(destination, name), ct);
        InstanceMigrationFiles.MakePrivate(destination);
    }

    internal static string ResolveSnapshotDirectory(InstanceMigrationJournal journal, CancellationToken ct)
    {
        if (journal.SnapshotFingerprint.Length == 0) throw new InvalidDataException("原始快照尚未完成。");
        var local = InstanceMigrationTransaction.Part(journal, "snapshot");
        if (Directory.Exists(local) && InstanceMigrationFiles.Fingerprint(local, ct) == journal.SnapshotFingerprint) return local;
        if (!string.IsNullOrWhiteSpace(journal.BackupDirectory) && Path.IsPathFullyQualified(journal.BackupDirectory))
        {
            var manifest = InstanceMigrationFiles.ReadJson<InstanceMigrationJournal>(InstanceMigrationFiles.Child(journal.BackupDirectory, "migration-backup.json"));
            var external = InstanceMigrationFiles.Child(journal.BackupDirectory, "snapshot");
            if (manifest.SchemaVersion == journal.SchemaVersion && manifest.TransactionId == journal.TransactionId &&
                manifest.VersionId == journal.VersionId && manifest.SnapshotFingerprint == journal.SnapshotFingerprint &&
                InstanceMigrationFiles.Fingerprint(external, ct) == journal.SnapshotFingerprint) return external;
        }
        throw new InvalidDataException("原始快照和已登记的外置备份均不可用或校验失败，未替换当前实例。");
    }

    internal static void SaveDurableBackup(InstanceMigrationJournal journal, string parent,
        InstanceDirectoryLayout layout, CancellationToken ct)
    {
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        ArchiveImportSafety.CheckLinks(parent);
        var forbidden = layout.Scopes.Select(scope => scope.PhysicalPath)
            .Concat(ExtraDirectories.Select(name => Path.Combine(layout.GameDirectory, name))).Concat(new[] {
            Path.Combine(layout.RootDirectory, "versions"), Path.Combine(layout.RootDirectory, ".xcl-instance-migrations") });
        if (forbidden.Any(path => InstanceMigrationFiles.Same(path, parent) || InstanceMigrationFiles.IsInside(path, parent)))
            throw new IOException("备份目录不能位于实例、游戏数据或临时恢复目录内，请选择独立目录。");
        // A chosen root-level backup folder is safe because only the explicit runtime data scopes are captured.
        Directory.CreateDirectory(parent);
        var name = "XCL2-" + InstanceMigrationFiles.Key(journal.VersionId)[..8] + "-" +
            journal.CreatedAtUtc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + journal.TransactionId[..8];
        var backup = InstanceMigrationFiles.Child(parent, name);
        ArchiveImportSafety.CreateNewDirectory(backup);
        InstanceMigrationFiles.CopyDirectory(InstanceMigrationTransaction.Part(journal, "snapshot"), InstanceMigrationFiles.Child(backup, "snapshot"), ct);
        if (InstanceMigrationFiles.Fingerprint(InstanceMigrationFiles.Child(backup, "snapshot"), ct) != journal.SnapshotFingerprint)
            throw new IOException("长期备份校验失败，未修改原实例；未完成备份已保留供检查。");
        journal.BackupDirectory = backup;
        InstanceMigrationFiles.WriteJson(InstanceMigrationFiles.Child(backup, "migration-backup.json"), journal);
        File.WriteAllText(InstanceMigrationFiles.Child(backup, "BACKUP-SCOPE.txt"),
            "XCL2 实例与用户数据备份\n" +
            "包含：实例目录元数据和私有文件，实际 mods/saves/resourcepacks/shaderpacks/config；常见截图、日志、崩溃报告、schematics、backups 及运行配置。\n" +
            "共享数据保存为独立副本，恢复不会覆盖其他实例的共享目录。\n" +
            "不包含：共享 libraries/assets 下载缓存、继承父版本目录、游戏根目录下未列入上述范围的第三方文件。此备份不是整个游戏目录的离线搬家包。\n" +
            "请保留原游戏根目录和迁移记录；回滚后若共享依赖缺失，请使用文件补全。\n" +
            "snapshot/version 是原实例，snapshot/scopes 是原共享数据；不要直接合并覆盖原共享目录。\n");
        InstanceMigrationTransaction.Write(journal);
    }

    internal static void VerifySources(IEnumerable<SourceCheck> checks, CancellationToken ct)
    {
        foreach (var source in checks)
        {
            ct.ThrowIfCancellationRequested();
            var hash = source.IsFile ? FileFingerprint(source.Path, ct) : InstanceMigrationFiles.Fingerprint(source.Path, ct, source.SkippedLinks);
            if (hash != source.Hash) throw new IOException("原文件在迁移准备期间被修改，请关闭占用程序后重试：" + source.Path);
        }
    }
    private static string FileFingerprint(string path, CancellationToken ct)
    {
        ArchiveImportSafety.CheckLinks(path);
        if (Directory.Exists(path)) throw new IOException("预期文件的位置被目录占用：" + path);
        if (!File.Exists(path)) return "missing";
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920]; int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) != 0) { ct.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, n); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static void CopyFile(string source, string destination, CancellationToken ct)
    {
        ArchiveImportSafety.CheckLinks(source); ArchiveImportSafety.CheckLinks(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920]; int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) != 0) { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, n); }
        output.Flush(true);
    }
}
