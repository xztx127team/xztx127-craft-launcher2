namespace XCL2.App.Services;

public enum MigrationValidationStatus { Skipped, Verified, Failed }
public enum MigrationValidationPhase { Ready, Launching, WaitingForWorld, WaitingForHuman, HumanApproved, Completed, Failed, Skipped }
public sealed record MigrationValidationRequest(string MinecraftDirectory, string VersionId, string GameDirectory,
    string SavesDirectory, bool IsolateVersion, string? RollbackDescription = null);
public sealed record MigrationValidationLaunchRequest(MigrationValidationRequest Target, string? AutoJoinWorldName, string QuickPlayLogPath);
public sealed partial record MigrationValidationResult(MigrationValidationStatus Status, string? ReportPath, bool KeepRunning, string Message)
{
    public bool OfferModMigration => Status == MigrationValidationStatus.Verified;
}
public sealed record MigrationValidationSnapshot(MigrationValidationPhase Phase, bool HasWorldFile, bool HasJoinEvidence,
    bool? SeedMatches, string Message, bool HumanVerifiedSeed = false, bool ManuallyConfirmedEntry = false)
{
    public bool CanConfirmNormal => Phase == MigrationValidationPhase.WaitingForHuman;
    public bool CanChooseCloseOrKeep => Phase == MigrationValidationPhase.HumanApproved;
}

/// <summary>Session launch, log evidence and human rendering judgement are deliberately separate states.</summary>
public sealed class MigrationValidationState
{
    private readonly object _gate = new();
    private MigrationValidationSnapshot _state = new(MigrationValidationPhase.Ready, false, false, null, "尚未验证");
    public MigrationValidationSnapshot Snapshot { get { lock (_gate) return _state; } }
    public void BeginLaunch() { lock (_gate) { Require(MigrationValidationPhase.Ready); Set(MigrationValidationPhase.Launching, "正在启动测试会话"); } }
    public void SessionStarted() { lock (_gate) { Require(MigrationValidationPhase.Launching); Set(MigrationValidationPhase.WaitingForWorld, "游戏会话已建立，等待新测试世界和日志证据"); } }
    public void ObserveEvidence(bool freshWorldFile, bool joined, bool? seedMatches, bool manuallyConfirmedEntry = false)
    {
        lock (_gate)
        {
            if (_state.Phase is not (MigrationValidationPhase.WaitingForWorld or MigrationValidationPhase.WaitingForHuman)) return;
            _state = _state with { HasWorldFile = freshWorldFile, HasJoinEvidence = joined, SeedMatches = seedMatches, ManuallyConfirmedEntry = manuallyConfirmedEntry };
            if (seedMatches == false) { Set(MigrationValidationPhase.Failed, "测试世界种子不匹配，未通过验证；建议回滚并重新测试。"); return; }
            Set(freshWorldFile && joined ? MigrationValidationPhase.WaitingForHuman : MigrationValidationPhase.WaitingForWorld,
                freshWorldFile && joined ? "已取得新存档和进入世界证据，请亲自检查画面、移动、贴图与声音。" : "等待本次新 TEST 存档及进入世界日志；进程存在不代表验证成功。");
        }
    }
    public void ObserveFailure(string reason)
    {
        lock (_gate)
        {
            if (_state.Phase is MigrationValidationPhase.Completed or MigrationValidationPhase.Skipped or MigrationValidationPhase.Failed) return;
            Set(MigrationValidationPhase.Failed, reason + " 建议停止使用迁移实例，查看日志并回滚。");
        }
    }
    public void SessionExited(int? exitCode, bool requestedAfterApproval)
    {
        lock (_gate)
        {
            if (requestedAfterApproval && _state.Phase == MigrationValidationPhase.HumanApproved) return;
            if (_state.Phase is MigrationValidationPhase.Completed or MigrationValidationPhase.Skipped or MigrationValidationPhase.Failed) return;
            Set(MigrationValidationPhase.Failed, $"测试会话已退出（退出码 {exitCode?.ToString() ?? "未知"}），尚未完成验证。建议查看日志并回滚。");
        }
    }
    public void ConfirmNormal(bool userVerifiedSeed)
    {
        lock (_gate)
        {
            Require(MigrationValidationPhase.WaitingForHuman);
            if (_state.SeedMatches != true && !userVerifiedSeed) throw new InvalidOperationException("无法自动读取种子时，需要先在游戏内用 /seed 核对显示的测试种子。");
            _state = _state with { HumanVerifiedSeed = userVerifiedSeed };
            Set(MigrationValidationPhase.HumanApproved, "你已确认测试世界正常。现在可选择关闭测试游戏或保持运行。");
        }
    }
    public void Complete() { lock (_gate) { Require(MigrationValidationPhase.HumanApproved); Set(MigrationValidationPhase.Completed, "本次日志及人工画面验证已完成"); } }
    public void Skip() { lock (_gate) { if (_state.Phase is not (MigrationValidationPhase.Completed or MigrationValidationPhase.Failed)) Set(MigrationValidationPhase.Skipped, "迁移已完成，但尚未通过游戏验证"); } }
    private void Require(MigrationValidationPhase phase) { if (_state.Phase != phase) throw new InvalidOperationException("当前测试阶段不能执行此操作。"); }
    private void Set(MigrationValidationPhase phase, string message) => _state = _state with { Phase = phase, Message = message };
}
