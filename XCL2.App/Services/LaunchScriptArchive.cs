using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace XCL2.App.Services;

/// <summary>One complete script per instance/JAR, with at most fifteen managed scripts.</summary>
internal static class LaunchScriptArchive
{
    internal const int MaximumScripts = 15;
    internal static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "启动脚本");
    private static readonly object Sync = new();
    private const string HashMarker = "# XCL2-CONTENT-SHA256: ";

    internal static string Save(string identityRoot, string identityVersion, string script, string? archiveDirectory = null)
    {
        if (!script.StartsWith("@echo off\r\n" + LaunchScriptExportPolicy.OwnershipMarker + "\r\n", StringComparison.Ordinal))
            throw new InvalidDataException("启动脚本格式不完整。");
        var directory = Path.GetFullPath(archiveDirectory ?? DefaultDirectory);
        var root = Path.GetFullPath(identityRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) root = root.ToUpperInvariant();
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root + "\n" + identityVersion))).ToLowerInvariant();
        var label = new string(identityVersion.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(48).ToArray());
        var fileName = "XCL2-" + (label.Length == 0 ? "version" : label) + "-" + identity + ".bat";
        var path = Path.Combine(directory, fileName);
        lock (Sync)
        {
            ArchiveImportSafety.CheckLinks(directory);
            Directory.CreateDirectory(directory);
            var leasePath = Path.Combine(directory, ".xcl2-scripts.lock");
            ArchiveImportSafety.CheckLinks(leasePath);
            // A concurrent writer must not block or cancel an already started game.
            using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            ArchiveImportSafety.CheckLinks(path);
            if (File.Exists(path) && !IsManaged(path))
                throw new IOException("同名启动脚本已被替换，未覆盖该文件：" + path);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
            LaunchScriptExportPolicy.Write(path, script + HashMarker + digest + "\r\n");
            var owned = Directory.EnumerateFiles(directory, "XCL2-*.bat", SearchOption.TopDirectoryOnly)
                .Where(IsManaged).OrderByDescending(candidate => string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(File.GetLastWriteTimeUtc).ThenBy(candidate => candidate, StringComparer.Ordinal).ToArray();
            foreach (var old in owned.Skip(MaximumScripts))
            {
                ArchiveImportSafety.CheckLinks(old);
                if (IsManaged(old)) File.Delete(old);
            }
        }
        return path;
    }

    private static bool IsManaged(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        var suffix = stem.LastIndexOf('-');
        if (!stem.StartsWith("XCL2-", StringComparison.Ordinal) || suffix < 0 || stem.Length - suffix - 1 != 64 ||
            !stem[(suffix + 1)..].All(Uri.IsHexDigit)) return false;
        try
        {
            ArchiveImportSafety.CheckLinks(path);
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return false;
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (!text.StartsWith("@echo off\r\n" + LaunchScriptExportPolicy.OwnershipMarker + "\r\n", StringComparison.Ordinal)) return false;
            var marker = text.LastIndexOf(HashMarker, StringComparison.Ordinal);
            if (marker < 2 || !text.AsSpan(marker - 2, 2).SequenceEqual("\r\n")) return false;
            var expected = text[(marker + HashMarker.Length)..].TrimEnd('\r', '\n');
            return expected.Length == 64 && expected.Equals(Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(text[..marker]))), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
