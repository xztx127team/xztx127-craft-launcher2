using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Prepares user-reviewed correspondence only; no key generation or automatic sending.</summary>
internal sealed class ExperimentalPermanentKeyRequestDialog : OverlayDialogControl
{
    private readonly string _deviceId;
    private readonly ComboBox _scope;
    private readonly TextBox _purpose;
    private readonly TextBox _template;
    private readonly TextBlock _feedback;

    public ExperimentalPermanentKeyRequestDialog()
    {
        _deviceId = TokenGateService.DeviceId;
        var host = Application.Current?.MainWindow;
        Width = Math.Max(240, Math.Min(620, (host?.ActualWidth > 0 ? host.ActualWidth : 760) - 64));
        Height = Math.Max(180, Math.Min(660, (host?.ActualHeight > 0 ? host.ActualHeight : 760) - 80));
        var layout = new Grid { Margin = new Thickness(18) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_0f9169c93b94daca", "向作者申请永久密钥"), FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        body.Children.Add(Label(ExperimentalKeyRequestPolicy.ReviewNotice));
        body.Children.Add(Label(XCL2.App.Services.Loc.F("Str_Legacy_8dab20dc19e54d73", "收件人：{0}", (ExperimentalKeyRequestPolicy.AuthorEmail))));
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_40f9c318f05c9a25", "申请范围")));
        _scope = new ComboBox { Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(8) };
        _scope.Items.Add(new ComboBoxItem { Content = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_dd7a4a73b4630744", "全部实验功能（由作者审核）"), TextWrapping = TextWrapping.Wrap }, Tag = "*" });
        foreach (var id in new[] { "multi-loader", "mini-world", "developer-toolbox", "performance-lab", "experience-lab", "shared-editions" })
        {
            var feature = ExperimentalFeatureCatalog.All.Single(item => item.Id == id);
            _scope.Items.Add(new ComboBoxItem { Content = new TextBlock { Text = feature.Title, TextWrapping = TextWrapping.Wrap }, Tag = feature.Id });
        }
        _scope.SelectedIndex = 0;
        body.Children.Add(_scope);
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_bd8c485ee87aa75a", "使用目的（最多 1500 字）")));
        _purpose = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80, MaxLength = 1500, Padding = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12) };
        body.Children.Add(_purpose);
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_71f73e4ae5b79d52", "申请示例 · 可复制后自行修改")));
        _template = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 140, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 10) };
        body.Children.Add(_template);
        _feedback = Label(XCL2.App.Services.Loc.T("Str_Legacy_1efd1f035150768b", "“打开邮件草稿”仅调用本机邮件程序。请自行检查正文后发送；没有邮件程序时可复制示例。设备申请编号用于作者签发本设备密钥。"));
        body.Children.Add(_feedback);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        layout.Children.Add(scroll);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        var copy = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_72a398b5baccefc7", "复制申请示例"));
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(BuildTemplate()); _feedback.Text = XCL2.App.Services.Loc.T("Str_Legacy_7b07015089d1c16e", "申请示例已复制。请补充实际使用目的，再联系作者审核。"); }
            catch (Exception ex) { _feedback.Text = XCL2.App.Services.Loc.F("Str_Legacy_68bee5e32a81c13c", "复制失败：{0}", (ex.Message)); }
        };
        var email = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_dd60d02bd3274d0f", "打开邮件草稿"));
        email.Click += (_, _) =>
        {
            try
            {
                var address = ExperimentalKeyRequestPolicy.BuildMailto(_deviceId, SelectedScope, _purpose.Text);
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
                _feedback.Text = XCL2.App.Services.Loc.T("Str_Legacy_c76a2a7ae9b60729", "已请求打开邮件程序。请在邮件程序中检查并发送；启动器未代你发送申请。");
            }
            catch (Exception ex) { _feedback.Text = XCL2.App.Services.Loc.F("Str_Legacy_74c47ca13491f350", "无法打开邮件程序，请复制申请示例自行发送。{0}", (ex.Message)); }
        };
        var close = ActionButton(XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"));
        close.Click += (_, _) => CloseWith(false);
        actions.Children.Add(copy); actions.Children.Add(email); actions.Children.Add(close);
        var footer = new ScrollViewer { Content = actions, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(footer, 1); layout.Children.Add(footer);
        Content = layout;
        _scope.SelectionChanged += (_, _) => RefreshTemplate();
        _purpose.TextChanged += (_, _) => RefreshTemplate();
        RefreshTemplate();
        if (host != null)
            OverlayViewportSizing.Observe(this, host, available =>
            {
                Width = Math.Min(620, available.Width);
                Height = Math.Min(660, available.Height);
                var inset = Width < 420 ? 12 : 18;
                layout.Margin = new Thickness(inset);
                footer.MaxHeight = Math.Max(1, Height * .35);
                foreach (var item in _scope.Items.OfType<ComboBoxItem>())
                    if (item.Content is TextBlock label) label.MaxWidth = Math.Max(1, Width - 2 * inset - 48);
            });
    }

    private string SelectedScope => (_scope.SelectedItem as ComboBoxItem)?.Tag as string ?? "*";
    private string BuildTemplate() => ExperimentalKeyRequestPolicy.BuildTemplate(_deviceId, SelectedScope, _purpose.Text);
    private void RefreshTemplate()
    {
        try { _template.Text = BuildTemplate(); }
        catch (Exception ex) { _feedback.Text = ex.Message; }
    }
    private static TextBlock Label(string text) => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private static Button ActionButton(string title) => new()
    { Content = title, Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 0, 8, 6) };
}
