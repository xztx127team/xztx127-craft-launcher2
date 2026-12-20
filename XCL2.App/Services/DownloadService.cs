using System.IO;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

public record ProgressInfo(string Stage, int Done, int Total, string CurrentFile)
{
    /// <summary>进度计数单位；保留原四参数构造和解构兼容性。</summary>
    public string Unit { get; init; } = "项";
}

/// <summary>
/// 游戏核心文件下载：支持官方源(Mojang/launchermeta)与 BMCLAPI 镜像源切换。
/// 覆盖：version manifest -> version json -> client jar -> libraries -> natives -> assets。
/// </summary>
public class DownloadService : IDisposable
{
    private const string OfficialManifestUrl = "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json";
    private const string BmclManifestUrl = "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly DownloadSource _source;
    private readonly int _maxConnections;
    // Missing-file repair is structural; downloads themselves still receive full
    // publisher-digest/transfer validation before atomic publication.
    internal bool ReuseExistingFiles { get; set; }

    /// <summary>并发下载信号量：控制"同时进行的单文件下载数"，供 libraries/assets 这类批量小文件
    /// 场景使用；<see cref="InstallVersionAsync"/> 里单个 client jar 之类的一次性大文件不受影响
    /// （本来就只有一个，谈不上并发）。maxConcurrency=1 时退化为原来的串行行为。</summary>
    private readonly SemaphoreSlim _concurrencyGate;

    /// <summary>全局限速器：多线程下载时所有并发连接共享同一个实例，保证限速值是"总速度"而不是
    /// "单连接速度"。null 表示不限速。</summary>
    private readonly DownloadRateLimiter? _rateLimiter;

    /// <summary>智能限速监控：非 null 时会持续采样系统网络占用，动态调整 _rateLimiter 的目标速度。
    /// 生命周期跟 DownloadService 实例绑定，安装流程结束后调用方应该 Dispose 该 DownloadService。</summary>
    private readonly SmartBandwidthMonitor? _bandwidthMonitor;

    /// <summary>实例内分片上限；实际分片同时受 AdaptiveDownloadConcurrency 的全局连接池约束。</summary>
    private readonly SemaphoreSlim _chunkConnectionGate;

    /// <summary>
    /// 默认构造同样遵守用户的并发设置及共享限速，避免 loader 内部下载意外退化为串行。
    /// 拉清单时不会产生批量任务或后台监控；没有活动配置时使用 8 路有界并发。
    /// </summary>
    public DownloadService(DownloadSource source) : this(source,
        maxConcurrency: ConfigService.Active?.Config.EnableMultiThreadDownload == false ? 1 : ConfigService.Active?.Config.MaxDownloadThreads ?? 8,
        speedLimitKBps: 0, smartThrottle: false, useSharedUserLimit: true)
    {
    }

    public DownloadService(DownloadSource source, int maxConcurrency, int speedLimitKBps, bool smartThrottle)
        : this(source, maxConcurrency, speedLimitKBps, smartThrottle, useSharedUserLimit: false) { }

    internal DownloadService(DownloadSource source, HttpClient http)
        : this(source, 8, 0, false, false, http) { }

    private DownloadService(DownloadSource source, int maxConcurrency, int speedLimitKBps, bool smartThrottle, bool useSharedUserLimit, HttpClient? http = null)
    {
        _http = http ?? LauncherHttpClientFactory.Create(TimeSpan.FromMinutes(10));
        _ownsHttp = http == null;
        _source = source;
        _maxConnections = Math.Clamp(maxConcurrency, 1, 64);
        _concurrencyGate = new SemaphoreSlim(_maxConnections);

        // 尊重单线程选择，所有下载服务再共同遵守全局 8 路分片上限。
        var chunkGateSize = Math.Min(8, _maxConnections);
        _chunkConnectionGate = new SemaphoreSlim(chunkGateSize);

        if ((!useSharedUserLimit && speedLimitKBps > 0) || smartThrottle)
        {
            // 用户固定限速由共享层实时读取，避免队列中每个实例各自获得完整额度。
            var localCap = !useSharedUserLimit && speedLimitKBps > 0 ? speedLimitKBps : 0;
            _rateLimiter = new DownloadRateLimiter(localCap * 1024L);
            if (smartThrottle)
            {
                _bandwidthMonitor = new SmartBandwidthMonitor(_rateLimiter, localCap);
            }
        }
    }

    /// <summary>释放智能限速监控占用的后台采样线程。安装流程结束后（成功/失败/取消都一样）应该调用，
    /// 避免每次新建 DownloadService 都留下一个永不退出的后台采样循环。不调用也不会导致下载出错，
    /// 只是那个采样任务会一直跑到进程退出——所以仍然建议显式释放，属于良好习惯而非强制要求。</summary>
    public void Dispose()
    {
        _bandwidthMonitor?.Dispose();
        _chunkConnectionGate.Dispose();
        _concurrencyGate.Dispose();
        if (_ownsHttp) _http.Dispose();
    }

    /// <summary>
    /// 按用户设置页里的配置创建 DownloadService，供真正会下载"一大批文件"的场景使用
    /// （目前是 DownloadCenterPage 里的版本安装入口）——集中在这一处做配置到构造参数的映射，
    /// 避免每个调用点各自读一遍 EnableMultiThreadDownload/MaxDownloadThreads/DownloadSpeedLimitKBps/
    /// SmartBandwidthThrottle 四个字段、还要各自处理"多线程开关关闭时并发数应该视为 1"这种细节。
    /// 只是"拉一次版本清单 JSON"这种不涉及批量文件下载的场景，仍然可以直接
    /// `new DownloadService(source)`，没必要为了一次 HTTP 请求启动限速器/智能监控。
    /// </summary>
    public static DownloadService CreateFromConfig(Models.AppConfig cfg)
    {
        var threads = cfg.EnableMultiThreadDownload ? Math.Max(1, cfg.MaxDownloadThreads) : 1;
        return new DownloadService(cfg.Source, threads, cfg.DownloadSpeedLimitKBps, cfg.SmartBandwidthThrottle, useSharedUserLimit: true);
    }

    public static DownloadService CreateForRepair(Models.AppConfig cfg)
    {
        var service = CreateFromConfig(cfg);
        service.ReuseExistingFiles = true;
        return service;
    }

    public async Task<VersionDetail> GetVersionDetailAsync(VersionManifestEntry entry, CancellationToken ct = default)
    {
        var json = await DownloadEndpoints.GetStringWithFallbackAsync(_http, entry.Url, _source != DownloadSource.Official,
            $"无法获取版本 {entry.Id} 的启动资料。", ct, document => ValidateVersionMetadata(document, entry), entry.Sha1);
        return JsonSerializer.Deserialize<VersionDetail>(json)!;
    }

    /// <summary>一键启动优先镜像，并依据用户的并发上限自适应选择分片；保留官方回退和限速。</summary>
    public static DownloadService CreateAccelerated(Models.AppConfig cfg)
    {
        var configured = cfg.EnableMultiThreadDownload ? Math.Max(1, cfg.MaxDownloadThreads) : 1;
        var threads = Math.Clamp(configured, 1, 16);
        return new DownloadService(DownloadSource.BMCLAPI, threads, cfg.DownloadSpeedLimitKBps, cfg.SmartBandwidthThrottle, useSharedUserLimit: true);
    }

