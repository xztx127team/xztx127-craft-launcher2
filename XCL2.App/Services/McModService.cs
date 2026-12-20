using System.Net.Http;
using System.IO;
using System.Text.RegularExpressions;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>
/// 接入 MC百科 (www.mcmod.cn)，主要给中文用户提供"中文名搜索/中文百科介绍"的补充来源。
///
/// 重要限制：MC百科没有官方公开 API，也不提供直接的 mod 文件下载链接（它是一个百科/资料站，
/// 不是像 Modrinth/CurseForge 那样的托管平台）。这里用搜索页 HTML 做轻量解析，只用来"搜出
/// 条目名 + 百科页面链接"，不负责下载安装——用户点进去之后是引导跳转到 MC百科官网页面查看
/// 详情（该 mod 具体的下载渠道由百科页面自己给出，通常最终还是指向 CurseForge/Modrinth/官方论坛）。
///
/// 因为 HTML 结构可能随时改版，解析全程做防御式处理：任何一步解析失败都返回空列表而不是抛异常，
/// 保证"MC百科解析挂了"不会导致整个综合搜索或下载中心不可用，静默降级即可。
/// </summary>
public class McModService
{
    private const string SearchUrl = "https://search.mcmod.cn/s?key={0}&filter=1";
    private static readonly HttpClient Http = Create();
    private static HttpClient Create()
    {
        var http = LauncherHttpClientFactory.Create(TimeSpan.FromSeconds(15));
        http.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) XCL2-Launcher/2.3");
        return http;
    }
    internal static string SearchUri(string query) => string.Format(SearchUrl, Uri.EscapeDataString(query));
    internal static async Task<List<McModSearchHit>> SearchDetailedAsync(string query, CancellationToken ct)
    {
        using var response = await Http.GetAsync(SearchUri(query), ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (html.Contains("验证码") && !html.Contains("/class/")) throw new InvalidDataException("请在浏览器完成站点验证。");
        return ParseSearchResults(html);
    }

    /// <summary>
    /// 按关键词搜索 MC百科条目（模组分类，classid=1，即"Mod"分类，排除资料/教程等其他类型）。
    /// query 为空时直接返回空列表——MC百科搜索页本身要求关键词，不支持空关键词浏览热门。
    /// </summary>
    public async Task<List<McModSearchHit>> SearchAsync(string query, CancellationToken ct = default)
    {
        var result = new List<McModSearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return result;

        try
        {
            result = await SearchDetailedAsync(query, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            // 网络失败/HTML 改版解析失败：静默返回空列表，交给上层展示"没有结果"，
            // 不影响用户同时使用的 Modrinth/CurseForge 搜索结果。
        }

        return result;
    }

    internal static List<McModSearchHit> ParseSearchResults(string html)
    {
        var hits = new List<McModSearchHit>();
        if (string.IsNullOrEmpty(html)) return hits;

        var limit = TimeSpan.FromMilliseconds(500);
        var matches = Regex.Matches(html,
            """<a\b[^>]*?\bhref\s*=\s*["'](?:(?:https?:)?//(?:www\.)?mcmod\.cn)?/class/(\d{1,10})\.html(?:[?#][^"']*)?["'][^>]*>(.*?)</a\s*>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline, limit);
        var seen = new HashSet<string>();
        foreach (Match match in matches)
        {
            string link = $"https://www.mcmod.cn/class/{match.Groups[1].Value}.html";
            var title = System.Net.WebUtility.HtmlDecode(Regex.Replace(match.Groups[2].Value, "<[^>]*>", "", RegexOptions.None, limit));
            title = Regex.Replace(title, @"\s+", " ").Trim();
            if (title.Length is 0 or > 180 || !seen.Add(link)) continue;
            hits.Add(new McModSearchHit { Title = title, PageUrl = link });
            if (hits.Count >= 50) break;
        }
        return hits;
    }
}


public class McModSearchHit
{
    public string Title { get; set; } = "";
    public string PageUrl { get; set; } = "";
}
