using System.IO;
using System.Text.Json;
using System.IO.Compression;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows;

namespace XCL2.App.Services;

/// <summary>Reads embedded interface text. User input and runtime values never pass through this catalogue.</summary>
public static class LocalizationJsonCatalog
{
    // Both kinds of built-in text travel in the same native WPF dictionary. The two
    // fallback locales store actual String resources; other locales carry a small
    // compressed copy of their source JSON in private string entries in that Page.
    // No satellite assemblies, external files, manifest names or ZIP archive are used.
    internal static Dictionary<string, string> ReadBuiltIn(string code)
    {
        var native = new ResourceDictionary
        {
            Source = new Uri($"/{typeof(LocalizationJsonCatalog).Assembly.GetName().Name};component/Resources/Lang/Lang.{code}.xaml", UriKind.Relative)
        };
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in native.Keys.OfType<string>())
            if (key.StartsWith("Str_", StringComparison.Ordinal)
                && native[key] is string value && !string.IsNullOrWhiteSpace(value))
                result.Add(key, value);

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
