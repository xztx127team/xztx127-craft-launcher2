using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>统一镜像候选、进程内健康退避与有校验的原子下载。</summary>
public static class DownloadEndpoints
{
    private sealed class HostHealth
    {
        public int ConsecutiveFailures;
        public DateTime RetryAfterUtc;
        public int Penalty
        {
            get { lock (this) return DateTime.UtcNow < RetryAfterUtc ? ConsecutiveFailures : 0; }
        }
    }

    private static readonly SemaphoreSlim RangeConnections = AdaptiveDownloadConcurrency.RangeConnections;
    private static readonly ConcurrentDictionary<string, HostHealth> Health = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> RateLimits = new(StringComparer.OrdinalIgnoreCase);
    private sealed class SourceProbe
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public DateTime ExpiresUtc;
        public double ResponseMilliseconds = double.NaN;
    }
    private static readonly SemaphoreSlim ProbeConnections = new(4, 4);
    private static readonly ConcurrentDictionary<string, SourceProbe> SourceProbes = new(StringComparer.OrdinalIgnoreCase);
    public static bool PreferMirror => ConfigService.Active?.Config.Source == DownloadSource.BMCLAPI;

    public static void ReportFailure(string url, Exception? error = null)
    {
        // A per-file rejection is not evidence that every file on this host is broken.
        if (error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or
            System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized or
            System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.MethodNotAllowed or
            System.Net.HttpStatusCode.RequestedRangeNotSatisfiable }) return;
        if (HostOf(url) is not { } host) return;
        var health = Health.GetOrAdd(host, _ => new HostHealth());
        lock (health)
        {
            if (DateTime.UtcNow >= health.RetryAfterUtc) health.ConsecutiveFailures = 0;
            health.ConsecutiveFailures = Math.Min(health.ConsecutiveFailures + 1, 5);
            health.RetryAfterUtc = DateTime.UtcNow.AddSeconds(Math.Min(300, 15 * Math.Pow(2, health.ConsecutiveFailures)));
        }
    }

    public static void ReportSuccess(string url)
    {
        if (HostOf(url) is { } host) Health.TryRemove(host, out _);
    }

    private static string? HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;

    public static IReadOnlyList<string> Candidates(string officialUrl, bool preferMirror)
    {
        officialUrl = DownloadMirrorPolicy.UpgradeLegacyOfficialUrl(officialUrl);
        var mirrors = DownloadMirrorPolicy.Mirrors(officialUrl, ConfigService.Active?.Config.DownloadMirrors);
        var official = new[] { officialUrl }.Concat(DownloadMirrorPolicy.OfficialCdnAlternatives(officialUrl));
        return OrderCandidates(preferMirror ? mirrors.Concat(official) : official.Concat(mirrors));
    }

    public static string? ToMirror(string officialUrl) =>
        DownloadMirrorPolicy.Mirrors(officialUrl, ConfigService.Active?.Config.DownloadMirrors).FirstOrDefault();

    public static IReadOnlyList<string> AllCandidates(string officialUrl, bool preferMirror) => Candidates(officialUrl, preferMirror);

    public static IReadOnlyList<string> OrderCandidates(IEnumerable<string> candidates) => candidates
        .Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal)
        .OrderBy(url => Health.TryGetValue(HostOf(url) ?? "", out var h) ? h.Penalty : 0)
        .ThenBy(url => IsPreferredOfficialCdn(url) ? 0 : 1).ToArray();

    private static bool IsPreferredOfficialCdn(string url) =>
        DownloadMirrorPolicy.IsPreferredOfficialCdn(url, ConfigService.Active?.Config.DownloadMirrors);

    public static IReadOnlyList<string> UnhealthyHosts() =>
        Health.Where(kv => kv.Value.Penalty > 0).Select(kv => kv.Key).ToArray();

    public static void ResetHealth()
    {
        Health.Clear();
        RateLimits.Clear();
        SourceProbes.Clear();
    }

    /// <summary>Probe public download sources concurrently; reuse the host result for a batch of small files.</summary>
    internal static async Task<IReadOnlyList<string>> ProbeCandidatesAsync(HttpClient http,
        IReadOnlyList<string> candidates, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Never send credential-bearing/signed requests to another endpoint, including a HEAD probe.
        if (candidates.Count < 2 || HasCredentialHeaders(http) ||
            candidates.Any(url => !DownloadMirrorPolicy.MayMirror(url))) return candidates;
        if (SourceProbes.Count > 128) SourceProbes.Clear();
        using var probing = DownloadTransferPolicy.BeginPhase("探测下载源");
        var results = await Task.WhenAll(candidates.Take(8).Select(async url =>
        {
            if (IsRateLimited(url)) return (Url: url, Delay: double.MaxValue);
            var authority = new Uri(url).GetLeftPart(UriPartial.Authority);
            var state = SourceProbes.GetOrAdd(authority, _ => new SourceProbe());
            await state.Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (DateTime.UtcNow < state.ExpiresUtc) return (Url: url, Delay: state.ResponseMilliseconds);
                await ProbeConnections.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    using var request = new HttpRequestMessage(HttpMethod.Head, url);
                    var timer = Stopwatch.StartNew();
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    // Only a successful HEAD measures host latency. A missing artifact is
                    // local to this URL; 405/501 can cache unsupported HEAD without labelling
                    // the host slow. Neither response is a network health failure.
                    if (response.IsSuccessStatusCode)
                    {
                        state.ResponseMilliseconds = timer.Elapsed.TotalMilliseconds;
                        state.ExpiresUtc = DateTime.UtcNow.AddMinutes(2);
                    }
                    else if (response.StatusCode is System.Net.HttpStatusCode.MethodNotAllowed or System.Net.HttpStatusCode.NotImplemented)
                    {
                        state.ResponseMilliseconds = double.NaN;
                        state.ExpiresUtc = DateTime.UtcNow.AddMinutes(2);
                    }
                    else
                    {
                        RecordResponse(url, response);
                        // Do not cache 404 from one unsynchronised version for other files.
                        return (Url: url, Delay: double.NaN);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
                {
                    state.ResponseMilliseconds = double.MaxValue;
                    state.ExpiresUtc = DateTime.UtcNow.AddSeconds(20);
                    ReportFailure(url);
                }
                finally { ProbeConnections.Release(); }
                return (Url: url, Delay: state.ResponseMilliseconds);
            }
            finally { state.Gate.Release(); }
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var measured = results.GroupBy(result => result.Url, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Delay, StringComparer.Ordinal);
        var unknownLatency = results.Any(result => double.IsNaN(result.Delay));
        return candidates.OrderBy(url => Health.TryGetValue(HostOf(url) ?? "", out var health) ? health.Penalty : 0)
            .ThenBy(url => IsPreferredOfficialCdn(url) ? 0 : 1)
            // Preserve the API-supplied file host ahead of its official sibling when
            // both are healthy. A fast third-party mirror must not undo the CDN setting.
            // Unknown HEAD support is neutral: preserve configured order rather than
            // treating a healthy GET-only endpoint as the slowest host for two minutes.
            .ThenBy(url => unknownLatency || IsPreferredOfficialCdn(url) ? 0 : measured.GetValueOrDefault(url, double.MaxValue)).ToArray();
    }

    internal static bool IsRateLimited(string url) => HostOf(url) is { } host &&
        RateLimits.TryGetValue(host, out var until) && until > DateTimeOffset.UtcNow;

    internal static Task WaitBeforeRetryAsync(IEnumerable<string> candidates, CancellationToken ct, string? reason = null)
    {
        ct.ThrowIfCancellationRequested();
        var availableAt = candidates.Select(url =>
            RateLimits.TryGetValue(HostOf(url) ?? "", out var until) ? until : DateTimeOffset.MinValue)
            .DefaultIfEmpty(DateTimeOffset.MinValue).Min();
        var cooldown = availableAt - DateTimeOffset.UtcNow;
        if (cooldown > TimeSpan.FromSeconds(30))
            throw new IOException($"下载来源正在限流，请约 {Math.Ceiling(cooldown.TotalSeconds)} 秒后重试。");
        var delay = cooldown > TimeSpan.Zero ? cooldown + TimeSpan.FromMilliseconds(100) : TimeSpan.FromMilliseconds(500);
        return DownloadTransferPolicy.WaitRetryAsync(delay, ct, reason);
    }

    internal static void RecordResponse(string url, HttpResponseMessage response)
    {
        if (response.StatusCode is not (System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable) ||
            response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter == null ||
            HostOf(url) is not { } host) return;
        var now = DateTimeOffset.UtcNow;
        var until = response.Headers.RetryAfter?.Date ?? now + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5));
        if (until <= now) until = now.AddSeconds(1);
        // Never hammer a rate-limited server from each small-file/chunk worker. Other
        // hosts remain available immediately; cancellation never waits for this cooldown.
        RateLimits.AddOrUpdate(host, until, (_, previous) => previous > until ? previous : until);
    }

    // 复用同一主机的 HTTP/2 连接；旧服务器和兼容模式仍可使用 HTTP/1.1。
    internal static HttpRequestMessage CreateFileRequest(string url) => new(HttpMethod.Get, url)
    {
        Version = System.Net.HttpVersion.Version20,
        VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
    };

    internal static bool HasCredentialHeaders(HttpClient http) => http.DefaultRequestHeaders.Any(header =>
        header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
        header.Key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
        header.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
        header.Key.Contains("api-key", StringComparison.OrdinalIgnoreCase) ||
        header.Key.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
        header.Key.Contains("token", StringComparison.OrdinalIgnoreCase));

    internal static async Task<IReadOnlyList<string>> ResolveCandidatesAsync(HttpClient http, string officialUrl,
        bool preferMirror, string name, string? sha1, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // 不把认证头或可能含签名的 URL 转交给公共/自定义镜像。
        if (HasCredentialHeaders(http)) return new[] { officialUrl };
        officialUrl = DownloadMirrorPolicy.UpgradeLegacyOfficialUrl(officialUrl);
        if (!DownloadMirrorPolicy.MayMirror(officialUrl)) return new[] { officialUrl };
        var candidates = Candidates(officialUrl, preferMirror);
        if (ConfigService.Active?.Config.DownloadMirrors?.PreferCurseForgeCdn != false)
        {
            var cdn = await CurseForgeNeoForgeCdnService.TryResolveAsync(officialUrl, ct);
            if (!string.IsNullOrWhiteSpace(cdn))
                candidates = OrderCandidates(Candidates(cdn, preferMirror).Concat(candidates));
        }
        try
        {
            return OrderCandidates(await Plugins.PluginProviderRegistry.AddMirrorAsync(
                officialUrl, name, sha1, candidates, ct));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // An optional provider's own deadline must not discard official candidates.
            // User cancellation and explicit plugin cancellation still propagate.
            return candidates;
        }
    }

    internal static Task<string> PrepareRequestUrlAsync(HttpClient http, string url,
        string name, string? sha1, CancellationToken ct)
    {
        // Candidate selection alone is insufficient: an interceptor can replace a
        // direct authenticated request's origin after the mirror check has passed.
        // Private URLs must not be exposed to plugin callbacks either.
        if (HasCredentialHeaders(http) || !DownloadMirrorPolicy.MayMirror(url)) return Task.FromResult(url);
        return Plugins.PluginInterceptionRegistry.PrepareDownloadAsync(url, name, sha1, ct);
    }

    public static async Task<string> GetStringWithFallbackAsync(HttpClient http, string officialUrl,
        bool preferMirror, string friendlyMessage, CancellationToken ct = default,
        Action<JsonElement>? validateJson = null, string? expectedSha1 = null)
    {
        var candidates = await ResolveCandidatesAsync(http, officialUrl, preferMirror, "metadata.json", expectedSha1, ct);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new List<Task<string>>();
        var started = new List<Task<string>>();
        var next = 0;
        Exception? lastError = null;
        void StartNext()
        {
            while (next < candidates.Count)
            {
                var url = candidates[next++];
                if (IsRateLimited(url)) { lastError = new HttpRequestException("下载源正在限流，请稍后重试。"); continue; }
                var task = FetchMetadataCandidateAsync(http, url, expectedSha1, validateJson, lifetime.Token);
                pending.Add(task); started.Add(task); return;
            }
        }
        StartNext();
        try
        {
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                // One preferred request first; hedge only if it is still waiting.
                // At most two live requests, including body/schema validation.
                if (pending.Count == 1 && next < candidates.Count)
                {
                    var first = pending[0];
                    if (await Task.WhenAny(first, Task.Delay(350, lifetime.Token)).ConfigureAwait(false) != first)
                        StartNext();
                }
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);
                try
                {
                    var result = await finished.ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return result;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is not Plugins.PluginFlowCanceledException) { lastError = ex; }
                if (next < candidates.Count) StartNext();
            }
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(friendlyMessage, lastError);
        }
        finally
        {
            // Drain losers before returning so no response/client outlives its owner.
            await lifetime.CancelAsync().ConfigureAwait(false);
            foreach (var task in started)
                try { await task.ConfigureAwait(false); } catch { }
        }
    }

    private static async Task<string> FetchMetadataCandidateAsync(HttpClient http, string url, string? expectedSha1,
        Action<JsonElement>? validateJson, CancellationToken ct)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var resolved = await PrepareRequestUrlAsync(http, url, "metadata.json", expectedSha1, attempt.Token);
            using var response = await http.GetAsync(resolved, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
            RecordResponse(resolved, response);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
                throw new InvalidDataException("元数据响应不完整。");
            var bytes = await ReadMetadataBytesAsync(response.Content, attempt.Token);
            if (!string.IsNullOrWhiteSpace(expectedSha1) &&
                !Convert.ToHexString(SHA1.HashData(bytes)).Equals(expectedSha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("版本信息 SHA-1 校验失败，正在尝试其他下载源。");
            var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
            var encoding = string.IsNullOrWhiteSpace(charset) ? new UTF8Encoding(false, true) : Encoding.GetEncoding(charset);
            using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
            var result = await reader.ReadToEndAsync(attempt.Token);
            using var document = JsonDocument.Parse(result);
            validateJson?.Invoke(document.RootElement);
            ReportSuccess(url);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not Plugins.PluginFlowCanceledException)
        { ReportFailure(url, ex); throw; }
    }

    private static async Task<byte[]> ReadMetadataBytesAsync(HttpContent content, CancellationToken ct)
    {
        // Some mirrors encode metadata even when the caller did not request compression.
        // AutomaticDecompression removes handled encodings; decode only those still present.
        const int maximumBytes = 32 * 1024 * 1024;
        await using var source = await content.ReadAsStreamAsync(ct);
        Stream decoded = source;
        try
        {
            foreach (var encoding in content.Headers.ContentEncoding.Reverse())
                decoded = encoding.ToLowerInvariant() switch
                {
                    "identity" => decoded,
                    "gzip" => new GZipStream(decoded, CompressionMode.Decompress),
                    "deflate" => new ZLibStream(decoded, CompressionMode.Decompress),
                    "br" => new BrotliStream(decoded, CompressionMode.Decompress),
                    _ => throw new InvalidDataException("元数据使用了无法识别的压缩格式。")
                };
            using var memory = new MemoryStream();
            using var bufferLease = new DownloadBuffer();
            var buffer = bufferLease.Bytes;
            while (true)
            {
                var read = await decoded.ReadAsync(buffer, ct);
                if (read == 0) break;
                if (memory.Length + read > maximumBytes) throw new InvalidDataException("元数据超过允许的大小。");
                memory.Write(buffer, 0, read);
            }
            ct.ThrowIfCancellationRequested();
            return memory.ToArray();
        }
        finally { if (!ReferenceEquals(decoded, source)) await decoded.DisposeAsync(); }
    }

    public static Task<string> DownloadFileWithFallbackAsync(HttpClient http, string officialUrl, bool preferMirror,
        string destPath, string friendlyMessage, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default,
        string? expectedSha1 = null, string? expectedSha512 = null, string? expectedMd5 = null,
        long? expectedSize = null, string? userAgent = null, string? expectedSha256 = null, Action<string>? validateFile = null) =>
        DownloadFilesWithFallbackAsync(http, new[] { officialUrl }, preferMirror, destPath, friendlyMessage,
            progress, ct, expectedSha1, expectedSha512, expectedMd5, expectedSize, userAgent, expectedSha256, validateFile);

    /// <summary>所有官方清单 URL 都参与回退；哈希不匹配与空文件同样触发换源，不提交坏文件。</summary>
    public static async Task<string> DownloadFilesWithFallbackAsync(HttpClient http, IEnumerable<string> officialUrls,
        bool preferMirror, string destPath, string friendlyMessage, IProgress<ProgressInfo>? progress = null,
        CancellationToken ct = default, string? expectedSha1 = null, string? expectedSha512 = null,
        string? expectedMd5 = null, long? expectedSize = null, string? userAgent = null, string? expectedSha256 = null, Action<string>? validateFile = null)
    {
        IDisposable targetLease;
        using (DownloadTransferPolicy.BeginPhase("等待文件占用"))
            targetLease = await DownloadTargetLock.AcquireAsync(destPath, ct);
        using var ownership = targetLease;
        ct.ThrowIfCancellationRequested();
        DownloadTransferPolicy.TrackTarget(destPath);
        var parent = Path.GetDirectoryName(Path.GetFullPath(destPath))!;
        ArchiveImportSafety.CheckLinks(destPath);
        Directory.CreateDirectory(parent);
        var name = Path.GetFileName(destPath);
        var expanded = new List<string>();
        foreach (var url in officialUrls.Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal).Take(16))
            expanded.AddRange(await ResolveCandidatesAsync(http, url, preferMirror, name, expectedSha1, ct));
        var candidates = OrderCandidates(expanded);
        if (candidates.Count == 0) throw new InvalidOperationException("没有可用的下载地址。");
        candidates = await ProbeCandidatesAsync(http, candidates, ct);
        Exception? lastError = null;
        DownloadTransferPolicy.EnsureDiskSpace(destPath, expectedSize ?? 0);
        // 首轮迅速换源，全部失败后再进行一次有限重试；不对同一个坏源连续请求三次。
        for (var round = 0; round < 2; round++)
        {
            if (round > 0)
            {
                var retryDelay = TimeSpan.FromMilliseconds(500);
                var availableAt = candidates.Select(url =>
                    RateLimits.TryGetValue(HostOf(url) ?? "", out var until) ? until : DateTimeOffset.MinValue).Min();
                if (availableAt > DateTimeOffset.UtcNow)
                {
                    var cooldown = availableAt - DateTimeOffset.UtcNow;
                    // Honor short Retry-After values without spinning or immediately
                    // declaring failure. Long server cooldowns stay visible and retryable.
                    if (cooldown > TimeSpan.FromSeconds(30))
                        throw new IOException(friendlyMessage + "（下载来源要求稍后重试，约 " + Math.Ceiling(cooldown.TotalSeconds) + " 秒）", lastError);
                    retryDelay = cooldown + TimeSpan.FromMilliseconds(100);
                }
                await DownloadTransferPolicy.WaitRetryAsync(retryDelay, ct, lastError?.Message);
            }
            foreach (var url in OrderCandidates(candidates))
            {
                ct.ThrowIfCancellationRequested();
                if (IsRateLimited(url))
                {
                    lastError ??= new HttpRequestException("下载源正在限流，请稍后重试。");
                    continue;
                }
                var temporary = destPath + ".fbpart-" + Guid.NewGuid().ToString("N");
                DownloadTransferPolicy.TrackTemporary(temporary, resumable: false, targetPath: destPath);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var fastFallback = round == 0 && candidates.Count > 1;
                attempt.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                try
                {
                    var resolved = await PrepareRequestUrlAsync(http, url, name, expectedSha1, attempt.Token);
                    attempt.CancelAfter(Timeout.InfiniteTimeSpan);
                    using var worker = await DownloadWorkers.AcquireAsync(ct).ConfigureAwait(false);
                    attempt.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                    using var request = CreateFileRequest(resolved);
                    if (!string.IsNullOrWhiteSpace(userAgent)) request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                    using var connecting = DownloadTransferPolicy.BeginPhase("连接");
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                    connecting.Dispose();
                    RecordResponse(resolved, response);
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
                        throw new InvalidDataException("服务端返回了未请求的部分文件，正在尝试其他下载源。");
                    var length = response.Content.Headers.ContentLength;
                    if (expectedSize is > 0 && length is > 0 && expectedSize != length)
                        throw new InvalidDataException("下载大小与资源清单不一致。");
                    DownloadTransferPolicy.EnsureDiskSpace(destPath, expectedSize is > 0 ? expectedSize.Value : length ?? 0);
                    var reporter = new TransferProgress(progress, name, HostOf(url), expectedSize is > 0 ? expectedSize.Value : length ?? 0);
                    var cfg = ConfigService.Active?.Config;
                    using var adaptiveTransfer = length is >= 8 * 1024 * 1024 ? AdaptiveDownloadConcurrency.EnterTransfer() : null;
                    var parallel = AdaptiveDownloadConcurrency.Select(resolved, length ?? 0,
                        cfg?.EnableMultiThreadDownload != false ? cfg?.MaxDownloadThreads ?? 4 : 1,
                        response.Headers.AcceptRanges.Contains("bytes"), DownloadTransferPolicy.EffectiveBytesPerSecond);
                    var transferWatch = Stopwatch.StartNew();
                    // 用 GET 响应头判断，无额外 HEAD；按实际条件选片数，与游戏核心下载共享 8 路连接池。
                    var canVerify = !string.IsNullOrWhiteSpace(expectedSha1) || !string.IsNullOrWhiteSpace(expectedSha256) ||
                        !string.IsNullOrWhiteSpace(expectedSha512) || !string.IsNullOrWhiteSpace(expectedMd5) ||
                        response.Headers.ETag is { IsWeak: false } || response.Content.Headers.LastModified.HasValue;
                    if (parallel > 1 && canVerify && length is >= 8 * 1024 * 1024 && response.Headers.AcceptRanges.Contains("bytes"))
                    {
                        var tag = response.Headers.ETag is { IsWeak: false } etag ? etag : null;
                        var modified = response.Content.Headers.LastModified;
                        response.Dispose();
                        worker.Dispose();
                        attempt.CancelAfter(Timeout.InfiniteTimeSpan);
                        try
                        {
                            await DownloadRangesAsync(http, resolved, temporary, length.Value, parallel, userAgent,
                                tag, modified, reporter, ct, fastFallback).ConfigureAwait(false);
                        }
                        catch (UnsupportedRangeException)
                        {
                            parallel = 1;
                            // CDN声明支持却返回200/错误区间时，全部分片已停止后重新走单流。
                            reporter.Reset();
                            using var fallbackWorker = await DownloadWorkers.AcquireAsync(ct).ConfigureAwait(false);
                            using var singleRequest = CreateFileRequest(resolved);
                            if (!string.IsNullOrWhiteSpace(userAgent)) singleRequest.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                            attempt.CancelAfter(TimeSpan.FromSeconds(45));
                            using var single = await http.SendAsync(singleRequest, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
                            RecordResponse(resolved, single);
                            single.EnsureSuccessStatusCode();
                            if (single.StatusCode == System.Net.HttpStatusCode.PartialContent)
                                throw new InvalidDataException("服务端返回了未请求的部分文件。");
                            if (single.Content.Headers.ContentLength is { } singleLength && singleLength != length)
                                throw new InvalidDataException("回退时服务端文件大小已改变。");
                            await CopySingleAsync(single, temporary, reporter, attempt, ct, fastFallback).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        parallel = 1;
                        await CopySingleAsync(response, temporary, reporter, attempt, ct, fastFallback).ConfigureAwait(false);
                    }
                    worker.Dispose();
                    attempt.CancelAfter(Timeout.InfiniteTimeSpan);
                    ct.ThrowIfCancellationRequested();
                    using (DownloadTransferPolicy.BeginPhase("校验"))
                        await Task.Run(() => VerifyFile(temporary, expectedSha1, expectedSha512, expectedMd5, expectedSize, expectedSha256, ct), ct);
                    if (validateFile != null) await Task.Run(() => validateFile(temporary), ct);
                    ct.ThrowIfCancellationRequested();
                    ArchiveImportSafety.CheckLinks(destPath);
                    File.Move(temporary, destPath, overwrite: true);
                    AdaptiveDownloadConcurrency.Record(resolved, length ?? 0, transferWatch.Elapsed, parallel);
                    DownloadTransferPolicy.TrackCompleted(destPath);
                    ReportSuccess(url);
                    return destPath;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is not (Plugins.PluginFlowCanceledException or DownloadDiskSpaceException))
                {
                    if (ex is HttpRequestException or TimeoutException or OperationCanceledException) AdaptiveDownloadConcurrency.Failed(url);
                    ReportFailure(url, ex);
                    lastError = ex;
                    DownloadTransferPolicy.ReportIssue($"{name} 下载失败，正在尝试其他下载源：{ex.Message}");
                }
                finally
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        throw new IOException(friendlyMessage + "（已尝试所有可用下载源）", lastError);
    }

    private sealed class UnsupportedRangeException : IOException { }

    // 不把每个网络buffer都排进WPF Dispatcher；大文件和多分片下载最多每100ms刷新一次。
    private sealed class TransferProgress(IProgress<ProgressInfo>? progress, string name, string? host, long total)
    {
        private readonly object _gate = new();
        private long _done, _lastReport;
        public void Reset() { lock (_gate) { _done = 0; _lastReport = 0; } }
        public void Add(int count, bool complete = false)
        {
            lock (_gate)
            {
                _done += count;
                var now = Stopwatch.GetTimestamp();
                if (!complete && _lastReport != 0 && Stopwatch.GetElapsedTime(_lastReport, now).TotalMilliseconds < 100) return;
                _lastReport = now;
                progress?.Report(new ProgressInfo("正在下载 " + name, Kilobytes(_done), Kilobytes(total),
                    $"{DownloadTransferPolicy.FormatCapacity(_done)} · {host}") { Unit = "KiB" });
            }
        }
    }

    private static async Task CopySingleAsync(HttpResponseMessage response, string path, TransferProgress progress,
        CancellationTokenSource attempt, CancellationToken ct, bool fastFallback = false)
    {
        using var phase = DownloadTransferPolicy.BeginPhase("传输");
        await using var input = await response.Content.ReadAsStreamAsync(attempt.Token).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var bufferLease = new DownloadBuffer();
        var buffer = bufferLease.Bytes;
        long done = 0;
        var readWindow = new DownloadReadWindow(fastFallback);
        while (true)
        {
            attempt.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
            var readStarted = Stopwatch.GetTimestamp();
            var read = await input.ReadAsync(buffer, attempt.Token).ConfigureAwait(false);
            if (read == 0) break;
            if (response.Content.Headers.ContentLength is not { } expected || done + read < expected)
                readWindow.Observe(read, Stopwatch.GetElapsedTime(readStarted));
            // 限速等待和磁盘写入不计作服务器无响应；用户取消仍立即生效。
            attempt.CancelAfter(Timeout.InfiniteTimeSpan);
            await DownloadTransferPolicy.ConsumeAsync(read, ct).ConfigureAwait(false);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            progress.Add(read);
        }
        if (response.Content.Headers.ContentLength is { } length && done != length)
            throw new InvalidDataException("下载连接提前结束，文件不完整。");
        progress.Add(0, complete: true);
    }

    private static async Task DownloadRangesAsync(HttpClient http, string url, string path, long total, int count,
        string? userAgent, System.Net.Http.Headers.EntityTagHeaderValue? etag, DateTimeOffset? modified,
        TransferProgress progress, CancellationToken ct, bool fastFallback = false)
    {
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) output.SetLength(total);
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? firstFailure = null;
        var unsupported = 0;
        var tasks = Enumerable.Range(0, count).Select(async index =>
        {
            var from = total * index / count;
            var to = total * (index + 1) / count - 1;
            using (DownloadTransferPolicy.BeginPhase("等待连接"))
                await RangeConnections.WaitAsync(batch.Token).ConfigureAwait(false);
            try
            {
                using var rangeWorker = await DownloadWorkers.AcquireAsync(batch.Token).ConfigureAwait(false);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(batch.Token);
                attempt.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                using var request = CreateFileRequest(url);
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
                if (etag != null) request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(etag);
                else if (modified.HasValue) request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(modified.Value);
                if (!string.IsNullOrWhiteSpace(userAgent)) request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using var connecting = DownloadTransferPolicy.BeginPhase("连接");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
                connecting.Dispose();
                RecordResponse(url, response);
                if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                    throw new UnsupportedRangeException();
                response.EnsureSuccessStatusCode();
                var range = response.Content.Headers.ContentRange;
                if (response.StatusCode != System.Net.HttpStatusCode.PartialContent || range?.From != from || range.To != to || range.Length != total ||
                    etag != null && response.Headers.ETag != null && !etag.Equals(response.Headers.ETag) ||
                    etag == null && modified.HasValue && response.Content.Headers.LastModified is { } actualModified && actualModified != modified.Value)
                    throw new UnsupportedRangeException();
                using var phase = DownloadTransferPolicy.BeginPhase("传输");
                await using var input = await response.Content.ReadAsStreamAsync(attempt.Token).ConfigureAwait(false);
                await using var output = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite,
                    128 * 1024, FileOptions.Asynchronous);
                output.Position = from;
                using var bufferLease = new DownloadBuffer();
                var buffer = bufferLease.Bytes;
                long done = 0;
                var readWindow = new DownloadReadWindow(fastFallback);
                while (true)
                {
                    attempt.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                    var readStarted = Stopwatch.GetTimestamp();
                    var read = await input.ReadAsync(buffer, attempt.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    if (done + read < to - from + 1)
                        readWindow.Observe(read, Stopwatch.GetElapsedTime(readStarted));
                    if (read > to - from + 1 - done) throw new UnsupportedRangeException();
                    attempt.CancelAfter(Timeout.InfiniteTimeSpan);
                    await DownloadTransferPolicy.ConsumeAsync(read, batch.Token).ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(0, read), batch.Token).ConfigureAwait(false);
                    done += read;
                    progress.Add(read);
                }
                if (done != to - from + 1) throw new InvalidDataException("下载分片提前结束，文件不完整。");
            }
            catch (UnsupportedRangeException)
            { Interlocked.Exchange(ref unsupported, 1); await batch.CancelAsync().ConfigureAwait(false); throw; }
            catch (OperationCanceledException) when (batch.IsCancellationRequested) { throw; }
            catch (Exception ex)
            { Interlocked.CompareExchange(ref firstFailure, ex, null); await batch.CancelAsync().ConfigureAwait(false); throw; }
            finally { RangeConnections.Release(); }
        }).ToArray();
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch
        {
            ct.ThrowIfCancellationRequested();
            if (firstFailure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
            if (Volatile.Read(ref unsupported) != 0) throw new UnsupportedRangeException();
            throw;
        }
        progress.Add(0, complete: true);
    }

    private static int Kilobytes(long bytes) => (int)Math.Clamp(bytes / 1024, 0, int.MaxValue);

    internal static void VerifyFile(string path, string? sha1, string? sha512, string? md5, long? expectedSize, string? sha256 = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var length = new FileInfo(path).Length;
        if (length == 0 || expectedSize is > 0 && expectedSize != length)
            throw new InvalidDataException("下载文件为空或大小不匹配。");
        var verifiers = new List<(string Expected, IncrementalHash Hash)>();
        try
        {
            foreach (var (expected, algorithm) in new[] { (sha512, HashAlgorithmName.SHA512), (sha256, HashAlgorithmName.SHA256), (sha1, HashAlgorithmName.SHA1), (md5, HashAlgorithmName.MD5) })
                if (!string.IsNullOrWhiteSpace(expected))
                    verifiers.Add((expected.Trim(), IncrementalHash.CreateHash(algorithm)));
            if (verifiers.Count == 0) return;
            // Multiple publisher digests are checked in one disk pass. Large modpacks
            // often supply SHA1 and SHA512 together; rereading doubles disk traffic.
            using var stream = File.OpenRead(path);
            using var bufferLease = new DownloadBuffer();
            var buffer = bufferLease.Bytes;
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var verifier in verifiers) verifier.Hash.AppendData(buffer, 0, count);
            }
            ct.ThrowIfCancellationRequested();
            foreach (var verifier in verifiers)
                if (!Convert.ToHexString(verifier.Hash.GetHashAndReset()).Equals(verifier.Expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"文件校验失败（{verifier.Hash.AlgorithmName.Name} 不匹配），正在尝试其他下载源。");
        }
        finally { foreach (var verifier in verifiers) verifier.Hash.Dispose(); }
    }
}

/// <summary>Bound sustained trickle responses using network-read time only, not user throttling or disk I/O.</summary>
internal sealed class DownloadReadWindow
{
    private readonly TimeSpan _window;
    private readonly int _minimumBytesPerSecond;
    internal DownloadReadWindow(bool fastFallback = false)
    {
        _window = TimeSpan.FromSeconds(fastFallback ? 12 : 30);
        _minimumBytesPerSecond = fastFallback ? 16 * 1024 : 1024;
    }
    private TimeSpan _networkTime;
    private long _bytes;
    internal void Observe(int bytes, TimeSpan networkTime)
    {
        _bytes += bytes;
        _networkTime += networkTime;
        if (_networkTime < _window) return;
        if (_bytes / _networkTime.TotalSeconds < _minimumBytesPerSecond)
            throw new TimeoutException($"下载源持续低于 {_minimumBytesPerSecond / 1024} KiB/s，正在尝试其他下载源。");
        _bytes = 0;
        _networkTime = TimeSpan.Zero;
    }
}
