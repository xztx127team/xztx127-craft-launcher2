using System.IO;
using System.Collections.Frozen;
using System.Text.Json;
using System.IO.Compression;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows;

namespace XCL2.App.Services;

/// <summary>Reads embedded interface text. User input and runtime values never pass through this catalogue.</summary>
public static class LocalizationJsonCatalog
{
    private sealed record CachedCatalog(IReadOnlyDictionary<string, string> Strings, long Access);
    private static readonly object CatalogGate = new();
    private static readonly Dictionary<string, CachedCatalog> Catalogs = new(StringComparer.OrdinalIgnoreCase);
    private static long _catalogAccess;
    private static readonly Dictionary<string, Task<IReadOnlyDictionary<string, string>>> PendingCatalogs =
        new(StringComparer.OrdinalIgnoreCase);

    internal static Task<IReadOnlyDictionary<string, string>> ReadBuiltInSnapshotAsync(string code,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        Task<IReadOnlyDictionary<string, string>> pending;
        lock (CatalogGate)
        {
            if (Catalogs.TryGetValue(code, out var cached))
            {
                Catalogs[code] = cached with { Access = ++_catalogAccess };
                return Task.FromResult(cached.Strings);
            }
            if (!PendingCatalogs.TryGetValue(code, out pending!))
            {
                var completion = new TaskCompletionSource<IReadOnlyDictionary<string, string>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                pending = completion.Task;
                PendingCatalogs[code] = pending;
                // BAML is WPF data: load on an STA, then discard the dictionary there.
                // Only immutable strings cross to the caller; never synchronously wait
                // for the application's dispatcher from an import/download worker.
                var reader = new Thread(() =>
                {
                    try { completion.TrySetResult(ReadBuiltInSnapshot(code)); }
                    catch (Exception error) { completion.TrySetException(error); }
                    finally { lock (CatalogGate) PendingCatalogs.Remove(code); }
                }) { IsBackground = true, Name = "XCL2 language catalogue" };
                try { reader.SetApartmentState(ApartmentState.STA); reader.Start(); }
                catch (Exception error)
                {
                    PendingCatalogs.Remove(code);
                    completion.TrySetException(error);
                }
            }
        }
        // Cancel the caller's wait, not a shared load requested by another caller.
        return cancellation.CanBeCanceled ? pending.WaitAsync(cancellation) : pending;
    }

    // Keep only immutable strings, never WPF dictionaries or deferred BAML objects.
    // Pin the two fallbacks and retain four recent choices, rather than all 54 locales.
    internal static IReadOnlyDictionary<string, string> ReadBuiltInSnapshot(string code)
    {
        lock (CatalogGate)
        {
            if (Catalogs.TryGetValue(code, out var cached))
            {
                Catalogs[code] = cached with { Access = ++_catalogAccess };
                return cached.Strings;
            }
        }
        var loaded = ReadBuiltInCore(code).ToFrozenDictionary(StringComparer.Ordinal);
        lock (CatalogGate)
        {
            if (Catalogs.TryGetValue(code, out var cached)) return cached.Strings;
            Catalogs[code] = new CachedCatalog(loaded, ++_catalogAccess);
            while (Catalogs.Count > 6)
            {
                var oldest = Catalogs.Where(pair => pair.Key is not "zh-Hans" and not "en-US")
                    .MinBy(pair => pair.Value.Access);
                Catalogs.Remove(oldest.Key);
            }
            return loaded;
        }
    }

    // Preserve the mutable return contract for existing callers without sharing cached state.
    internal static Dictionary<string, string> ReadBuiltIn(string code)
        => new(ReadBuiltInSnapshot(code), StringComparer.Ordinal);

    // Both kinds of built-in text travel in the same native WPF dictionary. The two
    // fallback locales store actual String resources; other locales carry a small
    // compressed copy of their source JSON in private string entries in that Page.
    // No satellite assemblies, external files, manifest names or ZIP archive are used.
    private static Dictionary<string, string> ReadBuiltInCore(string code)
    {
        var native = new ResourceDictionary
        {
            Source = new Uri($"/{typeof(LocalizationJsonCatalog).Assembly.GetName().Name};component/Resources/Lang/Lang.{code}.xaml", UriKind.Relative)
        };
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in native.Keys.OfType<string>())
            if (key.StartsWith("Str_", StringComparison.Ordinal))
                result.Add(key, ReadNativeString(native, code, key));

