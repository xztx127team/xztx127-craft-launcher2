using System.IO;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

internal sealed record LauncherUpdateManifest(int FormatVersion, string Architecture, string Version,
    string EntryPoint, bool StartupProbe, IReadOnlyList<LauncherUpdateManifestFile> Files)
{
    internal const string FileName = "xcl2-update-manifest.json";
    internal const int MaximumManifestBytes = 2 * 1024 * 1024;
    internal const long MaximumExpandedBytes = 4L * 1024 * 1024 * 1024;
    internal const int MaximumFiles = 20000;

    internal static LauncherUpdateManifest Read(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaximumManifestBytes) throw new InvalidDataException("更新清单超出大小限制。");
        var result = JsonSerializer.Deserialize<LauncherUpdateManifest>(data,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, MaxDepth = 12 })
            ?? throw new InvalidDataException("更新清单为空。");
        result.Validate();
        return result;
    }

    internal void Validate()
    {
        if (FormatVersion != 1 || Architecture is not ("x64" or "x86" or "arm64")
            || string.IsNullOrWhiteSpace(Version) || Version.Length > 80
            || !Regex.IsMatch(Version, @"^\d+(?:\.\d+){1,3}(?:-[A-Za-z0-9][A-Za-z0-9._-]*)?(?:\+[A-Za-z0-9][A-Za-z0-9._-]*)?$", RegexOptions.CultureInvariant)
            || Files == null || Files.Count is < 1 or > MaximumFiles)
            throw new InvalidDataException("更新清单格式、架构或文件数量无效。");
        ValidateRelativePath(EntryPoint);
        if (EntryPoint.Contains('/') || !EntryPoint.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新入口必须为根目录中的启动器 EXE。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in Files)
        {
            if (file == null) throw new InvalidDataException("更新清单包含空文件记录。");
            ValidateRelativePath(file.Path);
            if (!names.Add(file.Path) || file.Size < 0 || file.Size > MaximumExpandedBytes
                || file.Sha256?.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("更新清单包含重复路径、无效大小或 SHA256。");
            total = checked(total + file.Size);
            if (total > MaximumExpandedBytes) throw new InvalidDataException("更新包展开后超出大小限制。");
        }
        if (!names.Contains(EntryPoint) || names.Contains(FileName))
            throw new InvalidDataException("更新清单缺少入口或将清单本身列为安装文件。");
        // A file and a directory cannot occupy the same Windows path, regardless of ZIP ordering.
        foreach (var name in names)
        {
            var parent = name;
            while (parent.LastIndexOf('/') is var slash && slash >= 0)
            {
                parent = parent[..slash];
                if (names.Contains(parent)) throw new InvalidDataException("更新清单中的文件与目录路径冲突。");
            }
        }
    }

    internal static void ValidateRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 200 || path.Contains('\\') || path.StartsWith('/')
            || path.Any(c => c < 32 || "<>:\"|?*".Contains(c)))
            throw new InvalidDataException("更新包包含无效的 Windows 相对路径。");
        var parts = path.Split('/');
        foreach (var part in parts)
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')
                || Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidDataException("更新包包含保留名称或目录穿越路径。");
        }
        // Release archives must not replace user state, plugin installations or another update's transaction.
        if (parts[0].StartsWith(".xcl2-", StringComparison.OrdinalIgnoreCase)
            || new[] { "xcl2", "_update_temp", "up-log", "plugins", "instances", "worlds", "backups", ".git" }
                .Contains(parts[0], StringComparer.OrdinalIgnoreCase)
            || new[] { "config.json", "accounts.json", "settings.json" }.Contains(path, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包不能覆盖用户数据或更新事务目录。");
    }

    internal static string ArchitectureName(Architecture architecture) => architecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "x64",
        System.Runtime.InteropServices.Architecture.X86 => "x86",
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        _ => throw new PlatformNotSupportedException("当前进程架构不支持自动更新。")
    };

    internal static void VerifyFile(string path, LauncherUpdateManifestFile expected, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        if (file.Length != expected.Size || !ComputeHash(file, ct).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新文件大小或 SHA256 校验失败：" + expected.Path);
    }

    internal static string ComputeHash(Stream stream, CancellationToken ct = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var count = stream.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
                hash.AppendData(buffer, 0, count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}

internal sealed record LauncherUpdateManifestFile(string Path, long Size, string Sha256);

internal sealed record LauncherUpdateFilePlan(string TargetPath, string StagePath, string BackupPath,
    string RestorePath, string FailedPath, long ExpectedSize, string Sha256, string? OriginalSha256);

internal sealed record LauncherUpdateDependencyCheck(string Path, long Size, string Sha256);
