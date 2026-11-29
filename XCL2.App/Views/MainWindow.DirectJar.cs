using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    public void OpenDirectJarLauncher(string? initialDirectory = null)
    {
        if (_isWindowClosed || _closeRequestAccepted) return;
        var config = ConfigService.Config;
        var java = App.StartupArgs.JavaPathOverride ?? ConfigService.ResolveJavaPath(config.SelectedJavaId) ?? config.JavaPath;
        var dialog = new DirectJarLaunchDialog(initialDirectory, JavaEnvironmentPaths.ResolveExecutable(java) ?? java);
        if (dialog.ShowDialog() != true || dialog.Request is not { } request || dialog.Action == null) return;
        if (_isWindowClosed || _closeRequestAccepted) return;
        GameProcessInfo? created = null;
        try
        {
            if (dialog.Action == DirectJarLaunchDialog.RequestedAction.Export)
            {
                var path = DirectJarLaunchService.Export(request);
                MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_1db020a223b2f84c", "已导出可独立运行的 Java -jar 启动脚本：\n{0}\n\n本次没有启动 Java。脚本保留所填写的参数，请妥善保管。", (path)), XCL2.App.Services.Loc.T("Str_Legacy_c11ca48a5a9c2013", "启动脚本已导出"));
                return;
            }
            created = DirectJarLaunchService.Start(request);
            ProcessManager.Register(created);
            StartLiveGameDiagnostics(created);
            AttachGameExitMonitor(created);
            RefreshSidebar();
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_ff214e6ba4242fec", "已提交所选 JAR 的 Java 启动命令，可在游戏进程与日志中查看结果。"));
        }
        catch (Exception error)
        {
            if (created != null)
            {
                if (!ProcessManager.Processes.Contains(created))
                    try { ProcessManager.Register(created); } catch { }
                ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_0d959eee6ea0ad40", "Java 进程已经创建，但附加的界面或诊断初始化失败。游戏不会因此被结束，可在进程列表中查看。"), error.ToString());
                return;
            }
            ErrorPresenter.ShowFriendlyError(dialog.Action == DirectJarLaunchDialog.RequestedAction.Export
                ? XCL2.App.Services.Loc.T("Str_Legacy_56b02de35a18b03b", "导出 JAR 启动脚本失败。请检查文件路径和参数后重试。") : XCL2.App.Services.Loc.T("Str_Legacy_8d1061ca4d7f2dad", "直接启动 JAR 失败。请检查 Java、JAR 入口和工作目录后重试。"),
                error.ToString());
        }
    }
}
