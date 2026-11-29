using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class DependencySearchPathsDialog : OverlayDialogControl
{
    internal DependencySearchPathsDialog(string versionDirectory)
    {
        Width = 580; MaxHeight = 560;
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_4f093b9b83e10f1a", "本实例的依赖搜索目录"), TextWrapping = TextWrapping.Wrap, FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_ce264c4b4349cf2b", "可添加修改过的版本目录、游戏根目录或实际 libraries / assets / natives 目录，每行一个完整本地路径。检查和实际启动使用同一组目录；不会搬移、扫描整个磁盘或下载文件。所选实例、继承版本、客户端与游戏根目录仍会一起检查。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        string initial = ""; string? loadError = null;
        try { initial = string.Join(Environment.NewLine, VersionDependencyPaths.ReadCustomRoots(versionDirectory)); }
        catch (Exception ex) { loadError = XCL2.App.Services.Loc.F("Str_Legacy_5769fd3724b1078c", "原目录设置无法读取。可重新添加并保存覆盖此设置：{0}", (ex.Message)); }
        var paths = new TextBox { Text = initial, AcceptsReturn = true, Height = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(paths);
        var status = new TextBlock { Text = loadError ?? XCL2.App.Services.Loc.T("Str_Legacy_c5b8cbc9d3d36c7e", "优先使用列表中靠前且校验通过的文件。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        panel.Children.Add(status);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var add = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_2bea0470611ae9ce", "添加目录"), Margin = new Thickness(4), Padding = new Thickness(12, 7, 12, 7) };
        add.Click += (_, _) =>
        {
            var chooser = new CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_2c02e88903f2da1a", "选择实际依赖目录或游戏目录") };
            if (chooser.ShowDialog() == true)
                paths.Text = paths.Text.TrimEnd() + (paths.Text.Trim().Length == 0 ? "" : Environment.NewLine) + chooser.FolderName;
        };
        var save = new Button { Content = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_36f045d65075d775", "保存目录并重新检查"), TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(4), Padding = new Thickness(12, 7, 12, 7) };
        save.Click += (_, _) =>
        {
            try
            {
                VersionDependencyPaths.SaveCustomRoots(versionDirectory, paths.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
                CloseWith(true);
            }
            catch (Exception ex) { status.Text = XCL2.App.Services.Loc.F("Str_Legacy_e1b05a819f173f9c", "未保存：{0}", (ex.Message)); }
        };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Margin = new Thickness(4), Padding = new Thickness(12, 7, 12, 7) };
        cancel.Click += (_, _) => CloseWith(false);
        buttons.Children.Add(add); buttons.Children.Add(cancel); buttons.Children.Add(save); panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (Application.Current?.MainWindow is { } owner) OverlayViewportSizing.Observe(this, owner, viewport =>
        {
            Width = Math.Min(580, viewport.Width); MaxHeight = viewport.Height;
            save.MaxWidth = Math.Max(24, Width - 52);
            add.MaxWidth = Math.Max(24, Width - 52); cancel.MaxWidth = Math.Max(24, Width - 52);
        });
    }
}
