using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace XCL2.App.Services;

internal static class EasterEggVideoLink
{
    private const string VideoPath = "/video/BV1Px411w7FH";
    private const string MainlandUrl = "https://www.bilibili.com/en" + VideoPath;
    private const string OverseasUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    private static readonly HttpClient CountryClient = new(new HttpClientHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(3),
        MaxResponseContentBufferSize = 4096,
        DefaultRequestHeaders = { CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true } }
    };

    internal static async Task<string> ResolveAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "www.bilibili.com")
            return url;

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path != VideoPath && path != "/en" + VideoPath)
            return url;

        try
        {
            // Country.is resolves the request's public IP. Query again for each opening.
            var json = await CountryClient.GetStringAsync("https://api.country.is/").ConfigureAwait(false);
            using var response = JsonDocument.Parse(json);
            if (response.RootElement.ValueKind == JsonValueKind.Object &&
                response.RootElement.TryGetProperty("country", out var code) && code.ValueKind == JsonValueKind.String &&
                code.GetString() is { Length: 2 } country &&
                char.IsAsciiLetterUpper(country[0]) && char.IsAsciiLetterUpper(country[1]) &&
                country is not ("CN" or "XX" or "ZZ"))
                return OverseasUrl;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            // Keep the mainland link when the lookup fails or times out.
        }

        return MainlandUrl;
    }
}
