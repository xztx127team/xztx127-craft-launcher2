using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace XCL2.App.Services;

internal sealed record JavaRelease(int Major, bool IsLts)
{
    public string Label => $"Java {Major}" + (IsLts ? " · LTS" : "");
}
internal sealed record JavaCatalogAsset(int Major, string Arch, JavaPackageKind Kind, string Version,
    JavaDownloadSource Source, JavaInstallMode InstallMode = JavaInstallMode.Portable)
{
    public string Title => $"Eclipse Temurin {Version} · {Kind.ToString().ToUpperInvariant()}";
    public string Description => $"Windows {Arch} · {(InstallMode == JavaInstallMode.System ? "MSI 系统安装" : "ZIP 便携安装")} · {DownloadTransferPolicy.FormatCapacity(Source.Size ?? 0)}";
}

/// <summary>从官方清单读取主版本及具体构建；不把硬编码版本当成可下载结果。</summary>
internal sealed class JavaCatalogService : IDisposable
{
    private readonly HttpClient _http = LauncherHttpClientFactory.Create(TimeSpan.FromSeconds(15), useCookies: false);
    internal bool UsingKnownMajors { get; private set; }

    private static bool CatalogUnavailable(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or IOException
            or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or InvalidDataException;

    internal async Task<IReadOnlyList<JavaRelease>> GetReleasesAsync(CancellationToken ct)
    {
        UsingKnownMajors = false;
        try
        {
            var json = await _http.GetStringAsync("https://api.adoptium.net/v3/info/available_releases", ct).ConfigureAwait(false);
            return ParseReleases(json);
        }
        catch (Exception ex) when (CatalogUnavailable(ex, ct))
        {
            // 仅提供筛选项。安装按钮仍必须等官方发布记录给出实际包、大小与 SHA-256。
            UsingKnownMajors = true;
            return JavaService.KnownGoodMajorVersions.OrderDescending()
                .Select(m => new JavaRelease(m, m is 8 or 11 or 17 or 21 or 25)).ToArray();
        }
    }
    internal static IReadOnlyList<JavaRelease> ParseReleases(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var lts = root.GetProperty("available_lts_releases").EnumerateArray().Select(x => x.GetInt32()).ToHashSet();
        return root.GetProperty("available_releases").EnumerateArray().Select(x => x.GetInt32())
            .Where(x => x >= 8 && x <= 999).Distinct().OrderByDescending(x => x)
            .Select(x => new JavaRelease(x, lts.Contains(x))).ToArray();
    }
    internal Task<IReadOnlyList<JavaCatalogAsset>> GetAssetsAsync(int major, string arch, JavaPackageKind kind)
        => GetAssetsAsync(major, arch, kind, JavaInstallMode.Portable, CancellationToken.None);

    internal Task<IReadOnlyList<JavaCatalogAsset>> GetAssetsAsync(int major, string arch, JavaPackageKind kind, CancellationToken ct)
        => GetAssetsAsync(major, arch, kind, JavaInstallMode.Portable, ct);

    internal Task<IReadOnlyList<JavaCatalogAsset>> GetAssetsAsync(int major, string arch, JavaPackageKind kind, JavaInstallMode installMode)
        => GetAssetsAsync(major, arch, kind, installMode, CancellationToken.None);

    internal async Task<IReadOnlyList<JavaCatalogAsset>> GetAssetsAsync(int major, string arch, JavaPackageKind kind,
        JavaInstallMode installMode, CancellationToken ct)
    {
        var url = JavaPackagePolicy.AdoptiumAssetsUrl(major, arch, kind);
        Exception? primary = null;
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                var assets = ParseAssets(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), major, arch, kind, installMode);
                if (assets.Count != 0) return assets;
            }
        }
        catch (Exception ex) when (CatalogUnavailable(ex, ct)) { primary = ex; }

        // 校验信息只向发布者查询，不让文件镜像同时提供摘要。
        var repo = $"adoptium/temurin{major}-binaries";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        request.Headers.UserAgent.ParseAdd("XCL2");
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return Array.Empty<JavaCatalogAsset>();
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseTemurinRelease(json, major, arch, kind, installMode);
        }
        catch (Exception fallback) when (CatalogUnavailable(fallback, ct))
        {
            if (primary == null) return Array.Empty<JavaCatalogAsset>();
            throw new InvalidOperationException($"Java 发布信息查询失败。Adoptium：{primary.Message}，GitHub：{fallback.Message}", fallback);
        }
    }

    private static IReadOnlyList<JavaCatalogAsset> ParseTemurinRelease(string json, int major, string arch,
        JavaPackageKind kind, JavaInstallMode mode)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return Array.Empty<JavaCatalogAsset>();
        var tag = release.GetProperty("tag_name").GetString();
        if (string.IsNullOrWhiteSpace(tag)) throw new InvalidDataException("Temurin 发布版本为空。");
        var cpu = arch == "x86" ? "x86-32" : "x64";
        var prefix = $"OpenJDK{major}U-{JavaPackagePolicy.ImageType(kind)}_{cpu}_windows_hotspot_";
        var extension = mode == JavaInstallMode.System ? ".msi" : ".zip";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            if (name == null || !name.StartsWith(prefix, StringComparison.Ordinal) ||
                !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || name != Path.GetFileName(name)
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            var url = asset.GetProperty("browser_download_url").GetString();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com"
                || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
                || Uri.UnescapeDataString(uri.AbsolutePath) != $"/adoptium/temurin{major}-binaries/releases/download/{tag}/{name}") continue;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                || !digest[7..].All(Uri.IsHexDigit) || !asset.GetProperty("size").TryGetInt64(out var size) || size <= 0) continue;
            var source = new JavaDownloadSource(url, name, digest[7..], size);
            return new[] { new JavaCatalogAsset(major, arch, kind, tag, source, mode) };
        }
        return Array.Empty<JavaCatalogAsset>();
    }

    internal static IReadOnlyList<JavaCatalogAsset> ParseAssets(string json, int major, string arch, JavaPackageKind kind,
        JavaInstallMode installMode = JavaInstallMode.Portable)
    {
        using var doc = JsonDocument.Parse(json);
        var assets = new List<JavaCatalogAsset>();
        foreach (var asset in doc.RootElement.EnumerateArray())
        {
            var binary = asset.GetProperty("binary");
            if (binary.GetProperty("os").GetString() != "windows" || binary.GetProperty("architecture").GetString() != arch
                || binary.GetProperty("image_type").GetString() != JavaPackagePolicy.ImageType(kind)) continue;
            var version = asset.GetProperty("version");
            if (version.GetProperty("major").GetInt32() != major) continue;
            JavaDownloadSource source;
            try { source = JavaDownloadSource.FromAdoptiumBinary(binary, installMode == JavaInstallMode.System); }
            catch (InvalidOperationException) { continue; }
            if (source.Size is not > 0) continue;
            assets.Add(new JavaCatalogAsset(major, arch, kind,
                version.GetProperty("openjdk_version").GetString() ?? $"{major}", source, installMode));
        }
        return assets.DistinctBy(x => x.Source.Sha256).ToArray();
    }
    public void Dispose() => _http.Dispose();
}
