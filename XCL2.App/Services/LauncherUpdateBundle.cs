using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace XCL2.App.Services;

internal static class LauncherUpdateBundle
{
    internal static void ValidateRelease(LauncherUpdateManifest manifest, Architecture architecture, Version releaseVersion)
    {
        manifest.Validate();
        if (manifest.Architecture != LauncherUpdateManifest.ArchitectureName(architecture)
            || LauncherUpdatePolicy.ParseReleaseVersion(manifest.Version, true)?.Core != LauncherUpdatePolicy.ExtractVersion(releaseVersion.ToString()))
            throw new InvalidDataException("更新清单的版本或架构与所选发布不一致。");
    }

    internal static void VerifyLegacyDependencies(LauncherUpdateManifest manifest, string currentPath,
        LauncherUpdateMetadata executableMetadata, Architecture architecture, Version releaseVersion, CancellationToken ct = default)
    {
        ValidateRelease(manifest, architecture, releaseVersion);
        var entry = manifest.Files.Single(file => file.Path.Equals(manifest.EntryPoint, StringComparison.OrdinalIgnoreCase));
        if (entry.Size != executableMetadata.Size || !entry.Sha256.Equals(executableMetadata.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("旧格式 EXE 与官方依赖清单不匹配，请使用完整更新包。");
        var root = Path.GetDirectoryName(Path.GetFullPath(currentPath))!;
        foreach (var file in manifest.Files.Where(file => !file.Path.Equals(manifest.EntryPoint, StringComparison.OrdinalIgnoreCase)))
        {
            var installed = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
            RejectLinks(installed);
            try { LauncherUpdateManifest.VerifyFile(installed, file, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new InvalidDataException("现有依赖与新版不一致，不能只替换 EXE；请使用完整更新包。", ex); }
        }
    }

    internal static async Task<LauncherUpdatePlan> PrepareAsync(string archivePath, string currentPath,
        LauncherUpdateMetadata metadata, Architecture architecture, Version releaseVersion, string logPath,
        string transactionDirectory, bool guestSession, CancellationToken ct = default)
    {
        currentPath = Path.GetFullPath(currentPath);
        if (!File.Exists(currentPath) || LauncherRestartCommand.IsDotnetHost(currentPath))
            throw new InvalidOperationException("当前不是可替换的启动器 EXE，请使用完整发布包手动更新。");
        RejectLinks(currentPath);
        LauncherUpdateManifest.VerifyFile(archivePath, new("download.zip", metadata.Size, metadata.Sha256), ct);
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > LauncherUpdateManifest.MaximumFiles * 2 + 1)
            throw new InvalidDataException("更新包条目过多。");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName.TrimEnd('/');
            LauncherUpdateManifest.ValidateRelativePath(path);
            var unixKind = (entry.ExternalAttributes >> 16) & 0xf000;
            if (unixKind is not (0 or 0x8000 or 0x4000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新包不能包含符号链接或特殊文件。");
            if (entry.FullName.EndsWith('/')) continue;
            if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("更新包包含重复文件路径。");
        }
        if (!entries.TryGetValue(LauncherUpdateManifest.FileName, out var manifestEntry)
            || manifestEntry.Length > LauncherUpdateManifest.MaximumManifestBytes)
            throw new InvalidDataException("完整更新包缺少有效的根目录清单。");
        byte[] manifestBytes;
        await using (var source = manifestEntry.Open())
        using (var buffer = new MemoryStream())
        {
            await CopyBoundedAsync(source, buffer, manifestEntry.Length, ct);
            manifestBytes = buffer.ToArray();
        }
        var manifest = LauncherUpdateManifest.Read(manifestBytes);
        ValidateRelease(manifest, architecture, releaseVersion);
        if (entries.Count != manifest.Files.Count + 1 || manifest.Files.Any(file => !entries.ContainsKey(file.Path)))
            throw new InvalidDataException("更新包文件列表与清单不一致。");
        var root = Path.GetDirectoryName(currentPath)!;
        var requiredSpace = manifest.Files.Sum(file => file.Size);
        foreach (var file in manifest.Files)
        {
            var target = file.Path.Equals(manifest.EntryPoint, StringComparison.OrdinalIgnoreCase)
                ? currentPath : Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
            RejectLinks(target);
            if (File.Exists(target)) requiredSpace = checked(requiredSpace + new FileInfo(target).Length);
        }
        var driveRoot = Path.GetPathRoot(root);
        if (driveRoot != null && new DriveInfo(driveRoot).AvailableFreeSpace < requiredSpace + 64L * 1024 * 1024)
            throw new IOException("安装磁盘空间不足，无法同时暂存更新和完成故障恢复；当前版本保持不变。");
        var id = Guid.NewGuid().ToString("N");
        var staging = Path.Combine(root, ".xcl2-update-" + id);
        var backup = Path.Combine(root, ".xcl2-backup-" + id);
        var failed = Path.Combine(root, ".xcl2-failed-" + id);
        var restore = Path.Combine(root, ".xcl2-restore-" + id);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<LauncherUpdateFilePlan>();
        try
        {
            Directory.CreateDirectory(staging);
            // Apply the executable last so a transaction failure cannot expose it before its dependencies.
            foreach (var file in manifest.Files.OrderBy(file => file.Path.Equals(manifest.EntryPoint, StringComparison.OrdinalIgnoreCase)))
            {
                ct.ThrowIfCancellationRequested();
                var relative = file.Path.Replace('/', Path.DirectorySeparatorChar);
                var target = file.Path.Equals(manifest.EntryPoint, StringComparison.OrdinalIgnoreCase)
                    ? currentPath : Path.Combine(root, relative);
                if (!targets.Add(target) || Directory.Exists(target)) throw new InvalidDataException("安装目标存在文件或目录冲突。");
                RejectLinks(target);
                var staged = Path.Combine(staging, relative);
                // PowerShell 5.1 uses .NET Framework path handling; reject an unusable plan before closing the app.
                if (new[] { target, staged, Path.Combine(backup, relative), Path.Combine(restore, relative), Path.Combine(failed, relative) }.Any(path => path.Length >= 248))
                    throw new PathTooLongException("安装路径过长，请将启动器移到较短的目录后重试更新。");
                var entry = entries[file.Path];
                if (entry.Length != file.Size) throw new InvalidDataException("更新文件展开大小与清单不一致。");
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                await using (var source = entry.Open())
                await using (var destination = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { await CopyBoundedAsync(source, destination, file.Size, ct); destination.Flush(flushToDisk: true); }
                LauncherUpdateManifest.VerifyFile(staged, file, ct);
                string? originalHash = null;
                if (File.Exists(target))
                {
                    using var original = File.OpenRead(target);
                    originalHash = LauncherUpdateManifest.ComputeHash(original, ct);
                }
                files.Add(new(target, staged, Path.Combine(backup, relative), Path.Combine(restore, relative),
                    Path.Combine(failed, relative), file.Size, file.Sha256, originalHash));
            }
            var executable = files.Single(file => file.TargetPath.Equals(currentPath, StringComparison.OrdinalIgnoreCase));
            LauncherUpdatePackage.Verify(executable.StagePath, new(executable.ExpectedSize, executable.Sha256), architecture, ct);
            using var parent = Process.GetCurrentProcess();
            return new(currentPath, executable.StagePath, executable.BackupPath, executable.FailedPath,
                executable.RestorePath, logPath, Path.Combine(transactionDirectory, "updater-ready"),
                Path.Combine(transactionDirectory, "updater-abort"), Path.Combine(root, ".xcl2-authorize-" + id),
                Guid.NewGuid().ToString("N"), executable.ExpectedSize, executable.Sha256, executable.OriginalSha256!,
                Environment.ProcessId, parent.StartTime.ToUniversalTime().Ticks,
                architecture switch { Architecture.X64 => (ushort)0x8664, Architecture.X86 => (ushort)0x014c, _ => (ushort)0xaa64 },
                files.ToArray(), staging, manifest.StartupProbe ? Path.Combine(transactionDirectory, "startup-ready") : null,
                Path.GetFileName(transactionDirectory), guestSession);
        }
        catch { try { Directory.Delete(staging, recursive: true); } catch { } throw; }
    }

    internal static void RejectLinks(string path)
    {
        for (string? cursor = Path.GetFullPath(path); cursor != null; cursor = Path.GetDirectoryName(cursor))
        {
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("更新路径中存在重解析点或符号链接，未修改安装文件。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream target, long expectedSize, CancellationToken ct)
    {
        var buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, ct)) != 0)
        {
            total = checked(total + count);
            if (total > expectedSize) throw new InvalidDataException("更新文件解压大小超过清单声明。");
            await target.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        if (total != expectedSize) throw new InvalidDataException("更新文件不完整。");
    }
}
