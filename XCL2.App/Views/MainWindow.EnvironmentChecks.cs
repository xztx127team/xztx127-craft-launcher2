using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private async Task RunStartupEnvironmentChecksAsync()
    {
        if (_isWindowClosed) return;
        await StartupJavaSetupService.CheckAsync(ConfigService, GetStartupJavaScan);

    }
}
