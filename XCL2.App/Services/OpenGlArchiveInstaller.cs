using System.IO;
using System.Security.Cryptography;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace XCL2.App.Services;

/// <summary>Recursively locates a matching PE, keeps sibling dependencies and never deletes the input archive.</summary>
internal static class OpenGlArchiveInstaller
{
    internal sealed record Result(string LibraryPath, IReadOnlyList<string> Files);
    private const long MaxEntryBytes = 512L * 1024 * 1024;
    private const long MaxExtractedBytes = 1536L * 1024 * 1024;

    internal static bool CanReusePackage(string path, OpenGlPackage package)
    {
        if (package.Sha256 is not { Length: 64 } || !File.Exists(path)) return false;
        ArchiveImportSafety.CheckLinks(path);
        if (package.Size > 0 && new FileInfo(path).Length != package.Size) return false;
        using var input = File.OpenRead(path);
        // One downloaded archive digest, never a launch-time scan of game files.
        if (!Convert.ToHexString(SHA256.HashData(input)).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        ValidateArchive(path);
        return true;
    }

    internal static void ValidateArchive(string path)
    {
        using var archive = ArchiveFactory.OpenArchive(path);
        var found = false; var count = 0;
        foreach (var entry in archive.Entries)
        {
            if (++count > 20000) throw new InvalidDataException("OpenGL 压缩包条目过多。");
            if (entry.Key is { } key)
            {
                ArchiveImportSafety.ValidateRelative(key.TrimEnd('/', '\\'));
                if (!entry.IsDirectory && IsOpenGlName(key.Replace('\\', '/'))) found = true;
            }
        }
        if (!found)
            throw new InvalidDataException("压缩包内没有找到 OpenGL DLL；请确认下载的是运行库包，而不是源码、符号或开发文件。");
    }

    internal static async Task<Result> InstallAsync(string archivePath, string target, string architecture,
        CancellationToken ct, IProgress<ProgressInfo>? progress = null)
    {
        var machine = OpenGlPackagePolicy.MachineArchitecture(architecture);
        ArchiveImportSafety.CheckLinks(target);
        Directory.CreateDirectory(target);
        var staging = Path.Combine(target, ".xcl-opengl-extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            // Solid 7z files must be read sequentially. Retain their directory
            // structure, then search all extracted descendants, not just the root.
            await Task.Run(async () =>
            {
                using var archive = ArchiveFactory.OpenArchive(archivePath);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total = 0; var count = 0;
                var buffer = new byte[64 * 1024];
                async Task ExtractEntryAsync(IEntry entry, Func<Stream> open)
                {
                    ct.ThrowIfCancellationRequested();
                    if (++count > 20000) throw new InvalidDataException("OpenGL 压缩包条目过多。");
                    if (entry.Key is not { } key) return;
                    var path = ArchiveImportSafety.Resolve(staging, key.Replace('\\', '/'));
                    if (entry.IsDirectory || !key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return;
                    if (!seen.Add(path)) throw new InvalidDataException("压缩包包含重复的 DLL 路径：" + key);
                    if (entry.Size < 0 || entry.Size > MaxEntryBytes) throw new InvalidDataException("DLL 大小超出解压上限：" + key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var input = open();
                    await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    long written = 0; int read;
                    while ((read = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        written += read; total += read;
                        if (written > MaxEntryBytes || total > MaxExtractedBytes || entry.Size > 0 && written > entry.Size)
                            throw new InvalidDataException("OpenGL 压缩包解压数据超出上限。");
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                    if (written == 0 || entry.Size > 0 && written != entry.Size) throw new InvalidDataException("DLL 解压不完整：" + key);
                    progress?.Report(new("解压 OpenGL 运行库", count, 0, key));
                }
                if (archive.Type == ArchiveType.SevenZip)
                {
                    using var reader = archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry()) await ExtractEntryAsync(reader.Entry, reader.OpenEntryStream);
                }
                else if (archive.Type == ArchiveType.Zip)
                {
                    foreach (var entry in archive.Entries) await ExtractEntryAsync(entry, entry.OpenEntryStream);
                }
                else throw new InvalidDataException("请选择 ZIP 或 7z 格式的 OpenGL 运行库包。");
            }, ct).ConfigureAwait(false);
            var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            var candidates = files.Where(path => IsOpenGlName(path) && JavaExecutableArchitecture.TryReadArchitecture(path) == machine).ToArray();
            if (candidates.Length == 0)
                throw new InvalidDataException($"已检查压缩包全部目录，没有找到匹配 {architecture} 的 OpenGL DLL；压缩包已保留。");
            if (candidates.Length > 1)
                throw new InvalidDataException("压缩包含有多个同架构的 OpenGL 实现，无法替你确定应使用哪套。请选择明确的运行库包；压缩包已保留。");
            var selected = candidates[0];
            // A matching architecture subtree bounds dependency collection, while
            // root-only packages naturally use the whole extraction directory.
            var scope = FindArchitectureScope(selected, staging, architecture);
            var dependencies = files.Where(path => path.StartsWith(scope + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && JavaExecutableArchitecture.TryReadArchitecture(path) == machine).ToArray();
            if (dependencies.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
                throw new InvalidDataException("同一运行库包内存在同名 DLL，已停止以避免混用不同实现；压缩包已保留。");
            // Publish a complete set to its own package directory. Do not overwrite
            // files beside javaw.exe or mix DLLs with an earlier Mesa installation.
            var packageName = Path.GetFileNameWithoutExtension(archivePath);
            var destination = ArchiveImportSafety.Resolve(target, packageName + "/" + OpenGlPackagePolicy.NormalizeArchitecture(architecture));
            using var ownership = await DownloadTargetLock.AcquireAsync(destination + ".package", ct);
            var ready = Path.Combine(staging, ".ready");
            Directory.CreateDirectory(ready);
            foreach (var path in dependencies)
            {
                ct.ThrowIfCancellationRequested();
                File.Copy(path, Path.Combine(ready, Path.GetFileName(path)), overwrite: false);
            }
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            ArchiveImportSafety.CheckLinks(destination);
            // Retain prior output instead of deleting a user's customized DLL set.
            if (Directory.Exists(destination)) destination += "-" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(ready, destination);
            return new(Path.Combine(destination, Path.GetFileName(selected)), dependencies.Select(path => Path.Combine(destination, Path.GetFileName(path))).ToArray());
        }
        finally
        {
            // Only our disposable extraction workspace is cleaned; archives live
            // outside it and survive success, failure and cancellation.
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsOpenGlName(string path) => Path.GetFileName(path).Equals("opengl32.dll", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).Equals("opengl.dll", StringComparison.OrdinalIgnoreCase);

    private static string FindArchitectureScope(string selected, string root, string architecture)
    {
        var normalized = OpenGlPackagePolicy.NormalizeArchitecture(architecture);
        for (var parent = Path.GetDirectoryName(selected); parent != null && parent.Length > root.Length; parent = Path.GetDirectoryName(parent))
        {
            var name = Path.GetFileName(parent).ToLowerInvariant();
            if (normalized == "x64" && name is "x64" or "amd64" or "x86_64" or "win64" ||
                normalized == "x86" && name is "x86" or "i386" or "win32" ||
                normalized == "arm64" && name is "arm64" or "aarch64") return parent;
        }
        return root;
    }
}
