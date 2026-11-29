using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class ModCompatibilityPreviewDialog : OverlayDialogControl
{
    public bool OpenUpdateCheckRequested { get; private set; }
    public ModCompatibilityPreviewDialog(MainWindow owner, ModCompatibilityReport report)
    {
        Width = 620; MaxWidth = Math.Max(360, owner.ActualWidth - 80);
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_eb08463526680429", "模组兼容性预览"), FontSize = 18, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_f7268b2309555a3d", "Minecraft {0} · {1}\n已启用 {2} 个文件，识别到 {3} 个文件的元数据。", (report.MinecraftVersion), (report.Loader), (report.EnabledCount), (report.RecognizedCount)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        var rows = new StackPanel();
        if (report.Issues.Count == 0) rows.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_5bcb686da7fb53d8", "本地元数据中没有发现已支持检查范围内的问题。"), TextWrapping = TextWrapping.Wrap });
        foreach (var issue in report.Issues.Take(200))
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            row.Children.Add(new TextBlock { Text = issue.ModName + " · " + issue.Kind, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new TextBlock { Text = issue.Detail, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) }); rows.Children.Add(row);
        }
        if (report.Issues.Count > 200) rows.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_80f8528be2fe4a1c", "另有 {0} 项，建议分批整理后重新检查。", (report.Issues.Count - 200)), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new ScrollViewer { Content = rows, MaxHeight = Math.Clamp(owner.ActualHeight - 390, 100, 280), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_e1a7d29de5fa503e", "只读取本地文件，不安装、启用或修改模组。支持 Fabric / Quilt / Forge / NeoForge 的常见声明；复杂版本范围、依赖版本匹配、运行期冲突仍需加载器验证。"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) });
        var declarationText = new TextBox { Text = report.Declarations.Count == 0 ? "没有读取到依赖声明。" : string.Join("\n", report.Declarations.Take(300)), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(new Expander { Header = XCL2.App.Services.Loc.T("Str_Legacy_608679923ec0fb61", "查看原始依赖范围"), Content = declarationText });
        var online = new CheckBox { Content = XCL2.App.Services.Loc.T("Str_Legacy_a334ae90974e49fc", "允许在此页面手动联网检查模组更新"), IsChecked = owner.ConfigService.Config.AllowManualModUpdateNetworkChecks, Margin = new Thickness(0, 12, 0, 0) };
        var networkHint = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_735f10de4e716f20", "只在点击“检查更新”后访问 Modrinth；不改变已有模组自动更新提醒设置。"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
        body.Children.Add(new Expander { Header = XCL2.App.Services.Loc.T("Str_Legacy_85374fa1584805e9", "联网检查设置"), Margin = new Thickness(0, 12, 0, 0), Content = new StackPanel { Children = { online, networkHint } } });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var update = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_1ea82bf6bacd126c", "检查更新"), MinWidth = 96, IsEnabled = online.IsChecked == true, Margin = new Thickness(0, 0, 8, 0) };
        update.SetResourceReference(StyleProperty, "SecondaryButton");
        online.Click += (_, _) =>
        {
            var old = owner.ConfigService.Config.AllowManualModUpdateNetworkChecks;
            try { owner.ConfigService.Config.AllowManualModUpdateNetworkChecks = online.IsChecked == true; owner.ConfigService.Save(); update.IsEnabled = online.IsChecked == true; }
            catch (Exception ex) { owner.ConfigService.Config.AllowManualModUpdateNetworkChecks = old; online.IsChecked = old; ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_a523b678fcbae3c9", "联网设置未保存：{0}", (ex.Message))); }
        };
        update.Click += (_, _) => { OpenUpdateCheckRequested = true; Close(); };
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), MinWidth = 72 }; close.SetResourceReference(StyleProperty, "SecondaryButton"); close.Click += (_, _) => Close();
        actions.Children.Add(update); actions.Children.Add(close); body.Children.Add(actions);
        Content = new ScrollViewer { Content = body, MaxHeight = Math.Max(250, owner.ActualHeight - 100), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}
