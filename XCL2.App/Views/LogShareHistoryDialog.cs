using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class LogShareHistoryDialog : OverlayDialogControl
{
    private LogShareHistoryDialog()
    {
        MinWidth = 360; MaxWidth = 780;
        MaxHeight = Math.Max(300, Math.Min(650, (Application.Current.MainWindow?.ActualHeight ?? 760) - 100));
        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_c589c1e4bb9b6279", "本设备上传的日志"), FontSize = 18, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_c7de497f6ead40c1", "此列表保存在本机当前 Windows 用户下。服务端日志可能过期，列表不代表远端永久保留。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) }); root.Children.Add(header);
        var list = new StackPanel();
        var records = LogShareHistoryService.Read();
        if (records.Count == 0) list.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_ffbec1ceed09c048", "此设备还没有已上传的日志。") });
        foreach (var record in records)
        {
            var item = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            item.Children.Add(new TextBlock { Text = record.Title, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
            item.Children.Add(new TextBlock { Text = $"{record.UploadedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {record.Id}", Margin = new Thickness(0, 4, 0, 6) });
            var actions = new WrapPanel();
            AddButton(actions, XCL2.App.Services.Loc.T("Str_Legacy_801adb0249b19e8b", "打开上传文件"), () => ExternalLinkService.Open(record.Url));
            AddButton(actions, XCL2.App.Services.Loc.T("Str_Legacy_a9493182056647aa", "打开原文"), () => ExternalLinkService.Open(record.RawUrl));
            AddButton(actions, XCL2.App.Services.Loc.T("Str_Legacy_9d624b18e1821aeb", "复制链接"), () =>
            {
                try { Clipboard.SetText(record.Url); ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_412f24aaca0455d2", "已复制日志链接。")); }
                catch { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_b1314198a284c703", "剪贴板暂时不可用。")); }
            });
            item.Children.Add(actions); list.Children.Add(item);
        }
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        AddButton(footer, XCL2.App.Services.Loc.T("Str_Legacy_ff368ec02b1fcaa3", "选择本地崩溃日志…"), SelectLocalLogs);
        AddButton(footer, XCL2.App.Services.Loc.T("Str_Legacy_4b4de1cc29f0e632", "未上传的启动器异常"), LauncherCrashRecoveryService.ShowPending);
        AddButton(footer, XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), Close); Grid.SetRow(footer, 2); root.Children.Add(footer); Content = root;
    }
    private static async void SelectLocalLogs()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_fa1bc63d21399e58", "选择游戏、服务器或启动器崩溃日志"), Multiselect = true,
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_ec654cbf888fe69f", "日志与文本|*.log;*.txt|所有文件|*.*") };
        if (picker.ShowDialog() != true) return;
        if (picker.FileNames.Length > 8) { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_90d4312a64a269b4", "每次最多选择 8 份日志。")); return; }
        try
        {
            var sources = await Task.Run(() => picker.FileNames.Select(path => new DiagnosticExportSource(
                System.IO.Path.GetFileName(path), DiagnosticRedactionService.ReadTextTail(path))).ToArray());
            LogShareUploadDialog.Show(sources, XCL2.App.Services.Loc.T("Str_Legacy_dfde74aca12ab22b", "本地崩溃日志"));
        }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_279ff08fae703ba5", "读取失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000)))); }
    }

    private static void AddButton(Panel parent, string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) => action(); parent.Children.Add(button);
    }
    public static void ShowHistory()
    {
        try { OverlayDialogService.ShowNonModal(new LogShareHistoryDialog()); }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_46beb7d284f0dfeb", "读取上传历史失败：{0}", (DiagnosticRedactionService.Sanitize(ex.Message, 1000)))); }
    }
}
