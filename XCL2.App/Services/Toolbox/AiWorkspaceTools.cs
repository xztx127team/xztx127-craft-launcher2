using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiWorkspaceTools
{
    private const int MaxTextBytes = 2 * 1024 * 1024;
    private const int MaxFileBytes = 64 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static void Register(AiToolRegistry r)
    {
        RegisterDirectory(r);
        RegisterFiles(r);
        RegisterText(r);
        RegisterZip(r);
    }

    private static string S(JsonElement a, string key) => a.GetProperty(key).GetString()
        ?? throw new ArgumentException($"参数 {key} 需要字符串。");

    private static int IntArg(JsonElement a, string key, int fallback, int min, int max)
    {
        int n = a.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;
        if (n < min || n > max) throw new ArgumentOutOfRangeException(key, $"范围 {min} 至 {max}。");
        return n;
    }

    private static List<string> Paths(JsonElement a)
    {
        var array = a.GetProperty("paths");
        if (array.GetArrayLength() is < 1 or > 64) throw new ArgumentException("paths 需包含 1 至 64 个文件路径。");
        return array.EnumerateArray().Select(x => x.GetString() ?? throw new ArgumentException("路径需要字符串。")).ToList();
    }

    private static FileStream Open(AiToolContext c, string path, long max = MaxFileBytes)
    {
        var file = new FileStream(c.ReadPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length > max) throw new IOException($"文件超过本操作的 {max} 字节限制。");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    // Enforce the limit on actual bytes as well as on reported lengths (especially for ZIP members).
    private static long Pump(Stream source, Stream destination, long max, CancellationToken ct)
    {
        var buffer = new byte[65536];
        long total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int n = source.Read(buffer, 0, buffer.Length);
            if (n == 0) return total;
            total += n;
            if (total > max) throw new IOException($"内容超过 {max} 字节限制。");
            destination.Write(buffer, 0, n);
        }
    }

    private static byte[] Bytes(Stream input, int max, CancellationToken ct)
    {
        using var output = new MemoryStream();
        Pump(input, output, max, ct);
        return output.ToArray();
    }

    private static string Hash(Stream input, int max, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        Pump(input, sink, max, ct);
        sink.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    // Publish a completed sibling file in one no-replace move. A cancelled or failed call leaves no partial output.
    private static AiToolResult WriteNew(AiToolContext c, string output, Action<Stream> write, CancellationToken ct)
    {
        var target = c.NewPath(output);
        var relativeStage = c.Relative(Path.Combine(Path.GetDirectoryName(target)!, ".xcl2-" + Guid.NewGuid().ToString("N") + ".tmp"));
        var stage = c.NewPath(relativeStage);
        bool created = false;
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(stream);
            }
            ct.ThrowIfCancellationRequested();
            var bytes = new FileInfo(stage).Length;
            File.Move(c.ReadPath(relativeStage), c.NewPath(output), false);
            created = false;
            return AiToolResult.Json(new { path = c.Relative(target), bytes });
        }
        finally
        {
            if (created)
            {
                try { AiWorkspacePathPolicy.EnsureNoLinks(stage); File.Delete(stage); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string Clip(string value, int length = 240) => value.Length <= length ? value : value[..length] + "…";
}
