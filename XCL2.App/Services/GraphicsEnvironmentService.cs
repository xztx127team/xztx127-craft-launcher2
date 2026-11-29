using System.IO;
using System.Text;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Views;

namespace XCL2.App.Services;

internal static class GraphicsEnvironmentService
{
    internal sealed record Inspection(string Version, bool SupportsBackend, bool HasLwjgl3,
        IReadOnlyList<string> MissingDependencies, IReadOnlyList<string> UnverifiedDependencies, int VerifiedNativeClassifiers,
        GraphicsCompatibilityPolicy.Hardware Hardware, string RecentLog);

    internal static GraphicsCompatibilityPolicy.Hardware ReadHardware(string? gameDir = null)
    {
        var memory = MemoryOptimizerService.ReadPhysicalMemory();
        var log = ReadRecentLog(gameDir);
        return new(memory == null ? null : (long)memory.TotalMb, memory == null ? null : (long)memory.AvailableMb,
            Environment.ProcessorCount, Environment.Is64BitOperatingSystem, GraphicsCompatibilityPolicy.ParseOpenGl(log),
            GraphicsCompatibilityPolicy.ParseVulkan(log), log.Length == 0 ? "系统内存/线程采样；尚无可用游戏图形日志" : "系统采样及该实例最近日志（驱动更新后需重新运行游戏验证）");
    }
    internal static string ReadRecentLog(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return "";
        try
        {
            var path = Path.Combine(gameDir, "logs", "latest.log");
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-30)) return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // GL capabilities are logged at startup. Preserve a bounded head as well as the recent tail.
            var head = new byte[(int)Math.Min(stream.Length, 128 * 1024)];
            var headCount = stream.Read(head, 0, head.Length);
            if (stream.Length <= headCount) return Encoding.UTF8.GetString(head, 0, headCount);
            stream.Seek(Math.Max(headCount, stream.Length - 384 * 1024), SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return Encoding.UTF8.GetString(head, 0, headCount) + "\n[日志中段已略过]\n" + reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }
    internal static Inspection Inspect(string minecraftDir, string versionId, bool isolate, string? javaPath = null, CancellationToken cancellationToken = default, bool strict = false)
    {
        var architecture = JavaExecutableArchitecture.TryReadArchitecture(javaPath) ?? LaunchArgumentRulePolicy.CurrentArchitecture;
        var resolution = VersionInheritanceResolver.Load(minecraftDir, versionId, FolderService.ResolveVersionJson, architecture);
        var version = resolution.Effective.XclMinecraftVersion ?? resolution.Effective.ClientVersion ??
            resolution.ClientLayer.Detail.Id ?? versionId;
        var libs = resolution.Effective.Libraries.Where(l => l.IsApplicableToCurrentOs(architecture)).ToArray();
        var hasLwjgl3 = libs.Any(l => l.Name.StartsWith("org.lwjgl:lwjgl:3.", StringComparison.OrdinalIgnoreCase));
        var hasVulkan = libs.Any(l => l.Name.StartsWith("org.lwjgl:lwjgl-vulkan:", StringComparison.OrdinalIgnoreCase));
        var supports = GraphicsCompatibilityPolicy.SupportsBackend(version) && hasVulkan;
        var paths = new VersionDependencyPaths(minecraftDir, resolution, architecture, cancellationToken);
        var nativeRoot = paths.ResolveNatives(strict);
        var dependencies = GraphicsDependencyPolicy.Inspect(Path.Combine(minecraftDir, "libraries"),
            nativeRoot, libs, architecture, lib => paths.ResolveLibrary(lib, strict: strict).Path, cancellationToken, paths.NativeInspection, strict);
        var gameDir = isolate ? Path.Combine(minecraftDir, "versions", versionId) : minecraftDir;
        return new(version, supports, hasLwjgl3, dependencies.MissingDependencies, dependencies.UnverifiedDependencies,
            dependencies.VerifiedNativeClassifiers, ReadHardware(gameDir), ReadRecentLog(gameDir));
    }
    internal static void PrepareLaunch(LauncherService.LaunchOptions opts)
    {
        if (opts.GraphicsPreflightCompleted) return;
        var versionDir = ResourceDownloadPath.ResolveChild(Path.Combine(opts.MinecraftDir, "versions"), opts.VersionId);
        var settings = InstanceConfigService.TryLoad(versionDir) ?? new InstanceSettings();
        var inspection = Inspect(opts.MinecraftDir, opts.VersionId, opts.IsolateVersion, opts.JavaPath, opts.LaunchCancellationToken, strict: false);
        opts.LaunchCancellationToken.ThrowIfCancellationRequested();
        var messages = new List<string>();
        if (inspection.UnverifiedDependencies.Count > 0)
        {
            // Advisory evidence does not open a second modal repair/confirmation gate.
            try { LauncherLogService.AppendLine("图形依赖未验证项（继续使用现有文件）：" + string.Join("；", inspection.UnverifiedDependencies.Take(6))); }
            catch { }
        }
        var preferGl = settings.OpenGlCompatibilityMode;
        if (preferGl) opts.GraphicsApiPreference = InstanceConfigService.GraphicsApiOpenGl;
        if (!inspection.SupportsBackend && opts.GraphicsApiPreference == InstanceConfigService.GraphicsApiVulkan)
        {
            messages.Add("该版本元数据未确认原生 Vulkan 后端（原版从 26.2 开始）；本次保留游戏默认渲染器。安装 VulkanMod 等模组时请在模组配置中设置。");
            opts.GraphicsApiPreference = InstanceConfigService.GraphicsApiGame;
        }
        if (GraphicsCompatibilityPolicy.RequiresNewBackendCheck(inspection.Version) && inspection.MissingDependencies.Count > 0 && !opts.AllowMissingDependencies)
            messages.Add("新版图形依赖不完整：\n" + string.Join("\n", inspection.MissingDependencies.Take(8)) +
                "\n建议使用 OpenGL 兼容模式以减少 Vulkan 相关问题；切换后端不会自动补齐依赖；也可不补全并使用现有文件启动。");
        if (GraphicsCompatibilityPolicy.Is263(inspection.Version) && !preferGl && opts.GraphicsApiPreference != "opengl")
            messages.Add("26.3 的渲染路径有较大调整；遇到贴图异常、透明物体闪烁或驱动崩溃时建议使用 OpenGL 兼容模式。该提示不代表所有 26.3 都存在问题。");
        var gl = inspection.Hardware.OpenGlVersion;
        var required = GraphicsCompatibilityPolicy.RequiredOpenGl(inspection.Version);
        if (gl != null && gl < required && opts.GraphicsApiPreference != "vulkan")
            messages.Add($"最近日志显示 OpenGL {gl}，本版本规则要求至少 {required}。请更新匹配显卡的驱动；仅支持 Vulkan 的版本且显卡满足要求时才可切换 Vulkan。未解决前每次启动都会提醒。");
        if (opts.GraphicsApiPreference == "vulkan" && inspection.Hardware.VulkanVersion is { } vk && vk < new Version(1, 2))
            messages.Add($"日志记录的 Vulkan API 为 {vk}，低于原生后端所需的 1.2；还需 dynamic rendering / push descriptors 扩展。请更新显卡驱动或使用 OpenGL。");
        if (OpenGlTroubleshooter.IsOpenGlFailure(inspection.RecentLog))
            messages.Add("该实例最近日志记录过 OpenGL 初始化失败。可能是显卡驱动、远程桌面或硬件能力限制，不能仅凭 CPU 年代确定。请更新显卡驱动，必要时联系设备售后。");
        if (messages.Count > 0 && opts.SoftwareRenderer == null)
        {
            var accepted = OnUi(() => {
                var choice = MessageBoxDialog.ShowThreeChoice(string.Join("\n\n", messages), "图形兼容性检查",
                    "取消启动 / 去设置", "仍按当前设置启动", inspection.SupportsBackend ? "本次使用 OpenGL 兼容模式" : "查看驱动与检测报告", forceVisible: true);
                if (choice == XclMessageResult.Cancel) return false;
                if (choice == XclMessageResult.Yes)
                {
                    if (inspection.SupportsBackend) opts.GraphicsApiPreference = InstanceConfigService.GraphicsApiOpenGl;
                    else { GraphicsDiagnosticsDialog.ShowReport(opts.MinecraftDir, opts.VersionId); return false; }
                }
                return true;
            });
            if (!accepted) throw new OperationCanceledException("已取消启动，请调整图形设置或修复依赖后重试。");
        }
        // Vulkan shader compiler corruption can surface only in-game; fail early with repairable dependency list.
        if (inspection.MissingDependencies.Count > 0 && !opts.AllowMissingDependencies)
            throw new MissingLibrariesException(opts.VersionId, inspection.MissingDependencies.ToList(),
                "图形依赖缺失或校验失败，可补全、修改搜索目录或确认强制启动：\n" + string.Join("\n", inspection.MissingDependencies));
        opts.GraphicsPreflightCompleted = true;
    }
    private static T OnUi<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        return dispatcher == null || dispatcher.CheckAccess() ? action() : dispatcher.Invoke(action);
    }
    internal static IReadOnlyList<string> NativeArguments(InstanceSettings settings, string javaPath, bool hasLwjgl3)
        => GraphicsNativeLibraryPolicy.BuildArguments(settings.OpenGlLibraryPath, settings.VulkanLibraryPath, javaPath, hasLwjgl3);
}
