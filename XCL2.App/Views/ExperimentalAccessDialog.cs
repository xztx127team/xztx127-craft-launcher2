using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class ExperimentalAccessDialog : OverlayDialogControl
{
    private readonly string _featureId;
    private readonly bool _consume;
    private readonly StackPanel _body = new();
    private readonly TextBlock _cycleStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 6) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
    private ExperimentalHumanCheck? _check;
    private ExperimentalAccessWatcher? _watcher;
    private TextBox? _input;
    private string? _visibleCycleId;
    private string? _revealedCycleId;
    private bool _inputFromReveal;
    private bool _closed;
    public string? RevealedPassword { get; private set; }

    public static bool EnsureAccess(string featureId) => TokenGateService.IsUnlocked(featureId) || new ExperimentalAccessDialog(featureId).ShowDialog() == true;

    public ExperimentalAccessDialog(string featureId, bool consume = true)
    {
        _featureId = featureId; _consume = consume;
        MaxWidth = 600; MaxHeight = 650;
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = (consume ? XCL2.App.Services.Loc.T("Str_Legacy_e57778a13b82aa73", "输入密码 · ") : XCL2.App.Services.Loc.T("Str_Legacy_17e8d31d8ad13e4a", "查看密码 · ")) + ExperimentalFeatureCatalog.All.Single(f => f.Id == featureId).Title,
            FontSize = 18, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(_cycleStatus); root.Children.Add(_status); root.Children.Add(_body);
        var cancel = Button(XCL2.App.Services.Loc.T("Str_Common_Back", "返回"), () => CloseWith(false)); cancel.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(cancel);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        OverlayClosed += (_, _) => { _closed = true; _check?.Cancel(); _watcher?.Dispose(); };
        if (consume) ShowEntry(); else StartChallenge();
        _watcher = new ExperimentalAccessWatcher(this, featureId, UpdateStatus, ex =>
        {
            _cycleStatus.Text = XCL2.App.Services.Loc.F("Str_Legacy_d04b9fb8e5a6fc73", "授权状态暂不可用：{0}", (ex.Message));
            if (!_consume) InvalidatePassword(XCL2.App.Services.Loc.T("Str_Legacy_a848dca232dd5b21", "无法核实密码周期，请恢复后重新查看。"));
        });
        if (Application.Current?.MainWindow is { } owner)
            OverlayViewportSizing.Observe(this, owner, available =>
            { Width = Math.Min(600, available.Width); MaxHeight = Math.Min(650, available.Height); });
    }

    private static Button Button(string title, Action click)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(4) };
        button.Click += (_, _) => click(); return button;
    }

    private void UpdateStatus(ExperimentalAccessStatus state)
    {
        if (_closed) return;
        _cycleStatus.Text = ExperimentalAccessWatcher.Describe(state);
        bool changed = _visibleCycleId != null && _visibleCycleId != state.CycleId;
        _visibleCycleId = state.CycleId;
        if (!changed) return;
        if (!_consume) InvalidatePassword(XCL2.App.Services.Loc.T("Str_Legacy_71688549727a5b4c", "临时密钥已刷新，旧密码和本次查看进度已失效。请重新选择查看密码。"));
        else
        {
            if (_inputFromReveal && _input != null) _input.Clear();
            _inputFromReveal = false;
            _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_3a43cfde1edc8e02", "临时密钥周期已更新。请填写当前密码，或输入作者发送的永久密钥。");
        }
    }

    private void ShowEntry()
    {
        _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_ceaf8de69a381ee4", "先输入已有密码或作者签发的永久密钥。临时密码按统一的 24 小时周期刷新，查看和解锁都不会延长本周期；重启启动器会开启新周期，永久密钥不受临时刷新影响。");
        var input = _input = new TextBox { Margin = new Thickness(0, 8, 0, 8), MaxLength = 8192 };
        input.TextChanged += (_, _) => _inputFromReveal = false;
        _body.Children.Add(input);
        var actions = new WrapPanel();
        actions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Ui_Unlock", "解锁"), () =>
        {
            try
            {
                if (TokenGateService.Consume(_featureId, input.Text)) CloseWith(true);
                else _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_802887a2d46b760a", "密码错误、已过期或不匹配此功能；请选择“查看密码”取得本周期密码。永久密钥须由作者审核签发并匹配本设备。");
            }
            catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_3039560f624e64ce", "无法保存解锁状态：{0}", (ex.Message)); }
        }));
        actions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_3e26468c5c7dd1ac", "查看密码…"), () =>
        {
            var reveal = new ExperimentalAccessDialog(_featureId, consume: false);
            if (reveal.ShowDialog() != true) return;
            try
            {
                if (reveal._revealedCycleId != TokenGateService.GetGlobalStatus().CycleId)
                { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_9e2ae17abc3a6b5b", "刚才显示的密码已刷新，请重新查看。"); return; }
                input.Text = reveal.RevealedPassword ?? ""; _inputFromReveal = true; input.Focus();
            }
            catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_f302211585d09a6c", "无法核实密码周期：{0}", (ex.Message)); }
        }));
        _body.Children.Add(actions);
        if (!App.StartupArgs.DebugMode)
        {
            _body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_540d67ed16664f31", "{0}\n可私信作者，或发邮件至 {1}。迷你世界永久密钥只免除密码，阅读确认仍保留。", (ExperimentalKeyRequestPolicy.ReviewNotice), (ExperimentalKeyRequestPolicy.AuthorEmail)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 8) });
            var request = new WrapPanel();
            request.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_72a398b5baccefc7", "复制申请示例"), () =>
            {
                try { Clipboard.SetText(RequestText()); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_0f39f1c854582590", "已复制设备编号、申请功能和示例；请补全用途后自行联系作者，等待审核与回复。"); }
                catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_68bee5e32a81c13c", "复制失败：{0}", (ex.Message)); }
            }));
            request.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_dd60d02bd3274d0f", "打开邮件草稿"), () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(ExperimentalKeyRequestPolicy.BuildMailto(TokenGateService.DeviceId, _featureId)) { UseShellExecute = true });
                    _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_6e0c48c1dcca8d8f", "已请求打开邮件草稿。请检查并自行发送，审核通过后由作者发送密钥。");
                }
                catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_7db74c752f120366", "无法打开邮件应用，请复制申请示例：{0}", (ex.Message)); }
            }));
            _body.Children.Add(request);
        }
    }

    private string RequestText() => ExperimentalKeyRequestPolicy.BuildTemplate(TokenGateService.DeviceId, _featureId);

    private void StartChallenge()
    {
        _check?.Cancel(); _check = null; _body.Children.Clear(); RevealedPassword = null; _revealedCycleId = null;
        try { _visibleCycleId = TokenGateService.GetGlobalStatus().CycleId; }
        catch (Exception ex) { InvalidatePassword(XCL2.App.Services.Loc.F("Str_Legacy_86e2f23b8cf42983", "无法读取当前密钥周期：{0}", (ex.Message))); return; }
        if (App.StartupArgs.DebugMode) { Reveal(); return; }
        var challengeCycle = _visibleCycleId;
        _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_14f35c1129465c55", "仅查看密码需要通过四关小游戏。重复查看仍是本周期的同一个密码，取消不会锁定已经解锁的功能。");
        _check = new ExperimentalHumanCheck(_body, _status, () =>
        {
            if (_closed) return;
            try
            {
                if (challengeCycle != TokenGateService.GetGlobalStatus().CycleId)
                { InvalidatePassword(XCL2.App.Services.Loc.T("Str_Legacy_ec860d21465a6541", "闯关期间密钥周期已更换，请重新查看密码。")); return; }
                _check = null; _body.Children.Clear(); Reveal();
            }
            catch (Exception ex) { InvalidatePassword(XCL2.App.Services.Loc.F("Str_Legacy_f302211585d09a6c", "无法核实密码周期：{0}", (ex.Message))); }
        });
        _check.Start();
    }

    private void InvalidatePassword(string message)
    {
        _check?.Cancel(); _check = null; RevealedPassword = null; _revealedCycleId = null;
        _body.Children.Clear(); _status.Text = message;
        _body.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_805aad154827e3a4", "重新查看密码"), StartChallenge));
    }

    private bool RevealedPasswordIsCurrent()
    {
        try
        {
            if (RevealedPassword != null && _revealedCycleId == TokenGateService.GetGlobalStatus().CycleId) return true;
            InvalidatePassword(XCL2.App.Services.Loc.T("Str_Legacy_a208f3838405d04b", "密码已刷新，请重新查看后再复制或填写。"));
        }
        catch (Exception ex) { InvalidatePassword(XCL2.App.Services.Loc.F("Str_Legacy_f302211585d09a6c", "无法核实密码周期：{0}", (ex.Message))); }
        return false;
    }

    private void Reveal()
    {
        try
        {
            var snapshot = TokenGateService.GetPasswordSnapshot(_featureId);
            RevealedPassword = snapshot.Password; _revealedCycleId = snapshot.CycleId; _visibleCycleId = snapshot.CycleId;
            _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_5974cf395fb66888", "这是当前周期的密码；重复查看不会生成新密码。到期或手动刷新后旧密码失效。");
            var password = new TextBox { Text = RevealedPassword, IsReadOnly = true, FontSize = 20, Margin = new Thickness(0, 8, 0, 8) };
            _body.Children.Add(password);
            _body.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_e90719fb8d41a191", "复制密码"), () =>
            {
                if (!RevealedPasswordIsCurrent()) return;
                try { Clipboard.SetText(RevealedPassword!); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_39a116cb877745f5", "本周期密码已复制。"); }
                catch { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_136926bcf61a24b7", "剪贴板不可用，可选中文字手动复制。"); }
            }));
            _body.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_cd66ad1d0c22db96", "返回填写密码"), () => { if (RevealedPasswordIsCurrent()) CloseWith(true); }));
        }
        catch (Exception ex) { InvalidatePassword(XCL2.App.Services.Loc.F("Str_Legacy_8c5b69eea8367aa7", "无法取得密码：{0}", (ex.Message))); }
    }
}
