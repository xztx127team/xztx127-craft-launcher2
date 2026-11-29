using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class FriendlyErrorDialog : OverlayDialogControl
{
    public FriendlyErrorDialog(string summary, string detail, string title)
        : this(ErrorReport.Create(summary, detail, title), false) { }

    public FriendlyErrorDialog(ErrorReport report, bool logged)
    {
        MinWidth = 340; MaxWidth = 680;
        MaxHeight = Math.Max(300, Math.Min(680, (Application.Current.MainWindow?.ActualHeight ?? 800) - 100));
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = report.Title, FontWeight = FontWeights.Bold, FontSize = 18, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(new TextBlock { Text = report.Summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) });
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_027d90498c8bf933", "错误代码：{0}\n报告编号：{1}\n发生时间：{2:yyyy-MM-dd HH:mm:ss zzz}", (report.Code), (report.IncidentId), (report.Time)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_33e25a3e97183977", "错误原因"), FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = report.Cause, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_bb0025aeff0bde2a", "处理方法"), FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = report.Guidance, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        root.Children.Add(new TextBlock { Text = logged
            ? XCL2.App.Services.Loc.T("Str_Legacy_a3b09a23e8aa6265", "本次报告已写入本地日志。可复制或保存下方预览，反馈时补充操作步骤、预期结果与实际结果。")
            : XCL2.App.Services.Loc.T("Str_Legacy_b3cbef0868d94c27", "本地日志未能写入。请复制或保存本次报告，避免关闭窗口后丢失诊断信息。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var details = new TextBox { Text = report.ToText(), IsReadOnly = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, MaxHeight = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        details.SetResourceReference(Control.BackgroundProperty, "SideBrush");
        details.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        root.Children.Add(new Expander { Header = XCL2.App.Services.Loc.T("Str_Legacy_cd14423333505434", "预览脱敏报告（复制和保存使用此内容）"), Content = details });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }; root.Children.Add(status);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        Button Add(string label, RoutedEventHandler action)
        {
            var button = new Button { Content = label, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 8, 6) };
            button.Click += action; actions.Children.Add(button); return button;
        }
        Add(XCL2.App.Services.Loc.T("Str_Legacy_ffb27d27322916bb", "复制报告"), (_, _) => { try { Clipboard.SetText(details.Text); status.Text = XCL2.App.Services.Loc.T("Str_Legacy_4a4ac4daac6d1292", "已复制脱敏报告。"); } catch { status.Text = XCL2.App.Services.Loc.T("Str_Legacy_44593e963834ba0b", "剪贴板暂时不可用，请重试或保存报告。"); } });
        Add(XCL2.App.Services.Loc.T("Str_Legacy_3ce6f23be30abaaa", "保存报告…"), (_, _) =>
        {
            var picker = new SaveFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_efe527f7e8d82c6d", "保存脱敏错误报告"), FileName = $"XCL2-error-{report.Time:yyyyMMdd-HHmmss}-{report.IncidentId[..8]}.txt", Filter = XCL2.App.Services.Loc.T("Str_Legacy_7bb01290005c85b9", "文本报告|*.txt"), AddExtension = true };
            if (picker.ShowDialog() != true) return;
            try { File.WriteAllText(picker.FileName, details.Text, System.Text.Encoding.UTF8); status.Text = XCL2.App.Services.Loc.T("Str_Legacy_31ea87561866b289", "脱敏报告已保存。"); }
            catch (Exception ex) { status.Text = XCL2.App.Services.Loc.F("Str_Legacy_23f1b0daf05c7066", "保存失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000))); }
        });
        Add(XCL2.App.Services.Loc.T("Str_Legacy_3fcd80ea9fb006fc", "上传至 LogShare.CN…"), (_, _) => LogShareUploadDialog.Show(new[]
        {
            new DiagnosticExportSource("错误报告", details.Text),
            new DiagnosticExportSource("启动器会话日志", LauncherLogService.GetBufferedTail())
        }, report.Title));
        Add(XCL2.App.Services.Loc.T("Str_Legacy_a65f36d9d5f38c1c", "本设备上传记录"), (_, _) => LogShareHistoryDialog.ShowHistory());
        Add(XCL2.App.Services.Loc.T("Str_Legacy_5d79e28315e0a8e8", "问题反馈"), (_, _) => ExternalLinkService.Open(ErrorPresenter.GitHubRepoUrl + "/issues/new"));
        Add(XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), (_, _) => Close()).SetResourceReference(StyleProperty, "PrimaryButton");
        root.Children.Add(actions);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public static string GetCode(string evidence) => "XCL-" + ErrorReport.Classify(evidence).Category;
    public static void Show(ErrorReport report, bool logged) => OverlayDialogService.ShowModal(new FriendlyErrorDialog(report, logged));
    public static void Show(string summary, string detail, string title)
    {
        var report = ErrorReport.Create(summary, detail, title);
        Show(report, ErrorPresenter.TryLogTechnicalDetail(report.ToText()));
    }
}
