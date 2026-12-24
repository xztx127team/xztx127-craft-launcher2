using System.IO;
using System.IO.Compression;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

public class ModpackInstallService
{
    private readonly AppConfig _config;
    private readonly ModpackService _modpackService = new();

    public ModpackInstallService(AppConfig config) => _config = config;

    /// <summary>从整合包清单里读出来的环境要求。</summary>
    public sealed record ModpackRequirements(
        string? Name,
        string? McVersion,
        string? Loader,          // Fabric / Quilt / Forge / NeoForge / null
        string? LoaderVersion);

    /// <summary>
    /// 只读清单、不做任何安装，供界面在弹"起个实例名"的框之前先告诉用户
    /// "该包需要 Fabric 1.20.1"，让用户心里有数。
    /// </summary>
    public ModpackRequirements ReadRequirements(string modpackPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(modpackPath);

            // --- Modrinth .mrpack ---
            var mrIndex = archive.GetEntry("modrinth.index.json");
            if (mrIndex != null)
            {
                using var doc = JsonDocument.Parse(ArchiveImportSafety.ReadManifest(mrIndex));
                var root = doc.RootElement;

                string? name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
                string? mc = null, loader = null, loaderVer = null;

                if (root.TryGetProperty("dependencies", out var deps))
                {
                    if (deps.TryGetProperty("minecraft", out var m)) mc = m.GetString();
                    if (deps.TryGetProperty("fabric-loader", out var f)) { loader = "Fabric"; loaderVer = f.GetString(); }
                    else if (deps.TryGetProperty("quilt-loader", out var q)) { loader = "Quilt"; loaderVer = q.GetString(); }
                    else if (deps.TryGetProperty("neoforge", out var nf)) { loader = "NeoForge"; loaderVer = nf.GetString(); }
                    else if (deps.TryGetProperty("forge", out var fg)) { loader = "Forge"; loaderVer = fg.GetString(); }
                }
                return new ModpackRequirements(name, mc, loader, loaderVer);
            }

            // --- XCL2 .xclpack ---
            var xclManifest = archive.GetEntry("xclpack.json") ?? archive.GetEntry("xcl2-modpack.json")
                ?? archive.Entries.Where(e => e.Name == "xclpack.json" || e.Name == "xcl2-modpack.json").SingleOrDefault();
            if (xclManifest != null)
            {
                var m = JsonSerializer.Deserialize<ModpackManifest>(ArchiveImportSafety.ReadManifest(xclManifest));
                if (m != null)
                    return new ModpackRequirements(m.Name, m.McVersion, NormalizeLoader(m.ModLoader), m.ModLoaderVersion);
            }

            // --- CurseForge manifest.json ---
            var cfManifest = archive.GetEntry("manifest.json");
            if (cfManifest != null)
            {
                using var doc = JsonDocument.Parse(ArchiveImportSafety.ReadManifest(cfManifest));
                var root = doc.RootElement;
                string? name = root.TryGetProperty("name", out var n2) ? n2.GetString() : null;
                string? mc = null, loader = null, loaderVer = null;

                if (root.TryGetProperty("minecraft", out var mcNode))
                {
                    if (mcNode.TryGetProperty("version", out var v)) mc = v.GetString();
                    if (mcNode.TryGetProperty("modLoaders", out var loaders) &&
                        loaders.ValueKind == JsonValueKind.Array && loaders.GetArrayLength() > 0)
                    {
                        // CurseForge 的 id 形如 "forge-47.2.0" / "fabric-0.15.11" / "neoforge-21.1.66"
                        var selected = loaders.EnumerateArray().FirstOrDefault(item => item.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True);
                        if (selected.ValueKind == JsonValueKind.Undefined) selected = loaders[0];
                        var id = selected.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (!string.IsNullOrEmpty(id))
                        {
                            var dash = id.IndexOf('-');
                            var kind = dash > 0 ? id[..dash] : id;
                            loaderVer = dash > 0 ? id[(dash + 1)..] : null;
                            loader = kind.ToLowerInvariant() switch
                            {
                                "fabric" => "Fabric",
                                "quilt" => "Quilt",
                                "neoforge" => "NeoForge",
                                "forge" => "Forge",
                                _ => kind,
                            };
                        }
                    }
                }
                return new ModpackRequirements(name, mc, loader, loaderVer);
            }

            // Self-contained launcher ZIPs may carry a profile rather than a pack manifest.
            // Read version identifiers only. Never run the bundled launcher or import its commands.
            var profiles = archive.Entries.Where(entry =>
            {
                var parts = entry.FullName.Replace('\\', '/').Split('/');
                return parts.Length >= 3 && parts[^3].Equals("versions", StringComparison.OrdinalIgnoreCase)
                    && parts[^1].Equals(parts[^2] + ".json", StringComparison.OrdinalIgnoreCase);
            }).Take(32).ToArray();
            var detected = new List<VersionInfoResolver.Result>();
            foreach (var profile in profiles)
            {
                var detail = JsonSerializer.Deserialize<VersionDetail>(ArchiveImportSafety.ReadManifest(profile));
                if (detail == null) continue;
                var info = VersionInfoResolver.Resolve("", Path.GetFileNameWithoutExtension(profile.Name), detail);
                if (VersionInfoResolver.LooksLikeMcVersion(info.McVersion)) detected.Add(info);
            }
            var choices = detected.Where(info => info.ModLoader != null).Distinct().ToList();
            if (choices.Count == 0) choices = detected.Distinct().ToList();
            if (choices.Count == 1)
            {
                var info = choices[0];
                return new ModpackRequirements(Path.GetFileNameWithoutExtension(modpackPath), info.McVersion,
                    NormalizeLoader(info.ModLoader), info.ModLoaderVersion);
            }
        }
        catch
        {
            // 读不出来不算错误——退回"什么都不知道"，让调用方走"请用户手选版本"的路径。
        }

