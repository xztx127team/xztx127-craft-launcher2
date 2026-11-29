using System.IO;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class VersionSelectPage
{
    private void OpenDirectJar_Click(object sender, RoutedEventArgs e)
    {
        var directory = (FolderListBox.SelectedItem as GameFolder)?.Path;
        if (directory != null && InstalledListBox.SelectedItem is GameVersion version)
        {
            try { directory = ResourceDownloadPath.ResolveChild(Path.Combine(directory, "versions"), version.Id); }
            catch { /* No file is selected or executed from an invalid instance path. */ }
        }
        _owner.OpenDirectJarLauncher(directory);
    }
}
