using System.Windows;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void ShowDeviceUploads_Click(object sender, RoutedEventArgs e) => LogShareHistoryDialog.ShowHistory();
    private void ShowEnvironmentReport_Click(object sender, RoutedEventArgs e) =>
        GraphicsDiagnosticsDialog.ShowReport(_owner.ConfigService.Config.SelectedFolderPath, _owner.ConfigService.Config.SelectedVersionId);
}
