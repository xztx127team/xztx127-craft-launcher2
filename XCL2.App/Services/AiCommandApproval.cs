using System;
using System.Threading;
using System.Diagnostics;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>只批准当前命令的一次启动，不修改 Shell 总开关或持久化类别权限。</summary>
public sealed class AiCommandApproval
{
    private static string Changed => AiAuthorizationSnapshot.ChangedMessage;
    private readonly AiAuthorizationSnapshot _authorization;
    private readonly long _issuedAt = Stopwatch.GetTimestamp();
    private int _consumed;
    private int _elevatedRetryConsumed;
    internal string PermissionFingerprint => _authorization.Fingerprint;
    internal bool IsRevoked => _authorization.IsRevoked;
    public string OriginalShell { get; }
    public string OriginalCommand { get; }
    public string Shell { get; }
    public string Command { get; }
    public string Directory { get; }
    public bool Confirmed { get; }
    public string? PreauthorizedPythonSource { get; }

    private AiCommandApproval(AiAuthorizationSnapshot authorization, string originalShell, string originalCommand,
        string shell, string command, string directory, bool confirmed, string? pythonSource)
    {
        OriginalShell = originalShell;
        OriginalCommand = originalCommand;
        Shell = shell;
        Command = command;
        Directory = directory;
        Confirmed = confirmed;
        PreauthorizedPythonSource = pythonSource;
        _authorization = authorization;
    }

    /// <summary>缺少预授权时先询问用户；拒绝、取消和模式变更均不会产生执行许可。</summary>
    public static AiCommandApproval? Request(Func<AiAssistantConfig?> currentConfig, AiWorkModeContext workMode,
        string originalShell, string originalCommand, string shell, string command, string directory, int timeoutSeconds,
        Func<string, string, bool> confirm, CancellationToken ct, out string? denial)
    {
        ct.ThrowIfCancellationRequested();
        denial = null;
        if (!workMode.Allows("run_command")) { denial = workMode.DeniedMessage; return null; }
        var config = currentConfig();
        denial = HardDenial(config, originalShell, originalCommand, shell, command, directory, workMode.EffectiveMode);
        if (denial != null) return null;
        var authorization = new AiAuthorizationSnapshot(config!);
        var missingPermission = AiCommandPermissionService.GetCommandDenial(config, originalShell, originalCommand, directory, workMode.EffectiveMode)
            ?? AiCommandPermissionService.GetCommandDenial(config, shell, command, directory, workMode.EffectiveMode);
        var preauthorizedPython = AiCommandPermissionService.TryGetPreauthorizedPythonSource(config, shell, command, directory, out var pythonSource, workMode.EffectiveMode);
        var requiresConfirmation = missingPermission != null || AiShellPolicy.RequiresConfirmation(config, workMode.EffectiveMode) && !preauthorizedPython;
        var confirmed = false;
        if (requiresConfirmation)
        {
            var converted = originalShell != shell || originalCommand != command
                ? $"原 Shell：{originalShell}\n原命令：\n{originalCommand}\n\n实际执行：\n" : "";
            var reason = missingPermission != null
                ? "该命令尚未预先放行，正在申请仅执行这一次的权限。批准不会开启全局 Shell 或改变类别开关。\n\n" : "";
            confirmed = confirm(missingPermission != null ? "申请本次 Shell 命令权限" : "运行 Shell 命令",
                reason + $"Shell：{shell}\n工作目录：{directory}\n超时：{Math.Clamp(timeoutSeconds, 1, 120)} 秒\n"
                + Loc.F("Str_AiPermission_Classification", "本地识别的操作：{0}", AiCommandPermissionService.DescribeCommandCapabilities(shell, command, directory)) + "\n"
                + Loc.T("Str_AiPermission_Scope", "授权范围：仅这条实际命令、此工作目录及当前 AI 接口；五分钟内启动一次。") + "\n\n"
                + converted + command + "\n\n命令以当前用户权限执行，可能修改其他目录；输出将发送给当前 AI 接口。是否仅批准并执行这条命令？");
            ct.ThrowIfCancellationRequested();
            if (!confirmed) { denial = "系统：用户拒绝执行命令。"; return null; }
        }
        ct.ThrowIfCancellationRequested();
        if (!workMode.Allows("run_command")) { denial = workMode.DeniedMessage; return null; }
        var latest = currentConfig();
        denial = HardDenial(latest, originalShell, originalCommand, shell, command, directory, workMode.EffectiveMode);
        if (denial != null) return null;
        if (!authorization.IsCurrent(latest)) { denial = Changed; return null; }
        return new AiCommandApproval(authorization, originalShell, originalCommand, shell, command, directory, confirmed,
            preauthorizedPython ? pythonSource : null);
    }

