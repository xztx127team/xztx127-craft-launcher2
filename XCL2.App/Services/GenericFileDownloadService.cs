using System.IO;
using System.Net.Http;

namespace XCL2.App.Services;

/// <summary>
/// 百宝箱任意文件下载。公开文件接入统一镜像回退、限速与原子提交；
/// 用户指定的签名链接保持直连，自定义 User-Agent 保留在每次请求中。
/// 无来源哈希的文件只能验证传输完整性，不能据此证明内容真实。
/// </summary>
public class GenericFileDownloadService : IDisposable
{
    private readonly HttpClient _http = LauncherHttpClientFactory.Create(TimeSpan.FromMinutes(30));

    public void Dispose() => _http.Dispose();

    public async Task<string> DownloadAsync(string url, string saveDir, string fileName, string? userAgent,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
        => await DownloadAsync(new[] { url }, saveDir, fileName, userAgent, progress, ct);

    public async Task<string> DownloadAsync(IReadOnlyList<string> urls, string saveDir, string fileName, string? userAgent,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default, string? expectedSha256 = null, Action<string>? validateFile = null)
    {
        var url = urls.FirstOrDefault() ?? "";
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("下载地址不能为空。", nameof(url));

        if (string.IsNullOrWhiteSpace(fileName))
        {
            // 用户没填文件名：尝试从 URL 路径里取最后一段当文件名，取不到就兜底成一个
            // 带时间戳的通用名，避免因为文件名冲突/为空导致下载失败。
            try
            {
                var uri = new Uri(url);
                fileName = Path.GetFileName(uri.LocalPath);
            }
            catch { /* URL 格式不规范时忽略，走下面的兜底 */ }

            if (string.IsNullOrWhiteSpace(fileName))
                fileName = $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
        }

        // Share the archive/path policy: reject traversal, alternate streams,
        // reserved Windows devices and trailing dots/spaces before creating folders.
        try
        {
            if (ArchiveImportSafety.ValidateRelative(fileName).Length != 1)
                throw new InvalidDataException("不能包含目录。");
        }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException("请使用有效的文件名，不能包含目录、保留设备名、尾随空格或特殊路径字符。", nameof(fileName), ex);
        }
        var destPath = Path.Combine(saveDir, fileName);
        return await DownloadEndpoints.DownloadFilesWithFallbackAsync(_http, urls, DownloadEndpoints.PreferMirror,
            destPath, "下载失败：请检查网络及链接的直接下载权限", progress, ct, userAgent: userAgent, expectedSha256: expectedSha256, validateFile: validateFile);
    }
}
