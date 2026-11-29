using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace XCL2.App.Services;

public sealed partial class ModMigrationService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> TargetLocks = new(StringComparer.OrdinalIgnoreCase);
    public async Task<ModMigrationResult> ApplyAsync(ModMigrationPlan plan, CancellationToken ct = default, Func<Task>? ensureCurrent = null)
    {
        ObjectDisposedException.ThrowIf(plan.Disposed, plan);
        var request = ValidateRequest(plan.Request);
        var gate = TargetLocks.GetOrAdd(request.TargetModsDirectory, _ => new SemaphoreSlim(1, 1)); await gate.WaitAsync(ct);
        string? work = null, backup = null, retention = null; bool oldMoved = false, published = false;
        try
        {
            if (ensureCurrent != null) await ensureCurrent();
            RecoverPendingCore(request.TargetModsDirectory);
            await VerifySourceAsync(plan, ct); await VerifySnapshotAsync(request.TargetModsDirectory, plan.TargetSnapshot, ct);
            ValidateExistingMods(plan, plan.TargetSnapshot);
            var parent = Path.GetDirectoryName(request.TargetModsDirectory)!; Directory.CreateDirectory(parent);
            work = Path.Combine(parent, ".xcl-mod-migration-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
            var staging = Path.Combine(work, "new-mods"); Directory.CreateDirectory(staging);
            await CopyTreeAsync(request.TargetModsDirectory, staging, ct);
            if (request.BackupDirectory is { Length: > 0 })
            {
                backup = UniqueDirectory(request.BackupDirectory, "mods-backup");
                await CopyTreeAsync(request.SourceModsDirectory, Path.Combine(backup, "source-mods"), ct);
                await CopyTreeAsync(request.TargetModsDirectory, Path.Combine(backup, "target-mods"), ct);
                await VerifySnapshotAsync(Path.Combine(backup, "source-mods"), plan.Sources.ToDictionary(s => s.RelativePath, s => s.Sha512, StringComparer.OrdinalIgnoreCase), ct);
                await VerifySnapshotAsync(Path.Combine(backup, "target-mods"), plan.TargetSnapshot, ct);
            }
            retention = UniqueDirectory(request.RetentionDirectory, "mods-retained");
            await BuildStagedAsync(plan, staging, retention, ct);
            await VerifySourceAsync(plan, ct); await VerifySnapshotAsync(request.TargetModsDirectory, plan.TargetSnapshot, ct);
            var nextSnapshot = await SnapshotAsync(staging, ct);
            var journal = new MigrationJournal { Target = request.TargetModsDirectory, State = "Prepared", OldSnapshot = plan.TargetSnapshot, NewSnapshot = nextSnapshot };
            SaveJournal(work, journal);
            ct.ThrowIfCancellationRequested();
            if (ensureCurrent != null) await ensureCurrent();
            await VerifySourceAsync(plan, ct); await VerifySnapshotAsync(request.TargetModsDirectory, plan.TargetSnapshot, ct);
            ct.ThrowIfCancellationRequested();
            // Once the first rename begins, finish publication or rollback without observing cancellation.
            if (Directory.Exists(request.TargetModsDirectory)) { Directory.Move(request.TargetModsDirectory, Path.Combine(work, "old-mods")); oldMoved = true; }
            journal.State = "OldMoved"; SaveJournal(work, journal);
            Directory.Move(staging, request.TargetModsDirectory); published = true;
            journal.State = "Committed"; SaveJournal(work, journal);
            TryDeleteDirectory(work); work = null;
            return Result(plan, backup, retention);
        }
        catch
        {
            if (work != null && oldMoved && !published)
            {
                try
                {
                    if (Directory.Exists(request.TargetModsDirectory) || File.Exists(request.TargetModsDirectory)) throw new IOException("恢复目标已被其他程序占用。");
                    NoReparse(Path.Combine(work, "old-mods")); Directory.Move(Path.Combine(work, "old-mods"), request.TargetModsDirectory);
                }
                catch { throw new IOException("模组提交中断且自动恢复未完成。原目录保存在 " + Path.Combine(work, "old-mods") + "；请勿删除迁移日志目录。"); }
            }
            // A committed target is never deleted if writing its final journal fails. Recovery verifies it.
            if (work != null && !published) TryDeleteDirectory(work);
            throw;
        }
        finally { gate.Release(); }
    }

    /// <summary>For InstanceMigrationStagingContext only. Both paths must be outside the live source/target; the caller publishes the retained directory with its game transaction.</summary>
    public async Task<ModMigrationResult> StageAsync(ModMigrationPlan plan, string stagedModsDirectory,
        string retainedFilesDirectory, CancellationToken ct = default)
    {
        var gate = TargetLocks.GetOrAdd(Full(stagedModsDirectory), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { return await StageCoreAsync(plan, stagedModsDirectory, retainedFilesDirectory, ct); }
        finally { gate.Release(); }
    }
    private static async Task<ModMigrationResult> StageCoreAsync(ModMigrationPlan plan, string stagedModsDirectory,
        string retainedFilesDirectory, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(plan.Disposed, plan);
        stagedModsDirectory = Full(stagedModsDirectory); retainedFilesDirectory = Full(retainedFilesDirectory);
        if (Overlaps(stagedModsDirectory, plan.Request.SourceModsDirectory) || Overlaps(stagedModsDirectory, plan.Request.TargetModsDirectory)
            || Overlaps(retainedFilesDirectory, plan.Request.SourceModsDirectory) || Overlaps(retainedFilesDirectory, plan.Request.TargetModsDirectory)
            || Overlaps(stagedModsDirectory, retainedFilesDirectory)) throw new InvalidOperationException("StageAsync 只能操作独立迁移暂存目录。");
        NoReparse(stagedModsDirectory); NoReparse(retainedFilesDirectory);
        var stageParent = Path.GetDirectoryName(stagedModsDirectory)!; Directory.CreateDirectory(stageParent);
        var work = Path.Combine(stageParent, ".xcl-mod-stage-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
        var staged = Path.Combine(work, "mods"); var old = Path.Combine(work, "old");
        bool moved = false, published = false;
        var retention = UniqueDirectory(retainedFilesDirectory, "mods-retained");
        try
        {
            await VerifySourceAsync(plan, ct);
            var snapshot = await SnapshotAsync(stagedModsDirectory, ct); ValidateExistingMods(plan, snapshot);
            await CopyTreeAsync(stagedModsDirectory, staged, ct); await BuildStagedAsync(plan, staged, retention, ct);
            await VerifySourceAsync(plan, ct); await VerifySnapshotAsync(stagedModsDirectory, snapshot, ct); ct.ThrowIfCancellationRequested();
            if (Directory.Exists(stagedModsDirectory)) { Directory.Move(stagedModsDirectory, old); moved = true; }
            Directory.Move(staged, stagedModsDirectory); published = true;
            return Result(plan, null, retention);
        }
        finally
        {
            if (moved && !published)
            {
                if (Directory.Exists(stagedModsDirectory) || File.Exists(stagedModsDirectory))
                    throw new IOException("暂存恢复目标发生变化，原暂存目录保留于：" + old);
                Directory.Move(old, stagedModsDirectory);
            }
            TryDeleteDirectory(work);
        }
    }

    private static async Task BuildStagedAsync(ModMigrationPlan plan, string staged, string retention, CancellationToken ct)
    {
        Directory.CreateDirectory(staged);
        // Do not remove an unresolved original from staging until the retained copy was hash-verified.
        foreach (var source in plan.Sources.Where(s => !s.Ready))
            await CopyVerifiedAsync(Child(plan.Request.SourceModsDirectory, source.RelativePath), Child(retention, source.RelativePath), source.Sha512, ct);
        foreach (var source in plan.Sources)
        {
            var old = Child(staged, source.RelativePath);
            if (!File.Exists(old)) continue;
            if ((await HashAsync(old, ct)).Sha512 != source.Sha512) throw new IOException("暂存文件已变化，停止覆盖：" + source.RelativePath);
            File.Delete(old);
        }
        foreach (var node in plan.Sources.Where(s => s.Ready).SelectMany(s => s.Nodes).Distinct().Select(k => plan.Prepared[k]).DistinctBy(n => n.Sha512))
        {
            var destination = Child(staged, node.Artifact.FileName);
            if (File.Exists(destination)) throw new IOException("目标文件已存在，未覆盖：" + node.Artifact.FileName);
            await CopyVerifiedAsync(node.CachedPath, destination, node.Sha512, ct);
        }
        var report = new { targetMinecraft = plan.Request.MinecraftVersion, targetLoader = plan.Request.Loader,
            targetLoaderVersion = plan.Request.LoaderVersion, createdAt = DateTimeOffset.UtcNow, items = plan.Items };
        // A unique retention directory always includes a useful audit, even if all mods matched.
        await using var reportFile = new FileStream(Path.Combine(retention, "migration-report-" + Guid.NewGuid().ToString("N") + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(reportFile, report, new JsonSerializerOptions { WriteIndented = true }, ct);
    }
    private static ModMigrationResult Result(ModMigrationPlan plan, string? backup, string retention) => new(
        plan.Sources.Where(s => s.Ready).SelectMany(s => s.Nodes).Distinct().Select(k => plan.Prepared[k].Sha512).Distinct().Count(),
        plan.Sources.Count(s => !s.Ready), backup, retention, plan.Warnings);
    private static void ValidateExistingMods(ModMigrationPlan plan, IReadOnlyDictionary<string, string> snapshot)
    {
        var originals = plan.Sources.ToDictionary(s => s.RelativePath, s => s.Sha512, StringComparer.OrdinalIgnoreCase);
        foreach (var file in snapshot)
            if ((file.Key.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || file.Key.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                && (!originals.TryGetValue(file.Key, out var expected) || expected != file.Value))
                throw new IOException("目标 mods 包含不属于本次源快照的模组，不能自动合并或覆盖：" + file.Key);
    }
    private static async Task VerifySourceAsync(ModMigrationPlan plan, CancellationToken ct) =>
        await VerifySnapshotAsync(plan.Request.SourceModsDirectory, plan.Sources.ToDictionary(s => s.RelativePath, s => s.Sha512, StringComparer.OrdinalIgnoreCase), ct);
    private static async Task VerifySnapshotAsync(string directory, IReadOnlyDictionary<string, string> expected, CancellationToken ct)
    {
        var current = await SnapshotAsync(directory, ct);
        if (current.Count != expected.Count || current.Any(p => !expected.TryGetValue(p.Key, out var hash) || hash != p.Value))
            throw new IOException("目录内容在预览后发生变化，请重新预览后再迁移：" + directory);
    }
    private static async Task<Dictionary<string, string>> SnapshotAsync(string directory, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ListFiles(directory)) result.Add(Path.GetRelativePath(directory, file), (await HashAsync(file, ct)).Sha512);
        return result;
    }
    private static async Task CopyTreeAsync(string source, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in ListFiles(source)) await CopyVerifiedAsync(file, Child(destination, Path.GetRelativePath(source, file)), (await HashAsync(file, ct)).Sha512, ct);
    }
    private static async Task CopyVerifiedAsync(string source, string destination, string expected, CancellationToken ct)
    {
        NoReparse(source); NoReparse(destination); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        bool created = false;
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            { created = true; await input.CopyToAsync(output, 81920, ct); }
            if ((await HashAsync(destination, ct)).Sha512 != expected) throw new IOException("复制校验失败，未发布新文件。");
        }
        catch { if (created) try { File.Delete(destination); } catch { } throw; }
    }
    internal static async Task<(string Sha512, string Sha1, long Length)> HashAsync(string path, CancellationToken ct)
    {
        NoReparse(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512); using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buffer = new byte[81920]; long length = 0; int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        { length += read; sha512.AppendData(buffer, 0, read); sha1.AppendData(buffer, 0, read); }
        return (Convert.ToHexString(sha512.GetHashAndReset()).ToLowerInvariant(), Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant(), length);
    }
    private static List<string> ListFiles(string directory)
    {
        NoReparse(directory); var files = new List<string>(); if (!Directory.Exists(directory)) return files;
        var pending = new Stack<string>(); pending.Push(directory); var directories = 0;
        while (pending.Count > 0)
        {
            if (++directories > 4096) throw new IOException("目录层级/数量超过迁移检查上限。");
            var current = pending.Pop(); NoReparse(current);
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                NoReparse(entry);
                if (Directory.Exists(entry)) pending.Push(entry);
                else { files.Add(entry); if (files.Count > 8192) throw new IOException("目录文件数量超过迁移检查上限。"); }
            }
        }
        return files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }
    private static ModMigrationRequest ValidateRequest(ModMigrationRequest request)
    {
        var source = Full(request.SourceModsDirectory); var target = Full(request.TargetModsDirectory);
        var retention = Full(request.RetentionDirectory); var backup = string.IsNullOrWhiteSpace(request.BackupDirectory) ? null : Full(request.BackupDirectory);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("源 mods 目录不存在。");
        if (Overlaps(source, target)) throw new InvalidOperationException("请使用独立的原 mods 救援/源目录；源和目标不能相同或互相包含。");
        if (Overlaps(retention, source) || Overlaps(retention, target) || backup != null && (Overlaps(backup, source) || Overlaps(backup, target) || Overlaps(backup, retention)))
            throw new InvalidOperationException("备份和保留目录必须独立于源/目标 mods，且不能互相包含。");
        var minecraftVersion = request.MinecraftVersion?.Trim() ?? "";
        var loaderVersion = request.LoaderVersion?.Trim() ?? "";
        if (!ModMigrationCompatibility.IsConcreteVersion(minecraftVersion) || !ModMigrationCompatibility.IsConcreteVersion(loaderVersion)
            || ModMigrationCompatibility.NormalizeLoader(request.Loader) is not "fabric" and not "quilt" and not "forge" and not "neoforge")
            throw new ArgumentException("请选择具体的 Minecraft、加载器家族和加载器构建版本。");
        foreach (var path in new[] { source, target, retention, backup }.OfType<string>()) NoReparse(path);
        return request with { SourceModsDirectory = source, TargetModsDirectory = target, RetentionDirectory = retention, BackupDirectory = backup,
            Loader = ModMigrationCompatibility.NormalizeLoader(request.Loader), MinecraftVersion = minecraftVersion, LoaderVersion = loaderVersion };
    }
    private static string Full(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("必须选择实际目录。");
        var path = Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (path.Length <= (Path.GetPathRoot(path)?.TrimEnd(Path.DirectorySeparatorChar).Length ?? 0)) throw new ArgumentException("不能使用磁盘根目录。");
        return path;
    }
    private static bool Overlaps(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
        || a.StartsWith(b.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || b.StartsWith(a.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static string Child(string parent, string relative)
    {
        if (Path.IsPathRooted(relative)) throw new InvalidDataException("文件路径不应为绝对路径。");
        var result = Path.GetFullPath(Path.Combine(parent, relative));
        if (!result.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件路径超出目标目录。");
        return result;
    }
    private static void NoReparse(string path)
    {
        var ancestors = new Stack<string>();
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current)) ancestors.Push(current);
        foreach (var current in ancestors)
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("迁移不跟随符号链接或目录联接：" + current);
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
        }
    }
    private static string UniqueDirectory(string parent, string prefix)
    { NoReparse(parent); Directory.CreateDirectory(parent); var path = Path.Combine(parent, prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
    private static void TryDeleteDirectory(string path) { try { Directory.Delete(path, true); } catch { } }
    private sealed class MigrationJournal
    {
        public MigrationJournal() { }
        public string Target { get; set; } = "";
        public string State { get; set; } = "";
        public Dictionary<string, string> OldSnapshot { get; set; } = new();
        public Dictionary<string, string> NewSnapshot { get; set; } = new();
    }
    private static void SaveJournal(string work, MigrationJournal journal)
    {
        var path = Path.Combine(work, "journal.json"); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        NoReparse(work); NoReparse(path);
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(stream, journal); stream.Flush(flushToDisk: true); }
        File.Move(temporary, path, overwrite: true);
    }
    /// <summary>Call before using a target after an interrupted commit. It never overwrites externally modified files.</summary>
    public static IReadOnlyList<string> RecoverPending(string targetModsDirectory)
    {
        var target = Full(targetModsDirectory); var gate = TargetLocks.GetOrAdd(target, _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        try { return RecoverPendingCore(target); }
        finally { gate.Release(); }
    }
    private static IReadOnlyList<string> RecoverPendingCore(string targetModsDirectory)
    {
        var target = Full(targetModsDirectory); NoReparse(target); var parent = Path.GetDirectoryName(target)!; var warnings = new List<string>();
        if (!Directory.Exists(parent)) return warnings;
        foreach (var work in Directory.EnumerateDirectories(parent, ".xcl-mod-migration-*"))
        {
            NoReparse(work); var journalPath = Path.Combine(work, "journal.json"); NoReparse(journalPath); if (!File.Exists(journalPath)) continue;
            if (new FileInfo(journalPath).Length > 4 * 1048576) throw new InvalidDataException("模组迁移日志异常，需人工恢复。");
            var journal = JsonSerializer.Deserialize<MigrationJournal>(File.ReadAllText(journalPath));
            if (journal == null || !target.Equals(journal.Target, StringComparison.OrdinalIgnoreCase) || journal.State is "Recovered" or "Committed") continue;
            if (journal.State is not "Prepared" and not "OldMoved") throw new InvalidDataException("迁移日志状态未知，原件和日志保持不变：" + work);
            var old = Path.Combine(work, "old-mods");
            NoReparse(old); NoReparse(Path.Combine(work, "new-mods"));
            if (!Directory.Exists(target) && Directory.Exists(old))
            {
                var oldSnapshot = SnapshotSync(old);
                if (!SameSnapshot(oldSnapshot, journal.OldSnapshot)) throw new IOException("救援 mods 的校验与迁移日志不一致，未自动发布：" + old);
                Directory.Move(old, target); journal.State = "Recovered"; SaveJournal(work, journal); warnings.Add("已恢复中断提交前的 mods 目录：" + target);
            }
            else if (Directory.Exists(target))
            {
                var snapshot = SnapshotSync(target);
                if (!SameSnapshot(snapshot, journal.NewSnapshot) && !SameSnapshot(snapshot, journal.OldSnapshot)) throw new IOException("中断后的 mods 已被外部修改，未自动覆盖。原件/日志保留于：" + work);
                journal.State = "Recovered"; SaveJournal(work, journal); warnings.Add("已核实中断迁移的目录；救援副本保留于：" + work);
            }
        }
        return warnings;
    }
    private static Dictionary<string, string> SnapshotSync(string directory) => ListFiles(directory).ToDictionary(f => Path.GetRelativePath(directory, f), f =>
    { using var input = File.OpenRead(f); return Convert.ToHexString(SHA512.HashData(input)).ToLowerInvariant(); }, StringComparer.OrdinalIgnoreCase);
    private static bool SameSnapshot(IReadOnlyDictionary<string, string> actual, IReadOnlyDictionary<string, string> expected) =>
        actual.Count == expected.Count && actual.All(p => expected.TryGetValue(p.Key, out var hash) && p.Value == hash);
}
