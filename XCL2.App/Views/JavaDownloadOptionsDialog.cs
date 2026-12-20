using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Java 下载页的最后一步选择：包类型、安装方式和架构。</summary>
internal sealed class JavaDownloadOptionsDialog : OverlayDialogControl
{
    private readonly ComboBox _kind = new();
    private readonly ComboBox _mode = new();
    private readonly ComboBox _arch = new();
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly bool _is64BitSystem;
    private bool _performanceNoticeShown;

    public JavaPackageKind PackageKind => (_kind.SelectedItem as ComboBoxItem)?.Tag as string == "jre"
        ? JavaPackageKind.Jre : JavaPackageKind.Jdk;
    public JavaInstallMode InstallMode => (_mode.SelectedItem as ComboBoxItem)?.Tag as string == "System"
        ? JavaInstallMode.System : JavaInstallMode.Portable;
    public string Arch => (_arch.SelectedItem as ComboBoxItem)?.Tag as string ?? (_is64BitSystem ? "x64" : "x86");

    public JavaDownloadOptionsDialog(string arch, JavaPackageKind kind, JavaInstallMode mode, bool is64BitSystem)
    {
        _is64BitSystem = is64BitSystem;
        MinWidth = 470;
        MaxWidth = 620;

        _kind.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_2cd790cd2c0d40a1", "JDK（推荐，包含开发工具）"), Tag = "jdk" });
        _kind.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_dd26c9513fbb2541", "JRE（只运行原版游戏）"), Tag = "jre" });
        _mode.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_f861ebedb8f01f2d", "便携版（ZIP，无需安装）"), Tag = "Portable" });
        _mode.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_ff2d5c38a91d1006", "安装版（MSI，需要手动确认）"), Tag = "System" });
        _arch.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_b3934f553dc7df1d", "64 位（x64）"), Tag = "x64" });
        _arch.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_50a0f7cb5935565b", "32 位（x86）"), Tag = "x86" });
        SelectByTag(_kind, kind == JavaPackageKind.Jre ? "jre" : "jdk");
        SelectByTag(_mode, mode == JavaInstallMode.System ? "System" : "Portable");
        SelectByTag(_arch, arch is "x86" or "x64" ? arch : is64BitSystem ? "x64" : "x86");
        _arch.SelectionChanged += (_, _) => UpdateArchitectureNotice();

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_06ef00172fe9804f", "选择 Java 下载包"), FontSize = 19, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_e4c61060ce6c24e8", "请选择运行环境、安装方式和与系统匹配的架构。下载任务会显示在右上角下载框。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 12) });
        AddChoice(root, XCL2.App.Services.Loc.T("Str_Legacy_cbea77ac164db04e", "包类型"), _kind);
        AddChoice(root, XCL2.App.Services.Loc.T("Str_Legacy_e08b2157bfe3b625", "安装方式"), _mode);
        AddChoice(root, XCL2.App.Services.Loc.T("Str_Legacy_c7fec06c6fc16b22", "架构"), _arch);
        root.Children.Add(_notice);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Padding = new Thickness(14, 7, 14, 7) };
        var confirm = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_fa9ec453efcc099c", "加入右上角下载框"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        confirm.SetResourceReference(Button.StyleProperty, "PrimaryButton");
        cancel.Click += (_, _) => CloseWith(false);
        confirm.Click += (_, _) =>
        {
            if (!_is64BitSystem && Arch == "x64")
            {
                var use64 = MessageBoxDialog.ShowCustomYesNo(
                    XCL2.App.Services.Loc.T("Str_Legacy_f9050cd689aed5e0", "当前 Windows 是 32 位，64 位 Java 可能无法启动或无法正常运行游戏。请选择“继续选择 32 位”，或只有在你确认系统和启动环境支持时才点“我知道我在做什么，继续 64 位”。"),
                    XCL2.App.Services.Loc.T("Str_Legacy_4b2fa36015f5bff5", "Java 架构提醒"), XCL2.App.Services.Loc.T("Str_Legacy_0af99d0567541d77", "继续选择 32 位"), XCL2.App.Services.Loc.T("Str_Legacy_2c8500e6bbbf0ae2", "我知道我在做什么，继续 64 位"), rightIsPrimary: false);
                if (!use64)
                {
                    SelectByTag(_arch, "x86");
                    if (PackageKind == JavaPackageKind.Jre && !MessageBoxDialog.ShowConfirm(JavaPackagePolicy.JreWarning, XCL2.App.Services.Loc.T("Str_Legacy_054c0395b2c07aa8", "建议使用 JDK"))) return;
                    CloseWith(true);
                    return;
                }
            }
            else if (_is64BitSystem && Arch == "x86" && !_performanceNoticeShown)
            {
                _performanceNoticeShown = true;
                MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_194eb0817dc90896", "当前系统支持 64 位。32 位 Java 可能限制内存并造成游戏性能不佳；如果追求高质量游玩，建议选择 64 位。"), XCL2.App.Services.Loc.T("Str_Legacy_f0c1dcc593093516", "Java 性能提示"));
            }
            if (PackageKind == JavaPackageKind.Jre && !MessageBoxDialog.ShowConfirm(JavaPackagePolicy.JreWarning, XCL2.App.Services.Loc.T("Str_Legacy_054c0395b2c07aa8", "建议使用 JDK"))) return;
            CloseWith(true);
        };
        actions.Children.Add(cancel); actions.Children.Add(confirm); root.Children.Add(actions);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 600 };
        UpdateArchitectureNotice();
    }

    private static void AddChoice(Panel root, string label, ComboBox combo)
    {
        var labelText = new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 4) };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        root.Children.Add(labelText);
        combo.MinWidth = 270; root.Children.Add(combo);
    }

    private static void SelectByTag(ComboBox combo, string tag)
    {
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase));
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
    }

    private void UpdateArchitectureNotice()
    {
        if (!_is64BitSystem && Arch == "x64")
        {
            _notice.Text = XCL2.App.Services.Loc.T("Str_Legacy_fc528443a8aa78df", "当前系统是 32 位。64 位 Java 可能无法启动或运行游戏。请选择“改为 32 位”，只有确定系统支持时才继续 64 位。");
            _notice.Foreground = System.Windows.Media.Brushes.DarkOrange;
        }
        else if (_is64BitSystem && Arch == "x86")
        {
            _notice.Text = XCL2.App.Services.Loc.T("Str_Legacy_c1e3090c9beadf34", "当前系统支持 64 位。32 位 Java 可能限制内存并造成游戏性能不佳；追求高质量游玩建议选择 64 位。");
            _notice.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextSecondaryBrush");
        }
        else
        {
            _notice.Text = XCL2.App.Services.Loc.T("Str_Legacy_ed1d5466eb2efbf0", "JRE 适合只运行原版；模组、整合包和编译工具建议使用 JDK。便携版适合大多数情况，安装版会启动官方 MSI 安装程序。");
            _notice.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextSecondaryBrush");
        }
    }
}