        int ReadNumber(string key, int maximum)
        {
            if (native[key] is not string value || !int.TryParse(value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var number) || number <= 0 || number > maximum)
                throw new InvalidDataException($"Invalid built-in language metadata ({code}): {key}");
            return number;
        }

        var total = ReadNumber("__XclCatalogTotal", 100000);
        if (native.Contains("__XclCatalogChunks"))
        {
            var parts = ReadNumber("__XclCatalogChunks", 8192);
            var length = ReadNumber("__XclCatalogByteLength", 32 * 1024 * 1024);
            var count = ReadNumber("__XclCatalogJsonCount", 100000);
            using var compressed = new MemoryStream();
            for (var i = 0; i < parts; i++)
            {
                var key = "__XclCatalogPart" + i.ToString("D4", CultureInfo.InvariantCulture);
                if (native[key] is not string chunk || chunk.Length > 8192)
                    throw new InvalidDataException($"Missing or invalid language chunk ({code}): {key}");
                compressed.Write(Convert.FromBase64String(chunk));
            }
            compressed.Position = 0;
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using var data = new MemoryStream(length);
            var buffer = new byte[8192];
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (data.Length + read > length) throw new InvalidDataException($"Language catalogue too large: {code}");
                data.Write(buffer, 0, read);
            }
            if (data.Length != length || native["__XclCatalogSourceSha256"] is not string hash
                || !string.Equals(Convert.ToHexString(SHA256.HashData(data.ToArray())), hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Language catalogue checksum mismatch: {code}");
            data.Position = 0;
            var strings = Read(data);
            if (strings.Count != count) throw new InvalidDataException($"Language catalogue entry count mismatch: {code}");
            foreach (var pair in strings)
                if (!result.TryAdd(pair.Key, pair.Value))
                    throw new InvalidDataException($"Duplicate built-in language key: {code}/{pair.Key}");
        }
        if (result.Count != total)
            throw new InvalidDataException($"Incomplete built-in language {code}: {result.Count}/{total} entries");
        return result;
    }

    private static string ReadNativeString(ResourceDictionary native, string code, string key)
    {
        if (native[key] is string text && !string.IsNullOrWhiteSpace(text)) return text;
        // A resource declared as <StaticResource x:Key="alias" ResourceKey="text"/>
        // can be returned as the extension itself when the dictionary is enumerated.
        // Resolve within this catalogue rather than using ambient application resources,
        // which may still contain the previously selected language during a switch.
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = key;
        while (visited.Add(current))
        {
            if (visited.Count > 64)
                throw new InvalidDataException($"Built-in language alias chain too deep: {code}/{key}");
            if (!native.Contains(current))
                throw new InvalidDataException($"Missing built-in language alias target: {code}/{key} -> {current}");
            switch (native[current])
            {
                case string value when !string.IsNullOrWhiteSpace(value):
                    return value;
                case StaticResourceExtension { ResourceKey: string target }
                    when target.StartsWith("Str_", StringComparison.Ordinal):
                    current = target;
                    break;
                default:
                    throw new InvalidDataException($"Invalid or empty built-in language string: {code}/{current}");
            }
        }
        throw new InvalidDataException($"Cyclic built-in language alias: {code}/{key}");
    }

    public static Dictionary<string, string> Read(Stream stream)
    {
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 2
        });
        return ReadEntries(document.RootElement);
    }

    internal static Dictionary<string, string> ReadEntries(JsonElement entries)
    {
        if (entries.ValueKind != JsonValueKind.Object)
            throw new JsonException("A language catalogue must be a JSON object.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in entries.EnumerateObject())
        {
            if (!property.Name.StartsWith("Str_", StringComparison.Ordinal)
                || property.Value.ValueKind != JsonValueKind.String)
                throw new JsonException("A language catalogue contains an invalid string entry.");
            var value = property.Value.GetString();
            if (string.IsNullOrWhiteSpace(value) || !result.TryAdd(property.Name, value))
                throw new JsonException("A language catalogue contains an empty or duplicate entry.");
        }
        return result;
    }
}
