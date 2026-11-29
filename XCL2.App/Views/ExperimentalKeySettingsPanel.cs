using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Immediate key actions are independent from saving the ordinary settings form.</summary>
internal sealed class ExperimentalKeySettingsPanel : UserControl
{
    private readonly TextBlock _cycle = Label();
    private readonly TextBlock _remaining = Label();
    private readonly TextBlock _grants = Label();
    private readonly TextBlock _feedback = Label();
    private readonly Button _rotate;
    private readonly DispatcherTimer _timer;
    private ExperimentalKeyCycleStatus? _snapshot;
    private DateTimeOffset _lastRead;
    private bool _subscribed;
    private bool _refreshing;

    public ExperimentalKeySettingsPanel()
    {
        var body = new StackPanel();
        body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_40bbccad618dbdcc", "每个功能使用独立的随机临时密钥，同一周期内保持不变。仅在满 24 小时、重启启动器，或点击下面的刷新按钮时统一更换。保存普通设置不会刷新密钥。")));
        var status = new StackPanel { Margin = new Thickness(0, 8, 0, 10) };
        status.Children.Add(_cycle); status.Children.Add(_remaining); status.Children.Add(_grants);
        body.Children.Add(status);
        var actions = new WrapPanel();
        _rotate = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_862a037c8667e54b", "刷新全局临时密钥"));
        _rotate.Click += Rotate;
        actions.Children.Add(_rotate);
        var request = ActionButton(XCL2.App.Services.Loc.T("Str_Legacy_7d041a07755e6951", "联系作者申请永久密钥"));
        request.Click += (_, _) =>
        {
            try { new ExperimentalPermanentKeyRequestDialog().ShowDialog(); }
            catch (Exception ex) { MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_145be0230047cc90", "无法打开申请界面：{0}", (ex.Message))); }
        };
        actions.Children.Add(request);
        body.Children.Add(actions);
        body.Children.Add(_feedback);
        body.Children.Add(Label(ExperimentalKeyRequestPolicy.ReviewNotice));
        if (App.StartupArgs.DebugMode)
            body.Children.Add(Label(XCL2.App.Services.Loc.T("Str_Legacy_4eda658f93a0a862", "当前为 --debug 启动：实验功能直接开放；临时密钥的周期规则仍会正常维护。")));
        Content = body;
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded) Start(); else Stop(); };
    }

    private void Start()
    {
        if (!IsVisible || !IsLoaded || _subscribed) return;
        TokenGateService.Changed += OnKeysChanged;
        _subscribed = true;
        RefreshStatus();
        _timer.Start();
    }

    private void Stop()
    {
        _timer.Stop();
        if (_subscribed) TokenGateService.Changed -= OnKeysChanged;
        _subscribed = false;
    }

    private void OnKeysChanged()
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() => { if (_subscribed) RefreshStatus(); }));
    }

    private void Tick()
    {
        if (!IsVisible) return;
        var now = DateTimeOffset.UtcNow;
        if (now - _lastRead >= TimeSpan.FromSeconds(10) || now < _lastRead)
            RefreshStatus();
        else UpdateRemaining(now);
    }

    private void RefreshStatus()
    {
        _lastRead = DateTimeOffset.UtcNow;
        try
        {
            _snapshot = TokenGateService.GetGlobalStatus();
            _cycle.Text = XCL2.App.Services.Loc.F("Str_Legacy_56e7ef26b11745af", "本轮开始：{0:yyyy-MM-dd HH:mm:ss}\n到期时间：{1:yyyy-MM-dd HH:mm:ss}", (_snapshot.StartedAt.ToLocalTime()), (_snapshot.ExpiresAt.ToLocalTime()));
            _grants.Text = XCL2.App.Services.Loc.F("Str_Legacy_13e9c77ee8947957", "已解锁：临时 {0} 项 · 永久 {1} 项", (_snapshot.TemporaryUnlockedCount), (_snapshot.PermanentUnlockedCount));
            UpdateRemaining(_lastRead);
        }
        catch (Exception ex)
        {
            _snapshot = null;
            _cycle.Text = XCL2.App.Services.Loc.T("Str_Legacy_b15456a6d2bff876", "无法读取或保存当前密钥周期。");
            _remaining.Text = XCL2.App.Services.Loc.T("Str_Legacy_ba1c9d480417b142", "临时功能保持锁定，请检查数据目录是否可写后重试。");
            // Keep transient read failures in the status area, so a later successful refresh
            // replaces them without erasing the result of the user's last explicit action.
            _grants.Text = XCL2.App.Services.Loc.F("Str_Legacy_65224d5cc813e39c", "密钥状态读取失败：{0}", (ex.Message));
        }
    }

    private void UpdateRemaining(DateTimeOffset now)
    {
        if (_snapshot == null) return;
        var left = _snapshot.ExpiresAt - now;
        _remaining.Text = left <= TimeSpan.Zero ? XCL2.App.Services.Loc.T("Str_Legacy_c595375a1abec0c5", "本轮已到期，正在刷新临时密钥…")
            : XCL2.App.Services.Loc.F("Str_Legacy_aa46aa8a3daab6c3", "距离自动刷新：{0:00}:{1:00}:{2:00}", ((int)left.TotalHours), (left.Minutes), (left.Seconds));
    }

    private void Rotate(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _refreshing = true;
        _rotate.IsEnabled = false;
        try
        {
            if (!MessageBoxDialog.ShowDangerConfirm(
                    XCL2.App.Services.Loc.T("Str_Legacy_83f57cf7092c5174", "将立即更换所有功能的临时密钥，并开始新的 24 小时周期。\n\n当前临时解锁会失效，已打开的实验工具会重新检查授权；永久密钥授权会保留。普通设置不受影响。"),
                    XCL2.App.Services.Loc.T("Str_Legacy_862a037c8667e54b", "刷新全局临时密钥"), XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), XCL2.App.Services.Loc.T("Str_Legacy_6f3422008a5644ea", "刷新并锁定临时功能"))) return;
            var status = TokenGateService.RotateTemporaryKeys();
            _feedback.Text = XCL2.App.Services.Loc.F("Str_Legacy_9fa84797a59e6495", "全局临时密钥已刷新。新周期至 {0:MM-dd HH:mm:ss}，永久授权已保留。", (status.ExpiresAt.ToLocalTime()));
            RefreshStatus();
        }
        catch (Exception ex)
        {
            _feedback.Text = XCL2.App.Services.Loc.F("Str_Legacy_ca950c8ae1385b5a", "刷新未成功，未确认的新周期不会生效：{0}", (ex.Message));
        }
        finally { _refreshing = false; _rotate.IsEnabled = true; }
    }

    private static TextBlock Label(string text = "") => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) };
    private static Button ActionButton(string title) => new()
    { Content = title, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 8) };
}
