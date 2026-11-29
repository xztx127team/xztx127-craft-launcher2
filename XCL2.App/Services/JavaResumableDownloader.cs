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
        using var workers = new SemaphoreSlim(Math.Clamp(maxThreads, 1, 8));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var unsupported = 0;
        var tasks = Enumerable.Range(0, count).Select(async index =>
        {
            await workers.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                for (var attempt = 0; done[index] < PartLength(index); attempt++)
                {
                    try { await TransferPartAsync(index, stop.Token).ConfigureAwait(false); }
                    catch (RangeUnsupportedException) { Interlocked.Exchange(ref unsupported, 1); stop.Cancel(); throw; }
                    catch (Exception ex) when ((ex is HttpRequestException or IOException or OperationCanceledException)
                        && !stop.IsCancellationRequested && attempt < 2)
                    {
                        await DownloadTransferPolicy.WaitRetryAsync(TimeSpan.FromMilliseconds(500 * (attempt + 1)), stop.Token, ex.Message).ConfigureAwait(false);
                    }
                }
            }
            catch { stop.Cancel(); throw; }
            finally { workers.Release(); }
        }).ToArray();
        try
        {
            var singleStream = false;
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch when (Volatile.Read(ref unsupported) != 0 && !ct.IsCancellationRequested)
            {
                // All workers are stopped before switching transport. Never append a 200 response to a range.
                DeleteParts();
                DownloadTransferPolicy.ReportIssue("下载源不支持分段请求，已切换为单连接下载。");
                Array.Clear(done);
                await DownloadSingleAsync().ConfigureAwait(false);
                singleStream = true;
            }
            ct.ThrowIfCancellationRequested();
            using (DownloadTransferPolicy.BeginPhase("合并与校验"))
            {
                ArchiveImportSafety.CheckLinks(merged);
                if (!singleStream)
                await using (var output = new FileStream(merged, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true))
                    foreach (var part in parts)
                    {
                        ArchiveImportSafety.CheckLinks(part);
                        await using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
                        await input.CopyToAsync(output, ct).ConfigureAwait(false);
                    }
                if (!await MatchesAsync(merged, size, hash, ct).ConfigureAwait(false))
                {
                    DeleteParts();
                    throw new InvalidDataException("Java SHA-256 校验失败，已清除损坏分片，请重试。");
                }
                ct.ThrowIfCancellationRequested();
                ArchiveImportSafety.CheckLinks(destination);
                File.Move(merged, destination, true);
                DeleteParts();
                DownloadTransferPolicy.TrackCompleted(destination);
                Report(true);
            }
        }
        finally { if (File.Exists(merged)) File.Delete(merged); }

        void DeleteParts()
        {
            foreach (var part in parts) { ArchiveImportSafety.CheckLinks(part); if (File.Exists(part)) File.Delete(part); }
        }
        async Task DownloadSingleAsync()
        {
            for (var attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Array.Clear(done);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    using var request = new HttpRequestMessage(HttpMethod.Get, source.DownloadUrl);
                    request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode != HttpStatusCode.OK ||
                        (response.Content.Headers.ContentLength is { } length && length != size))
                        throw new InvalidDataException("Java 单连接响应大小或状态不正确。");
                    ArchiveImportSafety.CheckLinks(merged);
                    await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    await using var output = new FileStream(merged, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true);
                    var buffer = new byte[128 * 1024];
                    long received = 0;
                    using var phase = DownloadTransferPolicy.BeginPhase("传输");
                    while (true)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(45));
                        var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        if (received + read > size) throw new InvalidDataException("Java 响应超过清单大小。");
                        await DownloadTransferPolicy.ConsumeAsync(read, ct).ConfigureAwait(false);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        received += read;
                        Interlocked.Exchange(ref done[0], received);
                        Report();
                    }
                    if (received != size) throw new IOException("Java 单连接下载中断，请重试。");
                    return;
                }
                catch (Exception ex) when ((ex is HttpRequestException or IOException or OperationCanceledException)
                    && !ct.IsCancellationRequested && attempt < 2)
                { await DownloadTransferPolicy.WaitRetryAsync(TimeSpan.FromMilliseconds(500 * (attempt + 1)), ct, ex.Message).ConfigureAwait(false); }
            }
        }

        async Task TransferPartAsync(int index, CancellationToken token)
        {
            await AdaptiveDownloadConcurrency.RangeConnections.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var offset = done[index];
                var start = (long)index * ChunkSize + offset;
                var end = (long)index * ChunkSize + PartLength(index) - 1;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                using var request = new HttpRequestMessage(HttpMethod.Get, source.DownloadUrl);
                request.Headers.Range = new RangeHeaderValue(start, end);
                request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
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
                var buffer = new byte[128 * 1024];
                using var phase = DownloadTransferPolicy.BeginPhase("传输");
                while (done[index] < PartLength(index))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, PartLength(index) - done[index])), timeout.Token).ConfigureAwait(false);
                    if (read == 0) throw new IOException("Java 下载连接提前结束，保留分片以便续传。");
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
    private static async Task<bool> MatchesAsync(string path, long size, string hash, CancellationToken ct)
    {
        ArchiveImportSafety.CheckLinks(path);
        if (new FileInfo(path).Length != size) return false;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }
}
