using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

internal sealed record ManualLanguagePack(string Code, string SourcePath, string SourceHash, string? IndexPath = null);

internal static partial class DownloadedLanguagePacks
{
    internal static string ManualDirectoryPath => Path.Combine(AppContext.BaseDirectory, "xcl2", "lang");
    private static readonly string[] BundlePrefixes = ["", "xcl2lang/", "xcllang/", "xcllang/xcl2lang/",
        "xcl2lang-main/", "xcl2lang-master/"];

    // Discovery is exclusively called by an explicit language choice. Reading the cache
    // on startup or refreshing its official version never installs a side-loaded file.
    internal static Task<IReadOnlyList<ManualLanguagePack>> FindManualPacksAsync(IReadOnlyList<string> codes,
        CancellationToken cancellation) => Task.Run<IReadOnlyList<ManualLanguagePack>>(async () =>
    {
        var found = new Dictionary<string, ManualLanguagePack>(StringComparer.Ordinal);
        var requested = codes.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var code in requested) _ = PackPath(code);
        foreach (var prefix in BundlePrefixes)
        {
            cancellation.ThrowIfCancellationRequested();
            var folder = Path.Combine(ManualDirectoryPath, prefix);
            if (!Directory.Exists(folder)) continue;
            foreach (var code in requested)
            {
                if (found.ContainsKey(code)) continue;
                foreach (var path in LoosePaths(folder, code))
                {
                    if (!File.Exists(path) || string.Equals(Path.GetFullPath(path), Path.GetFullPath(PackPath(code)),
                            StringComparison.OrdinalIgnoreCase)) continue;
                    bool plain = IsPlainJson(path);
                    var bytes = await ReadFileAsync(path, plain ? MaxContent : MaxArchive, cancellation).ConfigureAwait(false);
                    string index = Path.Combine(folder, "manifest.json");
                    found[code] = new ManualLanguagePack(code, path, Convert.ToHexString(SHA256.HashData(bytes)),
                        !plain && File.Exists(index) ? index : null);
                    break;
                }
            }
        }

        // Keep editable loose files ahead of bundles. Among ZIPs the newest file wins.
        // Read only the index until a pack is explicitly accepted for installation.
        if (Directory.Exists(ManualDirectoryPath) && found.Count < requested.Length)
        {
            var archives = new DirectoryInfo(ManualDirectoryPath).EnumerateFiles("*.zip")
                .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var archive in archives)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using var source = OpenBundle(archive.FullName);
                    using var zip = new ZipArchive(source, ZipArchiveMode.Read);
                    var prefix = FindIndexPrefix(zip);
                    if (prefix is null) continue;
                    var manifest = await ReadZipEntryAsync(zip, prefix + "manifest.json", MaxManifest, cancellation).ConfigureAwait(false);
                    using var document = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = 4 });
                    var entries = document.RootElement.GetProperty("languages");
                    foreach (var code in requested)
                    {
                        if (found.ContainsKey(code) || !entries.TryGetProperty(code, out _)) continue;
                        var (hash, _) = ReadManifestEntry(manifest, code);
                        found[code] = new ManualLanguagePack(code, archive.FullName, hash);
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
                    or KeyNotFoundException or InvalidOperationException or FormatException or UnauthorizedAccessException)
                { ErrorPresenter.LogFallback("Read adjacent language bundle index", ex); }
                if (found.Count == requested.Length) break;
            }
        }

        var result = new List<ManualLanguagePack>();
        foreach (var code in requested)
        {
            cancellation.ThrowIfCancellationRequested();
            if (found.TryGetValue(code, out var candidate) && !AlreadyImported(candidate)) result.Add(candidate);
        }
        return result;
    }, cancellation);

    private static IEnumerable<string> LoosePaths(string folder, string code)
    {
        foreach (var directory in new[] { folder, Path.Combine(folder, "packs") })
        {
            yield return Path.Combine(directory, code + ".json");
            yield return Path.Combine(directory, code + ".json.gz");
        }
    }

    private static bool IsPlainJson(string path) => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static bool AlreadyImported(ManualLanguagePack candidate)
    {
        try
        {
            var receipt = new FileInfo(PackPath(candidate.Code) + ".manual.sha256");
            if (!receipt.Exists || receipt.Length != 64 ||
                !string.Equals(File.ReadAllText(receipt.FullName), candidate.SourceHash, StringComparison.OrdinalIgnoreCase))
                return false;
            // The installed data can legitimately differ after a scheduled GitHub update.
            // Retain it only if it still parses as this language.
            _ = ReadLocal(candidate.Code);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { return false; }
    }

    internal static Task InstallManualPacksAsync(IReadOnlyList<ManualLanguagePack> sources, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)>? progress = null) => Task.Run(async () =>
    {
        foreach (var item in sources)
        {
            cancellation.ThrowIfCancellationRequested();
            _ = PackPath(item.Code);
            progress?.Report((item.Code, false));
            byte[] packed;
            if (item.SourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var source = OpenBundle(item.SourcePath);
                using var zip = new ZipArchive(source, ZipArchiveMode.Read);
                var prefix = FindIndexPrefix(zip) ?? throw new InvalidDataException("Missing language bundle index.");
                var manifest = await ReadZipEntryAsync(zip, prefix + "manifest.json", MaxManifest, cancellation).ConfigureAwait(false);
                var (hash, length) = ReadManifestEntry(manifest, item.Code);
                if (!string.Equals(hash, item.SourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The selected language bundle changed.");
                packed = await ReadZipEntryAsync(zip, prefix + "packs/" + item.Code + ".json.gz", length, cancellation).ConfigureAwait(false);
                VerifyPack(packed, item.Code, hash, length);
            }
            else
            {
                bool plain = IsPlainJson(item.SourcePath);
                var bytes = await ReadFileAsync(item.SourcePath, plain ? MaxContent : MaxArchive, cancellation).ConfigureAwait(false);
                if (!Matches(SHA256.HashData(bytes), item.SourceHash))
                    throw new InvalidDataException("The selected language file changed.");
                using var data = new MemoryStream(bytes, writable: false);
                if (plain)
                {
                    _ = ReadPackJson(data, item.Code);
                    using var compressed = new MemoryStream();
                    using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                        gzip.Write(bytes);
                    if (compressed.Length > MaxArchive) throw new InvalidDataException("Compressed language pack is too large.");
                    packed = compressed.ToArray();
                }
                else
                {
                    packed = bytes;
                    if (item.IndexPath != null)
                    {
                        var index = await ReadFileAsync(item.IndexPath, MaxManifest, cancellation).ConfigureAwait(false);
                        var (hash, length) = ReadManifestEntry(index, item.Code);
                        VerifyPack(bytes, item.Code, hash, length);
                    }
                    else _ = ReadPack(data, item.Code);
                }
            }
            await CommitManualAsync(item.Code, packed, item.SourceHash, cancellation).ConfigureAwait(false);
            progress?.Report((item.Code, true));
        }
    }, cancellation);

    private static async Task CommitManualAsync(string code, byte[] packed, string sourceHash, CancellationToken cancellation,
        bool keepInstalled = false)
    {
        string path = PackPath(code);
        var gate = Gates.GetOrAdd(code, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (keepInstalled && HasUsablePack(code)) return;
            string packedHash = Convert.ToHexString(SHA256.HashData(packed));
            if (!await LocalMatchesAsync(path, packedHash, packed.Length, cancellation).ConfigureAwait(false))
                await SaveAsync(path, packed, cancellation).ConfigureAwait(false);
            // Finish recording the source after commit, even if cancellation arrives in
            // between. A later official update must not trigger re-import of the old file.
            await SaveAsync(path + ".manual.sha256", Encoding.ASCII.GetBytes(sourceHash.ToUpperInvariant()),
                CancellationToken.None).ConfigureAwait(false);
            RecordCheck(code);
        }
        finally { gate.Release(); }
    }

    private static FileStream OpenBundle(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is > 0 and <= MaxBundle) return stream;
        stream.Dispose();
        throw new InvalidDataException("Invalid language bundle size.");
    }

    private static string? FindIndexPrefix(ZipArchive zip)
    {
        if (zip.Entries.Count > 256) throw new InvalidDataException("Too many entries in language bundle.");
        return Array.Find(BundlePrefixes, prefix => zip.GetEntry(prefix + "manifest.json") != null);
    }

    private static async Task<byte[]> ReadZipEntryAsync(ZipArchive zip, string name, int limit, CancellationToken token)
    {
        var entry = zip.GetEntry(name);
        if (entry is null || entry.Length is <= 0 || entry.Length > limit ||
            zip.Entries.Count(item => string.Equals(item.FullName, name, StringComparison.Ordinal)) != 1)
            throw new InvalidDataException("Missing, duplicated or oversized language bundle entry.");
        using var input = entry.Open();
        return await ReadLimitedAsync(input, limit, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadFileAsync(string path, int limit, CancellationToken token)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 || input.Length > limit) throw new InvalidDataException("Invalid language file size.");
        return await ReadLimitedAsync(input, limit, token).ConfigureAwait(false);
    }
}
