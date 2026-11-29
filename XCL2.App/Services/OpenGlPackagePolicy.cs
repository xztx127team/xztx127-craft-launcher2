using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XCL2.App.Services;

internal sealed record OpenGlPackage(string Name, string Url, long Size, string? Sha256, string Publisher);
internal sealed record OpenGlDownloadOptions(string Architecture, string Distribution, string Version,
    string? CustomUrl = null, string? LocalArchive = null);
internal sealed class OpenGlPackageSelectionException(string message) : InvalidOperationException(message);

internal static class OpenGlPackagePolicy
{
    internal static string NormalizeArchitecture(string architecture) => architecture.ToLowerInvariant() switch
    {
        "x86" or "32" => "x86", "amd64" or "x64" or "x86_64" or "64" => "x64",
        "aarch64" or "arm64" => "arm64", _ => throw new ArgumentException("请选择 x86、x64 或 ARM64。")
    };

    internal static string MachineArchitecture(string architecture) => NormalizeArchitecture(architecture) switch
    { "x64" => "amd64", "arm64" => "aarch64", _ => "x86" };

    internal static string Repository(string distribution) => distribution switch
    {
        "msvc" or "mingw" => "pal1000/mesa-dist-win",
        "llvmpipe" => "mmozeiko/build-mesa",
        _ => throw new ArgumentException("未知的 Mesa 发布类型。")
    };

    internal static bool MatchesPackage(string name, OpenGlDownloadOptions options)
    {
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) return false;
        if (options.Distribution == "llvmpipe")
            return Regex.IsMatch(name, @"^mesa-llvmpipe-" + NormalizeArchitecture(options.Architecture) +
                @"-\d+(?:[.\-]\d+)*(?:-rc\d+)?\.(?:zip|7z)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (NormalizeArchitecture(options.Architecture) == "arm64") return false;
        return Regex.IsMatch(name, @"^mesa3d-[\w.\-]+-release-" + Regex.Escape(options.Distribution) + @"\.(?:7z|zip)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    internal static OpenGlPackage ParseRelease(string json, OpenGlDownloadOptions options)
    {
        var repository = Repository(options.Distribution);
        using var document = JsonDocument.Parse(json);
        var tag = document.RootElement.TryGetProperty("tag_name", out var tagValue) ? tagValue.GetString() : options.Version;
        ValidateKnownCompatibility(options, tag);
        var notes = document.RootElement.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() ?? "" : "";
        if (repository == "pal1000/mesa-dist-win" &&
            (options.Distribution == "msvc" || options.Distribution == "mingw" && NormalizeArchitecture(options.Architecture) == "x86") &&
            Regex.IsMatch(notes, @"OpenGL[^\r\n]{0,160}unavailable on MSVC and MinGW 32-bit", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)))
            throw Unavailable();
        if (!document.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("发布信息中没有下载文件列表。");
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (name == null || url == null || !MatchesPackage(name, options) || !IsPublisherAsset(url, repository)) continue;
            var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var sha256 = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? digest[7..] : null;
            if (sha256?.Length != 64 || !sha256.All(Uri.IsHexDigit)) sha256 = null;
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var length) ? length : 0;
            return new(name, url, size, sha256, repository);
        }
        throw new OpenGlPackageSelectionException($"此发布没有 {options.Architecture} / {options.Distribution} 的运行库包。请改选发布类型或版本，不会替换成其他架构。");
    }

    internal static void ValidateKnownCompatibility(OpenGlDownloadOptions options, string? tag)
    {
        // Confirmed by the publisher's 26.2.6 release notes and actual archive inspection.
        // Keep this narrow: do not assume later releases retain the build regression.
        if (tag == "26.2.6" && (options.Distribution == "msvc" ||
            options.Distribution == "mingw" && NormalizeArchitecture(options.Architecture) == "x86")) throw Unavailable();
    }
    private static OpenGlPackageSelectionException Unavailable() => new(
        "所选 Mesa 发布的说明已确认此构建缺少 OpenGL，已在下载大文件前停止。请选择 llvmpipe，或 x64 MinGW，或明确的其他发布版本；不会静默替换你选择的文件。");

    internal static bool IsPublisherAsset(string url, string repository) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.AbsolutePath.StartsWith("/" + repository + "/releases/download/", StringComparison.Ordinal);

    internal static string CustomFileName(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0)
            throw new ArgumentException("自定义下载地址必须是没有内嵌账号密码的 HTTPS 地址。");
        var name = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
            !(name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("请填写可直接下载 ZIP 或 7z 压缩包的地址。");
        return name;
    }
}
