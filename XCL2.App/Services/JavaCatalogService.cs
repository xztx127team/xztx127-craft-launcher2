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
    private readonly HttpClient _http = LauncherHttpClientFactory.Create(TimeSpan.FromSeconds(30));
    internal async Task<IReadOnlyList<JavaRelease>> GetReleasesAsync(CancellationToken ct)
    {
        var json = await _http.GetStringAsync("https://api.adoptium.net/v3/info/available_releases", ct);
        return ParseReleases(json);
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
        using var response = await _http.GetAsync(JavaPackagePolicy.AdoptiumAssetsUrl(major, arch, kind), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return Array.Empty<JavaCatalogAsset>();
        response.EnsureSuccessStatusCode();
        return ParseAssets(await response.Content.ReadAsStringAsync(ct), major, arch, kind, installMode);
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
