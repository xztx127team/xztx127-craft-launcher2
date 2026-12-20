using System.Globalization;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void InitializeNetworkProxySettings(AppConfig config)
    {
        DownloadProxyModeCombo.SelectedIndex = config.DownloadProxyMode switch
        {
            DownloadProxyMode.Direct => 1,
            DownloadProxyMode.Custom => 2,
            _ => 0
        };
        DownloadProxyHostBox.Text = config.DownloadProxyHost;
        DownloadProxyPortBox.Text = config.DownloadProxyPort.ToString(CultureInfo.InvariantCulture);
        DownloadProxySchemeCombo.SelectedIndex = config.DownloadProxyScheme switch
        {
            "https" => 1,
            "socks5" => 2,
            _ => 0
        };
        UpdateNetworkProxyInputs();
    }

    private void DownloadProxyMode_Changed(object sender, SelectionChangedEventArgs e) => UpdateNetworkProxyInputs();

    private void UpdateNetworkProxyInputs()
    {
        if (DownloadProxyInputs != null) DownloadProxyInputs.IsEnabled = DownloadProxyModeCombo.SelectedIndex == 2;
    }

    private void ValidateNetworkProxySettings()
    {
        if (DownloadProxyModeCombo.SelectedIndex != 2) return;
        if (!int.TryParse(DownloadProxyPortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            SetSettingError(DownloadProxyPortBox, "代理端口需为 1–65535 之间的整数。");
        if (!LauncherNetworkProxy.TryCreateAddress(DownloadProxyHostBox.Text, 7890, SelectedProxyScheme, out _))
            SetSettingError(DownloadProxyHostBox, "请输入代理主机名或 IP 地址，端口请填写在端口输入框中。");
    }

    private string SelectedProxyScheme => (DownloadProxySchemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "http";

    private void SaveNetworkProxySettings(AppConfig config)
    {
        config.DownloadProxyHost = DownloadProxyHostBox.Text.Trim();
        if (int.TryParse(DownloadProxyPortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
            config.DownloadProxyPort = port;
        config.DownloadProxyScheme = SelectedProxyScheme;
        config.DownloadProxyMode = DownloadProxyModeCombo.SelectedIndex switch
        {
            1 => DownloadProxyMode.Direct,
            2 => DownloadProxyMode.Custom,
            _ => DownloadProxyMode.System
        };
    }
}
