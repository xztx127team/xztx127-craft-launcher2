using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;

namespace XCL2.App.Services;

/// <summary>Owns local, data-only packs for the optional offline languages.</summary>
internal static partial class DownloadedLanguagePacks
{
    private const string Repository = "https://raw.githubusercontent.com/adorable189/xcl2lang/main/";
    private const int MaxArchive = 2 * 1024 * 1024;
    private const int MaxContent = 8 * 1024 * 1024;
    private const int MaxManifest = 128 * 1024;
    private const long MaxBundle = 110L * 1024 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromDays(3);
    private static readonly HttpClient Http = LauncherHttpClientFactory.Create(allowAutoRedirect: false, useCookies: false);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);
    private static CancellationTokenSource? _maintenance;
    private static Task? _worker;
    private static string? _activeCode;

    internal static string DirectoryPath => Path.Combine(
        Path.GetDirectoryName(ConfigService.Active?.ConfigPath)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XCL2"), "lang");

    private static string PackPath(string code)
    {
        if (!LocalizationService.SupportedLanguages.Any(x => x.Downloadable && x.Code == code))
            throw new ArgumentException("Unknown downloadable language.", nameof(code));
        return Path.Combine(DirectoryPath, code + ".json.gz");
    }

    internal static bool Exists(string code) => File.Exists(PackPath(code));

    internal static Dictionary<string, string> ReadLocal(string code)
    {
        using var stream = new FileStream(PackPath(code), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is <= 0 or > MaxArchive) throw new InvalidDataException("Invalid language pack size.");
        return ReadPack(stream, code);
    }

    private static Dictionary<string, string> ReadPack(Stream packed, string code)
    {
        using var gzip = new GZipStream(packed, CompressionMode.Decompress, leaveOpen: true);
        using var json = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = gzip.Read(buffer)) != 0)
        {
            if (json.Length + read > MaxContent) throw new InvalidDataException("Language pack is too large.");
            json.Write(buffer, 0, read);
        }
        json.Position = 0;
        return ReadPackJson(json, code);
    }

    private static Dictionary<string, string> ReadPackJson(Stream json, string code)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema)
            || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1
            || !root.TryGetProperty("code", out var culture) || culture.ValueKind != JsonValueKind.String || culture.GetString() != code
            || !root.TryGetProperty("strings", out var strings))
            throw new InvalidDataException("Unsupported language pack.");
        var entries = LocalizationJsonCatalog.ReadEntries(strings);
        if (entries.Count == 0 || entries.Any(x => x.Key.Length > 256 || x.Value.Length > 65536))
            throw new InvalidDataException("Invalid language entries.");
        return entries;
    }

    // A successful local read is sufficient, including when GitHub is unreachable.
    internal static Task EnsureInstalledAsync(string code, CancellationToken cancellation) =>
        InstallSelectionAsync(new[] { code }, cancellation);

    internal static async Task InstallSelectionAsync(IEnumerable<string> codes, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)>? progress = null)
    {
        byte[]? manifest = null;
        foreach (var code in codes)
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report((code, false));
            var gate = Gates.GetOrAdd(code, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                try
                {
                    _ = await Task.Run(() => ReadLocal(code), cancellation).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    timeout.CancelAfter(TimeSpan.FromSeconds(35));
                    manifest ??= await DownloadAsync("manifest.json", MaxManifest, timeout.Token).ConfigureAwait(false);
                    await FetchAsync(code, timeout.Token, manifest).ConfigureAwait(false);
                    RecordCheck(code);
                }
            }
            finally { gate.Release(); }
            progress?.Report((code, true));
        }
    }

    internal static Task InstallFromZipAsync(string fileName, IReadOnlyList<string> codes, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)> progress) => Task.Run(async () =>
    {
        using var source = OpenBundle(fileName);
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        await ImportBundleAsync(zip, codes, cancellation, progress, keepInstalled: false).ConfigureAwait(false);
    }, cancellation);

    private static async Task ImportBundleAsync(ZipArchive zip, IReadOnlyList<string> codes, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)>? progress, bool keepInstalled)
    {
        string prefix = FindIndexPrefix(zip) ?? throw new InvalidDataException("The language bundle index is missing.");
        var manifest = await ReadZipEntryAsync(zip, prefix + "manifest.json", MaxManifest, cancellation).ConfigureAwait(false);
        foreach (var code in codes)
        {
            cancellation.ThrowIfCancellationRequested();
            _ = PackPath(code);
            progress?.Report((code, false));
            var (hash, length) = ReadManifestEntry(manifest, code);
            var bytes = await ReadZipEntryAsync(zip, prefix + "packs/" + code + ".json.gz", length, cancellation).ConfigureAwait(false);
            VerifyPack(bytes, code, hash, length);
            await CommitManualAsync(code, bytes, hash, cancellation, keepInstalled).ConfigureAwait(false);
            progress?.Report((code, true));
        }
    }

    // Called on the dispatcher after applying the selected language. Keep checking only
    // this selection, including during a long-running session. Normal updates apply on
    // next activation; only an upgraded install with a missing pack needs a live refresh.
    internal static void SetActive(string? code, bool needsFirstLoad, Action reload, Dispatcher dispatcher)
    {
        if (code == _activeCode) return;
        if (_maintenance is { } previous)
        {
            previous.Cancel();
            _ = _worker!.ContinueWith(_ => previous.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        _activeCode = code;
        _maintenance = null;
        _worker = null;
        if (code is null) return;
        var gate = Gates.GetOrAdd(code, static _ => new SemaphoreSlim(1, 1));
        var owner = new CancellationTokenSource();
        _maintenance = owner;
        _worker = Task.Run(async () =>
        {
            var token = owner.Token;
            try
            {
                var elapsed = DateTime.UtcNow - File.GetLastWriteTimeUtc(PackPath(code) + ".checked");
                if (!needsFirstLoad && elapsed >= TimeSpan.Zero && elapsed < Interval)
                    await Task.Delay(Interval - elapsed, token).ConfigureAwait(false);
                while (true)
                {
                    var checkedSuccessfully = false;
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        await FetchAsync(code, token).ConfigureAwait(false);
                        checkedSuccessfully = true;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    { ErrorPresenter.LogFallback($"Check offline language pack ({code})", ex); }
                    finally
                    {
                        if (!token.IsCancellationRequested) RecordCheck(code);
                        gate.Release();
                    }
                    token.ThrowIfCancellationRequested();
                    if (checkedSuccessfully && needsFirstLoad && !dispatcher.HasShutdownStarted)
                    {
                        needsFirstLoad = await dispatcher.InvokeAsync(() =>
                        {
                            if (!token.IsCancellationRequested && LocalizationService.CurrentLanguageCode == code
                                && LocalizationService.CurrentPackMissing) reload();
                            return LocalizationService.CurrentPackMissing;
                        }, DispatcherPriority.Background, token);
                    }
                    await Task.Delay(Interval, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || dispatcher.HasShutdownStarted) { }
            catch (Exception ex) { ErrorPresenter.LogFallback($"Maintain offline language pack ({code})", ex); }
        });
    }

    private static void RecordCheck(string code)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            using var file = new FileStream(PackPath(code) + ".checked", FileMode.Create, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            file.WriteByte(1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ErrorPresenter.LogFallback("Save language check timestamp", ex); }
    }

    private static async Task FetchAsync(string code, CancellationToken cancellation, byte[]? manifest = null)
    {
        var path = PackPath(code);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        manifest ??= await DownloadAsync("manifest.json", MaxManifest, token).ConfigureAwait(false);
        var (hash, length) = ReadManifestEntry(manifest, code);
        if (await LocalMatchesAsync(path, hash, length, token).ConfigureAwait(false)) return;
        var packed = await DownloadAsync("packs/" + code + ".json.gz", length, token).ConfigureAwait(false);
        VerifyPack(packed, code, hash, length);
        await SaveAsync(path, packed, token).ConfigureAwait(false);
    }

    private static (string Hash, int Length) ReadManifestEntry(byte[] manifest, string code)
    {
        using var document = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = 4 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema)
            || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1
            || !root.TryGetProperty("languages", out var languages) || languages.ValueKind != JsonValueKind.Object
            || !languages.TryGetProperty(code, out var entry) || entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("sha256", out var digest) || digest.ValueKind != JsonValueKind.String
            || digest.GetString() is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit)
            || !entry.TryGetProperty("bytes", out var size) || size.ValueKind != JsonValueKind.Number
            || !size.TryGetInt32(out var length) || length is <= 0 or > MaxArchive)
            throw new InvalidDataException("Missing or invalid language manifest entry.");
        return (hash, length);
    }

    private static async Task<bool> LocalMatchesAsync(string path, string hash, int length, CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        using var local = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return local.Length == length && Matches(await SHA256.HashDataAsync(local, token).ConfigureAwait(false), hash);
    }

    private static void VerifyPack(byte[] packed, string code, string hash, int length)
    {
        if (packed.Length != length || !Matches(SHA256.HashData(packed), hash))
            throw new InvalidDataException("Language pack checksum mismatch.");
        using var data = new MemoryStream(packed, writable: false);
        _ = ReadPack(data, code);
    }

    private static async Task SaveAsync(string path, byte[] packed, CancellationToken token)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, packed, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException ex) { ErrorPresenter.LogFallback("Clean language pack download", ex); }
        }

    }

    private static bool Matches(byte[] bytes, string hash)
        => string.Equals(Convert.ToHexString(bytes), hash, StringComparison.OrdinalIgnoreCase);

    private static async Task<byte[]> DownloadAsync(string relative, int limit, CancellationToken token)
    {
        using var response = await Http.GetAsync(Repository + relative, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Language download is too large.");
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return await ReadLimitedAsync(input, limit, token).ConfigureAwait(false);
        }
        catch (IOException ex) { throw new HttpRequestException("The language pack transfer was interrupted.", ex); }
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream input, int limit, CancellationToken token)
    {
        using var data = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (data.Length + read > limit) throw new InvalidDataException("Language download is too large.");
            data.Write(buffer, 0, read);
        }
        return data.ToArray();
    }
}
