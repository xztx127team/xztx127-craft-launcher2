using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class DownloadCenterPage
{
    private CancellationTokenSource? _javaCatalogCancellation;
    private bool _updatingJavaFilters;
    private bool _usingKnownJavaMajors;
    private int _javaCatalogGeneration;

    private void InitializeJavaDownloads()
    {
        _updatingJavaFilters = true;
        JavaArchCombo.SelectedIndex = Environment.Is64BitOperatingSystem ? 0 : 1;
        _updatingJavaFilters = false;
        Unloaded += (_, _) =>
        {
            ++_javaCatalogGeneration;
            _javaCatalogCancellation?.Cancel();
            _javaCatalogCancellation = null;
        };
        Loaded += (_, _) =>
        {
            if (CatJava.IsChecked == true && JavaAssetList.Items.Count == 0 && _javaCatalogCancellation == null)
                _ = LoadJavaCatalogAsync();
        };
    }

    private async void JavaFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _updatingJavaFilters || CatJava.IsChecked != true) return;
        await LoadJavaCatalogAsync();
    }
    private async void JavaRefresh_Click(object sender, RoutedEventArgs e) => await LoadJavaCatalogAsync(refreshReleases: true);

    private async Task LoadJavaCatalogAsync(bool refreshReleases = false)
    {
        var generation = ++_javaCatalogGeneration;
        _javaCatalogCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _javaCatalogCancellation = cancellation;
        JavaAssetList.ItemsSource = null;
        JavaCatalogStatus.Text = XCL2.App.Services.Loc.T("Str_Legacy_81d5a192c5eeb4ca", "正在读取官方 Java 版本与安装包信息…");
        try
        {
            using var catalog = new JavaCatalogService();
            if (refreshReleases || JavaMajorCombo.Items.Count == 0)
            {
                var selected = (JavaMajorCombo.SelectedItem as JavaRelease)?.Major;
                var releases = await catalog.GetReleasesAsync(cancellation.Token);
                if (generation != _javaCatalogGeneration) return;
                _updatingJavaFilters = true;
                try
                {
                    _usingKnownJavaMajors = catalog.UsingKnownMajors;
                    JavaMajorCombo.ItemsSource = releases;
                    JavaMajorCombo.SelectedItem = releases.FirstOrDefault(r => r.Major == selected)
                        ?? releases.FirstOrDefault(r => r.Major == 21) ?? releases.FirstOrDefault();
                }
                finally { _updatingJavaFilters = false; }
            }
            if (JavaMajorCombo.SelectedItem is not JavaRelease release)
            { JavaCatalogStatus.Text = XCL2.App.Services.Loc.T("Str_Legacy_41cca908f43b6947", "官方暂未返回可用版本，请稍后刷新。"); return; }
            var arch = (JavaArchCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "x64";
            var kind = (JavaKindCombo.SelectedItem as ComboBoxItem)?.Tag as string == "jre" ? JavaPackageKind.Jre : JavaPackageKind.Jdk;
            var mode = (JavaInstallModeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "System" ? JavaInstallMode.System : JavaInstallMode.Portable;
            var assets = await catalog.GetAssetsAsync(release.Major, arch, kind, mode, cancellation.Token);
            if (generation != _javaCatalogGeneration) return;
            JavaAssetList.ItemsSource = assets;
            JavaCatalogStatus.Text = assets.Count == 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_b963b95a052715f6", "该版本、架构和类型没有可用的 Windows 安装包，请更换筛选条件。")
                : XCL2.App.Services.Loc.F("Str_Legacy_d7fc5a13549b2063", "已读取 Java {0} 最新构建 · 安装前验证 SHA-256 完整性。", (release.Major));
            if (_usingKnownJavaMajors) JavaCatalogStatus.Text += "（版本列表暂不可用，仅列出常用主版本。）";
        }
        catch (OperationCanceledException)
        {
            if (generation == _javaCatalogGeneration) JavaCatalogStatus.Text = XCL2.App.Services.Loc.T("Str_Legacy_5f9cdc5cf9e56005", "读取版本超时，请点击刷新重试。");
        }
        catch (Exception ex)
        {
            if (generation == _javaCatalogGeneration) JavaCatalogStatus.Text = XCL2.App.Services.Loc.F("Str_Legacy_c76edfdcf3a913b1", "读取 Java 版本失败：{0} 请点击刷新重试。", (ex.Message));
        }
        finally { if (generation == _javaCatalogGeneration) _javaCatalogCancellation = null; }
    }

    private void JavaDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: JavaCatalogAsset asset }) return;
        if (!Environment.Is64BitOperatingSystem && asset.Arch == "x64")
        {
            JavaCatalogStatus.Text = "当前系统只能运行 32 位 Java，请选择 x86。";
            return;
        }
        try
        {
            JavaDownloadQueueService.EnqueueCatalog(_owner.ConfigService, asset);
            ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_d4825fb3e861845e", "Java 已加入右上角下载栏目，可在那里暂停、继续或取消。"));
        }
        catch (Exception ex) { ErrorPresenter.ShowDownloadFailure(XCL2.App.Services.Loc.T("Str_Legacy_786c78a546ca99a9", "无法加入 Java 下载任务。"), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_0cf11a2255ea1050", "Java 下载")); }
    }

    private void JavaHelp_Click(object sender, RoutedEventArgs e) => OfflineHelpService.Show("java-download");
}