    public async Task<VersionManifestRoot> GetVersionManifestAsync(CancellationToken ct = default)
    {
        var custom = await Plugins.PluginProviderRegistry.GetSelectedManifestAsync(ct);
        if (custom != null) return new VersionManifestRoot
        {
            Latest = new LatestVersions { Release = custom.LatestRelease, Snapshot = custom.LatestSnapshot },
            Versions = custom.Versions.Select(v => new VersionManifestEntry { Id = v.Id, Type = v.Type, Url = v.Url, ReleaseTime = v.ReleaseTime }).ToList()
        };

        return await GetOfficialVersionManifestAsync(ct);
    }

    internal async Task<VersionManifestRoot> GetOfficialVersionManifestAsync(CancellationToken ct = default)
    {
        var json = await DownloadEndpoints.GetStringWithFallbackAsync(
            _http, OfficialManifestUrl, _source != DownloadSource.Official,
            "无法获取 Minecraft 版本清单，请检查网络连接或稍后重试。", ct, ValidateVersionManifest);
        return JsonSerializer.Deserialize<VersionManifestRoot>(json) ?? new VersionManifestRoot();
    }

    private static void ValidateVersionManifest(JsonElement document)
    {
        var manifest = JsonSerializer.Deserialize<VersionManifestRoot>(document.GetRawText());
        if (manifest?.Versions == null || manifest.Versions.Count == 0 || manifest.Versions.Any(entry =>
            entry == null || string.IsNullOrWhiteSpace(entry.Id) || !IsDownloadUrl(entry.Url)))
            throw new InvalidDataException("下载源返回的 Minecraft 版本清单不完整。");
    }

    private static bool IsDownloadUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "https" or "http";

    private static void ValidateVersionMetadata(JsonElement document, VersionManifestEntry entry)
    {
        var detail = JsonSerializer.Deserialize<VersionDetail>(document.GetRawText());
        var official = Uri.TryCreate(entry.Url, UriKind.Absolute, out var origin) &&
            (origin.Host.Equals("launchermeta.mojang.com", StringComparison.OrdinalIgnoreCase) ||
             origin.Host.Equals("piston-meta.mojang.com", StringComparison.OrdinalIgnoreCase));
        if (detail == null || string.IsNullOrWhiteSpace(detail.Id) || detail.Libraries == null || official && detail.Id != entry.Id)
            throw new InvalidDataException("下载源返回的版本信息不完整或版本不匹配。");
        // Custom providers may intentionally supply inherited profiles/instance aliases;
        // their main class and client come from the parent rather than these own fields.
        if (!official && !string.IsNullOrWhiteSpace(detail.InheritsFrom)) return;
        // Official vanilla profiles require an entry point and client, including alpha/beta.
        // Do not require modern arguments, Java or asset-index fields.
        if (string.IsNullOrWhiteSpace(detail.MainClass) || detail.Downloads == null ||
            !detail.Downloads.TryGetValue("client", out var client) || client == null || !IsDownloadUrl(client.Url))
            throw new InvalidDataException("下载源返回的版本信息不完整或版本不匹配。");
    }

    /// <summary>下载并安装一个原版版本到 .minecraft/versions/{id}/。 progress 用于回报 UI。</summary>
    public async Task InstallVersionAsync(string minecraftDir, VersionManifestEntry entry,
        IProgress<ProgressInfo>? progress, CancellationToken ct = default)
    {
        var versionDir = ResourceDownloadPath.ResolveChild(Path.Combine(minecraftDir, "versions"), entry.Id);
        var isNewInstance = !Directory.Exists(versionDir);
        if (isNewInstance) await Plugins.PluginInterceptionRegistry.ValidateInstanceAsync(minecraftDir, entry.Id, "vanilla", ct);
        Directory.CreateDirectory(versionDir);

        // 1. version json
        // 修复"Fabric/原版安装 404"：这是 Fabric 安装第一步"装原版父版本"实际发起的第一个网络
        // 请求，之前用 RemapUrl 只算出唯一一个 URL(镜像源用户就只请求镜像)，镜像对该具体版本
        // 短暂不同步时直接 404 到底、异常原样抛给用户。改成 Candidates 回退：镜像不行立刻退回官方，
        // 顺序仍然尊重用户在设置里选的源。
        progress?.Report(new ProgressInfo("下载版本信息", 0, 1, entry.Id));
        var versionJsonText = await DownloadEndpoints.GetStringWithFallbackAsync(
            _http, entry.Url, _source != DownloadSource.Official,
            $"无法获取版本 {entry.Id} 的版本信息，请检查网络连接或稍后重试。", ct,
            document => ValidateVersionMetadata(document, entry), entry.Sha1);
        var versionJsonPath = ResourceDownloadPath.ResolveChild(versionDir, $"{entry.Id}.json");
        await DownloadTargetLock.WriteTextAsync(versionJsonPath, versionJsonText, ct);

        var detail = JsonSerializer.Deserialize<VersionDetail>(versionJsonText) ?? new VersionDetail();

        detail.Id = entry.Id;

        // 2. client jar
        if (detail.Downloads != null && detail.Downloads.TryGetValue("client", out var clientArtifact))
        {
            progress?.Report(new ProgressInfo("下载客户端主程序", 0, 1, $"{entry.Id}.jar"));
            var jarPath = ResourceDownloadPath.ResolveChild(versionDir, $"{entry.Id}.jar");

            await DownloadFileWithSizeAsync(clientArtifact.Url, jarPath, clientArtifact.Sha1, ct, clientArtifact.Size);
        }

        // 3. libraries + natives
        await DownloadLibrariesOnlyAsync(minecraftDir, detail, progress, ct);

        // 4. assets
        if (detail.AssetIndex != null)
        {
            await DownloadAssetsAsync(minecraftDir, detail.AssetIndex, progress, ct);
        }

        progress?.Report(new ProgressInfo(Loc.T("Str_Cs_Installation_Complete", "安装完成"), 1, 1, entry.Id));
        if (isNewInstance) Plugins.PluginHostBridge.Current?.NotifyInstanceCreated(minecraftDir, entry.Id);
    }

