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

    private sealed record CachedLanguage(long Length, long ModifiedTicks,
        IReadOnlyDictionary<string, Entry> Entries, long Access);
    private const long MaximumRememberedBytes = 8L * 1024 * 1024;
    private static readonly object CacheMemoryGate = new();
    private static readonly Dictionary<string, CachedLanguage> CachedLanguages = new(StringComparer.OrdinalIgnoreCase);
    private static long _cacheAccess;
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { MaxDepth = 8 };

    private static void RememberCache(string path, FileInfo file, IReadOnlyDictionary<string, Entry> entries)
    {
        if (file.Length > MaximumRememberedBytes) return;
        var snapshot = entries.ToDictionary(pair => pair.Key,
            pair => new Entry { SourceHash = pair.Value.SourceHash, Translation = pair.Value.Translation }, StringComparer.Ordinal);
        lock (CacheMemoryGate)
        {
            CachedLanguages[path] = new(file.Length, file.LastWriteTimeUtc.Ticks, snapshot, ++_cacheAccess);
            while (CachedLanguages.Count > 2 || CachedLanguages.Values.Sum(value => value.Length) > MaximumRememberedBytes)
                CachedLanguages.Remove(CachedLanguages.MinBy(pair => pair.Value.Access).Key);
        }
    }

    private static void ForgetCache(string path)
    {
        lock (CacheMemoryGate) CachedLanguages.Remove(path);
    }

    // Internal snapshots never escape: Entry is mutable in the translation runner.
    // Returning independent entries prevents another generation from changing this cache.
    internal static Dictionary<string, Entry> Load(string code)
        => LoadSnapshot(code).ToDictionary(pair => pair.Key,
            pair => new Entry { SourceHash = pair.Value.SourceHash, Translation = pair.Value.Translation }, StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, Entry> LoadSnapshot(string code)
    {
        var loaded = new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            var path = CachePath(code);
            var file = new FileInfo(path);
            if (!file.Exists) { ForgetCache(path); return loaded; }
            if (file.Length is <= 0 or > MaximumLanguageBytes) { ForgetCache(path); return loaded; }
            var length = file.Length;
            var modified = file.LastWriteTimeUtc.Ticks;
            lock (CacheMemoryGate)
            {
                if (CachedLanguages.TryGetValue(path, out var cached) &&
                    cached.Length == length && cached.ModifiedTicks == modified)
                {
                    CachedLanguages[path] = cached with { Access = ++_cacheAccess };
                    return cached.Entries;
                }
            }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > MaximumLanguageBytes) return loaded;
            var payload = JsonSerializer.Deserialize<Dictionary<string, Entry>>(stream, CacheJsonOptions);
            if (payload is null) return loaded;
            foreach (var (key, entry) in payload)
                if (key.StartsWith("Str_", StringComparison.Ordinal) && key.Length <= 256
                    && entry is { SourceHash.Length: 24, Translation.Length: > 0 and <= 65536 }
                    && !string.IsNullOrWhiteSpace(entry.Translation))
                    loaded[key] = entry;
            file.Refresh();
            // A different process may atomically replace the file while we read its
            // old handle. Do not label that old snapshot with the new file's version.
            if (file.Exists && file.Length == length && file.LastWriteTimeUtc.Ticks == modified)
                RememberCache(path, file, loaded);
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
        foreach (var file in files.Where(file => !string.Equals(file.FullName, keepPath, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(file => file.LastWriteTimeUtc))
        {
            if (total + incomingBytes <= MaximumCacheBytes) break;
            var size = file.Length;
            file.Delete();
            ForgetCache(file.FullName);
            total -= size;
        }
        if (total + incomingBytes > MaximumCacheBytes)
            throw new IOException("Online translation cache quota cannot be reserved.");
    }

    internal static Task MaintainCacheAsync(CancellationToken ct)
        => Task.Run(() => MaintainCacheCoreAsync(ct), ct);

    private static async Task MaintainCacheCoreAsync(CancellationToken ct)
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

    internal static Task SaveAsync(string code, IReadOnlyDictionary<string, Entry> cache, CancellationToken ct)
        => Task.Run(() => SaveCoreAsync(code, cache, ct), ct);

    private static async Task SaveCoreAsync(string code, IReadOnlyDictionary<string, Entry> cache, CancellationToken ct)
    {
        await CacheWriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var ownership = await LockCacheAsync(ct).ConfigureAwait(false);
            var path = CachePath(code);
            var merged = new Dictionary<string, Entry>(LoadSnapshot(code), StringComparer.Ordinal);
            foreach (var (key, entry) in cache) merged[key] = entry;
            var written = new Dictionary<string, Entry>(StringComparer.Ordinal);
            // Bound a language file while serializing, rather than allocating an unbounded payload.
            using var payload = new MemoryStream();
            using (var writer = new Utf8JsonWriter(payload))
            {
                writer.WriteStartObject();
                foreach (var (key, entry) in merged.Reverse())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry is not { SourceHash.Length: 24, Translation.Length: > 0 and <= 65536 } ||
                        string.IsNullOrWhiteSpace(entry.Translation) || key.Length > 256 ||
                        !key.StartsWith("Str_", StringComparison.Ordinal)) continue;
                    var encoded = JsonSerializer.SerializeToUtf8Bytes(entry);
                    // Escaped property name + colon/comma + closing object.
                    var nameBytes = JsonSerializer.SerializeToUtf8Bytes(key).Length;
                    if (writer.BytesCommitted + writer.BytesPending + encoded.Length + nameBytes + 3 > MaximumLanguageBytes)
                        continue;
                    writer.WritePropertyName(key);
                    writer.WriteRawValue(encoded, skipInputValidation: true);
                    written[key] = entry;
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
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
                RememberCache(path, new FileInfo(path), written);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        finally { CacheWriteGate.Release(); }
    }
}
