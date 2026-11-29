using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Nested in the launcher's overlay host, only reachable from the Custom choice.</summary>
public sealed class WindowsCompatibilityTargetDialog : OverlayDialogControl
{
    private readonly ComboBox _versions = new() { MinWidth = 260, Margin = new Thickness(0, 12, 0, 12) };
    private readonly TextBlock _warning = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    public WindowsCompatibilityTarget SelectedTarget { get; private set; }

    public WindowsCompatibilityTargetDialog(WindowsCompatibilityTarget current)
    {
        MinWidth = 360; MaxWidth = 560;
        SelectedTarget = WindowsCompatibilityService.NormalizeTarget(current);
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_7f9a7f263c45323b", "自定义 Windows 兼容配置"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_6bcc001a244f4d67", "选择要采用的兼容行为。实际可用的系统功能始终以本机能力为上限。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        foreach (var target in Enum.GetValues<WindowsCompatibilityTarget>())
        {
            var item = new ComboBoxItem { Content = WindowsCompatibilityService.TargetName(target), Tag = target };
            _versions.Items.Add(item);
            if (target == SelectedTarget) _versions.SelectedItem = item;
        }
        _versions.SelectionChanged += (_, _) => UpdateWarning();
        body.Children.Add(_versions);
        _warning.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
        body.Children.Add(_warning);
        body.Children.Add(new TextBlock { Text = WindowsCompatibilityService.RuntimeNotice, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => CloseWith(false);
        var save = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_57c3546be147a1ab", "使用此配置"), Padding = new Thickness(16, 7, 16, 7) };
        save.Click += (_, _) =>
        {
            SelectedTarget = (WindowsCompatibilityTarget)((ComboBoxItem)_versions.SelectedItem).Tag;
            CloseWith(true);
        };
        row.Children.Add(cancel); row.Children.Add(save); body.Children.Add(row);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        UpdateWarning();
    }

    private void UpdateWarning()
    {
        var target = _versions.SelectedItem is ComboBoxItem { Tag: WindowsCompatibilityTarget selected } ? selected : SelectedTarget;
        _warning.Text = WindowsCompatibilityService.IsUntested(target)
            ? WindowsCompatibilityService.UntestedWarning
            : XCL2.App.Services.Loc.T("Str_Legacy_694e9b95f9ffe3d1", "Windows 7 使用软件绘制与旧版输入适配；Windows 8 / 8.1 使用普通兼容层。");
    }
}