    public async Task DownloadLibrariesOnlyAsync(string minecraftDir, VersionDetail detail,
        IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        => await DownloadLibrariesOnlyAsync(minecraftDir, detail, progress, ct, null);

    public async Task DownloadLibrariesOnlyAsync(string minecraftDir, VersionDetail detail,
        IProgress<ProgressInfo>? progress, CancellationToken ct, string? architecture)
    {
        var librariesDir = Path.Combine(minecraftDir, "libraries");
        var versionDir = ResourceDownloadPath.ResolveChild(Path.Combine(minecraftDir, "versions"), detail.Id);
        var nativesDir = NativeDirectoryPolicy.Resolve(versionDir, architecture);
        ArchiveImportSafety.CheckLinks(nativesDir);
        Directory.CreateDirectory(nativesDir);

        await DownloadLoggingConfigurationAsync(minecraftDir, detail, ct);
        var applicable = detail.Libraries.Where(lib => lib.IsApplicableToCurrentOs(architecture)).ToList();

        // 并发下载：libDone 用 Interlocked 递增，因为多个任务会同时写该计数器；
        // progress?.Report 本身只是把一个不可变 record 扔进 IProgress（WPF 场景下底层通常是
        // Dispatcher.Invoke 编组回 UI 线程），多线程并发调用是安全的，不需要额外加锁。
        // _concurrencyGate 的初始并发数就是"单线程下载"和"多线程下载"两种模式的唯一区别——
        // 关闭多线程下载时 maxConcurrency=1，有界工作队列中的文件会顺序进入下载阶段，
        // 不需要为"是否启用多线程"另外写一份分支逻辑。
        int libDone = 0;
        await RunDownloadBatchAsync(applicable, async (lib, downloadToken) =>
        {
            await _concurrencyGate.WaitAsync(downloadToken);
            try
            {
                downloadToken.ThrowIfCancellationRequested();
                if (lib.Downloads?.Artifact is { } art)
                {
                    var relativePath = string.IsNullOrEmpty(art.Path) ? lib.GetMavenPath() : art.Path;
                    if (string.IsNullOrEmpty(relativePath))
                        throw new InvalidDataException("依赖库缺少有效的下载路径，无法完成安装。");
                    var dest = ArchiveImportSafety.Resolve(librariesDir, relativePath);
                    // 同上：不预先 RemapUrl，让 DownloadFileAsync 自己拿到官方 URL 去算候选池，
                    // 保留"镜像缺该库就自动回退官方"的能力——这正是 Forge 装完却在启动时报
                    // "Module ... log4j not found" 的根因之一：库文件下载阶段镜像没有回退，
                    // 某个库（哪怕只有 log4j 这一个）下载失败/下到空文件，装的时候没有强校验，
                    // 结果是"看起来装完了"，直到真正启动、JPMS 解析模块时才暴露出该库缺失。
                    var repository = string.IsNullOrWhiteSpace(lib.Url) ? "https://libraries.minecraft.net/" : lib.Url.TrimEnd('/') + "/";
                    var artifactUrl = string.IsNullOrWhiteSpace(art.Url) ? repository + relativePath : art.Url;
                    await DownloadFileWithSizeAsync(artifactUrl, dest, art.Sha1, downloadToken, art.Size);
                }
                else if ((lib.Downloads == null || !string.IsNullOrEmpty(lib.Url)) && lib.Natives is not { Count: > 0 })
                {
                    // Fabric/Quilt 风格：没有 downloads 对象，只有 "name" (Maven坐标) + "url" (仓库地址)。
                    // 之前这种条目被整体跳过，导致 loader 自身的 jar 从未下载，
                    // 装完之后一启动就因为 classpath 缺 mainClass 所在的 jar 而失败。
                    var relativePath = lib.GetMavenPath();
                    if (string.IsNullOrEmpty(relativePath))
                        throw new InvalidDataException("依赖库缺少有效的 Maven 坐标，无法完成安装。");
                    else
                    {
                        var dest = ArchiveImportSafety.Resolve(librariesDir, relativePath);
                        // Older Mojang metadata can omit the default Maven repository URL.
                        var repository = string.IsNullOrWhiteSpace(lib.Url) ? "https://libraries.minecraft.net/" : lib.Url;
                        var baseUrl = repository.EndsWith("/") ? repository : repository + "/";
                        // No publisher digest is supplied here; cached and new JARs must still
                        // pass the full archive read before they can be used.
                        await DownloadFileAsync(baseUrl + relativePath, dest, "", downloadToken);
                    }
                }

                // natives (Windows classifier)
                if (lib.Natives != null && lib.Natives.TryGetValue("windows", out var classifierKey))
                {
                    var actualArchitecture = architecture ?? MinecraftPlatformRulePolicy.CurrentArchitecture;
                    var key = classifierKey.Replace("${arch}", actualArchitecture is "x86" or "arm" ? "32" : "64");
                    var nativeArt = lib.Downloads?.Classifiers?.GetValueOrDefault(key);
                    if (nativeArt == null)
                    {
                        var nativeCoordinate = lib.Name.Split('@', 2)[0].Split(':');
                        if (nativeCoordinate.Length < 3) throw new InvalidDataException("本机库坐标无效：" + lib.Name);
                        nativeArt = new DownloadArtifact { Path = new LibraryEntry
                        { Name = string.Join(":", nativeCoordinate.Take(3)) + ":" + key }.GetMavenPath() };
                    }
                    {
                        // Keep classifiers in the shared Maven cache. A random temporary
                        // JAR used to redownload every native on each repair and left the
                        // integrity checker without its extraction manifest afterwards.
                        var nativePath = nativeArt.Path;
                        if (string.IsNullOrWhiteSpace(nativePath))
                        {
                            var coordinate = lib.Name.Split('@', 2)[0].Split(':');
                            if (coordinate.Length < 3) throw new InvalidDataException("本机库坐标无效：" + lib.Name);
                            nativePath = new LibraryEntry { Name = string.Join(":", coordinate.Take(3)) + ":" + key }.GetMavenPath();
                        }
                        if (string.IsNullOrWhiteSpace(nativePath)) throw new InvalidDataException("本机库没有可用路径：" + lib.Name);
                        var cached = ArchiveImportSafety.Resolve(librariesDir, nativePath);
                        var nativeUrl = string.IsNullOrWhiteSpace(nativeArt.Url)
                            ? (string.IsNullOrWhiteSpace(lib.Url) ? "https://libraries.minecraft.net/" : lib.Url.TrimEnd('/') + "/") + nativePath
                            : nativeArt.Url;
                        await DownloadFileWithSizeAsync(nativeUrl, cached, nativeArt.Sha1, downloadToken, nativeArt.Size);
                        await ExtractNativesAsync(cached, nativesDir, progress, downloadToken, lib.Extract?.Exclude, actualArchitecture);
                    }
                }

                var done = Interlocked.Increment(ref libDone);
                progress?.Report(new ProgressInfo("下载依赖库", done, applicable.Count, lib.Name));
            }
            finally
            {
                _concurrencyGate.Release();
            }
        }, "依赖库下载", ct);
    }

    /// <summary>
    /// 只补全 assets（资源索引 + objects），不碰 version json / client jar / libraries。
    /// 供"启动前完整性检查"发现的 assets 缺失走"继续启动并补全"分支时调用——跟
    /// <see cref="DownloadLibrariesOnlyAsync"/> 是同一种"只修一块，不重装整个版本"的思路。
    /// AssetIndex 为 null（极少数极旧版本没有独立资源索引）时直接跳过，调用方不需要自己判空。
    /// </summary>
    public async Task DownloadAssetsOnlyAsync(string minecraftDir, VersionDetail detail,
        IProgress<ProgressInfo>? progress, CancellationToken ct = default)
    {
        if (detail.AssetIndex == null) return;
        await DownloadAssetsAsync(minecraftDir, detail.AssetIndex, progress, ct);
    }

    /// <summary>
    /// 只补全 client jar，不碰 version json / libraries / assets。用途同上——完整性检查发现
    /// 主程序 jar 缺失/损坏（0 字节）时，不需要为了这一个文件重新走完整安装流程。
    /// </summary>
    public async Task DownloadClientJarOnlyAsync(string minecraftDir, VersionDetail detail,
        IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        => await DownloadClientJarOnlyAsync(minecraftDir, detail, progress, ct, null, null);

    public async Task DownloadClientJarOnlyAsync(string minecraftDir, VersionDetail detail,
        IProgress<ProgressInfo>? progress, CancellationToken ct,
        string? targetVersionId, string? targetJarBaseName)
    {
        if (detail.Downloads == null || !detail.Downloads.TryGetValue("client", out var clientArtifact)) return;
        var directoryId = targetVersionId ?? detail.Id;
        var jarName = targetJarBaseName ?? detail.Id;
        var versionDir = ResourceDownloadPath.ResolveChild(Path.Combine(minecraftDir, "versions"), directoryId);
        var jarPath = ResourceDownloadPath.ResolveChild(versionDir, $"{jarName}.jar");
        Directory.CreateDirectory(versionDir);
        progress?.Report(new ProgressInfo("下载客户端主程序", 0, 1, $"{jarName}.jar"));
        await DownloadFileWithSizeAsync(clientArtifact.Url, jarPath, clientArtifact.Sha1, ct, clientArtifact.Size);
        progress?.Report(new ProgressInfo("下载客户端主程序", 1, 1, $"{jarName}.jar"));
    }

    private async Task DownloadAssetsAsync(string minecraftDir, AssetIndexRef assetIndexRef,
        IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var indexesDir = Path.Combine(minecraftDir, "assets", "indexes");
        // Index IDs are filenames, not arbitrary relative paths from downloaded metadata.
        var indexPath = ResourceDownloadPath.ResolveChild(indexesDir, $"{assetIndexRef.Id}.json");
        Directory.CreateDirectory(indexesDir);

        // Verify the index itself against Mojang metadata before trusting its object list.
        if (!string.IsNullOrWhiteSpace(assetIndexRef.Sha1))
            await DownloadFileWithSizeAsync(assetIndexRef.Url, indexPath, assetIndexRef.Sha1, ct, assetIndexRef.Size);
        else
            // A hashless custom index must be fetched and parsed before replacement;
            // a nonempty cached HTML/JSON error page cannot permanently block repair.
            await DownloadEndpoints.DownloadFileWithFallbackAsync(_http, assetIndexRef.Url, _source != DownloadSource.Official,
                indexPath, "无法获取完整的资源索引。", ct: ct, expectedSize: assetIndexRef.Size,
                validateFile: temporary => { _ = ParseAssetIndex(File.ReadAllText(temporary)); });
        var indexJson = await File.ReadAllTextAsync(indexPath, ct);
        var index = ParseAssetIndex(indexJson);

        var objectsDir = Path.Combine(minecraftDir, "assets", "objects");
        int done = 0;
        // Multiple logical names can map to one content-addressed object.
        var unique = index.Objects.GroupBy(entry => entry.Value.Hash, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var entry = group.First();
                if (group.Any(item => item.Value.Size != entry.Value.Size))
                    throw new InvalidDataException("同一资源摘要对应了不同大小。");
                return entry;
            }).OrderByDescending(entry => entry.Value.Size).ToArray();
        var total = unique.Length;

        // assets 通常是数量最多的一批小文件（成百上千个），最能体现多线程下载的收益；
        // 并发结构跟 DownloadLibrariesOnlyAsync 完全一致，同样复用 _concurrencyGate，
        // 保证 libraries 和 assets 两个阶段（虽然是先后调用，不会同时跑）用的是同一套并发上限配置。
        await RunDownloadBatchAsync(unique, async (pair, downloadToken) =>
        {
            var (name, obj) = (pair.Key, pair.Value);
            await _concurrencyGate.WaitAsync(downloadToken);
            try
            {
                downloadToken.ThrowIfCancellationRequested();
                var prefix = obj.Hash[..2];
                var dest = ArchiveImportSafety.Resolve(objectsDir, prefix + "/" + obj.Hash);
                // 内容寻址的资源在并行工作线程上直接验证，命中时无需创建跨进程写锁文件。
                // 未命中仍走原流程，在持锁后再次检查，避免与其他安装任务重复下载。
                if (!File.Exists(dest) || !(ReuseExistingFiles
                    ? RequiredFileProbe.IsUsable(dest, obj.Size, inspectArchive: false)
                    : VerifySha1(dest, obj.Hash, downloadToken, expectedSize: obj.Size)))
                {
                    var url = $"https://resources.download.minecraft.net/{prefix}/{obj.Hash}";
                    await DownloadFileWithSizeAsync(url, dest, obj.Hash, downloadToken, obj.Size);
                }
                var d = Interlocked.Increment(ref done);
                if (d % 25 == 0 || d == total)
                    progress?.Report(new ProgressInfo("下载资源文件", d, total, name));
            }
            finally
            {
                _concurrencyGate.Release();
            }
        }, "资源文件下载", ct);
    }

    private static AssetIndexFile ParseAssetIndex(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("资源索引缺少完整的资源列表，已停止安装。");
        var index = JsonSerializer.Deserialize<AssetIndexFile>(json)!;
        if (index.Objects == null || index.Objects.Values.Any(obj => obj == null || obj.Hash == null ||
            obj.Hash.Length != 40 || !obj.Hash.All(Uri.IsHexDigit) || obj.Size < 0))
            throw new InvalidDataException("资源索引包含无效 SHA1 或大小，已停止下载。");
        return index;
    }

    internal async Task DownloadLoggingConfigurationAsync(string minecraftDir, VersionDetail detail, CancellationToken ct = default)
    {
        var config = LauncherLoggingPolicy.Resolve(detail);
        if (config == null) return;
        var path = LauncherLoggingPolicy.PathFor(minecraftDir, config);
        await DownloadFileWithSizeAsync(config.File!.Url, path, config.File.Sha1, ct, config.File.Size);
        if (!LauncherLoggingPolicy.IsVerified(path, config))
            throw new InvalidDataException("日志安全配置校验失败，请重新补全依赖。");
    }

    private static bool LibraryApplies(LibraryEntry lib) => lib.IsApplicableToCurrentOs();

    /// <summary>Cancel sibling work on the first real failure, then await every writer before returning.</summary>
    private async Task RunDownloadBatchAsync<T>(IEnumerable<T> entries,
        Func<T, CancellationToken, Task> action, string stage, CancellationToken ct)
    {
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? firstFailure = null;
        // Keep only a bounded number of live operations. A resource index can contain
        // tens of thousands of entries; creating one task per entry before waiting on
        // _concurrencyGate retained every closure/token even with single-thread mode.
        // 跟随实例并发设置；实际 GET 仍受 DownloadWorkers 的进程级上限约束。
        var task = Parallel.ForEachAsync(entries, new ParallelOptions
        {
            MaxDegreeOfParallelism = _maxConnections,
            CancellationToken = batch.Token
        }, async (entry, workerToken) =>
        {
            try { await action(entry, workerToken).ConfigureAwait(false); }
            catch (Exception ex)
            {
                if (!batch.IsCancellationRequested && Interlocked.CompareExchange(ref firstFailure, ex, null) == null)
                {
                    DownloadTransferPolicy.ReportIssue($"{stage}已停止：{ex.Message}");
                    await batch.CancelAsync().ConfigureAwait(false);
                }
                throw;
            }
        });
        try { await task.ConfigureAwait(false); }
        catch
        {
            ct.ThrowIfCancellationRequested();
            if (firstFailure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
            throw;
        }
    }

    private static Task ExtractNativesAsync(string jarPath, string destDir,
        IProgress<ProgressInfo>? progress, CancellationToken ct, IReadOnlyList<string>? excludes = null,
        string? architecture = null) => Task.Run(async () =>
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            using var archive = ZipFile.OpenRead(jarPath);
            ArchiveImportSafety.ValidateArchive(archive, destDir);
            var nativeEntries = archive.Entries
                .Where(e => !e.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) &&
                           !(excludes?.Any(prefix => e.FullName.StartsWith(prefix, StringComparison.Ordinal)) ?? false) &&
                           e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Where(e => GraphicsDependencyPolicy.ReadNativeArchitecture(e, ct) is not { } machine ||
                            machine == (architecture ?? MinecraftPlatformRulePolicy.CurrentArchitecture))
                .ToList();
            // Legacy classifier archives can include x86 and x64 DLLs with identical
            // basenames. Select Java's machine type before flattening the archive.
            if (nativeEntries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
                throw new InvalidDataException("本机库归档含有同架构的重复 DLL 文件名，无法安全解压。");
            if (nativeEntries.Count == 0)
                throw new InvalidDataException("本机库归档中没有匹配当前 Java 架构的 DLL。");
            int total = nativeEntries.Count;
            int done = 0;
            progress?.Report(new ProgressInfo("解压原生库", 0, total, ""));
            foreach (var entry in nativeEntries)
            {
                ct.ThrowIfCancellationRequested();
                var dest = ResourceDownloadPath.ResolveChild(destDir, entry.Name);
                using var destinationLease = await DownloadTargetLock.AcquireAsync(dest, ct);
                // Rebuild native DLLs from the cached source during explicit repair.
                // This avoids hashing each destination and fixes stale same-size DLLs.
                {
                    var temporary = dest + ".xcl-tmp-" + Guid.NewGuid().ToString("N");
                    DownloadTransferPolicy.TrackTemporary(temporary, resumable: false, targetPath: dest);
                    try
                    {
                        await using (var entryStream = entry.Open())
                        await using (var fileStream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            using var bufferLease = new DownloadBuffer();
                            var buffer = bufferLease.Bytes;
                            var reportedCurrentFile = false;
                            int read; long written = 0;
                            while ((read = await entryStream.ReadAsync(buffer, ct)) > 0)
                            {
                                written += read;
                                if (written > entry.Length) throw new InvalidDataException("本机库解压数据超出声明大小。");
                                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                                if (!reportedCurrentFile)
                                {
                                    reportedCurrentFile = true;
                                    progress?.Report(new ProgressInfo("解压原生库", done, total, entry.Name));
                                }
                            }
                            if (written != entry.Length) throw new InvalidDataException("本机库没有完整解压。");
                        }
                        ct.ThrowIfCancellationRequested();
                        ArchiveImportSafety.CheckLinks(dest);
                        File.Move(temporary, dest, overwrite: true);
                    }
                    finally { TryDelete(temporary); }
                }
                done++;
                progress?.Report(new ProgressInfo("解压原生库", done, total, entry.Name));
            }
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not Plugins.PluginFlowCanceledException)
        {
            // Never report a complete install when extraction failed. The launch
            // dialog may still explicitly choose to continue with current files.
            throw new IOException($"无法解压必要本机库：{Path.GetFileName(jarPath)}。已下载的归档保留，可重试补全。", ex);
        }
    }, ct);

    private static readonly TimeSpan SingleAttemptTimeout = TimeSpan.FromSeconds(45);

    /// <summary>单个分片的最小体积。小于该值就不值得分片（分片本身有建连开销）。</summary>

    /// <summary>超过该体积的文件才考虑多线程分片下载。client.jar / 大 mod 属于这一类。</summary>
    private const long MultiPartThreshold = 8 * 1024 * 1024;   // 8 MB

    private Task DownloadFileAsync(string url, string destPath, string expectedSha1,
        CancellationToken ct, bool isSha1 = true) => DownloadFileWithSizeAsync(url, destPath, expectedSha1, ct, null);

    private async Task DownloadFileWithSizeAsync(string url, string destPath, string expectedSha1,
        CancellationToken ct, long? expectedSize)
    {
        IDisposable targetLease;
        using (DownloadTransferPolicy.BeginPhase("等待文件占用"))
            targetLease = await DownloadTargetLock.AcquireAsync(destPath, ct);
        using var ownership = targetLease;
        ct.ThrowIfCancellationRequested();
        DownloadTransferPolicy.TrackTarget(destPath);
        if (ReuseExistingFiles && RequiredFileProbe.IsUsable(destPath, expectedSize ?? 0,
                inspectArchive: IsArchivePath(destPath))) return;
        using (DownloadTransferPolicy.BeginPhase("校验"))
            if (File.Exists(destPath) && await Task.Run(() =>
                VerifySha1(destPath, expectedSha1, ct, IsArchivePath(destPath), expectedSize), ct).ConfigureAwait(false)) return;

        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        ArchiveImportSafety.CheckLinks(destPath + ".part");

        // ===== 多源候选 =====
        // 关键改动：不再只用 RemapUrl 算出的那**一个** URL，而是拿到一串候选
        // （官方 + BMCLAPI，顺序按用户设置的偏好 + 各主机近期健康度排）。
        // 旧行为下 BMCLAPI 一抽风，装一个版本几百个文件就会有文件三次重试全挂、
        // 整个安装终止；而换个源明明就能下下来。这是"整合包装到一半失败"最主要的成因。
        var candidates = await DownloadEndpoints.ResolveCandidatesAsync(_http, url, _source != DownloadSource.Official,
            Path.GetFileName(destPath), expectedSha1, ct);
        candidates = await DownloadEndpoints.ProbeCandidatesAsync(_http, candidates, ct);

        Exception? lastError = null;

        // 先遍历候选源再有限重试，坏镜像不再连续占用两次超时。
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (attempt > 1)
                await DownloadEndpoints.WaitBeforeRetryAsync(candidates, ct, lastError?.Message);
            foreach (var candidate in DownloadEndpoints.OrderCandidates(candidates))
            {
                ct.ThrowIfCancellationRequested();
                if (DownloadEndpoints.IsRateLimited(candidate))
                {
                    lastError ??= new HttpRequestException("下载源正在限流，请稍后重试。");
                    continue;
                }
                try
                {
                    await DownloadFromSingleUrlAsync(candidate, destPath, expectedSha1,
                        allowResume: !string.IsNullOrWhiteSpace(expectedSha1), ct, expectedSize,
                        fastFallback: attempt == 1 && candidates.Count > 1);

                    DownloadEndpoints.ReportSuccess(candidate);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;   // 用户真的取消了整个安装，直接往上抛
                }
                catch (Exception ex) when (ex is not (Plugins.PluginFlowCanceledException or DownloadDiskSpaceException))
                {
                    if (ex is HttpRequestException or TimeoutException or OperationCanceledException) AdaptiveDownloadConcurrency.Failed(candidate);
                    lastError = ex;
                    DownloadTransferPolicy.ReportIssue($"{Path.GetFileName(destPath)} 下载失败，正在尝试其他下载源：{ex.Message}");
                    DownloadEndpoints.ReportFailure(candidate, ex);
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        // A digest-bound .part is not an installed file. Keep a network-interrupted
        // prefix for manual retry; invalid completed hashes are removed by FinalizePart.
        // Hashless fragments cannot be bound to a future response and are discarded.
        if (string.IsNullOrWhiteSpace(expectedSha1)) TryDelete(destPath + ".part");
        var tried = string.Join(" / ", candidates.Select(c => { try { return new Uri(c).Host; } catch { return c; } }));
        throw new IOException(
            $"下载失败，已尝试全部下载源（{tried}）仍未成功：{Path.GetFileName(destPath)}", lastError);
    }

    /// <summary>
    /// 从**单个** URL 下载到 destPath，带断点续传和大文件分片。
    ///
    /// ===== 断点续传 =====
    /// 旧实现每次尝试都 File.Create(tmp)，从 0 字节重来。一个 25MB 的 client.jar 在
    /// 下到 24MB 时断线，就白下 24MB；网络差的用户可能永远下不完。
    /// 现在改成写 destPath + ".part"，失败时**保留**该文件，下次带
    /// Range: bytes=&lt;已有长度&gt;- 续着下。服务端不支持 Range（返回 200 而不是 206）时
    /// 自动退回从头下载，不会写出错位的文件。
    ///
    /// ===== 分片并行 =====
    /// 超过 8MB 且服务端支持 Range 的文件，切成若干片并行下。单连接受 TCP 慢启动和
    /// 单流限速影响，实际带宽往往远低于线路上限；分片能把大文件的下载时间压下来一大截，
    /// 这也是 PCL"下得快"的直接来源之一。
    /// 本地智能/固定限速器启用时使用单流；共享用户总限速仍由每个分片共同遵守。
    /// </summary>
    private async Task DownloadFromSingleUrlAsync(string url, string destPath, string expectedSha1,
        bool allowResume, CancellationToken ct, long? expectedSize = null, bool fastFallback = false)
    {
        using (var preparation = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            preparation.CancelAfter((fastFallback ? TimeSpan.FromSeconds(12) : SingleAttemptTimeout));
            url = await DownloadEndpoints.PrepareRequestUrlAsync(_http, url, Path.GetFileName(destPath), expectedSha1, preparation.Token);
        }
        var part = destPath + ".part";
        ArchiveImportSafety.CheckLinks(part);
        DownloadTransferPolicy.TrackTemporary(part, resumable: allowResume && !string.IsNullOrWhiteSpace(expectedSha1), targetPath: destPath);

        long existing = 0;
        // Only a trusted content hash can bind a previous fragment to this resource.
        // A length or URL alone cannot detect changed content, and retrying a verified
        // resource must keep its fragment instead of restarting the second round at zero.
        if (allowResume && !string.IsNullOrWhiteSpace(expectedSha1) && File.Exists(part))
        {
            try { existing = new FileInfo(part).Length; }
            catch (Exception ex) when (ex is not Plugins.PluginFlowCanceledException)
            {
                ErrorPresenter.LogFallback($"读取断点续传临时文件长度失败，已从头下载：{part}", ex);
                existing = 0;
            }
        }
        else
        {
            TryDelete(part);
        }

        // 有清单大小和摘要时直接请求实际分片，由 206 和 Content-Range 确认支持情况。
        // 只在未知长度时额外查询 HEAD；忽略 Range 的服务器仍会安全退回单流。
        long totalLength = expectedSize is > 0 ? expectedSize.Value : -1;
        var acceptsRange = totalLength >= MultiPartThreshold;
        HttpRequestException? headThrottle = null;
        if (existing == 0 && _maxConnections > 1 && _rateLimiter == null && !string.IsNullOrWhiteSpace(expectedSha1) &&
            totalLength < 0)
        {
            try
            {
                using var headCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headCts.CancelAfter(TimeSpan.FromSeconds(3));
                using var headReq = new HttpRequestMessage(HttpMethod.Head, url);
                using var headConnecting = DownloadTransferPolicy.BeginPhase("连接");
                using var headResp = await _http.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, headCts.Token).ConfigureAwait(false);
                DownloadEndpoints.RecordResponse(url, headResp);
                if ((headResp.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable) &&
                    DownloadEndpoints.IsRateLimited(url))
                    headThrottle = new HttpRequestException("下载源正在限流，请稍后重试。", null, headResp.StatusCode);
                if (headResp.IsSuccessStatusCode)
                {
                    totalLength = headResp.Content.Headers.ContentLength ?? -1;
                    acceptsRange = headResp.Headers.AcceptRanges.Contains("bytes");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is not Plugins.PluginFlowCanceledException)
            {
                // HEAD 失败不是致命问题（有些 CDN 不支持 HEAD），退回普通 GET 流程。
                ErrorPresenter.LogFallback($"下载前 HEAD 探测失败，已退回普通 GET：{url}", ex);
            }
        }

        // HEAD 404/405 can still fall back to GET, but an explicit server cooldown
        // must escape the nonfatal HEAD catch and immediately try another source.
        ct.ThrowIfCancellationRequested();
        if (headThrottle != null) throw headThrottle;
        DownloadTransferPolicy.EnsureDiskSpace(destPath, Math.Max(0, totalLength - existing));
        using var adaptiveTransfer = totalLength >= MultiPartThreshold ? AdaptiveDownloadConcurrency.EnterTransfer() : null;
        var chunkCount = AdaptiveDownloadConcurrency.Select(url, totalLength, _maxConnections, acceptsRange, DownloadTransferPolicy.EffectiveBytesPerSecond);

        // 已经下完了：直接改名验证
        if (totalLength > 0 && existing == totalLength)
        {
            await FinalizePartAsync(part, destPath, expectedSha1, ct, expectedSize);
            return;
        }
        if (existing > 0 && totalLength > 0 && existing > totalLength)
        {
            // .part 比目标文件还大，说明该残留文件跟当前 URL 对不上（可能换源了），丢掉重来。
            TryDelete(part);
            existing = 0;
        }

        // ---- 大文件 + 支持 Range + 无本地限速器 → 分片并行（仍遵守共享总限速）----
        if (chunkCount > 1 && _rateLimiter == null && existing == 0 && !string.IsNullOrWhiteSpace(expectedSha1))
        {
            var chunksPart = destPath + ".chunks-" + Guid.NewGuid().ToString("N");
            DownloadTransferPolicy.TrackTemporary(chunksPart, resumable: false, targetPath: destPath);
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await DownloadInChunksAsync(url, chunksPart, totalLength, chunkCount, ct, fastFallback);
                await FinalizePartAsync(chunksPart, destPath, expectedSha1, ct, expectedSize);
                AdaptiveDownloadConcurrency.Record(url, totalLength, watch.Elapsed, chunkCount);
                return;
            }
            catch (RangeDownloadUnsupportedException)
            {
                // HEAD can advertise bytes while GET ignores it. All chunk writers have
                // finished and their sparse file was removed before this single GET.
                ct.ThrowIfCancellationRequested();
                existing = 0;
            }
            finally { TryDelete(chunksPart); }
        }

        // ---- 单流下载（可能带续传）----
        using var worker = await DownloadWorkers.AcquireAsync(ct).ConfigureAwait(false);
        var singleWatch = System.Diagnostics.Stopwatch.StartNew();
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attemptCts.CancelAfter((fastFallback ? TimeSpan.FromSeconds(12) : SingleAttemptTimeout));

        // Accept-Ranges is advisory; some CDNs reject HEAD but serve correct ranges.
        // A rejected/malformed range gets one same-source full GET before abandoning it.
        var single = await SendSingleDownloadAsync(url, existing, expectedSize ?? -1, attemptCts.Token);
        using var resp = single.Response;
        var append = single.Append;
        if (!append && resp.StatusCode == System.Net.HttpStatusCode.PartialContent)
            throw new InvalidDataException("服务端返回了未请求的部分文件。");
        // HEAD is only a range/concurrency hint. A stale CDN HEAD must not override
        // the actual GET representation when the manifest has no authoritative size.
        if (expectedSize is not > 0)
            totalLength = append ? resp.Content.Headers.ContentRange!.Length!.Value : resp.Content.Headers.ContentLength ?? -1;
        if (existing > 0 && !append)
        {
            TryDelete(part);
            existing = 0;
        }

        DownloadTransferPolicy.EnsureDiskSpace(destPath, resp.Content.Headers.ContentLength ?? 0);
        long received = 0;
        ArchiveImportSafety.CheckLinks(part);
        // Hash fresh streams while writing. Resumed and multi-range files still
        // require an ordered, full-file verification after the final write.
        using var digest = !append && !string.IsNullOrWhiteSpace(expectedSha1)
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA1) : null;
        using (DownloadTransferPolicy.BeginPhase("传输"))
        await using (var fs = new FileStream(part, append ? FileMode.Append : FileMode.Create,
                         FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            using var bufferLease = new DownloadBuffer();
            var buffer = bufferLease.Bytes;
            await using var respStream = await resp.Content.ReadAsStreamAsync(attemptCts.Token);
            int read;
            var readWindow = new DownloadReadWindow(fastFallback);
            while (true)
            {
                attemptCts.CancelAfter((fastFallback ? TimeSpan.FromSeconds(12) : SingleAttemptTimeout));
                var readStarted = Stopwatch.GetTimestamp();
                read = await respStream.ReadAsync(buffer, attemptCts.Token).ConfigureAwait(false);
                if (read <= 0) break;
                if (totalLength <= 0 || existing + received + read < totalLength)
                    readWindow.Observe(read, Stopwatch.GetElapsedTime(readStarted));
                attemptCts.CancelAfter(Timeout.InfiniteTimeSpan);
                await DownloadTransferPolicy.ConsumeAsync(read, ct).ConfigureAwait(false);
                if (_rateLimiter != null) await _rateLimiter.ConsumeAsync(read, ct);
                digest?.AppendData(buffer, 0, read);
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
            }
        }

        worker.Dispose(); // 校验和原子替换不占用下载连接配额。
        if (resp.Content.Headers.ContentLength is { } responseLength && received != responseLength)
            throw new InvalidDataException("下载连接提前结束，文件不完整。");
        if (append && resp.Content.Headers.ContentRange is { From: { } from, To: { } to } && received != to - from + 1)
            throw new InvalidDataException("续传文件长度与响应范围不一致。");
        if (totalLength > 0 && existing + received != totalLength)
            throw new InvalidDataException("下载文件长度与服务器资源长度不一致。");

        await FinalizePartAsync(part, destPath, expectedSha1, ct, expectedSize, digest?.GetHashAndReset(), received);
        AdaptiveDownloadConcurrency.Record(url, received, singleWatch.Elapsed, 1);
    }

    private async Task<(HttpResponseMessage Response, bool Append)> SendSingleDownloadAsync(
        string url, long existing, long expectedLength, CancellationToken ct)
    {
        for (var requestIndex = 0; requestIndex < 2; requestIndex++)
        {
            ct.ThrowIfCancellationRequested();
            using var request = DownloadEndpoints.CreateFileRequest(url);
            var ranged = requestIndex == 0 && existing > 0;
            if (ranged) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            using var connecting = DownloadTransferPolicy.BeginPhase("连接");
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            try
            {
                DownloadEndpoints.RecordResponse(url, response);
                var range = response.Content.Headers.ContentRange;
                var partial = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
                if (ranged && (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable ||
                    partial && (range?.From != existing || range.Length is not { } total ||
                        total <= existing || range.To != total - 1 || expectedLength > 0 && total != expectedLength)))
                {
                    response.Dispose();
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return (response, ranged && partial);
            }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("下载源无法返回完整文件。");
    }

    /// <summary>把 .part 校验并改名成正式文件。校验不过就删掉 .part 并抛异常，
    /// 让上层换下一个源重试——绝不让损坏文件蒙混过关（这是之前"语言文件下坏了却当成功"的教训）。</summary>
    private static async Task FinalizePartAsync(string part, string destPath, string expectedSha1, CancellationToken ct,
        long? expectedSize = null, byte[]? streamedSha1 = null, long received = 0)
    {
        ct.ThrowIfCancellationRequested();

        ArchiveImportSafety.CheckLinks(part);
        ArchiveImportSafety.CheckLinks(destPath);
        using var verifying = DownloadTransferPolicy.BeginPhase("校验");
        var verified = streamedSha1 != null
            ? new FileInfo(part).Length == received && (expectedSize is not > 0 || expectedSize == received) &&
              Convert.ToHexString(streamedSha1).Equals(expectedSha1.Trim(), StringComparison.OrdinalIgnoreCase)
            : await Task.Run(() => VerifySha1(part, expectedSha1, ct, IsArchivePath(destPath), expectedSize), ct).ConfigureAwait(false);
        if (!verified)
        {
            TryDelete(part);
            throw new IOException($"文件校验失败（摘要不匹配、内容为空或归档不完整）：{Path.GetFileName(destPath)}");
        }

        ct.ThrowIfCancellationRequested();
        ArchiveImportSafety.CheckLinks(destPath);
        File.Move(part, destPath, overwrite: true);
        DownloadTransferPolicy.TrackCompleted(destPath);
    }

    /// <summary>
    /// 分片并行下载：把 [0, total) 切成若干段，各自带 Range 头并行下，写进同一个稀疏文件的对应偏移。
    /// 任何一片失败都直接抛出，由上层换源/重试（部分成功的 .part 会被丢弃，
    /// 因为分片下载的中间态无法安全续传——不知道哪些区间已经写好了）。
    /// </summary>
    private async Task DownloadInChunksAsync(string url, string part, long total, int chunkCount, CancellationToken ct, bool fastFallback = false)
    {
        // 分片数量已经由实际体积、用户上限和近期链路表现共同决定。
        var chunkSize = total / chunkCount;

        TryDelete(part);
        // 预分配文件长度，让各分片能直接 Seek 到自己的偏移写入。
        await using (var pre = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            pre.SetLength(total);

        var ranges = new List<(long From, long To)>();
        for (var i = 0; i < chunkCount; i++)
        {
            var from = i * chunkSize;
            var to = (i == chunkCount - 1) ? total - 1 : (from + chunkSize - 1);
            ranges.Add((from, to));
        }
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var batchToken = batch.Token;
        var unsupportedRange = 0;
        Exception? firstChunkFailure = null;

        var tasks = ranges.Select(async r =>
        {

            using var waitingConnection = DownloadTransferPolicy.BeginPhase("等待连接");
            await _chunkConnectionGate.WaitAsync(batchToken);
            waitingConnection.Dispose();
            try
            {
                await AdaptiveDownloadConcurrency.RangeConnections.WaitAsync(batchToken);
                try
                {
                    // 429/连接被拒这类瞬时性错误，立刻原地重试大概率还是失败（镜像站的限流窗口
                    // 通常有个最短间隔）；单个分片允许原地重试一次，重试前退避一小段随机时间，
                    // 避免"多个分片几乎同时失败、又几乎同时重试"这种自我共振式的持续限流。
                    Exception? chunkError = null;
                    for (var attempt = 1; attempt <= (fastFallback ? 1 : 2); attempt++)
                    {
                        if (attempt > 1)
                            await DownloadTransferPolicy.WaitRetryAsync(TimeSpan.FromMilliseconds(300 + Random.Shared.Next(200)), batchToken,
                                chunkError?.Message);

                        try
                        {
                            using var rangeWorker = await DownloadWorkers.AcquireAsync(batchToken).ConfigureAwait(false);
                            using var chunkCts = CancellationTokenSource.CreateLinkedTokenSource(batchToken);
                            chunkCts.CancelAfter(fastFallback ? TimeSpan.FromSeconds(12) : SingleAttemptTimeout);

                            using var req = DownloadEndpoints.CreateFileRequest(url);
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(r.From, r.To);
                            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

                            using var chunkConnecting = DownloadTransferPolicy.BeginPhase("连接");
                            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, chunkCts.Token).ConfigureAwait(false);
                            chunkConnecting.Dispose();
                            DownloadEndpoints.RecordResponse(url, resp);
                            if (resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                                throw new RangeDownloadUnsupportedException();
                            resp.EnsureSuccessStatusCode();

                            // 服务端如果无视 Range 返回整个文件（200），分片写入就会互相覆盖成一坨垃圾。
                            // 明确要求 206，不是就直接失败，让上层退回单流路径。
                            if (resp.StatusCode != System.Net.HttpStatusCode.PartialContent)
                                throw new RangeDownloadUnsupportedException();
                            var range = resp.Content.Headers.ContentRange;
                            if (range?.Unit != "bytes" || range.From != r.From || range.To != r.To || range.Length != total
                                || (resp.Content.Headers.ContentLength is { } bytes && bytes != r.To - r.From + 1))
                                throw new RangeDownloadUnsupportedException();

                            using var transmitting = DownloadTransferPolicy.BeginPhase("传输");
                            await using var fs = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                            fs.Seek(r.From, SeekOrigin.Begin);

                            using var bufferLease = new DownloadBuffer();
                            var buffer = bufferLease.Bytes;
                            await using var stream = await resp.Content.ReadAsStreamAsync(chunkCts.Token);
                            long received = 0;
                            var readWindow = new DownloadReadWindow(fastFallback);
                            while (true)
                            {
                                var readStarted = Stopwatch.GetTimestamp();
                                var read = await stream.ReadAsync(buffer, chunkCts.Token).ConfigureAwait(false);
                                if (read == 0) break;
                                if (received + read < r.To - r.From + 1)
                                    readWindow.Observe(read, Stopwatch.GetElapsedTime(readStarted));
                                if (read > r.To - r.From + 1 - received)
                                    throw new RangeDownloadUnsupportedException();
                                chunkCts.CancelAfter(Timeout.InfiniteTimeSpan);
                                await DownloadTransferPolicy.ConsumeAsync(read, batchToken).ConfigureAwait(false);
                                await fs.WriteAsync(buffer.AsMemory(0, read), batchToken).ConfigureAwait(false);
                                received += read;
                                chunkCts.CancelAfter(fastFallback ? TimeSpan.FromSeconds(12) : SingleAttemptTimeout);
                            }
                            if (received != r.To - r.From + 1)
                                throw new InvalidDataException("下载分片提前结束，文件不完整。");
                            return;
                        }
                        catch (RangeDownloadUnsupportedException)
                        { Interlocked.Exchange(ref unsupportedRange, 1); await batch.CancelAsync().ConfigureAwait(false); throw; }
                        catch (OperationCanceledException) when (batchToken.IsCancellationRequested)
                        {
                            throw;   // 用户取消：不重试，直接往上抛
                        }
                        catch (Plugins.PluginFlowCanceledException ex)
                        {
                            Interlocked.CompareExchange(ref firstChunkFailure, ex, null);
                            await batch.CancelAsync().ConfigureAwait(false);
                            throw;
                        }
                        catch (Exception ex)
                        {
                            chunkError = ex;
                            if (DownloadEndpoints.IsRateLimited(url)) break;
                        }
                    }
                    var failure = chunkError ?? new IOException("分片下载失败。");
                    if (Interlocked.CompareExchange(ref firstChunkFailure, failure, null) == null)
                        DownloadTransferPolicy.ReportIssue($"分片下载已停止：{failure.Message}");
                    await batch.CancelAsync().ConfigureAwait(false);
                    throw failure;
                }
                finally { AdaptiveDownloadConcurrency.RangeConnections.Release(); }
            }
            finally
            {
                _chunkConnectionGate.Release();
            }
        }).ToArray();

        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            TryDelete(part);   // 分片中间态无法续传，失败即丢弃
            ct.ThrowIfCancellationRequested();
            if (firstChunkFailure != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstChunkFailure).Throw();
            }
            if (Volatile.Read(ref unsupportedRange) != 0)
                throw new RangeDownloadUnsupportedException();
            throw;
        }
    }

    private sealed class RangeDownloadUnsupportedException : IOException { }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* 忽略清理失败，不影响主流程报错 */ }
    }

    private static bool IsArchivePath(string path) =>
        Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    internal static void ValidateArchiveFile(string path, CancellationToken ct = default)
    {
        if (!VerifySha1(path, "", ct, requireArchive: true))
            throw new InvalidDataException("下载的 JAR/ZIP 文件不完整或格式错误，正在尝试其他下载源。");
    }

    private static bool VerifySha1(string path, string expectedSha1, CancellationToken ct = default,
        bool requireArchive = false, long? expectedSize = null)
    {
        ct.ThrowIfCancellationRequested();
        if (expectedSize is > 0)
        {
            try { if (new FileInfo(path).Length != expectedSize.Value) return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        // Loader libraries may omit hashes; reject empty content and malformed JAR/ZIP
        // structures, but do not claim publisher integrity without an expected digest.
        if (string.IsNullOrWhiteSpace(expectedSha1))
        {
            try
            {
                if (new FileInfo(path).Length <= 0) return false;
                // Fabric/Quilt library metadata may lack a digest. A nonempty HTML
                // response or truncated JAR is not a usable library; validate its
                // directory before cache reuse or atomic publication. This does not
                // establish authenticity when no publisher hash is available.
                if (requireArchive)
                {
                    using var archive = ZipFile.OpenRead(path);
                    if (archive.Entries.Count == 0 || archive.Entries.Count > ArchiveImportSafety.MaximumEntries) return false;
                    long total = 0;
                    using var bufferLease = new DownloadBuffer();
                    var buffer = bufferLease.Bytes;
                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        // Bound verification work for hashless Maven responses, including zip bombs.
                        if (entry.Length < 0 || entry.Length > 2L * 1024 * 1024 * 1024 - total) return false;
                        total += entry.Length;
                        using var content = entry.Open();
                        long actual = 0;
                        int read;
                        while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            actual += read;
                            if (actual > entry.Length) return false;
                        }
                        if (actual != entry.Length) return false;
                    }
                    if (total == 0) return false;
                }
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return false; }
        }
        try
        {
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            using var fs = File.OpenRead(path);
            using var bufferLease = new DownloadBuffer();
            var buffer = bufferLease.Bytes; int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha1.AppendData(buffer, 0, read);
            }
            ct.ThrowIfCancellationRequested();
            return Convert.ToHexString(sha1.GetHashAndReset()).Equals(expectedSha1.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    /// <summary>
    /// 将官方 URL 映射为 BMCLAPI 镜像 URL（当选择镜像源时）。
    ///
    /// 注意适用范围已经变窄：走 DownloadFileAsync 的文件下载**不再依赖该方法**，
    /// 那条路径改用 DownloadEndpoints.Candidates 拿到官方+镜像的完整候选池并自动切换。
    /// 这里只剩下少数直接 GetStringAsync 的元数据请求（version manifest、asset index）在用，
    /// 那些是单次小请求，失败会立刻暴露给用户，不需要候选池。
    /// </summary>
    private string RemapUrl(string officialUrl)
    {
        if (_source == DownloadSource.Official) return officialUrl;

        if (officialUrl.Contains("launchermeta.mojang.com") || officialUrl.Contains("launcher.mojang.com"))
            return officialUrl
                .Replace("https://launchermeta.mojang.com", "https://bmclapi2.bangbang93.com")
                .Replace("https://launcher.mojang.com", "https://bmclapi2.bangbang93.com");

        if (officialUrl.Contains("libraries.minecraft.net"))
            return officialUrl.Replace("https://libraries.minecraft.net", "https://bmclapi2.bangbang93.com/maven");

        if (officialUrl.Contains("resources.download.minecraft.net"))
            return officialUrl.Replace("https://resources.download.minecraft.net", "https://bmclapi2.bangbang93.com/assets");

        return officialUrl;
    }
}
