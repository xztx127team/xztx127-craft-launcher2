using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XCL2.App.Services;

internal static class InstanceMigrationFiles
{
    internal static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal static bool Same(string a, string b) => Comparer.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)));
    internal static bool IsInside(string parent, string child) => Path.GetFullPath(child).StartsWith(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    internal static string Child(string root, string relative) => ArchiveImportSafety.Resolve(root, relative.Replace('\\', '/'));
    internal static string VersionDirectory(string root, string id) => Child(root, "versions/" + id);
    internal static string Key(string id)
    {
        _ = Child(Path.GetTempPath(), id);
        if (id.Contains('/') || id.Contains('\\') || id.StartsWith('.')) throw new InvalidDataException("实例名称必须是有效的单级目录名。");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToUpperInvariant())));
    }
    internal static string TransactionsDirectory(string root, string id) => Child(root, ".xcl-instance-migrations/" + Key(id));
    internal static string TransactionDirectory(string root, string id, string transactionId)
    {
        if (!Guid.TryParseExact(transactionId, "N", out _)) throw new InvalidDataException("迁移事务编号无效。");
        return Child(TransactionsDirectory(root, id), transactionId);
    }
    internal static void CopyDirectory(string source, string destination, CancellationToken ct,
        IReadOnlySet<string>? skipLinks = null)
    {
        ArchiveImportSafety.CheckLinks(source); ArchiveImportSafety.CheckLinks(destination);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("快照目标已存在，未覆盖：" + destination);
        Directory.CreateDirectory(destination);
        if (!Directory.Exists(source)) return;
        var count = 0;
        void Copy(string from, string to, int depth)
        {
            if (depth > 128) throw new InvalidDataException("目录超过迁移深度上限。");
            foreach (var entry in Directory.EnumerateFileSystemEntries(from).OrderBy(x => x, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                if (++count > ArchiveImportSafety.MaximumEntries) throw new InvalidDataException("目录条目过多，请先整理后迁移。");
                if (skipLinks?.Contains(Path.GetFullPath(entry)) == true) continue;
                ArchiveImportSafety.CheckLinks(entry);
                var target = Child(to, Path.GetFileName(entry));
                if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0)
                { Directory.CreateDirectory(target); Copy(entry, target, depth + 1); }
                else
                {
                    using var input = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var buffer = new byte[81920]; int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                    { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, n); }
                    output.Flush(true);
                }
            }
        }
        Copy(source, destination, 0);
    }
    internal static string Fingerprint(string directory, CancellationToken ct, IReadOnlySet<string>? skipLinks = null)
    {
        ArchiveImportSafety.CheckLinks(directory);
        if (!Directory.Exists(directory)) return "missing";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var count = 0;
        void Add(string value) => hash.AppendData(Encoding.UTF8.GetBytes(value + "\0"));
        void Walk(string current, int depth)
        {
            if (depth > 128) throw new InvalidDataException("目录超过迁移深度上限。");
            foreach (var entry in Directory.EnumerateFileSystemEntries(current).OrderBy(x => x, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                if (++count > ArchiveImportSafety.MaximumEntries) throw new InvalidDataException("目录条目过多。");
                var relative = Path.GetRelativePath(directory, entry).Replace('\\', '/');
                _ = ArchiveImportSafety.ValidateRelative(relative);
                if (skipLinks?.Contains(Path.GetFullPath(entry)) == true) continue;
                ArchiveImportSafety.CheckLinks(entry);
                if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) { Add("dir:" + relative); Walk(entry, depth + 1); }
                else
                {
                    using var file = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var fileHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[81920]; int n;
                    while ((n = file.Read(buffer, 0, buffer.Length)) != 0) { ct.ThrowIfCancellationRequested(); fileHash.AppendData(buffer, 0, n); }
                    Add("file:" + relative); Add(file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)); Add(Convert.ToHexString(fileHash.GetHashAndReset()));
                }
            }
        }
        Add("directory"); Walk(directory, 0); return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static void WriteJson<T>(string path, T value)
    {
        ArchiveImportSafety.CheckLinks(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, value, new JsonSerializerOptions { WriteIndented = true }); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
    }
    internal static T ReadJson<T>(string path)
    {
        ArchiveImportSafety.CheckLinks(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("迁移记录过大。");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new InvalidDataException("迁移记录为空。");
    }
    internal static void MakePrivate(string versionDirectory)
    {
        var path = Child(versionDirectory, "xcl/settings.json");
        JsonObject settings = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("实例设置不是有效 JSON 对象，未迁移。")
            : new JsonObject();
        settings["IsolateVersion"] = true;
        settings["DirectoryIsolation"] = new JsonObject { ["Mods"] = true, ["Saves"] = true,
            ["ResourcePacks"] = true, ["ShaderPacks"] = true, ["Config"] = true };
        WriteJson(path, settings);
        var manifest = Child(versionDirectory, "xcl/directory-links.json");
        if (File.Exists(manifest)) File.Delete(manifest); // This directory is a staging copy, never the original.
    }
}
