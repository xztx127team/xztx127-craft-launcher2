using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace XCL2.App.Services;

/// <summary>固定分片 + 内容哈希作为缓存身份。暂停、重试和重启均不依赖临时签名 URL。
/// 只有所有分片合并且 SHA-256 校验通过后，才发布供安装器使用的文件。</summary>
internal static class JavaResumableDownloader
{
    internal const int ChunkSize = 4 * 1024 * 1024;
    private sealed class RangeUnsupportedException : IOException { }

    // 每个安装包独立调度。首次按负载分散请求，之后优先把新分片交给传输更快的源。
    private sealed class Endpoint(string url)
    {
        internal readonly string Url = url;
        internal int Active, Failures;
        internal bool NoRange;
        internal double MillisecondsPerChunk;
        internal double Cost => (Active + 1) * (MillisecondsPerChunk > 0 ? MillisecondsPerChunk : 1000);
    }

    internal static async Task DownloadAsync(HttpClient http, JavaDownloadSource source, string destination,
        int maxThreads, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        if (source.Size is not > 0 || source.Sha256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Java 清单缺少大小或 SHA-256，无法安全续传。");
        var size = source.Size.Value;
        // Reject impossible metadata before allocating a potentially unbounded part array.
        if (size > 4L * 1024 * 1024 * 1024) throw new InvalidDataException("Java 安装包大小异常。");
        using var lease = await DownloadTargetLock.AcquireAsync(destination, ct).ConfigureAwait(false);
        DownloadTransferPolicy.TrackTarget(destination);
        if (File.Exists(destination) && await MatchesAsync(destination, size, hash, ct).ConfigureAwait(false)) return;
        var prefix = destination + "." + hash.ToLowerInvariant();
        var count = checked((int)((size + ChunkSize - 1) / ChunkSize));
        var parts = Enumerable.Range(0, count).Select(i => prefix + $".java-part-{i}").ToArray();
        var merged = prefix + ".java-merge";
        var done = new long[count];
        for (var i = 0; i < count; i++)
        {
            ArchiveImportSafety.CheckLinks(parts[i]);
            DownloadTransferPolicy.TrackTemporary(parts[i], resumable: true, targetPath: destination);
            var length = File.Exists(parts[i]) ? new FileInfo(parts[i]).Length : 0;
            if (length > PartLength(i)) { File.Delete(parts[i]); length = 0; }
            done[i] = length;
        }
        DownloadTransferPolicy.TrackTemporary(merged, resumable: false, targetPath: destination);
        DownloadTransferPolicy.EnsureDiskSpace(destination, size * 2 - done.Sum());
        var reportGate = new object();
        long lastReport = 0;
        void Report(bool force = false)
        {
            lock (reportGate)
            {
                var now = Stopwatch.GetTimestamp();
                if (!force && lastReport != 0 && Stopwatch.GetElapsedTime(lastReport, now).TotalMilliseconds < 150) return;
                lastReport = now;
                long bytes = 0;
                for (var i = 0; i < done.Length; i++) bytes += Interlocked.Read(ref done[i]);
                progress?.Report(new ProgressInfo("下载 Java 运行时", (int)(bytes / 1024), (int)((size + 1023) / 1024),
                    $"{source.FileName} · {DownloadTransferPolicy.FormatCapacity(bytes)} / {DownloadTransferPolicy.FormatCapacity(size)}") { Unit = "KiB" });
            }
        }
        long PartLength(int index) => Math.Min(ChunkSize, size - (long)index * ChunkSize);
        Report(true);
        // 只映射公开文件链接。签名 URL 和携带认证头的请求保持直连。
        var urls = DownloadEndpoints.HasCredentialHeaders(http)
            ? new[] { source.DownloadUrl }
            : DownloadEndpoints.Candidates(source.DownloadUrl, DownloadEndpoints.PreferMirror);
        var endpoints = urls.Select(url => new Endpoint(url)).ToArray();
        var schedule = new object();
        try
        {
            var verified = false;
            try
            {
                await Parallel.ForEachAsync(Enumerable.Range(0, count).Where(i => done[i] < PartLength(i)),
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(maxThreads, 1, 8), CancellationToken = ct },
                    DownloadPartAsync).ConfigureAwait(false);
                using (DownloadTransferPolicy.BeginPhase("合并与校验"))
                    verified = await MergeAsync().ConfigureAwait(false);
                if (!verified)
                {
                    // 混合分片无法定位损坏来源。丢弃整组，优先从原始地址独立取回并验证。
                    DeleteParts();
                    DownloadTransferPolicy.ReportIssue("Java 分片校验失败，正在从单一来源重新下载并校验。");
                }
            }
            catch (RangeUnsupportedException) when (!ct.IsCancellationRequested)
            {
                DownloadTransferPolicy.ReportIssue("可用下载源不支持分片，已切换为单连接下载。");
            }
            if (!verified) await DownloadSingleAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            ArchiveImportSafety.CheckLinks(destination);
            File.Move(merged, destination, true);
            DeleteParts();
            DownloadTransferPolicy.TrackCompleted(destination);
            Report(true);
        }
        finally { if (File.Exists(merged)) File.Delete(merged); }

        async ValueTask DownloadPartAsync(int index, CancellationToken token)
        {
            Exception? last = null;
            var tried = new HashSet<Endpoint>();
            for (var round = 0; round < 3; round++)
            {
                if (round > 0)
                {
                    string[] remaining;
                    lock (schedule) remaining = endpoints.Where(e => !e.NoRange).Select(e => e.Url).ToArray();
                    if (remaining.Length == 0 || (remaining.Length < endpoints.Length && remaining.All(DownloadEndpoints.IsRateLimited)))
                        throw new RangeUnsupportedException();
                    await DownloadEndpoints.WaitBeforeRetryAsync(remaining, token, last?.Message).ConfigureAwait(false);
                    tried.Clear();
                }
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    Endpoint? endpoint;
                    lock (schedule)
                    {
                        endpoint = endpoints.Where(e => !e.NoRange && !tried.Contains(e) && !DownloadEndpoints.IsRateLimited(e.Url))
                            .OrderBy(e => e.Failures).ThenBy(e => e.Cost).FirstOrDefault();
                        if (endpoint == null) break;
                        endpoint.Active++;
                    }
                    tried.Add(endpoint);
                    var before = done[index];
                    var started = Stopwatch.GetTimestamp();
                    try
                    {
                        await TransferPartAsync(index, endpoint.Url, round == 0 && endpoints.Length > 1, token).ConfigureAwait(false);
                        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        lock (schedule)
                        {
                            endpoint.Failures = 0;
                            if (done[index] - before >= ChunkSize / 2)
                            {
                                var sample = elapsed * ChunkSize / (done[index] - before);
                                endpoint.MillisecondsPerChunk = endpoint.MillisecondsPerChunk == 0
                                    ? sample : endpoint.MillisecondsPerChunk * .6 + sample * .4;
                            }
                        }
                        DownloadEndpoints.ReportSuccess(endpoint.Url);
                        return;
                    }
                    catch (RangeUnsupportedException)
                    {
                        lock (schedule) endpoint.NoRange = true;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested && IsTransferFailure(ex))
                    {
                        // 最后一次写入后的刷新失败不能再发起空区间请求。
                        if (done[index] >= PartLength(index)) throw;
                        last = ex;
                        lock (schedule) endpoint.Failures++;
                        DownloadEndpoints.ReportFailure(endpoint.Url, ex);
                    }
                    finally { lock (schedule) endpoint.Active--; }
                }
            }
            token.ThrowIfCancellationRequested();
            lock (schedule)
                if (endpoints.Any(e => e.NoRange)) throw new RangeUnsupportedException();
            throw new IOException("Java 分片下载失败，已保留可续传的分片。", last);
        }

