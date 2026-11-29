using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Thirty bounded, offline diagnostics and configuration transformations. No process or network execution.</summary>
internal static partial class AiPracticalTools
{
    private const int TextLimit = 2 * 1024 * 1024;
    private const long ByteBudget = 64L * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static void Register(AiToolRegistry r)
    {
        RegisterMinecraft(r);
        RegisterWorkspace(r);
        RegisterData(r);
    }
    private static string S(JsonElement a, string key) => a.GetProperty(key).GetString() ?? throw new ArgumentException(key + " 不能为空。");
    private static string Opt(JsonElement a, string key, string fallback = "") => a.TryGetProperty(key, out var v) ? v.GetString() ?? fallback : fallback;
    private static string Clip(string? s, int max = 240) => s == null ? "" : s.Length > max ? s[..max] + "…" : s;
    private static string Field(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static JsonElement Child(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
    private static IEnumerable<JsonElement> Array(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();
    private static int Limit(JsonElement a, int fallback = 40, int max = 100)
    {
        int n = a.TryGetProperty("limit", out var value) ? value.GetInt32() : fallback;
        return n is > 0 && n <= max ? n : throw new ArgumentException($"limit 必须为 1～{max}。");
    }
    private static FileStream Open(AiToolContext c, string path, long limit = ByteBudget)
    {
        var input = new FileStream(c.ReadPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length <= limit) return input;
        input.Dispose(); throw new IOException("文件超过本操作的大小限制。");
    }
    private static byte[] Read(Stream input, int max, CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[32768];
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (output.Length + count > max) throw new IOException("解压或读取的内容超过大小限制。");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
    private static string Text(AiToolContext c, string path, CancellationToken ct)
    {
        using var stream = Open(c, path, TextLimit);
        var bytes = Read(stream, TextLimit, ct);
        return Utf8.GetString(bytes).TrimStart('\ufeff');
    }
    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
        return doc.RootElement.Clone();
    }
    private static JsonElement JsonFile(AiToolContext c, string path, CancellationToken ct) => Json(Text(c, path, ct));
    private static string EntryText(ZipArchiveEntry entry, CancellationToken ct)
    {
        if (entry.Length > TextLimit) throw new IOException("归档内文本超过 2 MiB。");
        using var stream = entry.Open();
        return Utf8.GetString(Read(stream, TextLimit, ct)).TrimStart('\ufeff');
    }
    private static ZipArchive Archive(Stream stream)
    {
        var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count <= 20000) return archive;
        archive.Dispose(); throw new IOException("归档超过 20000 项。");
    }
    private static List<string> Files(AiToolContext c, string path, CancellationToken ct)
    {
        var pending = new Stack<string>(); pending.Push(c.ReadPath(path));
        var files = new List<string>(); int visited = 0;
        while (pending.TryPop(out var directory))
        {
            foreach (var item in new DirectoryInfo(c.ReadPath(c.Relative(directory))).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (++visited > 4000) throw new IOException("目录超过 4000 项，请指定更小的子目录。");
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var relative = c.Relative(item.FullName); c.ReadPath(relative);
                if ((item.Attributes & FileAttributes.Directory) != 0) pending.Push(item.FullName);
                else files.Add(relative);
            }
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }
    private static AiToolResult Rows<T>(IEnumerable<T> values, int limit = 40)
    {
        var all = values.ToList();
        return AiToolResult.Json(new { total = all.Count, items = all.Take(limit), truncated = all.Count > limit });
    }
    private static string[] Lines(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    private static Dictionary<string, string> Properties(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in Lines(text))
        {
            var line = raw.Trim(); if (line.Length == 0 || line[0] is '#' or '!') continue;
            int split = line.IndexOfAny(new[] { '=', ':' }); if (split < 0) continue;
            map[line[..split].Trim()] = line[(split + 1)..].Trim();
        }
        return map;
    }
    private sealed record CheckFile(string Path, string Algorithm, string Expected, long? Size = null);
    private static AiToolResult Verify(AiToolContext c, IEnumerable<CheckFile> expected, CancellationToken ct)
    {
        var rows = new List<object>(); long budget = ByteBudget; int count = 0;
        foreach (var item in expected)
        {
            ct.ThrowIfCancellationRequested();
            if (++count > 512) throw new ArgumentException("最多校验 512 个文件，请缩小范围。");
            if (!Regex.IsMatch(item.Expected, item.Algorithm switch { "SHA1" => "^[a-fA-F0-9]{40}$", "SHA256" => "^[a-fA-F0-9]{64}$", "SHA512" => "^[a-fA-F0-9]{128}$", _ => "(?!)" }))
                throw new ArgumentException("校验值格式或算法无效。");
            var path = c.ReadPath(item.Path);
            if (!File.Exists(path)) { rows.Add(new { path = Clip(item.Path), status = "missing" }); continue; }
            using var stream = Open(c, item.Path, long.MaxValue);
            if (stream.Length > budget) { rows.Add(new { path = Clip(item.Path), status = "skipped_byte_budget" }); continue; }
            using var hash = IncrementalHash.CreateHash(new HashAlgorithmName(item.Algorithm));
            var buffer = new byte[65536]; int read; long consumed = 0;
            while ((read = stream.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested(); consumed += read;
                if (consumed > budget) throw new IOException("实际读取数据超过累计 64 MiB 限制。");
                hash.AppendData(buffer, 0, read);
            }
            budget -= consumed;
            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            rows.Add(new { path = Clip(item.Path), status = actual.Equals(item.Expected, StringComparison.OrdinalIgnoreCase)
                && (item.Size == null || item.Size == stream.Length) ? "ok" : "mismatch", actual, bytes = stream.Length });
        }
        return AiToolResult.Json(new { checkedFiles = rows.Count, byteBudget = ByteBudget, items = rows });
    }
}
