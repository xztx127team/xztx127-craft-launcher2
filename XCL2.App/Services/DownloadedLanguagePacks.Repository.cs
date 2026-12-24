using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class DownloadedLanguagePacks
{
    private const string RepositoryApi = "https://api.github.com/repos/adorable0127/xcllang/";
    private const int MaxTreeBytes = 4 * 1024 * 1024;
    private static readonly SemaphoreSlim RepositoryGate = new(1, 1);
    private static readonly ConcurrentDictionary<string, ApiSnapshot> ApiSnapshots = new(StringComparer.Ordinal);
    private static RepositoryIndex? _repositoryIndex;
    private static DateTime _repositoryReadUtc;
    private sealed record ApiSnapshot(byte[] Bytes, string? ETag);
    private sealed record RepositoryFile(string Path, string Blob, int Size, string? Sha256 = null);
    private sealed record RepositoryIndex(string Revision, IReadOnlyDictionary<string, RepositoryFile> Packs);
    internal sealed record AvailableLanguagePack(string Code, string Path, int Bytes, bool HasManifestChecksum);
    internal sealed record RepositoryCatalog(string Revision, IReadOnlyList<AvailableLanguagePack> Languages);

    internal static async Task<RepositoryCatalog> DiscoverAsync(CancellationToken cancellation, bool refresh = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var index = await ReadRepositoryAsync(timeout.Token, refresh).ConfigureAwait(false);
            return new RepositoryCatalog(index.Revision, index.Packs.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new AvailableLanguagePack(pair.Key, pair.Value.Path, pair.Value.Size, pair.Value.Sha256 != null)).ToArray());
        }
        catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
        { throw new HttpRequestException("读取 GitHub 语言目录超时。可以重试，已安装的语言仍可离线使用。", error); }
    }

    // Prefer an immutable Git tree. Raw fallback requires per-language SHA-256 and size.
    private static async Task<RepositoryIndex> ReadRepositoryAsync(CancellationToken token, bool refresh = false)
    {
        await RepositoryGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!refresh && _repositoryIndex != null && DateTime.UtcNow - _repositoryReadUtc < TimeSpan.FromMinutes(5))
                return _repositoryIndex;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            attempt.CancelAfter(TimeSpan.FromSeconds(12));
            try { _repositoryIndex = await ReadCommitIndexAsync(attempt.Token).ConfigureAwait(false); }
            catch (Exception error) when (CanUseMirror(error, token))
            {
                // Raw GitHub remains available independently of REST quotas. Pin each
                // selected payload by the manifest digest even if HEAD changes mid-batch.
                var manifest = await ReadRawAsync("HEAD", "manifest.json", MaxManifest, token).ConfigureAwait(false);
                var records = ReadManifest(manifest);
                var packs = new Dictionary<string, RepositoryFile>(StringComparer.Ordinal);
                foreach (var language in LocalizationService.SupportedLanguages.Where(item => item.Downloadable))
                    if (records.TryGetValue(language.Code, out var record) && record.Length <= MaxArchive)
                        packs.Add(language.Code, new RepositoryFile("packs/" + language.Code + ".json.gz",
                            "sha256:" + record.Hash, record.Length, record.Hash));
                if (packs.Count == 0) throw new InvalidDataException("GitHub 清单中没有匹配的语言。", error);
                _repositoryIndex = new RepositoryIndex("HEAD", packs);
            }
            _repositoryReadUtc = DateTime.UtcNow;
            return _repositoryIndex;
        }
        finally { RepositoryGate.Release(); }
    }

    private static async Task<RepositoryIndex> ReadCommitIndexAsync(CancellationToken token)
    {
        using var metadata = await ReadApiJsonAsync("", 256 * 1024, token).ConfigureAwait(false);
        var branch = ReadString(metadata.RootElement, "default_branch");
        if (string.IsNullOrWhiteSpace(branch) || branch.Length > 256)
            throw new InvalidDataException("GitHub 仓库没有有效的默认分支。");
        using var reference = await ReadApiJsonAsync("git/ref/heads/" + string.Join("/", branch.Split('/').Select(Uri.EscapeDataString)),
            64 * 1024, token).ConfigureAwait(false);
        if (!reference.RootElement.TryGetProperty("object", out var commitRef) || ReadString(commitRef, "type") != "commit")
            throw new InvalidDataException("GitHub 默认分支没有指向有效提交。");
        var revision = ReadSha(commitRef);
        using var commit = await ReadApiJsonAsync("git/commits/" + revision, 256 * 1024, token, immutable: true).ConfigureAwait(false);
        if (ReadSha(commit.RootElement) != revision || !commit.RootElement.TryGetProperty("tree", out var rootTree))
            throw new InvalidDataException("GitHub 提交与目录版本不一致。");
        var treeId = ReadSha(rootTree);
        var blobs = await ReadTreeFilesAsync(treeId, token).ConfigureAwait(false);
        var manifests = new Dictionary<string, Dictionary<string, (string Hash, int Length)>>(StringComparer.Ordinal);
        foreach (var file in blobs.Values.Where(file => Path.GetFileName(file.Path) == "manifest.json"))
        {
            if (file.Size > MaxManifest) throw new InvalidDataException("语言清单超过大小限制。");
            var bytes = await ReadBlobAsync(file.Blob, MaxManifest, token, cache: true).ConfigureAwait(false);
            manifests[file.Path[..^"manifest.json".Length]] = ReadManifest(bytes);
        }
        var packs = new Dictionary<string, RepositoryFile>(StringComparer.Ordinal);
        foreach (var language in LocalizationService.SupportedLanguages.Where(language => language.Downloadable))
        {
            var candidates = blobs.Values.Where(file =>
                string.Equals(Path.GetFileName(file.Path), language.Code + ".json.gz", StringComparison.Ordinal) ||
                string.Equals(Path.GetFileName(file.Path), language.Code + ".json", StringComparison.Ordinal)).ToArray();
            if (candidates.Length == 0) continue;
            var validated = new List<RepositoryFile>();
            foreach (var candidate in candidates)
            {
                var limit = IsPlainJson(candidate.Path) ? MaxContent : MaxArchive;
                if (candidate.Size <= 0 || candidate.Size > limit)
                    throw new InvalidDataException($"语言文件大小无效：{candidate.Path}");
                var folder = candidate.Path[..(candidate.Path.LastIndexOf('/') + 1)];
                var manifest = manifests.Where(pair => folder.StartsWith(pair.Key, StringComparison.Ordinal))
                    .OrderByDescending(pair => pair.Key.Length).Select(pair => pair.Value).FirstOrDefault();
                if (manifest != null && manifest.TryGetValue(language.Code, out var expected))
                {
                    if (candidate.Size != expected.Length)
                        throw new InvalidDataException($"语言清单与仓库文件大小不一致：{candidate.Path}");
                    validated.Add(candidate with { Sha256 = expected.Hash });
                }
                else validated.Add(candidate);
            }
            // The live repository carries identical root/packs copies. Accept those,
            // but never silently pick among two different payloads for one locale.
            if (validated.Select(file => file.Blob).Distinct(StringComparer.Ordinal).Count() != 1)
                throw new InvalidDataException($"GitHub 中存在内容不同的同语言候选：{language.Code}，请维护者消除歧义。");
            packs[language.Code] = validated.OrderByDescending(file => file.Sha256 != null)
                .ThenBy(file => file.Path.Count(character => character == '/')).ThenBy(file => file.Path, StringComparer.Ordinal).First();
        }
        if (packs.Count == 0) throw new InvalidDataException("GitHub 当前提交中没有可识别的语言 JSON / JSON.GZ 文件。");
        return new RepositoryIndex(revision, packs);
    }

    private static async Task<Dictionary<string, RepositoryFile>> ReadTreeFilesAsync(string rootId, CancellationToken token)
    {
        using var recursive = await ReadApiJsonAsync("git/trees/" + rootId + "?recursive=1", MaxTreeBytes, token, immutable: true).ConfigureAwait(false);
        var root = recursive.RootElement;
        if (ReadSha(root) != rootId || !root.TryGetProperty("truncated", out var truncated) ||
            truncated.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("GitHub 目录响应缺少完整性信息。");
        var files = new Dictionary<string, RepositoryFile>(StringComparer.Ordinal);
        var total = 0;
        void AddEntries(JsonElement tree, string prefix, Queue<(string Id, string Prefix)>? pending)
        {
            if (!tree.TryGetProperty("tree", out var entries) || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("GitHub 目录响应无效。");
            foreach (var entry in entries.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (++total > 50000) throw new InvalidDataException("语言仓库目录过大，未使用不完整列表。");
                var relative = ReadString(entry, "path") ?? throw new InvalidDataException("语言仓库条目没有路径。");
                ValidateRepositoryPath(relative);
                var path = prefix + relative;
                if (path.Length > 1024) throw new InvalidDataException("语言仓库路径过长。");
                var type = ReadString(entry, "type");
                if (type == "tree" && pending != null) pending.Enqueue((ReadSha(entry), path + "/"));
                if (type != "blob" || ReadString(entry, "mode") is not ("100644" or "100755")) continue;
                if (!entry.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt32(out var length) || length < 0 ||
                    !files.TryAdd(path, new RepositoryFile(path, ReadSha(entry), length)))
                    throw new InvalidDataException("语言仓库存在重复或无效文件条目。");
            }
        }
        if (truncated.ValueKind == JsonValueKind.False) AddEntries(root, "", null);
        else
        {
            // Git Trees has no page parameter. A truncated recursive response must be
            // replaced by bounded traversal of non-recursive, immutable child trees.
            var pending = new Queue<(string Id, string Prefix)>();
            pending.Enqueue((rootId, ""));
            var traversed = 0;
            while (pending.TryDequeue(out var next))
            {
                if (++traversed > 128 || next.Prefix.Count(character => character == '/') > 12)
                    throw new InvalidDataException("语言仓库目录层级或数量超过限制，未使用截断结果。");
                using var tree = await ReadApiJsonAsync("git/trees/" + next.Id, MaxTreeBytes, token, immutable: true).ConfigureAwait(false);
                if (ReadSha(tree.RootElement) != next.Id || !tree.RootElement.TryGetProperty("truncated", out var incomplete) || incomplete.ValueKind != JsonValueKind.False)
                    throw new InvalidDataException("GitHub 子目录仍被截断，无法安全列举语言包。");
                AddEntries(tree.RootElement, next.Prefix, pending);
            }
        }
        return files;
    }

    private static void ValidateRepositoryPath(string path)
    {
        if (path.Length == 0 || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) ||
            path.Split('/').Any(part => part.Length == 0 || part is "." or ".."))
            throw new InvalidDataException("语言仓库包含无效相对路径。");
    }

    private static string? ReadString(JsonElement entry, string name)
        => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string ReadSha(JsonElement entry)
    {
        var sha = ReadString(entry, "sha");
        return sha is { Length: 40 } && sha.All(char.IsAsciiHexDigit) ? sha.ToLowerInvariant()
            : throw new InvalidDataException("GitHub 对象标识无效。");
    }

    private static async Task<byte[]> ReadBlobAsync(string sha, int limit, CancellationToken token, bool cache = false)
    {
        using var blob = await ReadApiJsonAsync("git/blobs/" + sha, checked(limit * 2 + 4096), token, immutable: cache, cache: cache).ConfigureAwait(false);
        var root = blob.RootElement;
        if (ReadString(root, "encoding") != "base64" || ReadSha(root) != sha
            || !root.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number || !length.TryGetInt32(out var size) || size <= 0 || size > limit
            || ReadString(root, "content") is not string encoded)
            throw new InvalidDataException("GitHub 语言文件响应无效或超过大小限制。");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException error) { throw new InvalidDataException("GitHub 语言文件 Base64 数据无效。", error); }
        if (bytes.Length != size) throw new InvalidDataException("GitHub 语言文件传输不完整。");
        VerifyBlob(bytes, sha);
        return bytes;
    }

    private static void VerifyBlob(byte[] bytes, string sha)
    {
        int size = bytes.Length;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes("blob " + size.ToString(CultureInfo.InvariantCulture) + "\0"));
        hash.AppendData(bytes);
        if (!Matches(hash.GetHashAndReset(), sha)) throw new InvalidDataException("GitHub 语言文件与所选提交的 Git 对象摘要不一致。");
    }

    private static async Task<byte[]> ReadRawAsync(string revision, string relative, int limit, CancellationToken token)
    {
        var path = string.Join("/", relative.Split('/').Select(Uri.EscapeDataString));
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(TimeSpan.FromSeconds(12));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://raw.githubusercontent.com/adorable0127/xcllang/{revision}/{path}");
        request.Headers.UserAgent.ParseAdd("XCL2-Launcher/2.3");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(attempt.Token).ConfigureAwait(false);
        return await ReadLimitedAsync(stream, limit, attempt.Token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadLanguageFileAsync(RepositoryFile file, string revision, CancellationToken token)
    {
        try
        {
            var bytes = await ReadRawAsync(revision, file.Path, file.Size, token).ConfigureAwait(false);
            if (bytes.Length != file.Size) throw new InvalidDataException("GitHub 语言文件传输不完整。");
            if (revision != "HEAD") VerifyBlob(bytes, file.Blob);
            else if (file.Sha256 == null || !Matches(SHA256.HashData(bytes), file.Sha256))
                throw new InvalidDataException("GitHub 语言文件校验失败。");
            return bytes;
        }
        catch (Exception error) when (CanUseMirror(error, token))
        {
            // FetchAsync verifies size and SHA-256 again before parsing or writing the root copy.
            if (revision == "HEAD")
                return await ReadRawAsync(revision, Path.GetFileName(file.Path), file.Size, token).ConfigureAwait(false);
            return await ReadBlobAsync(file.Blob, file.Size, token).ConfigureAwait(false);
        }
    }

    private static async Task<JsonDocument> ReadApiJsonAsync(string relative, int limit, CancellationToken token,
        bool immutable = false, bool cache = true)
    {
        ApiSnapshots.TryGetValue(relative, out var previous);
        if (immutable && previous != null && previous.Bytes.Length <= limit)
            return JsonDocument.Parse(previous.Bytes, new JsonDocumentOptions { MaxDepth = 12 });
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, relative.Length == 0 ? RepositoryApi.TrimEnd('/') : RepositoryApi + relative);
                request.Headers.UserAgent.ParseAdd("XCL2-Launcher/2.3");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
                if (previous?.ETag != null && EntityTagHeaderValue.TryParse(previous.ETag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotModified && previous != null)
                    return JsonDocument.Parse(previous.Bytes, new JsonDocumentOptions { MaxDepth = 12 });
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    var rateLimited = response.StatusCode == HttpStatusCode.TooManyRequests ||
                        response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
                    throw new HttpRequestException(rateLimited
                        ? "GitHub API 请求额度已用完，请稍后重试或使用已下载的语言包。"
                        : "GitHub 拒绝访问该语言仓库，请检查网络或代理设置。", null, response.StatusCode);
                }
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"GitHub 语言目录请求失败（HTTP {(int)response.StatusCode}，{(relative.Length == 0 ? "repo" : relative)}）。", null, response.StatusCode);
                if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("GitHub 语言响应超过大小限制。");
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var bytes = await ReadLimitedAsync(stream, limit, token).ConfigureAwait(false);
                if (response.Content.Headers.ContentLength is long expected && bytes.LongLength != expected)
                    throw new HttpRequestException("GitHub 语言响应被截断。");
                var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 });
                if (cache && bytes.Length <= 256 * 1024)
                {
                    if (ApiSnapshots.Count >= 128) ApiSnapshots.Clear();
                    ApiSnapshots[relative] = new ApiSnapshot(bytes, response.Headers.ETag?.ToString());
                }
                return document;
            }
            catch (Exception error) when (attempt < 2 && !token.IsCancellationRequested &&
                (error is IOException || error is HttpRequestException http &&
                    (http.StatusCode == null || (int)http.StatusCode >= 500 || http.StatusCode == HttpStatusCode.RequestTimeout)))
            { await Task.Delay(TimeSpan.FromMilliseconds(400 * (attempt + 1)), token).ConfigureAwait(false); }
        }
    }
}
