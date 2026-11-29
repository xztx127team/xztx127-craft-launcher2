using System.IO;
using System.Text;
using System.Text.Json;
using XCL2.App.Models;

namespace XCL2.App.Services;

public static class InstanceConfigService
{
    public const string GraphicsApiGame = "game";
    public const string GraphicsApiOpenGl = "opengl";
    public const string GraphicsApiVulkan = "vulkan";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>实例的 xcl/ 子目录路径。</summary>
    public static string GetXclDir(string versionDir) => Path.Combine(versionDir, "xcl");

    /// <summary>实例单独设置文件路径：&lt;versionDir&gt;/xcl/settings.json。</summary>
    public static string GetSettingsPath(string versionDir) => Path.Combine(GetXclDir(versionDir), "settings.json");

    /// <summary>该实例导出的启动脚本路径：&lt;versionDir&gt;/xcl/launch.bat。</summary>
    public static string GetLaunchScriptPath(string versionDir) => Path.Combine(GetXclDir(versionDir), "launch.bat");

    internal const int MaximumBytes = 1024 * 1024;
    private sealed record Copy(string Json, InstanceSettings Settings);

    internal static void CheckSettingsPaths(string versionDir)
    {
        var path = GetSettingsPath(versionDir);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path + ".bak");
    }

    private static void CheckLockPath(string path)
    {
        InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
        if (!OperatingSystem.IsWindows()) InstanceDirectoryPathSafety.CheckOrdinaryPath(path + ".lock");
    }

    internal static InstanceSettings ParseImported(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new InvalidDataException("实例设置超过 1 MiB。");
        return JsonSerializer.Deserialize<InstanceSettings>(json, JsonOpts) ?? throw new InvalidDataException("实例设置不能为空。");
    }

    private static Copy? ReadValid(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaximumBytes) return null;
        try
        {
            using var reader = new StreamReader(file, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            string json = reader.ReadToEnd();
            return JsonSerializer.Deserialize<InstanceSettings>(json, JsonOpts) is { } settings ? new(json, settings) : null;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException) { return null; }
    }

    private static Copy? ReadPrimaryForLoad(string path, out bool repairable)
    {
        try { repairable = true; return ReadValid(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            repairable = false;
            ErrorPresenter.LogFallback($"主设置暂时无法读取，尝试有效备份：{path}", ex);
            return null;
        }
    }

    /// <summary>Tries the primary and then its validated backup, without writing either file.</summary>
    public static InstanceSettings? TryLoad(string versionDir)
    {
        var path = GetSettingsPath(versionDir);
        try
        {
            CheckLockPath(path);
            if (!File.Exists(path))
            {
                InstanceDirectoryPathSafety.CheckOrdinaryPath(path + ".bak");
                if (!File.Exists(path + ".bak")) return null;
            }
            return ConfigMergeStore.UnderLock(path, () =>
            {
                InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
                if (ReadPrimaryForLoad(path, out _) is { } primary) return primary.Settings;
                InstanceDirectoryPathSafety.CheckOrdinaryPath(path + ".bak");
                return ReadValid(path + ".bak")?.Settings;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { ErrorPresenter.LogFallback($"读取实例设置失败：{path}", ex); return null; }
    }

    /// <summary>Restores a missing or corrupt primary from a valid backup; two damaged copies are left intact.</summary>
    public static InstanceSettings LoadOrCreateDefault(string versionDir)
    {
        var path = GetSettingsPath(versionDir);
        try
        {
            CheckLockPath(path);
            return ConfigMergeStore.UnderLock(path, () =>
            {
                InstanceDirectoryPathSafety.CheckOrdinaryPath(path);
                var primary = ReadPrimaryForLoad(path, out bool repairable);
                if (primary != null)
                {
                    try
                    {
                        InstanceDirectoryPathSafety.CheckOrdinaryPath(path + ".bak");
                        WriteValidated(path, primary.Json, primary, ReadValid(path + ".bak"));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    { ErrorPresenter.LogFallback($"更新实例设置备份失败：{path}", ex); }
                    return primary.Settings;
                }
                InstanceDirectoryPathSafety.CheckOrdinaryPath(path + ".bak");
                var backup = ReadValid(path + ".bak");
                if (backup != null)
                {
                    try { if (repairable) WriteValidated(path, backup.Json, null, backup); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    { ErrorPresenter.LogFallback($"修复实例设置主文件失败：{path}", ex); }
                    return backup.Settings;
                }
                var fresh = new InstanceSettings();
                if (repairable && !File.Exists(path) && !File.Exists(path + ".bak")) WriteValidated(path, JsonSerializer.Serialize(fresh, JsonOpts), null, null);
                else ErrorPresenter.LogFallback($"两个实例设置副本均无效，保留文件并在内存使用默认值：{path}");
                return fresh;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { ErrorPresenter.LogFallback($"读取或创建实例设置失败：{path}", ex); return new(); }
    }

    public static void Save(string versionDir, InstanceSettings settings) => Save(versionDir, settings, null);

    internal static void Save(string versionDir, InstanceSettings settings, Action<InstanceSettings, InstanceSettings?>? preserveLocal)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string path = GetSettingsPath(versionDir);
        CheckLockPath(path);
        ConfigMergeStore.UnderLock(path, () =>
        {
            CheckSettingsPaths(versionDir);
            var primary = ReadValid(path);
            var backup = ReadValid(path + ".bak");
            preserveLocal?.Invoke(settings, (primary ?? backup)?.Settings);
            string json = JsonSerializer.Serialize(settings, JsonOpts);
            if (Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new InvalidDataException("实例设置超过 1 MiB。");
            WriteValidated(path, json, primary, backup);
            return true;
        });
    }

    private static void WriteValidated(string path, string json, Copy? primary, Copy? backup)
    {
        // A known-good backup must exist before the primary is replaced.
        string backupPath = path + ".bak";
        if (backup == null && (primary == null || primary.Json == json)) ConfigMergeStore.WriteAtomically(backupPath, primary?.Json ?? json);
        if (primary?.Json == json) return;
        if (primary == null && File.Exists(path))
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                ConfigMergeStore.WriteAtomically(temporary, json);
                File.Replace(temporary, path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return;
        }
        // Only retain the exact backup which was validated under the instance lock.
        ConfigMergeStore.WriteWithBackup(path, json, primary?.Json, backup?.Json,
            candidate => string.Equals(candidate, backup?.Json ?? json, StringComparison.Ordinal));
    }

}

public partial class InstanceSettings
{
    public bool OptimizeMemoryBeforeLaunch { get; set; }

    /// <summary>是否启用版本隔离；null=跟随全局默认。</summary>
    public bool? IsolateVersion { get; set; }

    /// <summary>该实例使用的 Java 列表条目 Id；null=跟随全局/自动探测。</summary>
    public string? JavaId { get; set; }

    /// <summary>
    /// 该实例是否使用高性能独立显卡启动；null=“跟随所有”，即跟随全局
    /// <see cref="AppConfig.UseHighPerformanceGpuForGame"/>。true/false 分别表示该实例显式使用/不使用。
    /// </summary>
    public bool? UseHighPerformanceGpuForGame { get; set; }

    /// <summary>该实例的最小内存(MB)；null=跟随全局设置。</summary>
    public int? MinMemoryMb { get; set; }

    /// <summary>该实例的最大内存(MB)；null=跟随全局设置。</summary>
    public int? MaxMemoryMb { get; set; }

    /// <summary>该实例单独的 JVM 自定义参数；null=跟随全局 CustomJvmArgs（不覆盖，
    /// 而是在全局参数基础上追加——具体拼接顺序见 LauncherService）。</summary>
    public string? CustomJvmArgs { get; set; }

    /// <summary>
    /// Minecraft 26.1+ 的实例级“游戏内图形 API”偏好："game"=游戏自主设置，
    /// "opengl"=强制 OpenGL，"vulkan"=强制 Vulkan；null=旧配置/未设置，按 game 处理。
    /// 这是 Minecraft 自身的视频/图形选项，不是启动器窗口的渲染模式。
    /// </summary>
    public string? GraphicsApiPreference { get; set; }

    /// <summary>每个实例单独优先使用 OpenGL；旧版原本使用 OpenGL 时不注入未知游戏参数。</summary>
    public bool OpenGlCompatibilityMode { get; set; }
    /// <summary>可选 LWJGL 3 原生库绝对路径；留空使用系统驱动，不复制进 Java / Windows 目录。</summary>
    public string? OpenGlLibraryPath { get; set; }
    public string? VulkanLibraryPath { get; set; }
    /// <summary>默认检查堆参数、32 位上限及互斥 GC；保留 JVM 自适应策略。</summary>
    public bool EnableSafeJvmArguments { get; set; } = true;

    /// <summary>开启后自动加入的服务器地址；null/空=不自动进服务器。</summary>
    public string? AutoJoinServerAddress { get; set; }

    /// <summary>该实例最后一次成功启动的时间（UTC），仅用于展示，不参与任何启动逻辑判断。</summary>
    public DateTime? LastLaunchedAtUtc { get; set; }

    /// <summary>该实例是否开启"内存优化"；null=未配置，跟随全局 <see cref="AppConfig.EnableMemoryOptimization"/>。
    /// 优先级：实例单独设置 &gt; 全局设置——全局已配置但实例没配置时，实例视为"未配置"，
    /// 跟随全局；只有实例这里显式选了"开启"或"关闭"才会覆盖全局。</summary>
    public bool? EnableMemoryOptimization { get; set; }

    /// <summary>该实例是否在启动器打开时额外预览动态内存；null=跟随全局
    /// <see cref="AppConfig.MemoryOptimizationTiming"/>。启用动态内存后，每次启动游戏仍会重新计算，
    /// 预览不会把计算结果写回用户的手动内存值。</summary>
    public Models.MemoryOptimizationTiming? MemoryOptimizationTiming { get; set; }

    /// <summary>解析“是否使用高性能独立显卡”的最终生效值：实例未配置(null)时跟随总体设置。</summary>
    public bool ResolveUseHighPerformanceGpuForGame(AppConfig cfg) => UseHighPerformanceGpuForGame ?? cfg.UseHighPerformanceGpuForGame;

    /// <summary>解析"是否开启内存优化"的最终生效值：实例未配置(null)时跟随全局。</summary>
    public bool ResolveEnableMemoryOptimization(AppConfig cfg) => EnableMemoryOptimization ?? cfg.EnableMemoryOptimization;

    /// <summary>解析"内存优化触发时机"的最终生效值：实例未配置(null)时跟随全局。</summary>
    public Models.MemoryOptimizationTiming ResolveMemoryOptimizationTiming(AppConfig cfg) => MemoryOptimizationTiming ?? cfg.MemoryOptimizationTiming;
}
