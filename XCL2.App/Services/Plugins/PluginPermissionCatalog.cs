namespace XCL2.App.Services.Plugins;

internal enum PluginPermissionRisk { Read, Write, Sensitive, CodeExecution }
internal sealed record PluginPermissionDescriptor(string Permission, string Category, PluginPermissionRisk Risk)
{
    internal bool RequiresUpgradeReview => Risk >= PluginPermissionRisk.Write;
    internal string CategoryLabel => Category switch
    {
        "账户与身份" => Loc.T("Str_Plugin_Category_Accounts", "账户与身份"),
        "游戏与运行时" => Loc.T("Str_Plugin_Category_Game", "游戏与运行时"),
        "下载与资源安装" => Loc.T("Str_Plugin_Category_Downloads", "下载与资源安装"),
        "来源与网络" => Loc.T("Str_Plugin_Category_Network", "来源与网络"),
        "文件与项目" => Loc.T("Str_Plugin_Category_Files", "文件与项目"),
        "世界存档" => Loc.T("Str_Plugin_Category_Worlds", "世界存档"),
        "启动器设置" => Loc.T("Str_Plugin_Category_Settings", "启动器设置"),
        "启动与进程" => Loc.T("Str_Plugin_Category_Processes", "启动与进程"),
        "界面扩展" => Loc.T("Str_Plugin_Category_Ui", "界面扩展"),
        "事件、任务与插件通信" => Loc.T("Str_Plugin_Category_Events", "事件、任务与插件通信"),
        _ => Category
    };
    internal string RiskLabel => Risk switch
    {
        PluginPermissionRisk.Read => Loc.T("Str_Plugin_Risk_Read", "读取"),
        PluginPermissionRisk.Write => Loc.T("Str_Plugin_Risk_Write", "修改"),
        PluginPermissionRisk.Sensitive => Loc.T("Str_Plugin_Risk_Sensitive", "敏感能力"),
        _ => Loc.T("Str_Plugin_Risk_CodeExecution", "代码执行（已阻止）")
    };
}

/// <summary>One classification shared by the upgrade review and permission UI.</summary>
internal static class PluginPermissionCatalog
{
    internal static PluginPermissionDescriptor Get(string permission) => permission switch
    {
        PluginPermissionNames.AccountsRead => new(permission, "账户与身份", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.AuthProvider => new(permission, "账户与身份", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.InstancesRead or PluginPermissionNames.ModsRead or PluginPermissionNames.ResourcesRead or
        PluginPermissionNames.JavaRead => new(permission, "游戏与运行时", PluginPermissionRisk.Read),
        PluginPermissionNames.InstancesWrite or PluginPermissionNames.ModsWrite or PluginPermissionNames.JavaSelect or
        PluginPermissionNames.InstanceValidate => new(permission, "游戏与运行时", PluginPermissionRisk.Write),
        PluginPermissionNames.ResourcesInstall => new(permission, "下载与资源安装", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.DownloadsRead => new(permission, "下载与资源安装", PluginPermissionRisk.Read),
        PluginPermissionNames.DownloadsControl => new(permission, "下载与资源安装", PluginPermissionRisk.Write),
        PluginPermissionNames.DownloadIntercept or PluginPermissionNames.DownloadProvider or PluginPermissionNames.ModProvider or
        PluginPermissionNames.LoaderProvider => new(permission, "来源与网络", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.Network => new(permission, "来源与网络", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.InstanceFilesRead or PluginPermissionNames.ExternalFilesRead or PluginPermissionNames.ProjectsRead =>
            new(permission, "文件与项目", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.InstanceFilesWrite or PluginPermissionNames.ExternalFilesWrite or PluginPermissionNames.ProjectsWrite =>
            new(permission, "文件与项目", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.WorldsRead => new(permission, "世界存档", PluginPermissionRisk.Read),
        PluginPermissionNames.WorldsWrite => new(permission, "世界存档", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.SettingsRead or PluginPermissionNames.EnvironmentRead => new(permission, "启动器设置", PluginPermissionRisk.Read),
        PluginPermissionNames.SettingsWrite => new(permission, "启动器设置", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.LauncherControl => new(permission, "启动与进程", PluginPermissionRisk.Sensitive),
        PluginPermissionNames.ProcessInstall or PluginPermissionNames.LaunchModify => new(permission, "启动与进程", PluginPermissionRisk.CodeExecution),
        PluginPermissionNames.UiComponents => new(permission, "界面扩展", PluginPermissionRisk.CodeExecution),
        PluginPermissionNames.UiBasic or PluginPermissionNames.UiSettings or PluginPermissionNames.UiNavigation or
        PluginPermissionNames.UiInstanceActions or PluginPermissionNames.UiBackground or PluginPermissionNames.UiPreview or
        PluginPermissionNames.UiWindow => new(permission, "界面扩展", PluginPermissionRisk.Write),
        PluginPermissionNames.Lifecycle => new(permission, "事件、任务与插件通信", PluginPermissionRisk.Read),
        PluginPermissionNames.TasksManage => new(permission, "事件、任务与插件通信", PluginPermissionRisk.Write),
        PluginPermissionNames.Messaging => new(permission, "事件、任务与插件通信", PluginPermissionRisk.Sensitive),
        _ => throw new ArgumentOutOfRangeException(nameof(permission), permission, "未知插件权限，不能授权。")
    };
    internal static bool RequiresUpgradeReview(string permission) => Get(permission).RequiresUpgradeReview;
}
