using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class OnlineTranslationProvidersDialog : OverlayDialogControl
{
    private readonly List<OnlineTranslationProvider> _providers = OnlineTranslationProviderSettings.Read();
    private readonly StackPanel _rows = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };

    internal OnlineTranslationProvidersDialog()
    {
        Width = 620; MaxHeight = 680;
        var shell = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
        var choices = new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly,
            Margin = new Thickness(0, 10, 0, 0) };
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size =>
            {
                Width = Math.Min(620, size.Width); MaxHeight = Math.Min(680, size.Height);
                var compact = size.Height < 520 || size.Width < 480;
                shell.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                choices.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            });
        var panel = new DockPanel { Margin = new Thickness(22), LastChildFill = true };
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(Label(T("Title", "在线界面翻译服务"), 22, true));
        header.Children.Add(Label(T("Intro", "选择实验语言并同意在线翻译后，按下列顺序尝试已启用且支持目标语言的服务。只发送启动器内置的英文界面文字，不发送账号、聊天、路径或输入框内容。")));
        header.Children.Add(Label(T("Defaults", "新安装默认启用 Google；其他服务默认关闭。已保存的开关和顺序会保留。启用的服务均参与语言选择测试和后台自动补译，无需账户或密钥。")));
        header.Children.Add(new Expander
        {
            Header = T("SampleTitle", "查看实际测试样本与发送范围"),
            Content = new StackPanel
            {
                Margin = new Thickness(8, 4, 8, 4),
                Children =
                {
                    Label(T("SampleHint", "测试只发送以下固定英文句子；随后只发送内置英文界面模板。占位符不会填入实例名、账户、聊天、路径或你输入的内容。")),
                    Label(OnlineBetaUiTranslation.ProbeSample)
                }
            }
        });
        panel.Children.Add(header);
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom);
        _error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        _error.Text = OnlineTranslationProviderSettings.LoadWarning;
        footer.Children.Add(_error);
        footer.Children.Add(Label(T("ApplyHint", "保存后应用所选服务和顺序，并取消旧配置的请求。若当前已同意实验语言在线翻译，所选服务会立即用于后台补译；否则会等待选择语言并同意。已有有效译文会保留。")));
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = Loc.T("Str_Common_Cancel", "取消"), MinWidth = 88, Padding = new Thickness(14, 7, 14, 7) };
        cancel.Click += (_, _) => CloseWith(false);
        var save = new Button { Content = T("Save", "保存并使用所选服务"), MinWidth = 150, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(10, 0, 0, 0) };
        save.Click += (_, _) => Save();
        buttons.Children.Add(cancel); buttons.Children.Add(save); footer.Children.Add(buttons); panel.Children.Add(footer);
        panel.Children.Add(choices);
        shell.Content = panel;
        Content = shell;
        RenderProviders();
    }

    private static string T(string suffix, string fallback) => Loc.T("Str_Lang_Anonymous" + suffix, fallback);

    internal static string ProviderName(OnlineTranslationProvider provider) => provider.Kind switch
    {
        OnlineTranslationProviderKind.GooglePublic => T("GoogleName", "Google 公共翻译"),
        OnlineTranslationProviderKind.LibreTranslate => T("LibreName", "LibreTranslate（匿名自托管）"),
        OnlineTranslationProviderKind.MyMemory => T("MyMemoryName", "MyMemory（匿名公共服务）"),
        OnlineTranslationProviderKind.Apertium => T("ApertiumName", "Apertium（公共服务）"),
        _ => provider.Name
    };

    private static string ProviderScope(OnlineTranslationProviderKind kind) => kind switch
    {
        OnlineTranslationProviderKind.MyMemory => T("MyMemoryScope", "测试与自动补译 · 界面翻译最多 3,000 字符/24 小时"),
        OnlineTranslationProviderKind.Apertium => T("ApertiumScope", "测试与自动补译 · Valencià 等部分英文目标语言对"),
        OnlineTranslationProviderKind.LibreTranslate => T("LibreScope", "测试与自动补译 · 自己的匿名实例"),
        _ => T("GoogleScope", "测试与自动补译 · 无需设置")
    };

    private static TextBlock Label(string text, double size = 13, bool bold = false) => new()
    { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 7) };

    private void RenderProviders()
    {
        _rows.Children.Clear();
        foreach (var provider in _providers)
        {
            var box = new Expander { IsExpanded = provider.Enabled, Margin = new Thickness(0, 0, 0, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var title = new DockPanel { LastChildFill = true };
            var moves = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var up = new Button { Content = "↑", ToolTip = T("MoveUp", "提高优先级"), MinWidth = 32, Padding = new Thickness(5),
                IsEnabled = _providers.IndexOf(provider) > 0 };
            var down = new Button { Content = "↓", ToolTip = T("MoveDown", "降低优先级"), MinWidth = 32, Padding = new Thickness(5),
                IsEnabled = _providers.IndexOf(provider) < _providers.Count - 1, Margin = new Thickness(5, 0, 0, 0) };
            up.Click += (_, _) => Move(provider, -1); down.Click += (_, _) => Move(provider, 1);
            moves.Children.Add(up); moves.Children.Add(down); DockPanel.SetDock(moves, Dock.Right); title.Children.Add(moves);
            var caption = new StackPanel();
            caption.Children.Add(new TextBlock { Text = (_providers.IndexOf(provider) + 1) + ". " + ProviderName(provider), TextWrapping = TextWrapping.Wrap });
            var scope = new TextBlock { Text = ProviderScope(provider.Kind), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
            scope.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            caption.Children.Add(scope);
            var enabled = new CheckBox { Content = caption,
                IsChecked = provider.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            enabled.Checked += (_, _) => { provider.Enabled = true; box.IsExpanded = true; };
            enabled.Unchecked += (_, _) => provider.Enabled = false;
            title.Children.Add(enabled); box.Header = title;
            var fields = new StackPanel { Margin = new Thickness(8, 8, 8, 10) };
            switch (provider.Kind)
            {
                case OnlineTranslationProviderKind.GooglePublic:
                    fields.Children.Add(Label(T("GoogleHint", "无需配置，可直接使用。使用 Google 公共接口；服务可用性取决于当前网络，可能限流。暂时不可用时保留现有界面和本地译文。")));
                    break;
                case OnlineTranslationProviderKind.MyMemory:
                    fields.Children.Add(Label(T("MyMemoryHint", "默认关闭。提供方匿名额度为每日 5,000 字符，共享 IP 可能提前耗尽。启动器的界面、简介与搜索翻译共享本地 24 小时 5,000 字符预算；界面补译另限 3,000 字符，为手动简介与搜索保留额度。本地余额不代表提供方仍有可用额度。每次请求最多 500 个 UTF-8 字节并按段落拆分，适合少量补译。额度用尽会暂停，不会持续重试。")));
                    break;
                case OnlineTranslationProviderKind.Apertium:
                    fields.Children.Add(Label(T("ApertiumHint", "默认关闭。可用于 Valencià 实验语言。仅使用服务实际公布的英文到目标语言对；不支持的语言会跳过，不会绕经其他语言。公共服务不保证可用性，也不覆盖全部语言。")));
                    break;
                case OnlineTranslationProviderKind.LibreTranslate:
                    fields.Children.Add(Label(T("LibreHint", "可选：连接你自己的、允许匿名请求的 LibreTranslate 实例。远程实例使用 HTTPS，本机可用 http://localhost:5000。使用公共服务无需填写此项；实例的语言覆盖和限额由你部署的服务决定。")));
                    AddText(fields, T("LibreAddress", "自托管实例地址"), provider.Endpoint, value => provider.Endpoint = value);
                    break;
            }
            if (provider.Kind != OnlineTranslationProviderKind.LibreTranslate)
                fields.Children.Add(Label(Loc.F("Str_Lang_AnonymousReceiver", "接收地址：{0}", provider.Endpoint)));
            var status = Label(OnlineBetaUiTranslation.ProviderStatus(provider.Kind));
            status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); fields.Children.Add(status);
            box.Content = fields; _rows.Children.Add(box);
        }
    }

    private static void AddText(StackPanel panel, string label, string value, Action<string> update)
    {
        panel.Children.Add(Label(label));
        var text = new TextBox { Text = value, MinHeight = 34, Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch };
        text.TextChanged += (_, _) => update(text.Text);
        panel.Children.Add(text);
    }

    private void Move(OnlineTranslationProvider provider, int step)
    {
        var from = _providers.IndexOf(provider); var to = from + step;
        if (from < 0 || to < 0 || to >= _providers.Count) return;
        _providers.RemoveAt(from); _providers.Insert(to, provider); RenderProviders();
    }

    private void Save()
    {
        try { OnlineTranslationProviderSettings.Save(_providers); CloseWith(true); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { _error.Text = Loc.F("Str_Lang_AnonymousNotSaved", "未保存：{0}", ex.Message); }
    }
}
