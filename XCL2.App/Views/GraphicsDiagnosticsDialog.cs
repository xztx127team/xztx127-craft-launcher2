using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Same local report is used on first launch, in settings, and per instance.</summary>
public sealed class GraphicsDiagnosticsDialog : OverlayDialogControl
{
    private readonly TextBox _report = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 220, MaxHeight = 360, Margin = new Thickness(0, 10, 0, 10) };
    private readonly ComboBox _mode = new() { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly string? _minecraftDir;
    private readonly string? _versionId;
    private string _reportText = "";
    private readonly Button _ai = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_f778899b85ef67d9", "将此检测摘要交给 AI 分析"), Padding = new Thickness(12, 6, 12, 6), IsEnabled = false };
    public static void ShowReport(string? minecraftDir = null, string? versionId = null)
        => new GraphicsDiagnosticsDialog(minecraftDir, versionId).ShowDialog();
    private GraphicsDiagnosticsDialog(string? minecraftDir, string? versionId)
    {
        _minecraftDir = minecraftDir; _versionId = versionId;
        MinWidth = 500; MaxWidth = 760; MaxHeight = 640;
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_2496d205e4fc2962", "设备与游戏兼容性报告"), FontSize = 20, FontWeight = FontWeights.Bold });
        _mode.Items.Add("本地规则分析（默认）"); _mode.Items.Add("AI 辅助分析（使用已配置的服务）"); _mode.SelectedIndex = 0;
        _mode.SelectionChanged += (_, _) => { _ai.Visibility = _mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; };
        _ai.Visibility = Visibility.Collapsed;
        root.Children.Add(_mode); root.Children.Add(_report);
        var driverRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        AddLink(driverRow, XCL2.App.Services.Loc.T("Str_Legacy_a82c7a40e992b555", "NVIDIA 驱动"), "https://www.nvidia.com/Download/index.aspx");
        AddLink(driverRow, XCL2.App.Services.Loc.T("Str_Legacy_264eb2cb1142cf5c", "AMD 驱动"), "https://www.amd.com/en/support");
        AddLink(driverRow, XCL2.App.Services.Loc.T("Str_Legacy_3208ba74c0e83fd7", "Intel 驱动"), "https://www.intel.com/content/www/us/en/download-center/home.html");
        var mesa = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_725ca976b8a9f1d7", "下载 Mesa OpenGL 兼容库"), Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(8, 5, 8, 5) };
        mesa.Click += (_, _) => OpenGlDllDownloadService.StartWithConfirmation(); driverRow.Children.Add(mesa);
        root.Children.Add(driverRow);
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_cfb15955da6a4e0e", "OpenGL / Vulkan 能力由显卡与驱动共同决定。Mesa 是 CPU 软件渲染，不等于升级硬件驱动。优先安装适配本机系统的厂商驱动；旧设备请联系售后。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        var joke = new TextBlock { TextWrapping = TextWrapping.Wrap };
        joke.Inlines.Add(new Run(XCL2.App.Services.Loc.T("Str_Legacy_1f5ab8bd29a61aaf", "实在无法解决：")));
        joke.Inlines.Add(new Run(XCL2.App.Services.Loc.T("Str_Legacy_f0fa150e17fc31f4", "换个电脑")) { TextDecorations = TextDecorations.Strikethrough });
        joke.Inlines.Add(new Run(XCL2.App.Services.Loc.T("Str_Legacy_46c336e7968d34c3", "（玩笑保留；先尝试兼容版本与售后排查）"))); root.Children.Add(joke);
        _ai.Click += Analyze_Click; root.Children.Add(_ai);
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Finish", "完成"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(18, 6, 18, 6) };
        close.Click += (_, _) => CloseWith(true); root.Children.Add(close);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += async (_, _) => await RefreshAsync();
    }
    private static void AddLink(Panel panel, string title, string url)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(8, 5, 8, 5) };
        button.Click += (_, _) => ExternalLinkService.Open(url); panel.Children.Add(button);
    }
    private async Task RefreshAsync()
    {
        _report.Text = "正在采集系统信息并检查本地依赖…";
        try
        {
            _reportText = await Task.Run(() => {
                GraphicsEnvironmentService.Inspection? inspection = null;
                if (!string.IsNullOrWhiteSpace(_minecraftDir) && !string.IsNullOrWhiteSpace(_versionId))
                {
                    var cfg = ConfigService.Active?.Config;
                    var isolate = InstanceIsolationPolicy.Resolve(_minecraftDir, _versionId,
                        cfg?.IsolateVersionsByDefault ?? true, cfg?.VersionIsolationOverrides ?? new Dictionary<string, bool>());
                    inspection = GraphicsEnvironmentService.Inspect(_minecraftDir, _versionId, isolate);
                }
                var report = GraphicsCompatibilityPolicy.Evaluate(inspection?.Hardware ?? GraphicsEnvironmentService.ReadHardware());
                var text = report.Summary + "\n\n" + string.Join("\n", report.Matches.Select(r =>
                    $"{r.Id} · {r.Game.Range} · 轻量模组预算 0–{r.EstimatedLightMods} · " + r.Explanation));
                if (inspection != null)
                    text += $"\n\n实例：{inspection.Version}；原生 Vulkan 后端：{(inspection.SupportsBackend ? "元数据已确认" : "未确认")}。\n" +
                        (inspection.MissingDependencies.Count == 0 ? "已缓存的 LWJGL JAR 检查通过；本机库完整性请见下方结果，驱动扩展仍需游戏验证。" :
                        "需补全的图形依赖：\n" + string.Join("\n", inspection.MissingDependencies)) +
                        $"\n已逐项核对归档摘要及 DLL 内容的本机库分类器：{inspection.VerifiedNativeClassifiers} 个。" +
                        (inspection.UnverifiedDependencies.Count == 0 ? "" : "\n完整性未验证：\n" + string.Join("\n", inspection.UnverifiedDependencies));
                if (inspection != null)
                {
                    var incidents = HardwareCrashDiagnostics.Detect(inspection.RecentLog).Take(8).ToArray();
                    if (incidents.Length > 0) text += "\n\n最近日志的恢复线索（可能来自上次运行，需重新启动验证）：\n" +
                        DiagnosticRedactionService.Sanitize(string.Join("\n\n", incidents.Select(issue => issue.Text)), 16000);
                }
                return text;
            });
            _report.Text = _reportText; _ai.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _reportText = GraphicsCompatibilityPolicy.Evaluate(GraphicsEnvironmentService.ReadHardware()).Summary +
                "\n\n所选实例检查未完成：" + ex.Message;
            _report.Text = _reportText; _ai.IsEnabled = true;
        }
    }
    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is not MainWindow owner) return;
        if (!MessageBoxDialog.ShowCustomYesNo(XCL2.App.Services.Loc.T("Str_Legacy_55361968c9d45f23", "将发送当前可见的设备/版本检测摘要至你配置的 AI 服务，不发送游戏日志或账户凭据。AI 建议仍需实际测试。"),
            XCL2.App.Services.Loc.T("Str_Legacy_126de7c272a35d33", "AI 辅助分析"), XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), XCL2.App.Services.Loc.T("Str_Legacy_658fc23b80d1fbf6", "发送摘要"))) return;
        CloseWith(true);
        await owner.ShowCrashAnalysisOverlayAsync("请根据以下本地检测摘要分析 Minecraft 合适版本、OpenGL/Vulkan 设置及轻量模组预算。" +
            "明确区分观测事实与估算，不要声称能保证最大模组数；未知 GPU 能力需要进一步验证。\n\n" + _reportText, "设备兼容性 AI 分析");
    }
}
