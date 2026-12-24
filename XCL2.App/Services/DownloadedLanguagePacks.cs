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
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("语言包必须是 JSON 对象。");
        JsonElement strings;
        if (root.TryGetProperty("schema", out var schema))
        {
            if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1 ||
                !root.TryGetProperty("code", out var culture) || culture.ValueKind != JsonValueKind.String || culture.GetString() != code ||
                !root.TryGetProperty("strings", out strings) || root.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != root.EnumerateObject().Count())
                throw new InvalidDataException("语言包格式或语言标识不匹配。");
        }
        else strings = root; // Plain data-only catalogues use their discovered locale filename.
        var entries = LocalizationJsonCatalog.ReadEntries(strings);
        if (entries.Count is 0 or > 100000 || entries.Any(x => x.Key.Length > 256 || x.Value.Length > 65536))
            throw new InvalidDataException("语言条目为空或超过限制。");
        return entries;
    }

    // A successful local read is sufficient, including when GitHub is unreachable.
    internal static async Task EnsureInstalledAsync(string code, CancellationToken cancellation)
    {
        try { await InstallSelectionAsync(new[] { code }, cancellation).ConfigureAwait(false); }
        catch (Exception ex) when (CanUseMirror(ex, cancellation))
        {
            ErrorPresenter.LogFallback("GitHub language pack, switching to HTTPS mirror", ex);
            await InstallFromMirrorAsync(new[] { code }, cancellation).ConfigureAwait(false);
        }
    }

    internal static bool CanUseMirror(Exception error, CancellationToken ct) =>
        !ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException or JsonException
            or IOException or InvalidDataException or KeyNotFoundException or FormatException;

    internal static async Task InstallSelectionAsync(IEnumerable<string> codes, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)>? progress = null)
    {
        RepositoryIndex? repository = null;
        foreach (var code in codes.Distinct(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            _ = PackPath(code);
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
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    repository ??= await ReadRepositoryAsync(timeout.Token).ConfigureAwait(false);
                    await FetchAsync(code, timeout.Token, repository).ConfigureAwait(false);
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
        using var zip = AiBoundedArchive.Open(source, 4096, cancellation);
        await ImportBundleAsync(zip, codes, cancellation, progress, keepInstalled: false).ConfigureAwait(false);
    }, cancellation);

    private static async Task ImportBundleAsync(ZipArchive zip, IReadOnlyList<string> codes, CancellationToken cancellation,
        IProgress<(string Code, bool Ready)>? progress, bool keepInstalled)
    {
        foreach (var code in codes)
        {
            cancellation.ThrowIfCancellationRequested();
            _ = PackPath(code);
            progress?.Report((code, false));
            var pack = await ReadBundleLanguageAsync(zip, code, cancellation).ConfigureAwait(false);
            await CommitManualAsync(code, pack.Packed, pack.SourceHash, cancellation, keepInstalled).ConfigureAwait(false);
            progress?.Report((code, true));
        }
    }

    // Called on the dispatcher after applying the selected language. Keep checking only
    // this selection, including during a long-running session. Normal updates apply on
    // next activation; only an upgraded install with a missing pack needs a live refresh.
    internal static void SetActive(string? code, bool needsFirstLoad, Func<Task> reload, Dispatcher dispatcher)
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
                    try
                    {
                        // Mirror imports acquire the same per-locale gate. Never hold it while falling back.
                        if (needsFirstLoad) await EnsureInstalledAsync(code, token).ConfigureAwait(false);
                        else
                        {
                            try
                            {
                                await gate.WaitAsync(token).ConfigureAwait(false);
                                try { await FetchAsync(code, token).ConfigureAwait(false); }
                                finally { gate.Release(); }
                            }
                            catch (Exception ex) when (CanUseMirror(ex, token))
                            {
                                // Repair an absent/corrupt local copy. Never downgrade a working
                                // pack to a potentially older mirror when GitHub is offline.
                                if (HasUsablePack(code)) throw;
                                await InstallFromMirrorAsync(new[] { code }, token).ConfigureAwait(false);
                            }
                        }
                        RecordCheck(code);
                        checkedSuccessfully = true;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    { ErrorPresenter.LogFallback($"Check offline language pack ({code})", ex); }
                    token.ThrowIfCancellationRequested();
                    if (checkedSuccessfully && needsFirstLoad && !dispatcher.HasShutdownStarted)
                    {
                        var pendingReload = await dispatcher.InvokeAsync(() =>
                            !token.IsCancellationRequested && LocalizationService.CurrentLanguageCode == code
                                && LocalizationService.CurrentPackMissing ? reload() : Task.CompletedTask,
                            DispatcherPriority.Background, token);
                        await pendingReload.ConfigureAwait(false);
                        needsFirstLoad = await dispatcher.InvokeAsync(() => LocalizationService.CurrentPackMissing,
                            DispatcherPriority.Background, token);
                    }
                    await Task.Delay(checkedSuccessfully ? Interval : TimeSpan.FromMinutes(15), token).ConfigureAwait(false);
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

    private sealed record RepositoryReceipt(string Blob, string LocalHash, int LocalLength, string Revision);

    private static async Task FetchAsync(string code, CancellationToken cancellation, RepositoryIndex? repository = null)
    {
        var path = PackPath(code);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        repository ??= await ReadRepositoryAsync(token).ConfigureAwait(false);
        if (!repository.Packs.TryGetValue(code, out var file))
            throw new InvalidDataException($"GitHub 当前提交没有提供语言 {code}。请刷新目录或导入该语言文件。");
        if (file.Sha256 != null && !IsPlainJson(file.Path) && await LocalMatchesAsync(path, file.Sha256, file.Size, token).ConfigureAwait(false))
        {
            _ = ReadLocal(code);
            return;
        }
        try
        {
            var receiptFile = path + ".github.json";
            if (File.Exists(receiptFile))
            {
                var receiptBytes = await ReadFileAsync(receiptFile, 4096, token).ConfigureAwait(false);
                var receipt = JsonSerializer.Deserialize<RepositoryReceipt>(receiptBytes);
                if (receipt != null && receipt.Blob == file.Blob && receipt.LocalLength is > 0 and <= MaxArchive &&
                    receipt.LocalHash is { Length: 64 } && receipt.LocalHash.All(char.IsAsciiHexDigit) &&
                    await LocalMatchesAsync(path, receipt.LocalHash, receipt.LocalLength, token).ConfigureAwait(false))
                {
                    _ = ReadLocal(code);
                    return;
                }
            }
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException)
        { ErrorPresenter.LogFallback("Read language repository receipt", error); }
        var downloaded = await ReadLanguageFileAsync(file, repository.Revision, token).ConfigureAwait(false);
        if (downloaded.Length != file.Size || file.Sha256 != null && !Matches(SHA256.HashData(downloaded), file.Sha256))
            throw new InvalidDataException($"语言文件与同一提交中的清单不一致：{file.Path}");
        byte[] packed;
        using (var data = new MemoryStream(downloaded, writable: false))
        {
            if (IsPlainJson(file.Path))
            {
                _ = ReadPackJson(data, code);
                using var output = new MemoryStream();
                using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(downloaded);
                if (output.Length > MaxArchive) throw new InvalidDataException("压缩后的语言包超过大小限制。");
                packed = output.ToArray();
            }
            else { _ = ReadPack(data, code); packed = downloaded; }
        }
        packed = await RemoveUnsafeTranslationsAsync(packed, code, token).ConfigureAwait(false);
        await SaveAsync(path, packed, token).ConfigureAwait(false);
        var receiptData = JsonSerializer.SerializeToUtf8Bytes(new RepositoryReceipt(file.Blob,
            Convert.ToHexString(SHA256.HashData(packed)), packed.Length, repository.Revision));
        await SaveAsync(path + ".github.json", receiptData, CancellationToken.None).ConfigureAwait(false);
    }

    private static JsonDocument ParseLanguageManifest(byte[] manifest)
    {
        var options = new JsonDocumentOptions { MaxDepth = 4 };
        try { return JsonDocument.Parse(manifest, options); }
        catch (JsonException)
        {
            // Some published manifests omit a comma between consecutive locale records.
            // Only repair that separator. The normal schema, uniqueness and digest checks still apply.
            var text = new System.Text.UTF8Encoding(false, true).GetString(manifest);
            var fixedText = System.Text.RegularExpressions.Regex.Replace(text,
                @"(?m)^(\s*\})[ \t]*\r?\n(?=[ \t]*""[A-Za-z0-9-]{2,64}""\s*:\s*\{)", "$1,\n",
                System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
            return JsonDocument.Parse(fixedText, options);
        }
    }

    private static Dictionary<string, (string Hash, int Length)> ReadManifest(byte[] manifest)
    {
        using var document = ParseLanguageManifest(manifest);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema)
            || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1
            || !root.TryGetProperty("languages", out var languages) || languages.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("语言清单格式不受支持。");
        var result = new Dictionary<string, (string Hash, int Length)>(StringComparer.Ordinal);
        foreach (var property in languages.EnumerateObject())
        {
            var entry = property.Value;
            if (property.Name.Length is < 2 or > 64 || property.Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-') ||
                entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("sha256", out var digest) ||
                digest.ValueKind != JsonValueKind.String || digest.GetString() is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit) ||
                !entry.TryGetProperty("bytes", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt32(out var length) || length is <= 0 or > MaxContent ||
                !result.TryAdd(property.Name, (hash, length)))
                throw new InvalidDataException("语言清单包含重复、无效的语言或摘要信息。");
        }
        return result;
    }

    private static (string Hash, int Length) ReadManifestEntry(byte[] manifest, string code)
    {
        var entries = ReadManifest(manifest);
        if (!entries.TryGetValue(code, out var entry) || entry.Length > MaxArchive)
            throw new InvalidDataException($"语言清单缺少有效条目：{code}");
        return entry;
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

    private static async Task<byte[]> RemoveUnsafeTranslationsAsync(byte[] packed, string code, CancellationToken token)
    {
        using var input = new MemoryStream(packed, writable: false);
        var entries = ReadPack(input, code);
        var baseline = await LocalizationService.GetBuiltInSourceStringsSnapshotAsync(token).ConfigureAwait(false);
        var rejected = new List<string>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (baseline.TryGetValue(entry.Key, out var original) &&
                (original.Contains('{') || original.Contains('}') || entry.Value.Contains('{') || entry.Value.Contains('}')) &&
                !OnlineBetaUiTranslation.Validate(original, entry.Value)) rejected.Add(entry.Key);
        }
        if (rejected.Count == 0) return packed;
        foreach (var key in rejected) entries.Remove(key);
        if (entries.Count == 0) throw new InvalidDataException("语言包没有可安全使用的条目，占位符与内置界面不匹配。");
        // Retain usable translations; the existing built-in fallback fills rejected keys.
        // Never patch format strings by guessing argument positions or replacing braces.
        var json = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, code, strings = entries });
        if (json.Length > MaxContent) throw new InvalidDataException("语言包超过解压大小限制。");
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(json);
        if (output.Length > MaxArchive) throw new InvalidDataException("语言包超过压缩大小限制。");
        LauncherLogService.AppendLine($"[语言包] {code} 有 {rejected.Count} 条格式占位符不匹配，已保留内置回退文本。");
        return output.ToArray();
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
