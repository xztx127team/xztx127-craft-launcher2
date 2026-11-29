using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>Explicit package/architecture selection, mirrored downloads and retained ZIP/7z archives.</summary>
public static class OpenGlDllDownloadService
{
    private static int _running;
    public static string DefaultFolder => Path.Combine(App.DataDir, "OpenGLDriver");

    public static void StartWithConfirmation()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) { dispatcher.Invoke(StartWithConfirmation); return; }
        if (!OperatingSystem.IsWindows()) { MessageBoxDialog.ShowWarning("该功能仅支持 Windows。", "下载 OpenGL 运行库"); return; }
        if (Volatile.Read(ref _running) != 0) { MessageBoxDialog.ShowInfo("OpenGL 任务正在进行，请查看下载列表。"); return; }
        var dialog = new OpenGlDownloadOptionsDialog(JavaExecutableArchitecture.TryReadArchitecture(ConfigService.Active?.Config.JavaPath));
        if (dialog.ShowDialog() != true || dialog.Options is not { } options) return;
        var picker = new CompatibleFolderDialog
        {
            Title = "选择保存 OpenGL 压缩包和 DLL 的文件夹",
            InitialDirectory = Directory.Exists(DefaultFolder) ? DefaultFolder : App.DataDir
        };
        if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.FolderName)) return;
        var target = picker.FolderName;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        try
        {
            var queued = DownloadQueueService.Instance.StartNew("OpenGL 运行库（" + options.Architecture + "）",
                (item, ct) => RunAsync(item, target, options, ct), originPage: "OpenGL 显卡驱动");
            queued.KeepRequiredProgressOnCompletion = true;
            // Completion also covers cancellation before the scheduler starts the
            // delegate; that path used to leave the global running flag stuck.
            _ = queued.Completion.ContinueWith(_ => Interlocked.Exchange(ref _running, 0), TaskScheduler.Default);
            DownloadQueueService.Instance.NotifyRequiredTask(queued);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _running, 0);
            MessageBoxDialog.ShowWarning("无法登记下载任务：" + ex.Message, "下载 OpenGL 运行库");
        }
    }

    internal static async Task<OpenGlPackage> ResolvePackageAsync(HttpClient http, OpenGlDownloadOptions options, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(options.CustomUrl))
            return new(OpenGlPackagePolicy.CustomFileName(options.CustomUrl), options.CustomUrl, 0, null, "用户指定地址");
        var repository = OpenGlPackagePolicy.Repository(options.Distribution);
        var release = string.IsNullOrWhiteSpace(options.Version) ? "latest" : "tags/" + Uri.EscapeDataString(options.Version);
        var api = "https://api.github.com/repos/" + repository + "/releases/" + release;
        Exception? apiFailure = null;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var json = await DownloadEndpoints.GetStringWithFallbackAsync(http, api, DownloadEndpoints.PreferMirror,
                    "无法读取 Mesa 发布信息。", timeout.Token, root =>
                    {
                        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                            throw new InvalidDataException("发布资料缺少文件列表。");
                    });
                return OpenGlPackagePolicy.ParseRelease(json, options);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OpenGlPackageSelectionException) { throw; }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or InvalidDataException or InvalidOperationException) { apiFailure = ex; }
        }
        // Public release pages can remain available when the unauthenticated API is limited.
        using var fallback = CancellationTokenSource.CreateLinkedTokenSource(ct);
        fallback.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var tag = options.Version;
            if (string.IsNullOrWhiteSpace(tag))
            {
                using var latest = await http.GetAsync("https://github.com/" + repository + "/releases/latest", HttpCompletionOption.ResponseHeadersRead, fallback.Token);
                latest.EnsureSuccessStatusCode();
                var location = latest.RequestMessage?.RequestUri;
                var prefix = "/" + repository + "/releases/tag/";
                if (location == null || !location.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                    throw new InvalidDataException("无法确定最新发布标签。");
                tag = Uri.UnescapeDataString(location.AbsolutePath[prefix.Length..]);
            }
            OpenGlPackagePolicy.ValidateKnownCompatibility(options, tag);
            var html = await http.GetStringAsync("https://github.com/" + repository + "/releases/expanded_assets/" + Uri.EscapeDataString(tag), fallback.Token);
            foreach (Match match in Regex.Matches(html, "href=\"(?<path>/[^\"]+/releases/download/[^\"]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)))
            {
                var url = "https://github.com" + System.Net.WebUtility.HtmlDecode(match.Groups["path"].Value);
                var name = Path.GetFileName(new Uri(url).LocalPath);
                if (OpenGlPackagePolicy.IsPublisherAsset(url, repository) && OpenGlPackagePolicy.MatchesPackage(name, options))
                    return new(name, url, 0, null, repository);
            }
            throw new InvalidDataException("发布页面中没有匹配所选类型和架构的运行库包。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or InvalidDataException)
        { throw new IOException("官方发布信息暂不可用，可指定 ZIP / 7z 直链或导入已下载的包。" + ex.Message, apiFailure ?? ex); }
    }

    private static async Task RunAsync(DownloadQueueItem item, string target, OpenGlDownloadOptions options, CancellationToken ct)
    {
        ArchiveImportSafety.CheckLinks(target);
        var archiveDirectory = Path.Combine(target, "archives");
        Directory.CreateDirectory(archiveDirectory);
        string archivePath;
        OpenGlPackage? package = null;
        if (options.LocalArchive is { } local)
        {
            archivePath = ArchiveImportSafety.Resolve(archiveDirectory, Path.GetFileName(local));
            using var ownership = await DownloadTargetLock.AcquireAsync(archivePath, ct);
            if (!Path.GetFullPath(local).Equals(Path.GetFullPath(archivePath), StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(archivePath)) archivePath = Path.Combine(archiveDirectory, Guid.NewGuid().ToString("N")[..8] + "-" + Path.GetFileName(local));
                var copying = archivePath + ".copying-" + Guid.NewGuid().ToString("N");
                try
                {
                    await using (var input = File.OpenRead(local))
                    await using (var output = new FileStream(copying, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        await input.CopyToAsync(output, ct);
                    ct.ThrowIfCancellationRequested();
                    File.Move(copying, archivePath);
                }
                finally { if (File.Exists(copying)) File.Delete(copying); } // The user's original archive is never removed.
            }
        }
        else
        {
            using var http = LauncherHttpClientFactory.Create(TimeSpan.FromMinutes(15));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("XCL2");
            item.CreateProgress().Report(new("读取 OpenGL 发布信息", 0, 1, options.Distribution));
            package = await ResolvePackageAsync(http, options, ct);
            archivePath = ArchiveImportSafety.Resolve(archiveDirectory, package.Name);
            if (!await Task.Run(() => OpenGlArchiveInstaller.CanReusePackage(archivePath, package), ct))
            {
                // Retain an existing distinct/unchecked archive instead of replacing it.
                if (File.Exists(archivePath)) archivePath = ArchiveImportSafety.Resolve(archiveDirectory,
                    Guid.NewGuid().ToString("N")[..8] + "-" + package.Name);
                await DownloadEndpoints.DownloadFilesWithFallbackAsync(http, new[] { package.Url }, DownloadEndpoints.PreferMirror,
                    archivePath, "OpenGL 下载未完成，请重试或指定其他运行库包。", item.CreateProgress(), ct,
                    expectedSha256: package.Sha256, expectedSize: package.Size > 0 ? package.Size : null,
                    validateFile: OpenGlArchiveInstaller.ValidateArchive);
            }
        }
        ct.ThrowIfCancellationRequested();
        var result = await OpenGlArchiveInstaller.InstallAsync(archivePath, target, options.Architecture, ct, item.CreateProgress());
        var receipt = new { package?.Publisher, package?.Url, package?.Sha256, options.Architecture,
            Archive = archivePath, OpenGlLibrary = result.LibraryPath, Files = result.Files, DownloadedUtc = DateTime.UtcNow };
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(result.LibraryPath)!, "XCL-OpenGL-source.json"),
            JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false), ct);
        item.CompletionText = $"已找到 {options.Architecture} OpenGL DLL：{result.LibraryPath}\n同架构运行库 {result.Files.Count} 个。原始压缩包已保留：{archivePath}\n可在实例图形设置中选择此 DLL；不要复制到 Windows 系统目录。";
    }
}
