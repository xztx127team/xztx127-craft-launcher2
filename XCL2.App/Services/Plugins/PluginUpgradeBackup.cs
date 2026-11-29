using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Services.Plugins;

/// <summary>Verified backup of installation, configuration and persistent data; never executable runtime copies.</summary>
internal static class PluginUpgradeBackup
{
    private const string LayoutFileName = "backup-layout.json";
    private static readonly string SandboxStatePath = Path.Combine("sandbox", "state");
    private const long MaximumBytes = 4L * 1024 * 1024 * 1024;

    private static bool IsSandboxTemporaryPath(string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/');
        return parts.Length >= 4 && parts[0] == "sandbox" && parts[1] == "state" &&
            parts[3].Equals("temp", StringComparison.OrdinalIgnoreCase);
    }

    private static void Move(string source, string target)
    {
        WorldArchiveService.RejectLinks(source); WorldArchiveService.RejectLinks(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Directory.Exists(source)) Directory.Move(source, target); else File.Move(source, target);
    }

    internal static void Restore(string backup, string pluginRoot, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        WorldArchiveService.RejectLinks(backup);
        var staging = Path.Combine(pluginRoot, "staging", "restore-" + Guid.NewGuid().ToString("N"));
        var rollback = staging + "-old";
        WorldArchiveService.RejectLinks(staging); WorldArchiveService.RejectLinks(rollback);
        Directory.CreateDirectory(staging); Directory.CreateDirectory(rollback);
        var moved = new List<string>(); var installed = new List<string>();
        var preserveRecovery = false;
        var restoreSandboxState = false;
        var restoreBroker = false;
        try
        {
            using (var zip = ZipFile.OpenRead(backup))
            {
                var index = zip.GetEntry("backup-sha256.json") ?? throw new InvalidDataException("不是 XCL2 插件备份。");
                if (index.Length > 16 * 1024 * 1024 || zip.Entries.Count > 100001) throw new InvalidDataException("备份清单过大。");
                using var manifest = index.Open();
                var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(manifest) ?? throw new InvalidDataException("备份清单为空。");
                if (zip.Entries.Count != hashes.Count + 1) throw new InvalidDataException("备份包含未校验文件。");
                long size = 0;
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in hashes)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = pair.Key;
                    if (name.Contains('\\') || name.Contains(':') || name.StartsWith('/') || name.Split('/').Any(p => p is "." or ".." or "") ||
                        !(name.StartsWith("installed/", StringComparison.Ordinal) || name.StartsWith("config/", StringComparison.Ordinal) || name.StartsWith("data/", StringComparison.Ordinal) ||
                          name.StartsWith("broker/", StringComparison.Ordinal) || name.StartsWith("sandbox/state/", StringComparison.Ordinal) || name is "plugins-state.json" or LayoutFileName) ||
                        IsSandboxTemporaryPath(name) || !names.Add(name) || name.Split('/').Length > 65)
                        throw new InvalidDataException("备份包含不允许的路径。");
                    var entry = zip.GetEntry(name) ?? throw new InvalidDataException("备份缺少文件。");
                    if (name == LayoutFileName && entry.Length > 4096) throw new InvalidDataException("备份布局声明过大。");
                    size = checked(size + entry.Length);
                    if (size > MaximumBytes || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                        (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("备份过大或含链接。");
                    var target = ArchiveImportSafety.Resolve(staging, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var input = entry.Open();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    if (!string.Equals(CopyAndHash(input, output, ct, entry.Length), pair.Value, StringComparison.Ordinal))
                        throw new InvalidDataException("备份校验失败，未恢复任何文件。");
                    output.Flush(true);
                }
            }
            var layoutPath = Path.Combine(staging, LayoutFileName);
            if (File.Exists(layoutPath))
            {
                using var layout = JsonDocument.Parse(File.ReadAllBytes(layoutPath));
                if (layout.RootElement.ValueKind != JsonValueKind.Object ||
                    !layout.RootElement.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version is not (2 or 3) ||
                    !layout.RootElement.TryGetProperty("sandboxStateIncluded", out var state) || state.ValueKind != JsonValueKind.True)
                    throw new InvalidDataException("不支持的插件备份布局。");
                restoreSandboxState = true;
                if (version == 3)
                {
                    if (!layout.RootElement.TryGetProperty("brokerIncluded", out var broker) || broker.ValueKind != JsonValueKind.True)
                        throw new InvalidDataException("不支持的插件备份布局。");
                    restoreBroker = true;
                }
            }
            if (!restoreSandboxState && Directory.Exists(Path.Combine(staging, SandboxStatePath)) ||
                !restoreBroker && Directory.Exists(Path.Combine(staging, "broker")))
                throw new InvalidDataException("受保护数据缺少已校验的备份布局声明。");

            // Old backups did not capture broker/state. Keep those live trees intact;
            // explicit schema flags also distinguish a genuinely empty snapshot.
            var roots = new List<string> { "installed", "config" };
            if (restoreSandboxState) roots.Add(SandboxStatePath);
            if (restoreBroker) roots.Add("broker");
            roots.AddRange(new[] { "data", "plugins-state.json" });
            ct.ThrowIfCancellationRequested();
            // Once replacement starts, finish or roll back the whole transaction.
            // Cancellation may stop extraction, never leave half of a snapshot live.
            foreach (var name in roots)
            {
                var current = Path.Combine(pluginRoot, name); WorldArchiveService.RejectLinks(current);
                if (Directory.Exists(current) || File.Exists(current)) { Move(current, Path.Combine(rollback, name)); moved.Add(name); }
                var next = Path.Combine(staging, name);
                if (Directory.Exists(next) || File.Exists(next)) { Move(next, current); installed.Add(name); }
            }
            // ZIP restores content, not ACLs. Workspace preparation reapplies the
            // package-specific state ACL and host-only broker ACL before execution.
        }
        catch (Exception failure)
        {
            var failures = new List<Exception> { failure };
            foreach (var name in installed.AsEnumerable().Reverse())
            {
                try
                {
                    // Move the failed replacement aside; do not destroy either version
                    // until all previous roots have been put back successfully.
                    Move(Path.Combine(pluginRoot, name), Path.Combine(staging, "failed-new", name));
                }
                catch (Exception rollbackError) { failures.Add(rollbackError); }
            }
            foreach (var name in moved.AsEnumerable().Reverse())
            {
                try { Move(Path.Combine(rollback, name), Path.Combine(pluginRoot, name)); }
                catch (Exception rollbackError) { failures.Add(rollbackError); }
            }
            if (failures.Count > 1)
            {
                preserveRecovery = true;
                throw new IOException(string.Format(Loc.T("Str_Plugin_RestoreRollbackFailed",
                    "恢复未完成，自动回滚也未完全完成。已保留恢复文件用于重试：{0}"), staging + " / " + rollback), new AggregateException(failures));
            }
            throw;
        }
        finally
        {
            if (!preserveRecovery) { TryDelete(staging); TryDelete(rollback); }
        }
    }

    internal static string Create(string pluginRoot, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.Combine(pluginRoot, "backups"); WorldArchiveService.RejectLinks(directory); Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, $"plugins-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
        var temporary = target + ".tmp";
        try
        {
            var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal); long bytes = 0; var directories = 0;
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                var layout = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 3, sandboxStateIncluded = true, brokerIncluded = true });
                hashes.Add(LayoutFileName, Convert.ToHexString(SHA256.HashData(layout))); bytes += layout.Length;
                using (var output = zip.CreateEntry(LayoutFileName, CompressionLevel.Fastest).Open()) output.Write(layout);
                void Add(string file)
                {
                    ct.ThrowIfCancellationRequested(); WorldArchiveService.RejectLinks(file);
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    bytes = checked(bytes + input.Length);
                    if (bytes > MaximumBytes || hashes.Count >= 100000) throw BackupBounds();
                    var relative = Path.GetRelativePath(pluginRoot, file).Replace('\\', '/');
                    _ = ArchiveImportSafety.ValidateRelative(relative);
                    if (relative.Split('/').Length > 65) throw BackupBounds();
                    using var output = zip.CreateEntry(relative, CompressionLevel.Fastest).Open();
                    hashes.Add(relative, CopyAndHash(input, output, ct, input.Length));
                }
                void Walk(string dir, int depth = 1)
                {
                    ct.ThrowIfCancellationRequested(); WorldArchiveService.RejectLinks(dir);
                    if (depth > 64 || ++directories > 100000) throw BackupBounds();
                    foreach (var file in Directory.EnumerateFiles(dir))
                        if (!IsSandboxTemporaryPath(Path.GetRelativePath(pluginRoot, file))) Add(file);
                    foreach (var child in Directory.EnumerateDirectories(dir))
                        if (!IsSandboxTemporaryPath(Path.GetRelativePath(pluginRoot, child))) Walk(child, depth + 1);
                }
                foreach (var name in new[] { "installed", "config", "data", "broker", SandboxStatePath })
                { var dir = Path.Combine(pluginRoot, name); if (Directory.Exists(dir)) Walk(dir, name == SandboxStatePath ? 2 : 1); }
                var state = Path.Combine(pluginRoot, "plugins-state.json"); if (File.Exists(state)) Add(state);
                var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(hashes);
                if (manifestBytes.Length > 16 * 1024 * 1024) throw new IOException("插件备份校验清单超过 16 MiB；未修改插件。");
                using var manifest = zip.CreateEntry("backup-sha256.json").Open(); manifest.Write(manifestBytes);
            }
            using (var verify = ZipFile.OpenRead(temporary))
                foreach (var pair in hashes)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = verify.GetEntry(pair.Key)!; using var stream = entry.Open();
                    if (CopyAndHash(stream, Stream.Null, ct, entry.Length) != pair.Value) throw new IOException("备份校验失败，未修改插件。");
                }
            ct.ThrowIfCancellationRequested();
            using (var flush = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.None)) flush.Flush(true);
            File.Move(temporary, target); return target;
        }
        finally { TryDelete(temporary); }
    }

    private static string CopyAndHash(Stream input, Stream output, CancellationToken ct, long expectedLength)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920]; long total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length); if (read == 0) break;
            total = checked(total + read);
            if (total > expectedLength) throw new InvalidDataException("备份文件大小已改变。");
            hash.AppendData(buffer, 0, read); output.Write(buffer, 0, read);
        }
        if (total != expectedLength) throw new InvalidDataException("备份文件不完整。");
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static IOException BackupBounds() => new(Loc.T("Str_Plugin_BackupBounds",
        "插件备份超过 4 GiB、10 万文件或 64 层目录上限；原文件未修改。"));
    private static void TryDelete(string path)
    {
        // Cleanup must not turn a committed restore into a false failure or hide
        // the original error. A surviving staging entry is safe to clean later.
        try { if (Directory.Exists(path)) Directory.Delete(path, true); else if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
