using System.Windows;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class ToolboxPage
{
    private CancellationTokenSource? _serverPingCancellation;
    private DependencyPropertyChangedEventHandler? _serverProbeVisibilityHandler;

    private CancellationTokenSource BeginServerProbe()
    {
        var cancellation = new CancellationTokenSource();
        _serverPingCancellation = cancellation;
        _serverProbeVisibilityHandler = (_, _) => { if (!PingHostBox.IsVisible) cancellation.Cancel(); };
        PingHostBox.IsVisibleChanged += _serverProbeVisibilityHandler;
        PingGoBtn.IsEnabled = PingLinkBtn.IsEnabled = false;
        PingCancelBtn.IsEnabled = true;
        PingResultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return cancellation;
    }
    private void EndServerProbe(CancellationTokenSource cancellation)
    {
        if (ReferenceEquals(_serverPingCancellation, cancellation))
        {
            _serverPingCancellation = null;
            PingHostBox.IsVisibleChanged -= _serverProbeVisibilityHandler;
            _serverProbeVisibilityHandler = null;
            PingGoBtn.IsEnabled = PingLinkBtn.IsEnabled = true;
            PingCancelBtn.IsEnabled = false;
        }
        cancellation.Dispose();
    }
    private void PingCancel_Click(object sender, RoutedEventArgs e) => _serverPingCancellation?.Cancel();

    private async void PingGo_Click(object sender, RoutedEventArgs e)
    {
        if (_serverPingCancellation != null) return;
        if (!ServerPingAddress.TryParse(PingHostBox.Text, PingPortBox.Text, out var endpoint, out var error))
        { PingResultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DangerBrush"); PingResultText.Text = error; ToastService.ShowWarning(error ?? XCL2.App.Services.Loc.T("Str_Legacy_ae94845b584ae674", "服务器地址不正确。")); return; }
        var cancellation = BeginServerProbe();
        PingResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_4ca8bbed2cb08716", "正在连接 {0}…", (endpoint!.DisplayAddress));
        PingLinkResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_48b38210f467f48a", "连接后识别本次连接使用的本机网卡…");
        try
        {
            var result = await ServerPingService.PingAsync(endpoint, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            PingResultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, result.Success ? "TextPrimaryBrush" : "DangerBrush");
            var connection = result.ConnectionLatencyMs.HasValue ? $"连接耗时（含地址解析）：{result.ConnectionLatencyMs} ms\n" : "";
            PingResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_45260a926c0118f6", "目标：{0}\n{1}{2}{3}", (result.ServerAddress ?? endpoint.DisplayAddress), ((result.ResolutionNote == null ? "" : result.ResolutionNote + "\n")), (connection), ((result.Success || result.StatusReceived ? $"服务器响应延迟：{(result.LatencyMs.HasValue ? result.LatencyMs + " ms" : "未取得有效 Pong")}\n版本：{result.VersionName ?? "未知"}\n" +
                    $"在线人数：{result.OnlinePlayers?.ToString() ?? "?"} / {result.MaxPlayers?.ToString() ?? "?"}\n" +
                    "MOTD：" + (string.IsNullOrWhiteSpace(result.MotdPlain) ? "(空)" : result.MotdPlain) +
                    (result.Success ? "" : "\n\n提示：" + result.ErrorMessage)
                    : result.ErrorMessage)));
            PingLinkResultText.Text = result.LocalLink is { } link
                ? XCL2.App.Services.Loc.F("Str_Legacy_e6deb054d730263c", "本次连接的本机链路：{0}（{1}）\n系统报告速率：{2}", (link.Name), (link.InterfaceType), (ServerLinkRateService.FormatRate(link.BitsPerSecond)))
                : XCL2.App.Services.Loc.T("Str_Legacy_4183de9a91f40fa7", "未能确定本次连接的本机链路速率；可点击“检测本机链路速率”查看当前网卡。");
        }
        catch (OperationCanceledException) { PingResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_0ac30ce7c5b3b8ca", "测速已取消。"); PingLinkResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_157286a1f7f02f43", "本次链路检测已取消。"); }
        catch (Exception ex) { PingResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_311ebf701c277485", "测速失败：{0}", (ex.Message)); PingLinkResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_53882218476340f4", "本次链路速率暂不可用。"); }
        finally { EndServerProbe(cancellation); }
    }

    private async void PingLink_Click(object sender, RoutedEventArgs e)
    {
        if (_serverPingCancellation != null) return;
        var cancellation = BeginServerProbe();
        PingLinkResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_0ba7148b943151f4", "正在读取本机网卡链路速率…");
        try
        {
            var links = await ServerLinkRateService.DetectAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            PingLinkResultText.Text = links.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_d3d3aa4658ff2233", "未发现已连接且有 IP 地址的网卡。") :
                XCL2.App.Services.Loc.F("Str_Legacy_8444490f7c67bf60", "本机已连接网卡（不代表服务器路由选择）：\n{0}", (string.Join("\n", links.Select(link =>
                    $"{link.Name}（{link.InterfaceType}）：{ServerLinkRateService.FormatRate(link.BitsPerSecond)}"))));
        }
        catch (OperationCanceledException) { PingLinkResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a4c9c5397a901016", "链路检测已取消。"); }
        catch (Exception ex) { PingLinkResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_39ff767ed6bd8324", "无法读取本机链路速率：{0}", (ex.Message)); }
        finally { EndServerProbe(cancellation); }
    }
}
