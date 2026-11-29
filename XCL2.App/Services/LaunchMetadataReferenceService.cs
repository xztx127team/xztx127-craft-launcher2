using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>Consult the selected version's actual publisher descriptor, not a guessed version-range table.</summary>
internal static class LaunchMetadataReferenceService
{
    internal sealed record Reference(VersionDetail? Vanilla, string Description);
    private sealed record Cached(DateTime ExpiresUtc, VersionDetail Value);
    private static readonly ConcurrentDictionary<string, Cached> Cache = new(StringComparer.Ordinal);
    private static VersionManifestRoot? _manifest;
    private static DateTime _manifestExpires;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static bool CanConsult(LaunchCheckNetworkMode mode)
    {
        bool connected;
        try { connected = NetworkInterface.GetIsNetworkAvailable(); }
        catch { connected = false; }
        return LaunchInspectionPolicy.MayUseNetwork(mode, connected);
    }

    internal static async Task<Reference> ConsultAsync(VersionInheritanceResolver.Resolution resolution,
        AppConfig config, CancellationToken ct)
    {
        // This guard precedes even the reference cache: offline means instance
        // structure only. Network failure never upgrades the inspection severity.
        if (!CanConsult(config.LaunchCheckNetworkMode)) return new(null, "离线检查：只读取必要的本地实例文件。");
        var ids = new[] { resolution.Effective.XclMinecraftVersion, resolution.Effective.ClientVersion,
            resolution.ClientLayer.Detail.Id, resolution.Layers[0].VersionId }
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await Gate.WaitAsync(deadline.Token).ConfigureAwait(false);
            try
            {
                foreach (var id in ids)
                    if (Cache.TryGetValue(id!, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
                        return new(cached.Value, "已读取 " + id + " 对应的原版启动资料（本次会话缓存）。");
                using var downloader = DownloadService.CreateForRepair(config);
                if (_manifest == null || _manifestExpires <= DateTime.UtcNow)
                {
                    _manifest = await downloader.GetOfficialVersionManifestAsync(deadline.Token).ConfigureAwait(false);
                    _manifestExpires = DateTime.UtcNow.AddHours(1);
                }
                var entry = ids.Select(id => _manifest.Versions.FirstOrDefault(version => version.Id == id)).FirstOrDefault(v => v != null);
                if (entry == null) return new(null, "没有找到该实例可对应的原版启动资料，保留本地加载器描述。");
                var detail = await downloader.GetVersionDetailAsync(entry, deadline.Token).ConfigureAwait(false);
                if (Cache.Count >= 256) Cache.Clear();
                Cache[entry.Id] = new(DateTime.UtcNow.AddHours(6), detail);
                return new(detail, "已核对 " + entry.Id + " 的版本启动资料；加载器仍使用自身入口和参数。");
            }
            finally { Gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is System.IO.IOException or System.Net.Http.HttpRequestException or
            OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        { return new(null, "在线启动资料暂不可用，已继续本地结构检查：" + ex.Message); }
    }

}
