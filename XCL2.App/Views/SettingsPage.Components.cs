using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private async void OpenInstalledComponents_Click(object sender, RoutedEventArgs e)
    {
        var config = _owner.ConfigService.Config;
        var root = config.SelectedFolderPath;
        var id = config.SelectedVersionId;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(id))
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_169efc9c39b42c0d", "请先在“版本实例”中选择一个已安装实例，再打开组件管理。"));
            return;
        }
        if (sender is Button button) button.IsEnabled = false;
        try
        {
            var versions = await Task.Run(() => new FolderService().ScanVersions(root));
            var version = versions.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (version == null) { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_6a9a4898736f055f", "所选实例已不存在，请在“版本实例”重新选择。")); return; }
            var dialog = new InstalledVersionComponentsDialog(_owner, root, version, deferModNavigation: true);
            dialog.ShowDialog();
            if (dialog.Changed) _owner.RefreshSidebar();
            if (dialog.NavigateToModsRequested) _owner.NavigateToModManager();
        }
        catch (Exception error) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_849eda3f11a55714", "无法打开组件管理：{0}", (error.Message))); }
        finally { if (sender is Button currentButton) currentButton.IsEnabled = true; }
    }
}
