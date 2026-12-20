using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void OpenTranslationProviders_Click(object sender, RoutedEventArgs e)
        => OverlayDialogService.ShowModal(new OnlineTranslationProvidersDialog(), forceVisible: true);
}
