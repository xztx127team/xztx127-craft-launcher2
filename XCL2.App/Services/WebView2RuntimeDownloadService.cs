using System.IO;
using Microsoft.Win32;
using XCL2.App.Views;

namespace XCL2.App.Services;

/// <summary>Save the official Evergreen bootstrapper through the normal download queue.
/// Downloading never launches an executable or requests elevation.</summary>
public static class WebView2RuntimeDownloadService
{
    // Microsoft's own deployment sample uses this evergreen link:
    // https://github.com/MicrosoftEdge/WebView2Samples/blob/main/SampleApps/WV2DeploymentWiXCustomActionSample/Product.wxs
    public const string BootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    private static DownloadQueueItem? _active;

    public static bool StartWithSavePicker()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) return dispatcher.Invoke(StartWithSavePicker);
        if (_active is { } existing && !existing.Completion.IsCompleted)
        {
            DownloadQueueService.Instance.NotifyRequiredTask(existing);
            return true;
        }
        var picker = new SaveFileDialog
        {
            Title = Loc.T("Str_WebView2_SaveInstaller", "保存 WebView2 官方在线安装程序"),
            FileName = "MicrosoftEdgeWebView2Setup.exe", DefaultExt = ".exe",
            Filter = "Windows installer (*.exe)|*.exe", AddExtension = true, OverwritePrompt = true
        };
        try
        {
            if (picker.ShowDialog() != true) return false;
            var destination = picker.FileName;
            var queued = DownloadQueueService.Instance.StartNew("Microsoft WebView2 Runtime", async (item, ct) =>
            {
                using var downloader = new GenericFileDownloadService();
                await downloader.DownloadAsync(new[] { BootstrapperUrl }, Path.GetDirectoryName(destination)!,
                    Path.GetFileName(destination), null, item.CreateProgress(), ct,
                    validateFile: MiniWorldCatalog.ValidateDownloadedExecutable);
                item.CompletionText = Loc.T("Str_WebView2_InstallerSaved", "安装程序已保存，请手动运行安装（需要联网），然后重启启动器：") + destination;
            }, targetFolderPath: Path.GetDirectoryName(destination), supportsPause: false, originPage: "WebView2");
            _active = queued;
            queued.KeepRequiredProgressOnCompletion = true;
            DownloadQueueService.Instance.NotifyRequiredTask(queued);
            return true;
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowWarning(Loc.T("Str_WebView2_DownloadFailed", "无法开始 WebView2 下载：") + ex.Message);
            return false;
        }
    }
}