        return new ModpackRequirements(Path.GetFileNameWithoutExtension(modpackPath), null, null, null);
    }

    private static string? NormalizeLoader(string? loader) => string.IsNullOrWhiteSpace(loader) ? null : loader.Trim().ToLowerInvariant() switch
    { "fabric" => "Fabric", "quilt" => "Quilt", "forge" => "Forge", "neoforge" => "NeoForge", "vanilla" => null, _ => loader.Trim() };

    /// <summary>
    /// 把版本目录名规整成合法的文件夹名。用户输入的实例名可能带 \ / : * ? " &lt; &gt; |
    /// 这些 Windows 不允许的字符，直接拿去建目录会抛异常。
    /// </summary>
    public static string SanitizeInstanceName(string raw)
    {
        var name = (raw ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim(' ', '.');   // Windows 目录名不能以空格或点结尾
        if (string.IsNullOrEmpty(name)) name = "modpack";
        return name;
    }

    /// <summary>给一个不跟现有目录冲突的实例名（重名时自动加 (2)(3)…）。</summary>
    public static string MakeUniqueInstanceName(string minecraftDir, string desired)
    {
        var versionsDir = Path.Combine(minecraftDir, "versions");
        var name = SanitizeInstanceName(desired);
        if (!Directory.Exists(Path.Combine(versionsDir, name))) return name;

        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name} ({i})";
            if (!Directory.Exists(Path.Combine(versionsDir, candidate))) return candidate;
        }
        return $"{name}_{DateTime.Now:yyyyMMddHHmmss}";
    }

    /// <summary>安装结果。</summary>
    public sealed record InstallResult(
        string InstanceId,
        string InstanceDir,
        string? McVersion,
        string? Loader,
        List<string> FailedFiles);

    /// <summary>
    /// 从零安装：新建实例目录 → 装原版 → 装加载器 → 解整合包内容。
    /// </summary>
    /// <param name="modpackPath">.mrpack / .xclpack / CurseForge .zip</param>
    /// <param name="minecraftDir">目标 .minecraft 根目录</param>
    /// <param name="instanceName">用户自定义的实例名（会被 SanitizeInstanceName 规整并去重）</param>
    /// <param name="javaExeForForge">Forge/NeoForge 安装器需要本地 Java 来跑；
    /// Fabric/Quilt 不需要，传 null 即可。没有 Java 又遇到 Forge 包时会抛出带说明的异常。</param>
    public async Task<InstallResult> InstallToNewInstanceAsync(
        string modpackPath,
        string minecraftDir,
        string instanceName,
        string? javaExeForForge,
        IProgress<ProgressInfo>? progress,
        CancellationToken ct = default)
    {
        var req = ReadRequirements(modpackPath);
        ArchiveImportSafety.CheckLinks(modpackPath);
        return await InstallNewAsync(req, minecraftDir, instanceName, javaExeForForge, progress, ct,
            dir => ImportContentsAsync(modpackPath, dir, progress, ct), modpackPath);
    }

    internal static void RequireCompatible(ModpackRequirements req, GameVersion installed)
    {
        if (!string.IsNullOrWhiteSpace(req.McVersion) && req.McVersion != installed.McVersion ||
            req.Loader != null && (!string.Equals(req.Loader, installed.ModLoader, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(req.LoaderVersion) &&
                ShortVersion(req.McVersion, req.LoaderVersion) != ShortVersion(req.McVersion, installed.ModLoaderVersion)))
            throw new InvalidOperationException($"需要 Minecraft {req.McVersion} {req.Loader} {req.LoaderVersion}，所选实例为 {installed.Details}。请新建实例或选择匹配的版本。");
    }

    private static string? ShortVersion(string? mc, string? version) =>
        version != null && mc != null && version.StartsWith(mc + "-", StringComparison.Ordinal) ? version[(mc.Length + 1)..] : version;

    internal async Task ImportContentsAsync(string path, string dir, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var text = new Progress<string>(message => progress?.Report(new ProgressInfo(message, 0, 0, "")));
        if (ModpackService.IsMrpack(path))
        {
            var result = await _modpackService.ImportMrpackAsync(path, dir, text, ct);
            if (result.FailedFiles.Count > 0)
                throw new IOException("整合包文件下载不完整：" + string.Join("、", result.FailedFiles.Take(10)));
        }
        else if (ModpackService.IsCurseForgePack(path))
            await _modpackService.ImportCurseForgeAsync(path, dir, text, ct);
        else
            await Task.Run(() => _modpackService.Import(path, dir, text, ct), ct);
    }

    internal async Task<InstallResult> InstallNewAsync(ModpackRequirements req, string minecraftDir, string instanceName,
        string? javaExeForForge, IProgress<ProgressInfo>? progress, CancellationToken ct, Func<string, Task> installContent,
        string? archivePath = null)
    {
        if (string.IsNullOrWhiteSpace(req.McVersion))
            throw new InvalidOperationException("缺少 Minecraft 版本，请选择匹配的已有实例。");
        if (req.Loader is not (null or "Fabric" or "Quilt" or "Forge" or "NeoForge"))
            throw new InvalidDataException($"暂不支持加载器 {req.Loader}。");
        var mc = req.McVersion;
        VersionInheritanceResolver.ValidateId(mc);
        // The canonical vanilla directory must never become our disposable instance.
        var instanceId = MakeUniqueInstanceName(minecraftDir, instanceName);
        if (instanceId.Equals(mc, StringComparison.OrdinalIgnoreCase))
            instanceId = MakeUniqueInstanceName(minecraftDir, instanceId + " (2)");
        var instanceDir = ArchiveImportSafety.Resolve(Path.Combine(minecraftDir, "versions"), instanceId);
        if (archivePath != null)
        {
            using var archive = ZipFile.OpenRead(archivePath);
            ArchiveImportSafety.ValidateArchive(archive, instanceDir);
        }
        await Plugins.PluginInterceptionRegistry.ValidateInstanceAsync(minecraftDir, instanceId, "modpack", ct);
        var queue = DownloadQueueService.Instance.CurrentItem;
        queue?.RegisterInstallationTarget(instanceId);
        queue?.RegisterInstallationTarget(mc);
        ArchiveImportSafety.CreateNewDirectory(instanceDir);
        try
        {
            progress?.Report(new ProgressInfo("准备完整原版", 0, 1, mc));
            using var downloader = DownloadService.CreateForRepair(_config);
            var manifest = await downloader.GetVersionManifestAsync(ct);
            var entry = manifest.Versions.FirstOrDefault(v => v.Id == mc)
                ?? throw new InvalidOperationException($"找不到 Minecraft {mc} 对应的官方版本。");
            await downloader.InstallVersionAsync(minecraftDir, entry, progress, ct);

            string produced = mc;
            string? build = req.LoaderVersion;
            if (req.Loader != null)
            {
                using var loaders = new ClientLoaderInstallService(_config) { PackTarget = instanceId, PackMinecraft = mc };
                if (queue != null) loaders.InstallationTargetResolved += queue.RegisterInstallationTarget;
                progress?.Report(new ProgressInfo($"安装 {req.Loader}", 0, 1, build ?? mc));
                if (req.Loader is "Fabric" or "Quilt")
                {
                    produced = req.Loader == "Fabric"
                        ? await loaders.InstallFabricClientAsync(minecraftDir, mc, build ?? "", progress, ct)
                        : await loaders.InstallQuiltClientAsync(minecraftDir, mc, build ?? "", progress, ct);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(build))
                        build = req.Loader == "Forge"
                            ? (await loaders.GetForgeInstallerVersionsAsync(mc, ct)).OrderByDescending(v => v.IsRecommended).FirstOrDefault()?.DisplayVersion
                            : (await loaders.GetNeoForgeVersionsAsync(ct)).Where(v => ComponentProfileComposer.MinecraftForNeoForge(v) == mc)
                                .OrderBy(v => v.Contains('-')).FirstOrDefault();
                    if (string.IsNullOrWhiteSpace(build))
                        throw new InvalidOperationException($"找不到适合 Minecraft {mc} 的 {req.Loader}。");
                    if (string.IsNullOrWhiteSpace(javaExeForForge))
                        javaExeForForge = new JavaService().FindJava(_config.JavaPath, LauncherService.GetRequiredJavaMajorVersion(minecraftDir, mc),
                            configService: ConfigService.Active);
                    if (string.IsNullOrWhiteSpace(javaExeForForge) || !File.Exists(javaExeForForge))
                        throw new InvalidOperationException($"安装 {req.Loader} 需要 Java，请先在设置中配置。");
                    var full = (req.Loader == "Forge" || mc == "1.20.1") && !build.StartsWith(mc + "-", StringComparison.Ordinal)
                        ? mc + "-" + build : build;
                    produced = await loaders.InstallForgeOrNeoForgeClientAsync(minecraftDir,
                        req.Loader == "Forge" ? ServerCoreType.Forge : ServerCoreType.NeoForge, full, javaExeForForge, progress, ct);
                }
            }
            if (!produced.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
            {
                // Copy only the runtime profile and its own JAR, never another instance's mods, saves or settings.
                var source = ArchiveImportSafety.Resolve(Path.Combine(minecraftDir, "versions"), produced);
                var json = ArchiveImportSafety.Resolve(source, produced + ".json");
                var profile = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(json, ct))?.AsObject()
                    ?? throw new InvalidDataException("安装器生成的版本描述无效。");
                profile["id"] = instanceId;
                profile["xclMinecraftVersion"] = mc;
                profile["xclComponentLoader"] = req.Loader ?? "Vanilla";
                profile["xclComponentLoaderVersion"] = ShortVersion(mc, build);
                var jar = ArchiveImportSafety.Resolve(source, produced + ".jar");
                if (File.Exists(jar)) File.Copy(jar, Path.Combine(instanceDir, instanceId + ".jar"));
                var natives = NativeDirectoryPolicy.Resolve(source);
                ArchiveImportSafety.CheckLinks(natives);
                if (Directory.Exists(natives))
                {
                    var target = Directory.CreateDirectory(NativeDirectoryPolicy.Resolve(instanceDir)).FullName;
                    foreach (var file in Directory.EnumerateFiles(natives))
                    {
                        ct.ThrowIfCancellationRequested();
                        ArchiveImportSafety.CheckLinks(file);
                        File.Copy(file, ArchiveImportSafety.Resolve(target, Path.GetFileName(file)));
                    }
                }
                await DownloadTargetLock.WriteTextAsync(Path.Combine(instanceDir, instanceId + ".json"), profile.ToJsonString(), ct);
            }
            var layout = InstanceDirectoryLayout.Resolve(_config, minecraftDir, instanceId);
            if (layout.HasSharedDirectories || !layout.BulkIsolation)
                InstanceConfigService.Save(instanceDir, new InstanceSettings
                {
                    IsolateVersion = true,
                    DirectoryIsolation = new() { Mods = true, Saves = true, Config = true, ShaderPacks = true, ResourcePacks = true }
                });
            CheckRuntime(minecraftDir, instanceId);
            ct.ThrowIfCancellationRequested();
            await installContent(instanceDir);
            ct.ThrowIfCancellationRequested();
            CheckRuntime(minecraftDir, instanceId);
            Plugins.PluginHostBridge.Current?.NotifyInstanceCreated(minecraftDir, instanceId);
            return new InstallResult(instanceId, instanceDir, mc, req.Loader, new());
        }
        catch
        {
            try { Directory.Delete(instanceDir, recursive: true); } catch { }
            throw;
        }
    }

    private static void CheckRuntime(string root, string id)
    {
        var ready = VersionInheritanceResolver.Load(root, id, FolderService.ResolveVersionJson);
        var client = ready.ClientLayer;
        var jarName = string.IsNullOrEmpty(client.Detail.Id) ? client.VersionId : client.Detail.Id;
        var jar = LauncherService.ResolveVersionFile(client.Directory, jarName, "jar");
        if (string.IsNullOrWhiteSpace(ready.Effective.MainClass) || jar == null || new FileInfo(jar).Length == 0)
            throw new InvalidDataException("实例版本描述或客户端主程序不完整。");
    }
}
