using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class OnlineBetaUiTranslation
{
    // Shared by ALL languages, including the temporary file used for an atomic commit.
    internal const long MaximumCacheBytes = 50L * 1024 * 1024;
    private const int MaximumLanguageBytes = 16 * 1024 * 1024;
    private static readonly SemaphoreSlim CacheWriteGate = new(1, 1);
    private static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XCL2", "beta-ui-locales");

    private static string CachePath(string code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 40
            || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ArgumentException("Invalid language cache code.", nameof(code));
        // One canonical filename even when settings contain different letter casing.
        return Path.Combine(CacheDirectory, code.ToLowerInvariant() + ".json");
    }

    // Call from a worker only. No disk reads/deserialization on the WPF dispatcher.
    internal static Dictionary<string, Entry> Load(string code)
    {
        var loaded = new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            var path = CachePath(code);
            if (!File.Exists(path)) return loaded;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumLanguageBytes) return loaded;
            var payload = JsonSerializer.Deserialize<Dictionary<string, Entry>>(stream,
                new JsonSerializerOptions { MaxDepth = 8 });
            if (payload is null) return loaded;
            foreach (var (key, entry) in payload)
                if (key.StartsWith("Str_", StringComparison.Ordinal) && key.Length <= 256
                    && entry is { SourceHash.Length: 24, Translation.Length: > 0 and <= 65536 })
                    loaded[key] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ErrorPresenter.LogFallback("Read online beta translation cache", ex); }
        return loaded;
    }

    private static async Task<FileStream> LockCacheAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDirectory);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Serialize separate launcher processes as well as tasks in this process.
                return new FileStream(Path.Combine(CacheDirectory, "cache.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (clock.Elapsed < TimeSpan.FromSeconds(2))
            { await Task.Delay(50, ct).ConfigureAwait(false); }
        }
    }

    private static void ReserveCacheSpace(long incomingBytes, string? keepPath = null)
    {
        // A crash may leave a partial commit. All writers hold cache.lock.
        foreach (var file in Directory.EnumerateFiles(CacheDirectory, "*.tmp")) File.Delete(file);
        var files = new DirectoryInfo(CacheDirectory).GetFiles("*.json");
        long total = files.Sum(file => file.Length);
        foreach (var file in files.OrderBy(file => string.Equals(file.FullName, keepPath, StringComparison.OrdinalIgnoreCase))
                     .ThenBy(file => file.LastWriteTimeUtc))
        {
            if (total + incomingBytes <= MaximumCacheBytes) break;
            var size = file.Length;
            file.Delete();
            total -= size;
        }
        if (total + incomingBytes > MaximumCacheBytes)
            throw new IOException("Online translation cache quota cannot be reserved.");
    }

    internal static async Task MaintainCacheAsync(CancellationToken ct)
    {
        await CacheWriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var ownership = await LockCacheAsync(ct).ConfigureAwait(false);
            ReserveCacheSpace(0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ErrorPresenter.LogFallback("Trim online beta translation cache", ex); }
        finally { CacheWriteGate.Release(); }
    }

    internal static async Task SaveAsync(string code, IReadOnlyDictionary<string, Entry> cache, CancellationToken ct)
    {
        await CacheWriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var ownership = await LockCacheAsync(ct).ConfigureAwait(false);
            var path = CachePath(code);
            var merged = Load(code);
            foreach (var (key, entry) in cache) merged[key] = entry;
            // Bound a language file while serializing, rather than allocating an unbounded payload.
            using var payload = new MemoryStream();
            using (var writer = new Utf8JsonWriter(payload))
            {
                writer.WriteStartObject();
                foreach (var (key, entry) in merged.Reverse())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry is null || entry.Translation.Length > 65536 || key.Length > 256) continue;
                    var encoded = JsonSerializer.SerializeToUtf8Bytes(entry);
                    // Escaped property name + colon/comma + closing object.
                    var nameBytes = JsonSerializer.SerializeToUtf8Bytes(key).Length;
                    if (writer.BytesCommitted + writer.BytesPending + encoded.Length + nameBytes + 3 > MaximumLanguageBytes)
                        continue;
                    writer.WritePropertyName(key);
                    writer.WriteRawValue(encoded, skipInputValidation: true);
                }
                writer.WriteEndObject();
            }
            ReserveCacheSpace(payload.Length, path);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                payload.Position = 0;
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                                 FileShare.None, 65536, FileOptions.Asynchronous))
                {
                    await payload.CopyToAsync(output, ct).ConfigureAwait(false);
                    await output.FlushAsync(ct).ConfigureAwait(false);
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally { try { File.Delete(temporary); } catch (IOException) { } }
        }
        finally { CacheWriteGate.Release(); }
    }
}
