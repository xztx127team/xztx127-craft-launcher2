using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Matches the installer's storage model: artifact JARs are cached, legacy classifiers are extracted.</summary>
internal static class GraphicsDependencyPolicy
{
    internal sealed record DependencyInspection(IReadOnlyList<string> MissingDependencies,
        IReadOnlyList<string> UnverifiedDependencies, int VerifiedNativeClassifiers, int ComparedNativeClassifiers = 0);

    internal static IReadOnlyList<string> Check(string libraryRoot, string extractedNatives,
        IEnumerable<LibraryEntry> libraries, string architecture, Func<LibraryEntry, string>? resolveLibrary = null, CancellationToken cancellationToken = default)
        => Inspect(libraryRoot, extractedNatives, libraries, architecture, resolveLibrary, cancellationToken).MissingDependencies;

    internal static DependencyInspection Inspect(string libraryRoot, string extractedNatives,
        IEnumerable<LibraryEntry> libraries, string architecture, Func<LibraryEntry, string>? resolveLibrary = null,
        CancellationToken cancellationToken = default, DependencyInspection? nativeInspection = null, bool strict = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var missing = new List<string>();
        var unverified = new List<string>();
        var selected = libraries.Where(l => l.Name.StartsWith("org.lwjgl:", StringComparison.OrdinalIgnoreCase) &&
            l.IsApplicableToCurrentOs(architecture)).ToArray();
        foreach (var lib in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifact = lib.Downloads?.Artifact;
            var relative = string.IsNullOrWhiteSpace(artifact?.Path) ? lib.GetMavenPath() : artifact.Path;
            if (string.IsNullOrWhiteSpace(relative) || lib.Natives?.Count > 0 && artifact == null) continue;
            try
            {
                var path = resolveLibrary?.Invoke(lib) ?? ArchiveImportSafety.Resolve(libraryRoot, relative);
                ArchiveImportSafety.CheckLinks(path);
                var attributes = File.GetAttributes(path);
                var file = new FileInfo(path);
                if ((attributes & FileAttributes.Directory) != 0 || file.Length == 0)
                { missing.Add(lib.Name + "（依赖文件为空或位置被目录占用）"); continue; }
                if (artifact?.Size is > 0 && file.Length != artifact.Size)
                {
                    if (!strict && RequiredFileProbe.IsUsable(path, inspectArchive: true))
                        unverified.Add(lib.Name + "（现有 JAR 可读取，但大小与元数据不同，可能经过兼容性替换）");
                    else missing.Add(lib.Name + "（大小与元数据不一致）");
                    continue;
                }
                if (strict && !string.IsNullOrWhiteSpace(artifact?.Sha1))
                {
                    var hash = artifact!.Sha1;
                    if (hash.Length != 40 || !hash.All(Uri.IsHexDigit))
                    { unverified.Add(lib.Name + "（SHA-1 元数据无效，现有文件未判为缺失）"); continue; }
                    if (!Convert.ToHexString(HashFile(path, HashAlgorithmName.SHA1, cancellationToken)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                        missing.Add(lib.Name + "（SHA-1 校验失败）");
                }
            }
            catch (FileNotFoundException) { missing.Add(lib.Name + "（依赖文件缺失）"); }
            catch (DirectoryNotFoundException) { missing.Add(lib.Name + "（依赖文件缺失）"); }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { unverified.Add(lib.Name + "（无法完成读取检查：" + ex.Message + "）"); }
        }
        var natives = nativeInspection ?? InspectNativeClassifiers(libraryRoot, extractedNatives, selected, architecture, resolveLibrary, cancellationToken, strict);
        missing.AddRange(natives.MissingDependencies);
        return natives with { MissingDependencies = missing, UnverifiedDependencies = natives.UnverifiedDependencies.Concat(unverified).ToArray() };
    }

    // Native resolution uses the same checker for all declared native classifiers (including
    // jinput/twitch), while the graphics report passes only its LWJGL subset.
    internal static DependencyInspection InspectNativeClassifiers(string libraryRoot, string extractedNatives,
        IEnumerable<LibraryEntry> libraries, string architecture, Func<LibraryEntry, string>? resolveLibrary = null,
        CancellationToken cancellationToken = default, bool strict = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var missing = new List<string>();
        var unverified = new List<string>();
        var verifiedClassifiers = 0;
        var comparedClassifiers = 0;
        var selected = libraries.Where(l => l.IsApplicableToCurrentOs(architecture));
        // All classifiers use the same selected directory. Avoid re-enumerating every
        // DLL for every library in a large profile.
        NativeDirectoryPolicy.DirectoryInspection? inspectedDirectory = null;
        // Older installers discard classifier archives after extraction. A single DLL proves only
        // presence/architecture, never that all declared native files survived extraction.
        foreach (var lib in selected.Where(l => l.Natives?.ContainsKey("windows") == true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ArchiveImportSafety.CheckLinks(extractedNatives);
                var directory = inspectedDirectory ??= NativeDirectoryPolicy.Inspect(extractedNatives, architecture);
                if (!directory.HasCompatibleDll && directory.HasUnverifiedFiles)
                { unverified.AddRange(directory.Warnings); continue; }
                if (!directory.HasCompatibleDll)
                {
                    missing.Add(lib.Name + "：解压后的图形本机库缺失或与 Java 架构不匹配（" + architecture + "）");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(lib.Natives!["windows"]))
                { unverified.Add(lib.Name + "：Windows 本机库分类器名称为空，无法核对完整性。"); continue; }
                var key = lib.Natives!["windows"].Replace("${arch}", architecture is "x86" or "arm" ? "32" : "64");
                var native = lib.Downloads?.Classifiers?.GetValueOrDefault(key);
                var classifier = new LibraryEntry { Name = string.Join(":", lib.Name.Split('@', 2)[0].Split(':').Take(3)) + ":" + key };
                // Old launcher metadata may only retain Maven coordinates and a natives
                // mapping. The classifier JAR can still be in the shared cache.
                native ??= new DownloadArtifact { Path = classifier.GetMavenPath() };
                classifier.Downloads = new LibraryDownloads { Artifact = native };
                var relative = string.IsNullOrWhiteSpace(native.Path) ? classifier.GetMavenPath() : native.Path;
                if (string.IsNullOrWhiteSpace(relative))
                { unverified.Add(lib.Name + "：未声明可定位的本机库归档，现有 DLL 完整性未验证。"); continue; }
                ArchiveImportSafety.ValidateRelative(relative);
                var archivePath = resolveLibrary?.Invoke(classifier) ?? ArchiveImportSafety.Resolve(libraryRoot, relative!);
                ArchiveImportSafety.CheckLinks(archivePath);
                if (!File.Exists(archivePath))
                {
                    unverified.Add(lib.Name + "：安装时的本机库归档未保留，无法核对全部 DLL；仅确认存在匹配架构的 DLL。可继续尝试，出现问题后补全依赖。");
                    continue;
                }
                try { ValidateArchiveFile(archivePath, native, cancellationToken, strict); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    unverified.Add(lib.Name + "：现有 DLL 已找到，但用于比对的归档未能验证，不能据此判定 DLL 缺失：" + error.Message);
                    continue;
                }
                using var archive = OpenClassifier(archivePath);
                if (archive.Entries.Count > 4096) throw new InvalidDataException("本机库归档条目超过检查上限");
                ArchiveImportSafety.ValidateArchive(archive, extractedNatives);
                var dlls = archive.Entries.Where(e => !e.FullName.StartsWith("META-INF", StringComparison.OrdinalIgnoreCase) &&
                    e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    !(lib.Extract?.Exclude?.Any(prefix => e.FullName.StartsWith(prefix, StringComparison.Ordinal)) ?? false)).ToArray();
                if (dlls.Length == 0) throw new InvalidDataException("本机库归档未包含 DLL");
                comparedClassifiers++;
                long total = 0;
                var hasMatchingArchitecture = false;
                var hasUnknownArchitecture = false;
                var requiredNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in dlls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    total = checked(total + entry.Length);
                    if (entry.Length > 128 * 1024 * 1024 || total > 256 * 1024 * 1024)
                        throw new InvalidDataException("本机库解压数据超过检查上限");
                    // LWJGL 2/JInput classifier JARs can contain both 32-bit and 64-bit
                    // DLLs. Other launchers may extract only the architecture being used.
                    // Inspect the archive's PE header before requiring its extracted file.
                    var declaredArchitecture = ReadNativeArchitecture(entry, cancellationToken);
                    if (declaredArchitecture != null && declaredArchitecture != architecture) continue;
                    if (!requiredNames.Add(entry.Name))
                        throw new InvalidDataException("本机库归档包含同架构的重复 DLL 文件名，无法确定解压结果");
                    var target = ArchiveImportSafety.Resolve(extractedNatives, entry.Name);
                    try
                    {
                        if ((File.GetAttributes(target) & FileAttributes.Directory) != 0 || new FileInfo(target).Length == 0)
                            throw new NativeRuntimeMismatchException("DLL 为空或位置被目录占用：" + entry.Name);
                        if (new FileInfo(target).Length != entry.Length)
                        {
                            if (strict || JavaExecutableArchitecture.TryReadArchitecture(target) != architecture)
                                throw new NativeRuntimeMismatchException("DLL 大小或架构与归档不一致：" + entry.Name);
                            unverified.Add(lib.Name + "：现有 " + entry.Name + " 匹配 Java 架构，但大小与归档不同，可能是兼容性替换；完整性未验证。");
                        }
                    }
                    catch (FileNotFoundException) { throw new NativeRuntimeMismatchException("DLL 缺失：" + entry.Name); }
                    catch (DirectoryNotFoundException) { throw new NativeRuntimeMismatchException("DLL 缺失：" + entry.Name); }
                    if (strict && !HashEntry(entry, cancellationToken).AsSpan().SequenceEqual(HashFile(target, HashAlgorithmName.SHA256, cancellationToken)))
                        throw new NativeRuntimeMismatchException("DLL 与安装归档不一致：" + entry.Name);
                    var actualArchitecture = JavaExecutableArchitecture.TryReadArchitecture(target);
                    if (actualArchitecture != null && actualArchitecture != architecture)
                        throw new NativeRuntimeMismatchException("DLL 与 Java 架构不匹配：" + entry.Name);
                    hasMatchingArchitecture |= actualArchitecture == architecture;
                    hasUnknownArchitecture |= actualArchitecture == null || declaredArchitecture == null;
                }
                if (!hasMatchingArchitecture && !hasUnknownArchitecture) throw new NativeRuntimeMismatchException("归档中的 DLL 均不匹配 Java 架构 " + architecture);
                if (hasUnknownArchitecture)
                    unverified.Add(lib.Name + "：存在未能识别架构的 DLL，不能据此判定文件缺失。");
                if (strict && (string.IsNullOrWhiteSpace(native.Sha1) || native.Sha1.Length != 40 || !native.Sha1.All(Uri.IsHexDigit)))
                    unverified.Add(lib.Name + "：全部 DLL 与缓存归档一致，但元数据没有归档摘要，无法验证归档来源完整性。");
                else if (strict) verifiedClassifiers++;
            }
            catch (NativeRuntimeMismatchException ex) { missing.Add(lib.Name + "：本机库文件不完整：" + ex.Message); }
            catch (ClassifierUnavailableException ex) { unverified.Add(lib.Name + "：本机库比对归档不可读，现有 DLL 尚未验证：" + ex.Message); }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
            { unverified.Add(lib.Name + "：本机库检查未完成，不能据此判定文件缺失：" + ex.Message); }
        }
        return new(missing, unverified, verifiedClassifiers, comparedClassifiers);
    }

    private sealed class NativeRuntimeMismatchException : IOException
    { internal NativeRuntimeMismatchException(string message) : base(message) { } }
    private sealed class ClassifierUnavailableException : IOException
    { internal ClassifierUnavailableException(string message, Exception inner) : base(message, inner) { } }
    private static ZipArchive OpenClassifier(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { throw new ClassifierUnavailableException(ex.Message, ex); }
    }

    internal static string? ReadNativeArchitecture(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        // PE headers are tiny; never inflate a complete DLL merely to determine its
        // machine type. A malformed/unrecognized header remains an unverified file.
        if (entry.Length < 64) return null;
        using var stream = entry.Open();
        var header = new byte[64];
        stream.ReadExactly(header);
        if (BitConverter.ToUInt16(header, 0) != 0x5a4d) return null;
        var offset = BitConverter.ToUInt32(header, 0x3c);
        if (offset < 64 || offset > Math.Min(entry.Length - 24, 1024 * 1024)) return null;
        var buffer = new byte[4096];
        var remaining = (long)offset - header.Length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (count == 0) return null;
            remaining -= count;
        }
        stream.ReadExactly(header.AsSpan(0, 6));
        if (BitConverter.ToUInt32(header, 0) != 0x00004550) return null;
        return BitConverter.ToUInt16(header, 4) switch
        {
            0x014c => "x86", 0x8664 => "amd64", 0xaa64 or 0xa641 or 0xa64e => "aarch64",
            0x01c0 or 0x01c4 => "arm", 0x0200 => "ia64", _ => null
        };
    }

