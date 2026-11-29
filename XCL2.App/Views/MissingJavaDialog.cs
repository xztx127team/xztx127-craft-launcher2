using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class MissingJavaDialog : OverlayDialogControl
{
    private readonly CheckBox _suppress = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_ef0ea88a28dbbdc7", "以后不再提示未安装 Java"), Margin = new Thickness(0, 12, 0, 8) };
    private readonly ComboBox _kind = new() { SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 8) };
    private readonly ComboBox _version = new() { Margin = new Thickness(0, 4, 0, 8) };
    public bool SuppressFuturePrompts => _suppress.IsChecked == true;
    public JavaPackageKind PackageKind => _kind.SelectedIndex == 1 ? JavaPackageKind.Jre : JavaPackageKind.Jdk;
    public int MajorVersion => (_version.SelectedItem as ComboBoxItem)?.Tag is int major ? major : 21;

    public MissingJavaDialog(bool foundUnverified = false)
    {
        Width = 540;
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = foundUnverified ? Loc.T("Str_Java_ProbeInconclusive", "已找到 Java 程序，暂时无法确认版本") : Loc.T("Str_Legacy_921ab1b991185626", "尚未检测到可用 Java"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_9f091d3bf146411c", "Java 版 Minecraft 需要 Java。推荐安装 JDK，它包含运行环境及部分模组、安装工具需要的开发组件。基岩版不需要 Java。未勾选不再提示时，每次启动仍会检测。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) });
        _kind.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_d2937d5c15f2c49c", "JDK（推荐，默认）") });
        _kind.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_6dd0cd54493e3a07", "JRE（仅运行环境）") });
        panel.Children.Add(_kind);
        foreach (var item in new[] { (8, "Java 8 · 旧版 Minecraft"), (17, "Java 17 · 1.17–1.20.4"), (21, "Java 21 · 1.20.5–1.21.x"), (25, "Java 25 · 26.1 起") })
            _version.Items.Add(new ComboBoxItem { Tag = item.Item1, Content = item.Item2 });
        _version.SelectedIndex = 2;
        panel.Children.Add(_version);
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_d6d9e09201b7adc9", "下载为便携安装，无需覆盖系统 Java。具体版本以游戏元数据要求为准；发行商未提供的系统／架构组合可能无法下载。"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_suppress);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var later = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_aff755f1aa2a083b", "暂不下载"), Padding = new Thickness(14, 7, 14, 7) };
        var download = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_07c552afdfa71cf4", "下载并登记 Java"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        later.Click += (_, _) => CloseWith(false);
        download.Click += (_, _) =>
        {
            if (PackageKind == JavaPackageKind.Jre && !MessageBoxDialog.ShowConfirm(JavaPackagePolicy.JreWarning, XCL2.App.Services.Loc.T("Str_Legacy_054c0395b2c07aa8", "建议使用 JDK"))) return;
            CloseWith(true);
        };
        actions.Children.Add(later); actions.Children.Add(download); panel.Children.Add(actions);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 600 };
    }
}