        async Task<bool> MergeAsync()
        {
            ArchiveImportSafety.CheckLinks(merged);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var bufferLease = new DownloadBuffer();
            var buffer = bufferLease.Bytes;
            await using var output = new FileStream(merged, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true);
            foreach (var part in parts)
            {
                ct.ThrowIfCancellationRequested();
                ArchiveImportSafety.CheckLinks(part);
                await using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1, true);
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                {
                    digest.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
            return output.Length == size && Convert.ToHexString(digest.GetHashAndReset()).Equals(hash, StringComparison.OrdinalIgnoreCase);
        }

        void DeleteParts()
        {
            foreach (var part in parts) { ArchiveImportSafety.CheckLinks(part); if (File.Exists(part)) File.Delete(part); }
        }

        async Task DownloadSingleAsync()
        {
            Exception? last = null;
            var ordered = urls.OrderBy(url => url == source.DownloadUrl ? 0 : 1).ToArray();
            for (var round = 0; round < 2; round++)
            {
                if (round > 0) await DownloadEndpoints.WaitBeforeRetryAsync(ordered, ct, last?.Message).ConfigureAwait(false);
                foreach (var url in ordered)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DownloadEndpoints.IsRateLimited(url)) continue;
                    Array.Clear(done);
                    try
                    {
                        await TransferSingleAsync(url, round == 0 && ordered.Length > 1).ConfigureAwait(false);
                        if (!await MatchesAsync(merged, size, hash, ct).ConfigureAwait(false))
                            throw new InvalidDataException("Java 安装包 SHA-256 校验失败。");
                        DownloadEndpoints.ReportSuccess(url);
                        return;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && (IsTransferFailure(ex) || ex is InvalidDataException))
                    {
                        last = ex;
                        DownloadEndpoints.ReportFailure(url, ex);
                    }
                }
            }
            throw new IOException("没有下载源能提供校验通过的 Java 安装包。", last);
        }

        async Task TransferSingleAsync(string url, bool fastFallback)
        {
            using var worker = await DownloadWorkers.AcquireAsync(ct).ConfigureAwait(false);
            if (DownloadEndpoints.IsRateLimited(url)) throw new HttpRequestException("Java 下载源正在限流。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
            using var request = DownloadEndpoints.CreateFileRequest(url);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            DownloadEndpoints.RecordResponse(url, response);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.OK ||
                (response.Content.Headers.ContentLength is { } length && length != size))
                throw new InvalidDataException("Java 单连接响应大小或状态不正确。");
            ArchiveImportSafety.CheckLinks(merged);
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(merged, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true);
            using var bufferLease = new DownloadBuffer();
            var buffer = bufferLease.Bytes;
            var window = new DownloadReadWindow(fastFallback);
            long received = 0;
            using var phase = DownloadTransferPolicy.BeginPhase("传输");
            while (true)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                var started = Stopwatch.GetTimestamp();
                var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (received + read < size) window.Observe(read, Stopwatch.GetElapsedTime(started));
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                if (received + read > size) throw new InvalidDataException("Java 响应超过清单大小。");
                await DownloadTransferPolicy.ConsumeAsync(read, ct).ConfigureAwait(false);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                Interlocked.Exchange(ref done[0], received);
                Report();
            }
            if (received != size) throw new IOException("Java 单连接下载中断，请重试。");
        }

        async Task TransferPartAsync(int index, string url, bool fastFallback, CancellationToken token)
        {
            await AdaptiveDownloadConcurrency.RangeConnections.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var worker = await DownloadWorkers.AcquireAsync(token).ConfigureAwait(false);
                if (DownloadEndpoints.IsRateLimited(url)) throw new HttpRequestException("Java 下载源正在限流。");
                var offset = done[index];
                var start = (long)index * ChunkSize + offset;
                var end = (long)index * ChunkSize + PartLength(index) - 1;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                using var request = DownloadEndpoints.CreateFileRequest(url);
                request.Headers.Range = new RangeHeaderValue(start, end);
                request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                DownloadEndpoints.RecordResponse(url, response);
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable) throw new RangeUnsupportedException();
                response.EnsureSuccessStatusCode();
                var range = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" || range.From != start || range.To != end || range.Length != size
                    || (response.Content.Headers.ContentLength is { } length && length != end - start + 1))
                    throw new RangeUnsupportedException();
                ArchiveImportSafety.CheckLinks(parts[index]);
                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                await using var output = new FileStream(parts[index], FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 128 * 1024, true);
                output.SetLength(offset);
                output.Position = offset;
                using var bufferLease = new DownloadBuffer();
                var buffer = bufferLease.Bytes;
                var window = new DownloadReadWindow(fastFallback);
                using var phase = DownloadTransferPolicy.BeginPhase("传输");
                while (done[index] < PartLength(index))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(fastFallback ? 12 : 45));
                    var started = Stopwatch.GetTimestamp();
                    var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, PartLength(index) - done[index])), timeout.Token).ConfigureAwait(false);
                    if (read == 0) throw new IOException("Java 下载连接提前结束，保留分片以便续传。");
                    if (done[index] + read < PartLength(index)) window.Observe(read, Stopwatch.GetElapsedTime(started));
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    await DownloadTransferPolicy.ConsumeAsync(read, token).ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    Interlocked.Add(ref done[index], read);
                    Report();
                }
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            finally { AdaptiveDownloadConcurrency.RangeConnections.Release(); }
        }
    }

    private static bool IsTransferFailure(Exception error) =>
        error is HttpRequestException or TimeoutException or OperationCanceledException or IOException and not DownloadDiskSpaceException;

    private static async Task<bool> MatchesAsync(string path, long size, string hash, CancellationToken ct)
    {
        ArchiveImportSafety.CheckLinks(path);
        if (new FileInfo(path).Length != size) return false;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }
}
