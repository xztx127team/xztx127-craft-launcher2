using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>所有 Java 入口使用统一下载列表；已有下载流水线时复用当前条目。</summary>
public static class JavaDownloadQueueService
{
    internal static DownloadQueueItem EnqueueCatalog(ConfigService config, JavaCatalogAsset asset)
    {
        var kind = JavaPackagePolicy.ImageType(asset.Kind);
        var service = new JavaService();
        var mode = asset.InstallMode.ToString();
        var versionId = asset.InstallMode == JavaInstallMode.Portable
            ? $"java-{asset.Major}-{asset.Arch}-{kind}"
            : $"java-{asset.Major}-{asset.Arch}-{kind}-{mode.ToLowerInvariant()}";
        var request = new DownloadRecoveryRequest(service.RuntimeDir, versionId,
            "https://api.adoptium.net/v3/info/available_releases", Kind: "java", JavaMajor: asset.Major,
            JavaArch: asset.Arch, JavaPackage: kind, JavaInstallMode: mode);
        return DownloadQueueService.Instance.StartNew($"Java {asset.Version} · {kind.ToUpperInvariant()} · {mode} ({asset.Arch})",
            (item, ct) => InstallAndRegisterAsync(config, service, asset, item, ct),
            targetVersionId: request.VersionId, targetFolderPath: service.RuntimeDir,
            recoveryRequest: request, originPage: "下载中心 · Java", preservePartsOnPause: true);
    }

    internal static async Task RecoverCatalogAsync(ConfigService config, DownloadRecoveryRequest request,
        DownloadQueueItem item, CancellationToken ct)
    {
        var service = new JavaService();
        if (!request.IsJavaAllowed(service.RuntimeDir)) throw new InvalidOperationException("Java 恢复信息无效。");
        using var catalog = new JavaCatalogService();
        var kind = request.JavaPackage == "jre" ? JavaPackageKind.Jre : JavaPackageKind.Jdk;
        var mode = request.JavaInstallMode == "System" ? JavaInstallMode.System : JavaInstallMode.Portable;
        var assets = await catalog.GetAssetsAsync(request.JavaMajor, request.JavaArch, kind, mode, ct);
        var asset = assets.FirstOrDefault() ?? throw new InvalidOperationException("所选 Java 暂无可用安装包，请刷新 Java 下载列表。");
        // Re-query trusted metadata on restart. If upstream changed, its hash gives it a new cache identity.
        item.CreateProgress().Report(new ProgressInfo("恢复 Java 下载", 0, 1, asset.Title));
        await InstallAndRegisterAsync(config, service, asset, item, ct);
    }

    private static async Task InstallAndRegisterAsync(ConfigService config, JavaService service, JavaCatalogAsset asset,
        DownloadQueueItem item, CancellationToken ct)
    {
        var path = await service.InstallCatalogAssetAsync(asset, item.CreateProgress(), ct);
        ct.ThrowIfCancellationRequested();
        void Register()
        {
            config.RegisterJava(path, asset.Major, "Downloaded");
            config.Config.PreferredJavaPackageKind = asset.Kind.ToString();
            config.Config.PreferredJavaInstallMode = asset.InstallMode.ToString();
            config.Save();
        }
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            await dispatcher.InvokeAsync(Register);
        else Register();
    }

    public static Task<string> DownloadRecommendedAsync(JavaService service,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default) =>
        DownloadAsync(service, new JavaDownloadRequest(21,
            Environment.Is64BitOperatingSystem ? "x64" : "x86", JavaInstallMode.Portable), progress, ct);

    public static Task<string> DownloadAsync(JavaService service, JavaDownloadRequest request,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var queue = DownloadQueueService.Instance;
        // A Java download requested while another task is running must receive its own
        // title-bar task. Reusing CurrentItem silently attached Java bytes to an unrelated
        // game/resource download and could make the launch flow continue too early.
        return queue.RunAndWaitAsync($"下载 {JavaPackagePolicy.ImageType(request.PackageKind).ToUpperInvariant()} {request.MajorVersion} · {request.InstallMode} ({request.Arch})",
            DownloadIntoItemAsync, ct);

        async Task<string> DownloadIntoItemAsync(DownloadQueueItem item, CancellationToken token)
        {
            // 下载阶段可取消；MSI 真正运行时由 JavaService 临时关闭取消并等待真实退出。
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            var queueProgress = item.CreateProgress();
            var combined = new Progress<ProgressInfo>(info =>
            {
                queueProgress.Report(info);
                progress?.Report(info);
            });
            return await service.DownloadJavaAsync(request, combined, linked.Token);
        }
    }
}
