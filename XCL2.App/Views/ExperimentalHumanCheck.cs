using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace XCL2.App.Views;

/// <summary>查看实验性功能密码前的本地人机验证：四道小关卡，全部通过才回调 onPassed。</summary>
internal sealed class ExperimentalHumanCheck
{
    private const int LevelCount = 4;
    private readonly Random _random = new();
    private readonly StackPanel _host;
    private readonly TextBlock _status;
    private readonly Action _onPassed;
    private DispatcherTimer? _timer;
    private int _level;
    private bool _done;

    public ExperimentalHumanCheck(StackPanel host, TextBlock status, Action onPassed)
    { _host = host; _status = status; _onPassed = onPassed; }

    public void Start() { _done = false; _level = 0; Render(); }
    public void Cancel() { _done = true; StopTimer(); }

    private void StopTimer() { if (_timer != null) { _timer.Stop(); _timer = null; } }

    private void Render()
    {
        if (_done) return;
        StopTimer(); _host.Children.Clear();
        _host.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_4a1db32d0636b112", "人机验证 · 第 {0} / {1} 关", (_level + 1), (LevelCount)), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
        switch (_level)
        {
            case 0: OrderLevel(); break;
            case 1: MathLevel(); break;
            case 2: SliderLevel(); break;
            default: ReactionLevel(); break;
        }
    }

    private void Pass()
    {
        if (_done) return;
        if (++_level >= LevelCount) { _done = true; StopTimer(); _onPassed(); return; }
        _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_d8fc8f5a2f1af148", "通过！进入下一关。"); Render();
    }

    private void Fail(string message) { if (_done) return; _status.Text = message; Render(); }

    private static Button Btn(string text, Action click, double minWidth = 0)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(4), MinWidth = minWidth };
        b.Click += (_, _) => click(); return b;
    }

    // 第 1 关：按 1→5 的顺序点击打乱的按钮
    private void OrderLevel()
    {
        _host.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_446bf4ae3eafe46a", "请按 1 → 5 的顺序依次点击数字。"), Margin = new Thickness(0, 0, 0, 6) });
        var next = 1; var panel = new WrapPanel();
        foreach (var n in Enumerable.Range(1, 5).OrderBy(_ => _random.Next()))
        {
            var number = n; Button? button = null;
            button = Btn(number.ToString(), () =>
            {
                if (number != next) { Fail(XCL2.App.Services.Loc.T("Str_Legacy_056ed89808302d6f", "顺序错了，重新来过。")); return; }
                button!.IsEnabled = false; next++;
                if (next > 5) Pass();
            }, 44);
            panel.Children.Add(button);
        }
        _host.Children.Add(panel);
    }

    // 第 2 关：简单算术
    private void MathLevel()
    {
        int a = _random.Next(3, 10), b = _random.Next(2, 9), c = _random.Next(2, 9), answer = a + b * c;
        _host.Children.Add(new TextBlock { Text = $"{a} + {b} × {c} = ?", FontSize = 20, Margin = new Thickness(0, 0, 0, 6) });
        var input = new TextBox { MaxLength = 4, Padding = new Thickness(8), Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        void Submit() { if (int.TryParse(input.Text.Trim(), out var v) && v == answer) Pass(); else Fail(XCL2.App.Services.Loc.T("Str_Legacy_bed7bebf13e49047", "答案不对，换一道题。")); }
        input.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Submit(); } };
        _host.Children.Add(input); _host.Children.Add(Btn(XCL2.App.Services.Loc.T("Str_Legacy_d3778f951012679c", "提交"), Submit));
        input.Loaded += (_, _) => input.Focus();
    }

    // 第 3 关：把滑块对准目标值
    private void SliderLevel()
    {
        int target = _random.Next(15, 86);
        _host.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_98b33f886c5fd930", "把滑块拖到 {0}（允许误差 ±3），然后点确认。", (target)), Margin = new Thickness(0, 0, 0, 6) });
        var value = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_851312d1ffd6e549", "当前：0"), Margin = new Thickness(0, 4, 0, 0) };
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 0, SmallChange = 1, LargeChange = 5, MinWidth = 260 };
        slider.ValueChanged += (_, _) => value.Text = XCL2.App.Services.Loc.F("Str_Legacy_72021854295d6e62", "当前：{0}", ((int)Math.Round(slider.Value)));
        _host.Children.Add(slider); _host.Children.Add(value);
        _host.Children.Add(Btn(XCL2.App.Services.Loc.T("Str_Status_Confirm", "确认"), () =>
        {
            if (Math.Abs(Math.Round(slider.Value) - target) <= 3) Pass(); else Fail(XCL2.App.Services.Loc.T("Str_Legacy_2aa892a4cfea56ec", "没对准，重新来一次。"));
        }));
    }

    // 第 4 关：等按钮变绿后再点（过早或过晚都算失败）
    private void ReactionLevel()
    {
        _host.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_19e4ae58ced9622b", "按钮变绿后立刻点击；变绿之前点击或超过 2 秒都会失败。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        var green = false; var armed = DateTime.MinValue;
        var button = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_729fdebb849b7164", "等待……"), Padding = new Thickness(12, 14, 12, 14), Margin = new Thickness(4), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) =>
        {
            if (_done) return;
            if (!green) { Fail(XCL2.App.Services.Loc.T("Str_Legacy_581cc15b8b494464", "太早了，等它变绿。")); return; }
            if ((DateTime.UtcNow - armed).TotalSeconds > 2) { Fail(XCL2.App.Services.Loc.T("Str_Legacy_8b857b3d259f3002", "太慢了，重来。")); return; }
            Pass();
        };
        _host.Children.Add(button);
        var wait = TimeSpan.FromMilliseconds(_random.Next(1200, 3200));
        var timer = new DispatcherTimer { Interval = wait };
        _timer = timer;
        timer.Tick += (_, _) =>
        {
            if (_done || !ReferenceEquals(_timer, timer)) return;
            if (green) { StopTimer(); Fail(XCL2.App.Services.Loc.T("Str_Legacy_8b857b3d259f3002", "太慢了，重来。")); return; }
            green = true; armed = DateTime.UtcNow; button.Content = XCL2.App.Services.Loc.T("Str_Legacy_eb76cf87851b2396", "现在点！");
            // The same pair that renders success text on a panel remains readable when reversed.
            // Local values also keep this ready state visible while the pointer is already over it.
            button.SetResourceReference(Control.BackgroundProperty, "SuccessTextBrush");
            button.SetResourceReference(Control.BorderBrushProperty, "SuccessTextBrush");
            button.SetResourceReference(Control.ForegroundProperty, "PanelBrush");
            timer.Interval = TimeSpan.FromSeconds(2.2);
        };
        timer.Start();
    }
}