    /// <summary>紧邻 Process.Start 调用；许可绑定固定命令/目录，只能消费一次，执行前复检撤销和模式。</summary>
    public bool TryBeginExecution(AiAssistantConfig? config, AiWorkModeContext workMode, CancellationToken ct, out string? denial)
    {
        if (!ValidateExecution(config, workMode, ct, out denial)) return false;
        if (Interlocked.Exchange(ref _consumed, 1) != 0)
        { denial = "系统：本次命令许可已经使用，未重复执行。"; return false; }
        return true;
    }

    /// <summary>Only the same already-attempted command can receive one UAC retry. UI consent is separate.</summary>
    internal bool TryBeginElevatedRetry(AiAssistantConfig? config, AiWorkModeContext workMode, CancellationToken ct, out string? denial)
    {
        if (!CanRequestElevatedRetry(config, workMode, ct, out denial)) return false;
        if (Interlocked.Exchange(ref _elevatedRetryConsumed, 1) != 0)
        { denial = "系统：本次命令的提权重试许可已使用，未重复执行。"; return false; }
        return true;
    }

    internal bool CanRequestElevatedRetry(AiAssistantConfig? config, AiWorkModeContext workMode, CancellationToken ct, out string? denial)
    {
        if (!ValidateExecution(config, workMode, ct, out denial)) return false;
        if (Volatile.Read(ref _consumed) != 1)
        { denial = "系统：原命令尚未正常尝试，不能直接提权执行。"; return false; }
        if (Volatile.Read(ref _elevatedRetryConsumed) != 0)
        { denial = "系统：本次提权重试许可已使用。"; return false; }
        return true;
    }

    internal bool IsStillPermitted(AiAssistantConfig? config, AiWorkModeContext workMode, out string? denial)
        => ValidateExecution(config, workMode, CancellationToken.None, out denial, requireFreshStart: false);

    private bool ValidateExecution(AiAssistantConfig? config, AiWorkModeContext workMode, CancellationToken ct, out string? denial,
        bool requireFreshStart = true)
    {
        ct.ThrowIfCancellationRequested();
        denial = null;
        if (!_authorization.IsCurrent(config)) { denial = Changed; return false; }
        // The five-minute window limits starts, including a privileged retry. A command
        // already started inside that window has its own execution timeout.
        if ((requireFreshStart || Volatile.Read(ref _consumed) == 0)
            && Stopwatch.GetElapsedTime(_issuedAt) > TimeSpan.FromMinutes(5))
        { denial = Loc.T("Str_AiPermission_Expired", "系统：本次命令许可已过期，请重新请求确认。"); return false; }
        if (!workMode.Allows("run_command")) { denial = workMode.DeniedMessage; return false; }
        denial = HardDenial(config, OriginalShell, OriginalCommand, Shell, Command, Directory, workMode.EffectiveMode);
        if (denial != null) return false;
        if (!Confirmed)
        {
            denial = AiCommandPermissionService.GetCommandDenial(config, OriginalShell, OriginalCommand, Directory, workMode.EffectiveMode)
                ?? AiCommandPermissionService.GetCommandDenial(config, Shell, Command, Directory, workMode.EffectiveMode);
            if (denial != null) return false;
            var pythonStillApproved = PreauthorizedPythonSource != null
                && AiCommandPermissionService.IsPreauthorizedPython(config, "python", PreauthorizedPythonSource, Directory, workMode.EffectiveMode);
            if (AiShellPolicy.RequiresConfirmation(config, workMode.EffectiveMode) && !pythonStillApproved) { denial = Changed; return false; }
        }
        return true;
    }

    private static string? HardDenial(AiAssistantConfig? config, string originalShell, string originalCommand,
        string shell, string command, string directory, AiWorkMode mode)
        => AiCommandPermissionService.GetCommandApprovalDenial(config, originalShell, originalCommand, directory, mode)
            ?? AiCommandPermissionService.GetCommandApprovalDenial(config, shell, command, directory, mode);

}
