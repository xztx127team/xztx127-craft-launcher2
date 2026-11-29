using System.Windows;
using System.Windows.Controls;

namespace XCL2.App.Views;

/// <summary>No dismiss/skip button; failed downloads keep the gate visible with a retry action.</summary>
internal sealed class LauncherRequiredUpdateDialog : OverlayDialogControl
{
    internal LauncherRequiredUpdateDialog(string tag, string reason, string changelog,
        Func<Task<string>> install, Action exit, Func<Task<bool>> recheck)
    {
        Width = 590;
        MaxWidth = Math.Max(300, (Application.Current.MainWindow?.ActualWidth ?? 760) - 64);
        MaxHeight = Math.Max(260, (Application.Current.MainWindow?.ActualHeight ?? 640) - 64);
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_511529285602d761", "需要更新启动器"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_749fb3d00d0a3733", "{0}\n{1}\n完成安装后才能继续使用启动器。", (tag), (reason)),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        root.Children.Add(new ScrollViewer { MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = changelog, TextWrapping = TextWrapping.Wrap } });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) };
        root.Children.Add(status);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var quit = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_94f6c147bc9714bb", "退出启动器"), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        quit.Click += (_, _) => exit();
        var update = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_6f340c2e81205462", "安装更新"), Padding = new Thickness(12, 7, 12, 7) };
        var refresh = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_159cfcae71383933", "重新检查要求"), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        update.Click += async (_, _) =>
        {
            refresh.IsEnabled = update.IsEnabled = quit.IsEnabled = false;
            status.Text = XCL2.App.Services.Loc.T("Str_Legacy_45e25d7df9576b6f", "正在下载并校验更新…");
            try { status.Text = await install(); }
            catch (Exception ex) { status.Text = XCL2.App.Services.Loc.F("Str_Legacy_26e93c7848fc4c35", "更新未完成，请重试：{0}", (ex.Message)); }
            finally { refresh.IsEnabled = update.IsEnabled = quit.IsEnabled = true; update.Content = XCL2.App.Services.Loc.T("Str_Legacy_c69696f5a13d61c2", "重试安装"); }
        };
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = update.IsEnabled = quit.IsEnabled = false;
            try
            {
                status.Text = XCL2.App.Services.Loc.T("Str_Legacy_fcad65e76a0faf6c", "正在重新检查发布者的更新要求…");
                if (await recheck()) { Close(); return; }
                status.Text = XCL2.App.Services.Loc.T("Str_Legacy_a3f834a84ef1df47", "仍需安装更新，或暂时无法联网确认。可以重试安装或退出。");
            }
            catch (Exception ex) { status.Text = XCL2.App.Services.Loc.F("Str_Legacy_590d036c675d550e", "重新检查失败：{0}", (ex.Message)); }
            finally { refresh.IsEnabled = update.IsEnabled = quit.IsEnabled = true; }
        };
        buttons.Children.Add(refresh); buttons.Children.Add(quit); buttons.Children.Add(update); root.Children.Add(buttons);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
