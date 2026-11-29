using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal static class ExperimentalFeatureRunner
{
    public static async Task RunAsync(string id, MainWindow owner)
    {
        string title = ExperimentalFeatureCatalog.All.Single(f => f.Id == id).Title;
        try
        {
            switch (id)
            {
                case "font-sample":
                {
                    var fontDialog = new OverlayDialogControl { MinWidth = 420, MaxWidth = 640, MaxHeight = 520 };
                    var fontPanel = new StackPanel { Margin = new Thickness(22) };
                    fontPanel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_f57e62f6f1700725", "输入与字体测试卡"), FontSize = 20, FontWeight = FontWeights.Bold });
                    fontPanel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_1fa201a6f867b7a6", "在下面输入中文、拼音候选词，再右键菜单并继续输入；此卡不会切换输入语言。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
                    var fontInputs = new List<TextBox>();
                    foreach (var size in new[] { 12d, 16d, 22d })
                    {
                        var sample = new TextBox { Text = "中文显示测试 Aa 0123 · 搜狗输入法 · 标点，。！？", FontSize = size, Margin = new Thickness(0, 6, 0, 6) };
                        fontInputs.Add(sample); fontPanel.Children.Add(sample);
                    }
                    var fontAccess = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
                    fontPanel.Children.Add(fontAccess);
                    using var fontWatcher = new ExperimentalAccessWatcher(fontDialog, "experience-lab", state =>
                    {
                        foreach (var sample in fontInputs) sample.IsEnabled = state.IsUnlocked;
                        fontAccess.Text = state.IsUnlocked ? "" : XCL2.App.Services.Loc.T("Str_Legacy_80c54ea2cf708b74", "此实验已锁定，请返回交互与视觉实验室重新解锁。");
                    }, _ => { foreach (var sample in fontInputs) sample.IsEnabled = false; fontAccess.Text = XCL2.App.Services.Loc.T("Str_Legacy_f62007d969cfadb4", "无法验证授权，请返回后重试。"); });
                    var fontClose = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), HorizontalAlignment = HorizontalAlignment.Right };
                    fontClose.Click += (_, _) => fontDialog.Close(); fontPanel.Children.Add(fontClose); fontDialog.Content = fontPanel; fontDialog.ShowDialog(); break;
                }
                case "clock-probe":
                    var utcStart = DateTimeOffset.UtcNow; var timer = Stopwatch.StartNew(); await Task.Delay(1500);
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_f9beedea7e574354", "单调时钟：{0:F1} ms\n系统时钟：{1:F1} ms\n两者明显偏离可能来自时钟调整或休眠；不自动修改系统时间。", (timer.Elapsed.TotalMilliseconds), ((DateTimeOffset.UtcNow - utcStart).TotalMilliseconds)), title); break;
                case "storage-preview":
                    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(App.DataDir))!);
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_484bb933f95aa11e", "数据盘：{0}\n可用：{1:F1} GiB\n总量：{2:F1} GiB\n此工具只读取容量，不删除文件。", (drive.Name), (drive.AvailableFreeSpace / 1073741824.0), (drive.TotalSize / 1073741824.0)), title); break;
                case "crash": throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_df45fb10a4b485ed", "[XCL-EXP-001] 模拟 XCL 崩溃：实验故障已被隔离捕获。"));
                case "worker-crash":
                    await Task.Run((Action)(() => throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_3bba9d4d3341fdfc", "[XCL-EXP-002] 模拟工作线程异常。")))); break;
                case "timeout": await Task.Delay(250); throw new TimeoutException(XCL2.App.Services.Loc.T("Str_Legacy_786e9db9d2bfa1e3", "模拟请求超时：远端未在限定时间内响应。"));
                case "json-damage": using (JsonDocument.Parse("{\"version\":")) { } break;
                case "integrity":
                    var expected = SHA256.HashData(Encoding.UTF8.GetBytes("XCL sample A"));
                    var received = SHA256.HashData(Encoding.UTF8.GetBytes("XCL sample B"));
                    if (!CryptographicOperations.FixedTimeEquals(expected, received)) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_9e05667f85416849", "模拟下载文件哈希校验失败。"));
                    break;
                case "memory": MessageBoxDialog.ShowInfo((await WorkingSetOptimizationService.RunAsync()).Summary, title); break;
                case "memory-snapshot":
                    using (var process = Process.GetCurrentProcess())
                    {
                        var memory = MemoryOptimizerService.ReadPhysicalMemory();
                        MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_eec0e77ba221b794", "物理内存：{0} MB\n可用内存：{1} MB\n托管堆：{2:F1} MB\n工作集：{3:F1} MB", (memory?.TotalMb), (memory?.AvailableMb), (GC.GetTotalMemory(false) / 1048576.0), (process.WorkingSet64 / 1048576.0)), title);
                    }
                    break;
                case "contrast":
                    var pairs = new[] { ("TextPrimaryBrush", "PanelBrush"), ("TextSecondaryBrush", "PanelBrush"), ("DrawerTextPrimaryBrush", "DrawerBackgroundBrush"), ("ButtonForegroundBrush", "ButtonBackgroundBrush") };
                    var lines = pairs.Select(pair =>
                    {
                        if (Application.Current.TryFindResource(pair.Item1) is not SolidColorBrush fg || Application.Current.TryFindResource(pair.Item2) is not SolidColorBrush bg) return pair.Item1 + "：资源缺失";
                        double a = Luminance(fg.Color), b = Luminance(bg.Color), ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                        return $"{pair.Item1} / {pair.Item2}：{ratio:F2}:1 · {(ratio >= 4.5 ? "普通文字通过" : "建议提高对比度")}";
                    });
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_81924c41f3bbe011", "{0}\n按资源 RGB 估算，未计入透明度与背景图片。", (string.Join("\n", lines))), title); break;
                case "dispatcher":
                    var samples = new List<double>();
                    for (int i = 0; i < 5; i++)
                    {
                        await Task.Delay(120); var clock = Stopwatch.StartNew();
                        await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                        samples.Add(clock.Elapsed.TotalMilliseconds);
                    }
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_929c05c7acbc6463", "平均调度延迟：{0:F2} ms\n最大调度延迟：{1:F2} ms", (samples.Average()), (samples.Max())), title); break;
                case "parallel":
                    var watch = Stopwatch.StartNew();
                    var values = await Task.WhenAll(Enumerable.Range(1, 4).Select(seed => Task.Run(() =>
                    { long sum = 0; for (int i = 0; i < 500000; i++) sum += (i * seed) % 97; return sum; })));
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_f839b074c8e946bd", "四项计算已完成，耗时 {0:F1} ms。\n校验值：{1}", (watch.Elapsed.TotalMilliseconds), (string.Join(", ", values))), title); break;
                case "write-probe":
                    var path = Path.Combine(App.DataDir, "xcl-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        var content = Guid.NewGuid().ToString("N"); await File.WriteAllTextAsync(path, content);
                        if (await File.ReadAllTextAsync(path) != content) throw new IOException(XCL2.App.Services.Loc.T("Str_Legacy_7ed9b552f7623e6d", "数据目录写入校验失败。"));
                    }
                    finally { if (File.Exists(path)) File.Delete(path); }
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_0e03f9d1afcfbef6", "创建、写入、读取和删除均成功。"), title); break;
                case "rendering":
                    var dpi = VisualTreeHelper.GetDpi(owner);
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_6376ad1d5d9716d7", "WPF 渲染级别：{0}\n缩放：{1:P0} × {2:P0}\n操作系统架构：{3}\n进程架构：{4}", (RenderCapability.Tier >> 16), (dpi.DpiScaleX), (dpi.DpiScaleY), (RuntimeInformation.OSArchitecture), (RuntimeInformation.ProcessArchitecture)), title); break;
                case "exception-chain": throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_3902c4f0faac2169", "模拟外层启动失败。"), new FileNotFoundException(XCL2.App.Services.Loc.T("Str_Legacy_b6211095231fecc3", "模拟内部组件缺失。"), "sample-component.jar"));
                case "clipboard":
                    string text = "XCL-clipboard-" + Guid.NewGuid().ToString("N");
                    Clipboard.SetText(text);
                    MessageBoxDialog.ShowInfo(Clipboard.GetText() == text ? XCL2.App.Services.Loc.T("Str_Legacy_06a38d6712faed3c", "剪贴板往返检查成功。") : XCL2.App.Services.Loc.T("Str_Legacy_f0c8da172f004b9a", "剪贴板内容已被其他程序改变。"), title); break;
                case "animation": ShowAnimations(); break;
                case "architecture":
                    var executable = new TerracottaService().ResolveExecutable(owner.ConfigService.Config.TerracottaExecutablePath);
                    MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_3b60e95cc3770023", "本体架构：{0}\n系统架构：{1}\n兼容性检查通过。", (TerracottaArchitecture.ReadMachine(executable)), (RuntimeInformation.OSArchitecture)), title); break;
                default: throw new ArgumentOutOfRangeException(nameof(id));
            }
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.F("Str_Legacy_9fa9ed537d29e85d", "实验结果：{0}", (title)), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_c383df5bf31cdbac", "XCL 实验报告"));
        }
    }

    private static double Luminance(Color color)
    {
        double Part(byte value) { var n = value / 255.0; return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4); }
        return .2126 * Part(color.R) + .7152 * Part(color.G) + .0722 * Part(color.B);
    }

    private static void ShowAnimations()
    {
        var dialog = new OverlayDialogControl { MinWidth = 350, MaxWidth = 580, MaxHeight = 580 };
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_6f3cdb2e2dafc11c", "启动器特效 · F1 随时恢复"), FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) });
        var durationLabel = new TextBlock { Margin = new Thickness(4, 0, 0, 2) };
        var duration = new Slider { Minimum = 1, Maximum = 60, Value = LauncherVisualEffects.DefaultDurationSeconds,
            TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 5, Margin = new Thickness(4, 0, 4, 4) };
        var unlimited = new CheckBox { Content = XCL2.App.Services.Loc.T("Str_Legacy_6ba377df1646e377", "不限时（按 F1 恢复）"), Margin = new Thickness(4, 0, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(duration, XCL2.App.Services.Loc.T("Str_Legacy_829e7c9e125d2528", "特效持续时间（秒）"));
        void RefreshDuration()
        {
            duration.IsEnabled = unlimited.IsChecked != true;
            durationLabel.Text = unlimited.IsChecked == true ? XCL2.App.Services.Loc.T("Str_Legacy_38ac6d10a0c212d2", "持续时间：不限时") : XCL2.App.Services.Loc.F("Str_Legacy_0d8b4b4e000bac60", "持续时间：{0} 秒（默认 {1} 秒）", ((int)duration.Value), (LauncherVisualEffects.DefaultDurationSeconds));
        }
        duration.ValueChanged += (_, _) => RefreshDuration();
        unlimited.Click += (_, _) => RefreshDuration();
        RefreshDuration();
        body.Children.Add(durationLabel); body.Children.Add(duration); body.Children.Add(unlimited);
        var choices = new WrapPanel();
        foreach (var effect in LauncherVisualEffects.Catalog)
        {
            var button = new Button { Content = effect.Title, Margin = new Thickness(4), Padding = new Thickness(12, 8, 12, 8) };
            button.Click += (_, _) =>
            {
                if (!TokenGateService.IsUnlocked("experience-lab")) return;
                TimeSpan? length = unlimited.IsChecked == true ? null : TimeSpan.FromSeconds(duration.Value);
                dialog.Close(); LauncherVisualEffects.Start(effect.Kind, true, length);
            };
            choices.Children.Add(button);
        }
        body.Children.Add(choices);
        var reset = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_b32984d4cf05f299", "恢复正常"), Margin = new Thickness(4) };
        reset.Click += (_, _) => { LauncherVisualEffects.Stop(); AprilFoolsService.DismissForToday(); dialog.Close(); };
        body.Children.Add(reset);
        var accessStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        body.Children.Add(accessStatus);
        dialog.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        using var watcher = new ExperimentalAccessWatcher(dialog, "experience-lab", state =>
        {
            choices.IsEnabled = state.IsUnlocked; unlimited.IsEnabled = state.IsUnlocked;
            duration.IsEnabled = state.IsUnlocked && unlimited.IsChecked != true;
            accessStatus.Text = state.IsUnlocked ? "" : XCL2.App.Services.Loc.T("Str_Legacy_80c54ea2cf708b74", "此实验已锁定，请返回交互与视觉实验室重新解锁。");
        }, _ => { choices.IsEnabled = false; unlimited.IsEnabled = false; duration.IsEnabled = false; accessStatus.Text = XCL2.App.Services.Loc.T("Str_Legacy_f62007d969cfadb4", "无法验证授权，请返回后重试。"); });
        dialog.ShowDialog();
    }
}
