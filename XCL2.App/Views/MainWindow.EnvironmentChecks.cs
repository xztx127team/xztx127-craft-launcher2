using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private async Task RunStartupEnvironmentChecksAsync()
    {
        if (_isWindowClosed) return;
        await StartupJavaSetupService.CheckAsync(ConfigService, GetStartupJavaScan);
        if (_isWindowClosed || ConfigService.Config.InitialHardwareReportShown) return;
        try
        {
            GraphicsDiagnosticsDialog.ShowReport(ConfigService.Config.SelectedFolderPath, ConfigService.Config.SelectedVersionId);
            ConfigService.Config.InitialHardwareReportShown = true;
            ConfigService.Save();
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("首次环境检测报告未能显示，下次启动重试。", ex); }
    }
}
