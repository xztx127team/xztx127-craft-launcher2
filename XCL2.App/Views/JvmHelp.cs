using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal static class JvmHelp
{
    private sealed record Preset(string Name, string Text, string[] Args);
    private static readonly Preset[] Choices =
    {
        new("软件渲染 · Mesa", "通过启动器使用 CPU 绘制游戏。首次需要下载并校验对应 Java 架构的 Mesa，帧率可能降低。删除 -Dxcl2.softwareRenderer=true 可取消。",
            new[] { "-Dxcl2.softwareRenderer=true", "-Dorg.lwjgl.opengl.Display.allowSoftwareOpenGL=true" }),
        new("兼容旧版 LWJGL", "允许旧版 LWJGL 在只有软件 OpenGL 时继续运行。此选项本身不安装驱动。", new[] { "-Dorg.lwjgl.opengl.Display.allowSoftwareOpenGL=true" }),
        new("UTF-8 编码", "用于日志或配置文件出现乱码的情况。旧整合包如果依赖系统编码，可撤销此项。", new[] { "-Dfile.encoding=UTF-8" }),
        new("优先 IPv4", "双栈网络连接服务器异常时可尝试。只提供 IPv6 的服务器将无法连接。", new[] { "-Djava.net.preferIPv4Stack=true" }),
        new("G1 垃圾收集", "适用于常见的 Java 8 及更新版本。若已有别的垃圾收集器，会先提示冲突。", new[] { "-XX:+UseG1GC", "-XX:MaxGCPauseMillis=200" }),
        new("内存不足时生成堆转储", "便于排查内存不足，可能占用与堆相当的磁盘空间。转储可能含隐私数据，请勿公开分享。", new[] { "-XX:+HeapDumpOnOutOfMemoryError" })
    };

    internal static void Attach(TextBox box, CheckBox? advanced = null)
    {
        var host = box.Parent as Panel;
        var border = box.Parent as Border;
        if (host == null && border == null) return;
        int index = host?.Children.IndexOf(box) ?? 0;
        var row = new DockPanel { Margin = box.Margin };
        if (host != null) host.Children.RemoveAt(index); else border!.Child = null;
        box.Margin = new Thickness(0);
        Grid.SetColumn(row, Grid.GetColumn(box)); Grid.SetRow(row, Grid.GetRow(box));
        Grid.SetColumnSpan(row, Grid.GetColumnSpan(box));
        var ball = new Button { Content = "?", Width = 32, Height = 32, Padding = new Thickness(0), FontSize = 17,
            FontWeight = FontWeights.Bold, Opacity = .78, Margin = new Thickness(8,0,0,0), VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "智能 JVM 参数 · 查看说明与一键填充" };
        ball.SetResourceReference(FrameworkElement.StyleProperty, "FloatingButton");
        System.Windows.Automation.AutomationProperties.SetName(ball,"智能 JVM 参数帮助");
        ball.MouseEnter += (_,_) => ball.Opacity = 1;
        ball.MouseLeave += (_,_) => ball.Opacity = .78;
        DockPanel.SetDock(ball, Dock.Right);
        row.Children.Add(ball); row.Children.Add(box); if (host != null) host.Children.Insert(index,row); else border!.Child = row;
        var menu = new ContextMenu { PlacementTarget = ball, Placement = PlacementMode.Bottom, MaxWidth = 420 };
        var intro = new MenuItem { IsEnabled = false, Header = new TextBlock { MaxWidth = 320, TextWrapping = TextWrapping.Wrap,
            Text = "选择预设追加到当前参数。自定义参数需开启高级模式并保存。内存大小请在内存设置调整。" } };
        menu.Items.Add(intro);
        string? original = null, generated = null;
        bool? previousMode = null;
        var undo = new MenuItem { Header = "撤销上次填充", IsEnabled = false };
        foreach (var choice in Choices)
        {
            var label = new StackPanel { MaxWidth = 320 };
            label.Children.Add(new TextBlock { Text = choice.Name, FontWeight = FontWeights.SemiBold });
            label.Children.Add(new TextBlock { Text = choice.Text, FontSize = 12, Margin = new Thickness(0,3,0,0), TextWrapping = TextWrapping.Wrap });
            var item = new MenuItem { Header = label, ToolTip = string.Join(" ",choice.Args) };
            item.Click += (_,_) => {
                try
                {
                    var next = Merge(box.Text,choice.Args);
                    if (next == box.Text) { ToastService.ShowInfo("已包含该预设。"); return; }
                    original = box.Text; previousMode = advanced?.IsChecked;
                    box.Text = generated = next;
                    if (advanced != null) advanced.IsChecked = true;
                    box.CaretIndex = box.Text.Length;
                    box.Focus();
                    ToastService.ShowInfo(box.IsReadOnly ? "已追加到生成结果，可复制参数。" : "参数已填充，请确认高级模式已开启并保存。");
                }
                catch (Exception error) { ToastService.ShowWarning(error.Message); }
            };
            menu.Items.Add(item);
        }
        undo.Click += (_,_) => {
            if (box.Text != generated || original == null) return;
            box.Text = original;
            if (advanced != null) advanced.IsChecked = previousMode;
            generated = original = null;
        };
        menu.Items.Add(new Separator()); menu.Items.Add(undo);
        menu.Opened += (_,_) => undo.IsEnabled = original != null && box.Text == generated;
        ball.Click += (_,_) => menu.IsOpen = true;
    }

    internal static string Merge(string existing, IEnumerable<string> additions)
    {
        var tokens = LauncherService.SplitArgsRespectingQuotes(existing);
        var result = existing;
        foreach (var arg in additions)
        {
            var key = arg.Split('=')[0] + "=";
            if (tokens.Contains(arg)) continue;
            if (tokens.Any(t => t.StartsWith(key,StringComparison.Ordinal)) ||
                arg == "-XX:+UseG1GC" && tokens.Any(t => t == "-XX:-UseG1GC" ||
                    t.StartsWith("-XX:+Use",StringComparison.Ordinal) && t.EndsWith("GC",StringComparison.Ordinal)))
                throw new InvalidOperationException("已有冲突参数，请先检查 " + arg + "。原内容已保留。");
            result = string.IsNullOrWhiteSpace(result) ? arg : result.TrimEnd() + " " + arg;
        }
        return result;
    }
}
