using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

/// <summary>Official API: https://www.logshare.cn/api-docs (verified 2026-11-06).</summary>
internal sealed class LogShareClient
{
    private readonly HttpClient _http;
    internal LogShareClient(HttpClient http) => _http = http;
    internal static readonly HttpClient SharedHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(310) };

    internal async Task<LogShareReceipt> UploadAsync(IReadOnlyList<DiagnosticExportEntry> entries, string source,
        CancellationToken ct = default)
    {
        if (entries.Count is < 1 or > 8) throw new InvalidOperationException("请选择 1 至 8 份日志。");
        // These are the exact already-redacted strings shown by the upload preview.
        var payload = new
        {
            source = source.Length <= 64 ? source : source[..64],
            content = entries[0].Title + "\n" + entries[0].SanitizedText,
            files = entries.Skip(1).Select((entry, i) => new
            {
                name = $"diagnostic-{i + 2:00}.txt", content = entry.Title + "\n" + entry.SanitizedText
            }).ToArray()
        };
        using var body = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(310));
        ct = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.logshare.cn/v1/log") { Content = body };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "LogShare 请求过于频繁，请稍后重试。",
                HttpStatusCode.RequestEntityTooLarge => "LogShare 拒绝了过大的日志，请减少勾选项后重试。",
                _ => $"LogShare 上传失败（HTTP {(int)response.StatusCode}）。日志仍保留在本地。"
            });
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var limited = new MemoryStream();
        var buffer = new byte[4096];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (limited.Length + count > 65536) throw new InvalidDataException("LogShare 返回的响应异常过大。");
            limited.Write(buffer, 0, count);
        }
        using var json = JsonDocument.Parse(limited.ToArray());
        var root = json.RootElement;
        if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False)
            throw new InvalidDataException("LogShare 未接受这份日志，请稍后重试。");
        var id = root.TryGetProperty("id", out var idValue) ? idValue.GetString() ?? "" : "";
        if (!Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,128}$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("LogShare 没有返回有效的日志编号。");
        var token = root.TryGetProperty("token", out var tokenValue) ? tokenValue.GetString() ?? "" : "";
        if (token.Length > 4096) throw new InvalidDataException("LogShare 返回了无效的管理令牌。");
        // Never pass an untrusted response URL to the shell.
        return new(id, "https://logshare.cn/" + id, "https://api.logshare.cn/v1/raw/" + id, token);
    }
}

internal sealed record LogShareReceipt(string Id, string Url, string RawUrl, string Token);