    private static byte[] HashEntry(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        using var input = entry.Open();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920]; long count = 0; int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count += read;
            if (count > entry.Length) throw new InvalidDataException("DLL 解压大小超过声明值");
            digest.AppendData(buffer, 0, read);
        }
        if (count != entry.Length) throw new InvalidDataException("DLL 解压数据不完整");
        return digest.GetHashAndReset();
    }

    private static byte[] HashFile(string path, HashAlgorithmName algorithm, CancellationToken cancellationToken)
    {
        using var input = File.OpenRead(path);
        using var digest = IncrementalHash.CreateHash(algorithm);
        var buffer = new byte[81920]; int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        { cancellationToken.ThrowIfCancellationRequested(); digest.AppendData(buffer, 0, read); }
        return digest.GetHashAndReset();
    }

    private static void ValidateArchiveFile(string path, DownloadArtifact artifact, CancellationToken cancellationToken, bool strict)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var length = new FileInfo(path).Length;
        if (length is <= 0 or > 256 * 1024 * 1024 || artifact.Size > 0 && artifact.Size != length)
            throw new InvalidDataException("本机库归档为空或大小不符");
        if (!strict || string.IsNullOrWhiteSpace(artifact.Sha1)) return;
        if (artifact.Sha1.Length != 40 || !artifact.Sha1.All(Uri.IsHexDigit)) return;
        if (!Convert.ToHexString(HashFile(path, HashAlgorithmName.SHA1, cancellationToken)).Equals(artifact.Sha1, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("本机库归档 SHA-1 校验失败");
    }
}
