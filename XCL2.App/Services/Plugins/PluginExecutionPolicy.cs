using XCL2.App.Models;

namespace XCL2.App.Services.Plugins;

internal static class PluginExecutionPolicy
{
    // Retired UserProcess/Administrator values never opt a plugin out of isolation.
    // DeviceUserProcess is a distinct, newly reviewed mode.
    internal static PluginExecutionMode Normalize(PluginExecutionMode value) => value == PluginExecutionMode.DeviceUserProcess ? value : PluginExecutionMode.Sandbox;

    internal static void DemandSupportedMode(PluginExecutionMode mode)
    {
        if (mode != PluginExecutionMode.Sandbox && mode != PluginExecutionMode.DeviceUserProcess)
            throw new InvalidOperationException("旧版普通进程和管理员授权不可用；请重新审核运行模式。");
    }

    internal static bool IsCodeAffectingCapability(string permission) => permission is
        PluginPermissionNames.UiComponents or PluginPermissionNames.ProcessInstall or PluginPermissionNames.LaunchModify or
        PluginPermissionNames.DownloadIntercept or PluginPermissionNames.DownloadProvider or PluginPermissionNames.LoaderProvider or
        PluginPermissionNames.ResourcesInstall or PluginPermissionNames.InstanceFilesWrite or PluginPermissionNames.ExternalFilesWrite or
        PluginPermissionNames.InstancesWrite or PluginPermissionNames.ModsWrite or PluginPermissionNames.JavaSelect;

    // These existing broker operations accept managed resource IDs, never arbitrary
    // executables or writable paths. They still require a declaration and an explicit grant.
    internal static bool IsManagedDeviceCapability(string permission) => permission is
        PluginPermissionNames.InstancesWrite or PluginPermissionNames.ModsWrite or PluginPermissionNames.JavaSelect;

    internal static bool IsPermissionAvailable(string permission, PluginExecutionMode mode) =>
        (mode == PluginExecutionMode.Sandbox || mode == PluginExecutionMode.DeviceUserProcess) &&
        PluginPermissionService.IsAvailable(permission) &&
        (!IsCodeAffectingCapability(permission) || mode == PluginExecutionMode.DeviceUserProcess && IsManagedDeviceCapability(permission));

    internal static PluginOperationException HostExecutionDenied(string operation) => new("SandboxCodeExecutionBlocked",
        Loc.T("Str_Plugin_Risk_CodeExecution", "代码执行（已阻止）") + ": " + operation);

    internal static void DemandProjectWrite(string brokerDirectory, string projectRoot)
    {
        // A user-selected external project is read-only for plugins. A long-lived
        // projects.write grant cannot overwrite a JAR, script, launch profile, Java
        // executable or startup file which a normal host process might execute later.
        if (!PluginSandboxWorkspace.IsWithin(System.IO.Path.Combine(brokerDirectory, "projects"), projectRoot))
            throw HostExecutionDenied("projects.write: " + Loc.T("Str_Plugin_Category_Files", "文件与项目"));
    }

    internal static void DemandSafeIsolationSetting(bool? requested)
    {
        // Switching shared/isolated game directories also switches the executable
        // mod and launch-profile set. Only the launcher's own settings UI may do it.
        if (requested.HasValue) throw HostExecutionDenied("settings.write: IsolateVersionsByDefault");
    }

    internal static string Describe(PluginExecutionMode mode) => mode switch
    {
        PluginExecutionMode.DeviceUserProcess => "设备运行（当前用户，无 AppContainer）",
        PluginExecutionMode.UserProcess => "旧版普通进程授权（已停用）",
        PluginExecutionMode.Administrator => "旧版管理员授权（已停用）",
        _ => "AppContainer 沙盒（默认）"
    };
}
