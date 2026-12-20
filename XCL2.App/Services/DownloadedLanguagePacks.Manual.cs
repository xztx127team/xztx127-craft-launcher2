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
        "xcllang-main/", "xcl2lang-main/", "xcl2lang-master/"];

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
        // Read only requested language entries to capture their content identity before consent.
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
                    using var zip = AiBoundedArchive.Open(source, 4096, cancellation);
                    foreach (var code in requested)
                    {
                        if (found.ContainsKey(code) || FindBundleLanguages(zip, code).Length == 0) continue;
                        var pack = await ReadBundleLanguageAsync(zip, code, cancellation).ConfigureAwait(false);
                        found[code] = new ManualLanguagePack(code, archive.FullName, pack.SourceHash);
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
                using var zip = AiBoundedArchive.Open(source, 4096, cancellation);
                var pack = await ReadBundleLanguageAsync(zip, item.Code, cancellation).ConfigureAwait(false);
                if (!string.Equals(pack.SourceHash, item.SourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The selected language bundle changed.");
                packed = pack.Packed;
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
        packed = await RemoveUnsafeTranslationsAsync(packed, code, cancellation).ConfigureAwait(false);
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
        if (zip.Entries.Count > 4096) throw new InvalidDataException("语言压缩包条目过多。");
        var indexes = zip.Entries.Where(entry => entry.Name == "manifest.json").ToArray();
        foreach (var index in indexes) ValidateRepositoryPath(index.FullName);
        if (indexes.Length > 1) throw new InvalidDataException("语言压缩包包含多个清单，无法确定版本。");
        return indexes.Length == 0 ? null : indexes[0].FullName[..^"manifest.json".Length];
    }

    private static ZipArchiveEntry[] FindBundleLanguages(ZipArchive zip, string code)
    {
        var candidates = zip.Entries.Where(entry => entry.Name == code + ".json.gz" || entry.Name == code + ".json")
            .OrderBy(entry => entry.FullName.Count(character => character == '/')).ThenBy(entry => entry.FullName, StringComparer.Ordinal).ToArray();
        if (candidates.Length > 8) throw new InvalidDataException("同一语言的压缩包候选过多。");
        foreach (var candidate in candidates) ValidateRepositoryPath(candidate.FullName);
        return candidates;
    }

    private static async Task<(byte[] Packed, string SourceHash)> ReadBundleLanguageAsync(ZipArchive zip, string code, CancellationToken token)
    {
        var candidates = FindBundleLanguages(zip, code);
        if (candidates.Length == 0) throw new InvalidDataException($"压缩包不包含所选语言：{code}");
        var prefix = FindIndexPrefix(zip);
        Dictionary<string, (string Hash, int Length)>? manifest = null;
        if (prefix != null)
            manifest = ReadManifest(await ReadZipEntryAsync(zip, prefix + "manifest.json", MaxManifest, token).ConfigureAwait(false));
        byte[]? selected = null;
        string? sourceHash = null;
        bool plain = false;
        foreach (var candidate in candidates)
        {
            var candidatePlain = IsPlainJson(candidate.FullName);
            var bytes = await ReadZipEntryAsync(zip, candidate.FullName, candidatePlain ? MaxContent : MaxArchive, token).ConfigureAwait(false);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (manifest != null && manifest.TryGetValue(code, out var expected) &&
                (bytes.Length != expected.Length || !string.Equals(hash, expected.Hash, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"压缩包语言文件与清单不一致：{candidate.FullName}");
            if (sourceHash != null && sourceHash != hash)
                throw new InvalidDataException($"压缩包存在内容不同的同语言文件：{code}");
            selected = bytes; sourceHash = hash; plain = candidatePlain;
        }
        using var data = new MemoryStream(selected!, writable: false);
        if (!plain) { _ = ReadPack(data, code); return (selected!, sourceHash!); }
        _ = ReadPackJson(data, code);
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(selected!);
        if (compressed.Length > MaxArchive) throw new InvalidDataException("压缩后的语言包超过大小限制。");
        return (compressed.ToArray(), sourceHash!);
    }

    private static async Task<byte[]> ReadZipEntryAsync(ZipArchive zip, string name, int limit, CancellationToken token)
    {
        var entry = zip.GetEntry(name);
        if (entry is null || entry.Length is <= 0 || entry.Length > limit ||
            zip.Entries.Count(item => string.Equals(item.FullName, name, StringComparison.Ordinal)) != 1)
            throw new InvalidDataException("Missing, duplicated or oversized language bundle entry.");
        using var input = entry.Open();
        var bytes = await ReadLimitedAsync(input, limit, token).ConfigureAwait(false);
        if (bytes.LongLength != entry.Length) throw new InvalidDataException("语言压缩包条目被截断。");
        return bytes;
    }

    private static async Task<byte[]> ReadFileAsync(string path, int limit, CancellationToken token)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 || input.Length > limit) throw new InvalidDataException("Invalid language file size.");
        return await ReadLimitedAsync(input, limit, token).ConfigureAwait(false);
    }
}
