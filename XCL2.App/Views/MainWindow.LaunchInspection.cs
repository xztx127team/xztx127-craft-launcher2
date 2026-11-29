using System.IO;
using System.Runtime.CompilerServices;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private sealed record LaunchIdentity(string Root, string Version);
    private static readonly ConditionalWeakTable<GameProcessInfo, LaunchIdentity> LaunchIdentities = new();
    private static LaunchFailureStore FailureStore => new(Path.Combine(App.DataDir, "launch-health"));

    private async Task<bool> PrepareLaunchInspectionAsync(GameFolder folder, string versionId, AppConfig cfg,
        LauncherService.LaunchOptions? options, bool forceInspection, string? architecture, CancellationToken ct)
    {
        if (options?.LaunchInspectionPrepared == true) return true;
        var mode = cfg.IntegrityCheckMode ?? IntegrityCheckMode.Simple;
        var previous = FailureStore.Read(folder.Path, versionId);
        if (LaunchInspectionPolicy.ShouldOfferExpandedCheck(cfg.OfferExpandedCheckAfterCrash, previous != null, mode))
        {
            var answer = MessageBoxDialog.ShowThreeChoice(
                XCL2.App.Services.Loc.F("Str_Legacy_9d0ef996e270d8bd", "「{0}」上次异常退出。此次可以额外检查 JAR 目录、客户端入口和本机库架构；只检查版本声明需要的游戏文件，不扫描存档，也不逐个计算文件哈希。\n\n检查发现缺失后仍可以跳过补全。这个选择只用于本次启动。", (versionId)),
                XCL2.App.Services.Loc.T("Str_Legacy_552d6711b6fbb531", "上次启动异常"), XCL2.App.Services.Loc.T("Str_Launch_Cancel", "取消启动"), XCL2.App.Services.Loc.T("Str_Legacy_a2f0d34ca61b0ecd", "按通常方式启动"), XCL2.App.Services.Loc.T("Str_Legacy_24430fcd6837e889", "本次加强检查"), forceVisible: true);
            if (answer == XclMessageResult.Cancel) return false;
            if (answer == XclMessageResult.Yes) mode = IntegrityCheckMode.Strict;
            try { FailureStore.Clear(folder.Path, versionId, previous!.StartedUtc); }
            catch (Exception ex) { ErrorPresenter.LogFallback("更新启动检查选择记录", ex); }
        }
        if (options != null)
        {
            options.LaunchInspectionPrepared = true;
            options.UseExpandedFileCheck = mode == IntegrityCheckMode.Strict;
        }
        if (!cfg.EnableLaunchHealthCheck && !forceInspection && mode != IntegrityCheckMode.Strict) return true;
        try
        {
            var resolution = await Task.Run(() => VersionInheritanceResolver.Load(folder.Path, versionId,
                FolderService.ResolveVersionJson, architecture), ct);
            var reference = await LaunchMetadataReferenceService.ConsultAsync(resolution, cfg, ct);
            if (options != null) options.ReferenceLaunchMetadata = reference.Vanilla;
            LauncherLogService.AppendLine("[启动参数资料] " + reference.Description);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { LauncherLogService.AppendLine("[启动参数资料] 保留本地描述，由结构检查处理：" + ex.Message); }
        return true;
    }

    private static void RememberLaunchResult(GameProcessInfo process, GameExitAssessment assessment)
    {
        if (!LaunchIdentities.TryGetValue(process, out var identity)) return;
        LaunchIdentities.Remove(process);
        try
        {
            if (assessment.Kind == GameExitKind.Crash)
                FailureStore.Record(identity.Root, identity.Version, new(process.StartedAt.ToUniversalTime(),
                    (process.ExitedAt ?? DateTime.Now).ToUniversalTime(), process.ExitCode,
                    OpenGlTroubleshooter.IsOpenGlFailure(assessment.Evidence) ? "OpenGL" : assessment.JvmIssues?.Count > 0 ? "JVM" : "Game"));
            else if (assessment.Kind == GameExitKind.Normal)
                FailureStore.Clear(identity.Root, identity.Version, process.StartedAt.ToUniversalTime());
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("保存本次启动结果", ex); }
    }
}
