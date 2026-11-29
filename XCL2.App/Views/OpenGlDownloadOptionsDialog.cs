using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class OpenGlDownloadOptionsDialog : OverlayDialogControl, IRequiredOverlayDialog
{
    private readonly ComboBox _architecture = new() { MinWidth = 220 };
    private readonly ComboBox _distribution = new() { MinWidth = 220 };
    private readonly TextBox _version = new();
    private readonly TextBox _url = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private string? _localArchive;
    internal OpenGlDownloadOptions? Options { get; private set; }

    internal OpenGlDownloadOptionsDialog(string? javaArchitecture)
    {
        Width = 560;
        if (Application.Current?.MainWindow is { } owner) OverlayViewportSizing.Observe(this, owner, viewport =>
        { Width = Math.Min(560, viewport.Width); MaxHeight = viewport.Height; });
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_6b4055df9fb6330b", "选择 OpenGL 运行库"), FontSize = 20, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_ce699f0b61e87b9e", "Mesa 是软件渲染兼容库，速度取决于 CPU。选择与游戏 Java 相同的位数。下载使用官方源和已启用的镜像，完成后保留原始压缩包。不会修改系统目录。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        AddChoice(_architecture, XCL2.App.Services.Loc.T("Str_Legacy_da147e8d1b050d1b", "64 位 Java（x64）"), "x64");
        AddChoice(_architecture, XCL2.App.Services.Loc.T("Str_Legacy_9c527ea23e5b2ebc", "32 位 Java（x86）"), "x86");
        AddChoice(_architecture, "ARM64 Java", "arm64");
        _architecture.SelectedIndex = javaArchitecture == "x86" ? 1 : javaArchitecture == "aarch64" ? 2 : 0;
        AddField(panel, XCL2.App.Services.Loc.T("Str_Legacy_e5c08257306e0831", "游戏 Java 架构"), _architecture);
        AddChoice(_distribution, XCL2.App.Services.Loc.T("Str_Legacy_02f847ad6acb75b5", "精简 llvmpipe 软件渲染包（mmozeiko）"), "llvmpipe");
        AddChoice(_distribution, XCL2.App.Services.Loc.T("Str_Legacy_a41a934c34439c43", "完整 Mesa MSVC 包（pal1000）"), "msvc");
        AddChoice(_distribution, XCL2.App.Services.Loc.T("Str_Legacy_dcbf9a84815c69c9", "完整 Mesa MinGW 包（pal1000）"), "mingw");
        _distribution.SelectedIndex = 0;
        AddField(panel, XCL2.App.Services.Loc.T("Str_Legacy_fda6adc843dc923e", "下载内容（明确选定后不会静默换包）"), _distribution);
        AddField(panel, XCL2.App.Services.Loc.T("Str_Legacy_fb494ad4e6c1cd89", "发布版本 / 标签（留空使用最新发布）"), _version);
        AddField(panel, XCL2.App.Services.Loc.T("Str_Legacy_9cd168eda6292a37", "可选：指定 ZIP / 7z 的 HTTPS 直链"), _url);
        var local = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_3b5e030dddebee0d", "使用已下载的 ZIP / 7z…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 8) };
        local.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_ec3bac94905a72ad", "OpenGL 压缩包|*.zip;*.7z"), CheckFileExists = true };
            if (picker.ShowDialog() != true) return;
            _localArchive = picker.FileName;
            _url.Text = "";
            local.Content = XCL2.App.Services.Loc.F("Str_Legacy_c53c2f39c958a70f", "已选择：{0}", (System.IO.Path.GetFileName(_localArchive)));
        };
        _url.TextChanged += (_, _) => { if (!string.IsNullOrWhiteSpace(_url.Text)) { _localArchive = null; local.Content = XCL2.App.Services.Loc.T("Str_Legacy_3b5e030dddebee0d", "使用已下载的 ZIP / 7z…"); } };
        panel.Children.Add(local);
        _error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); panel.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Margin = new Thickness(8), Padding = new Thickness(14, 7, 14, 7) };
        cancel.Click += (_, _) => CloseWith(false);
        var accept = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_42416f2919a7e231", "继续并选择保存目录"), Margin = new Thickness(8), Padding = new Thickness(14, 7, 14, 7) };
        accept.SetResourceReference(StyleProperty, "PrimaryButton");
        accept.Click += (_, _) =>
        {
            try
            {
                var architecture = ((ComboBoxItem)_architecture.SelectedItem).Tag.ToString()!;
                var distribution = ((ComboBoxItem)_distribution.SelectedItem).Tag.ToString()!;
                var url = string.IsNullOrWhiteSpace(_url.Text) ? null : _url.Text.Trim();
                if (url != null) _ = OpenGlPackagePolicy.CustomFileName(url);
                if (url == null && _localArchive == null && architecture == "arm64" && distribution != "llvmpipe")
                    throw new ArgumentException(XCL2.App.Services.Loc.T("Str_Legacy_4590a89c5773623e", "ARM64 请选择 llvmpipe 包，或指定 ARM64 运行库压缩包。"));
                Options = new(architecture, distribution, _version.Text.Trim(), url, _localArchive);
                CloseWith(true);
            }
            catch (Exception ex) { _error.Text = ex.Message; }
        };
        buttons.Children.Add(cancel); buttons.Children.Add(accept); panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static void AddChoice(ComboBox combo, string label, string tag) => combo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
    private static void AddField(Panel panel, string label, Control input)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 4), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
    }
}
