using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class MigrationValidationDialog : OverlayDialogControl, IOverlayDialogDismissGuard, IOverlayHostCloseGuard
{
    private readonly MigrationTestWorldPlan _plan;
    private readonly Func<MigrationValidationLaunchRequest, CancellationToken, Task<GameProcessInfo?>> _launch;
    private readonly CancellationTokenSource _stop;
    private readonly MigrationValidationState _state = new();
    private readonly MigrationValidationEvidence _evidence = new();
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 6) };
    private readonly TextBlock _localEvidence = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly CheckBox _manualEntry = new() { Content = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_7052b55d66f9978f", "此版本未识别到进入标记；我确认已进入上方 TEST 世界（已有本次会话日志）"), TextWrapping = TextWrapping.Wrap }, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 8) };
    private readonly CheckBox _seedChecked = new() { Content = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_4d2a858631296c75", "我已在游戏中用 /seed 核对，种子与上方随机种子一致"), TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button _cancelLaunch = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_a2dcc86f83fad09d", "取消测试启动"), Visibility = Visibility.Collapsed };
    private readonly Button _start = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_877a260cf13a12ff", "启动迁移验证") };
    private readonly Button _normal = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_7da3fc7ef3afc435", "我已进入 TEST 世界，画面与操作正常"), IsEnabled = false };
    private readonly Button _abnormal = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_4415da2f394a13b1", "画面或运行异常，未通过") , IsEnabled = false };
    private readonly Button _finishClose = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_9f2a41da3d4bda4d", "关闭测试游戏并完成"), Visibility = Visibility.Collapsed };
    private readonly Button _finishKeep = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_78ab74de5f148032", "保持测试游戏运行"), Visibility = Visibility.Collapsed };
    private readonly Button _dismiss = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_790f8ba8d5326ab7", "暂不验证") };
    private GameProcessInfo? _session;
    private DateTimeOffset _sessionStarted;
    private string? _report;
    private bool _busy, _polling, _closed, _closeAfterApproval, _launchCancellationRequested;
    public bool IsHostCloseBlocked => _busy;
    private MigrationValidationResult _result = new(MigrationValidationStatus.Skipped, null, false, XCL2.App.Services.Loc.T("Str_Legacy_e10c9c4aa709d7d1", "迁移已完成，游戏尚未验证。"));

    public static async Task<MigrationValidationResult> ShowAsync(MainWindow owner, MigrationValidationRequest request,
        Func<MigrationValidationLaunchRequest, CancellationToken, Task<GameProcessInfo?>> launch, CancellationToken ct = default, bool autoStart = false)
    {
        ct.ThrowIfCancellationRequested();
        var plan = await Task.Run(() => MigrationTestWorldGenerator.Prepare(request), ct);
        ct.ThrowIfCancellationRequested();
        var dialog = new MigrationValidationDialog(owner, plan, launch, ct, autoStart);
        await OverlayDialogService.ShowModalAsync(dialog);
        return dialog._result;
    }

    private MigrationValidationDialog(MainWindow owner, MigrationTestWorldPlan plan,
        Func<MigrationValidationLaunchRequest, CancellationToken, Task<GameProcessInfo?>> launch, CancellationToken ct, bool autoStart)
    {
        _plan = plan; _launch = launch; _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Width = 700; MaxWidth = Math.Max(280, owner.ActualWidth - 60);
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_07e20fce30073c14", "迁移后的游戏验证"), FontSize = 22, FontWeight = FontWeights.SemiBold });
        AddText(body, XCL2.App.Services.Loc.T("Str_Legacy_e67753c2f2d83fdb", "可选择现在启动。测试使用独立 JVM 进程，防止内嵌 JVM 退出影响启动器。进程启动、进入世界日志和人工画面检查分别记录；只有最后确认正常才通过。"));
        var instructions = new TextBox { Text = plan.Instructions, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 8) };
        body.Children.Add(instructions);
        var copy = new WrapPanel();
        AddButton(copy, XCL2.App.Services.Loc.T("Str_Legacy_bea7ce35bcbf27ff", "复制 TEST 名称"), () => Copy(plan.WorldName));
        AddButton(copy, XCL2.App.Services.Loc.T("Str_Legacy_a9e95897bd7cba68", "复制随机种子"), () => Copy(plan.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        body.Children.Add(copy);
        AddText(body, XCL2.App.Services.Loc.T("Str_Legacy_a930d82d2fd18e35", "首次新世界由游戏自身创建；当前不存在跨版本创建世界的通用启动参数。按上方名称与种子创建，不要选择原有存档。日志和存档证据就绪后，正常确认按钮才会启用。"));
        body.Children.Add(_status); body.Children.Add(_localEvidence); body.Children.Add(_log); body.Children.Add(_manualEntry); body.Children.Add(_seedChecked);
        var actions = new WrapPanel();
        foreach (var button in new[] { _start, _cancelLaunch, _normal, _abnormal, _finishClose, _finishKeep, _dismiss })
        {
            StyleButton(button); button.MaxWidth = Math.Max(120, Math.Min(660, MaxWidth - 40));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
            button.ContentTemplate = new DataTemplate { VisualTree = text };
            actions.Children.Add(button);
        }
        if (!string.IsNullOrWhiteSpace(plan.Target.RollbackDescription)) AddText(body, XCL2.App.Services.Loc.F("Str_Legacy_3acce74d10810ecf", "回滚提示：{0}", (plan.Target.RollbackDescription)));
        _manualEntry.Checked += async (_, _) => await PollAsync();
        _manualEntry.Unchecked += async (_, _) => await PollAsync();
        _cancelLaunch.Click += (_, _) => CancelPendingLaunch();
        _start.Click += async (_, _) => await LaunchAsync();
        _normal.Click += async (_, _) => await ConfirmNormalAsync();
        _abnormal.Click += (_, _) => { _state.ObserveFailure("你确认画面或运行异常，验证未通过。"); SaveReport(); Refresh(); };
        _finishClose.Click += async (_, _) => await FinishAsync(keepRunning: false);
        _finishKeep.Click += async (_, _) => await FinishAsync(keepRunning: true);
        _dismiss.Click += (_, _) => RequestDismiss();
        var layout = new Grid { MaxHeight = Math.Max(180, owner.ActualHeight - 90) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var footer = new Border { Child = actions, Padding = new Thickness(20, 8, 20, 12) };
        Grid.SetRow(footer, 1); layout.Children.Add(footer); Content = layout;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await PollAsync();
        OverlayClosed += (_, _) =>
        {
            _closed = true; _timer.Stop(); _stop.Cancel();
            if (_session != null) _session.OutputReceived -= OnOutput;
            _stop.Dispose();
        };
        var autoLaunchStarted = false;
        Loaded += async (_, _) =>
        {
            if (!autoStart || autoLaunchStarted || _closed) return;
            autoLaunchStarted = true;
            await LaunchAsync();
        };
        Refresh();
    }
    private static void AddText(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) });
    private static void StyleButton(Button button)
    { button.SetResourceReference(StyleProperty, "CompactActionButton"); button.Padding = new Thickness(10, 6, 10, 6); button.Margin = new Thickness(0, 0, 7, 6); button.MinHeight = 32; }
    private static void AddButton(Panel panel, string title, Action action)
    { var button = new Button { Content = title }; StyleButton(button); button.Click += (_, _) => action(); panel.Children.Add(button); }
    private void Copy(string value) { try { Clipboard.SetText(value); } catch (Exception ex) { _localEvidence.Text = XCL2.App.Services.Loc.F("Str_Legacy_68bee5e32a81c13c", "复制失败：{0}", (ex.Message)); } }
    private void OnOutput(string line) => _evidence.ObserveOutput(line);

    private async Task LaunchAsync()
    {
        if (_busy || _state.Snapshot.Phase != MigrationValidationPhase.Ready) return;
        _busy = true; _state.BeginLaunch(); Refresh();
        try
        {
            // null here means manual creation; the bridge must suppress the normal default-world setting.
            _session = await _launch(new(_plan.Target, null, _plan.QuickPlayLogPath), _stop.Token);
            if (_session == null) { _state.Skip(); _result = new(MigrationValidationStatus.Skipped, _report, false, "未创建游戏测试会话。"); return; }
            _sessionStarted = new DateTimeOffset(_session.StartedAt);
            _session.OutputReceived += OnOutput;
            foreach (var line in _session.GetOutputSnapshot().Split('\n')) _evidence.ObserveOutput(line);
            _state.SessionStarted();
            if (_stop.IsCancellationRequested) _state.Skip();
            _timer.Start(); _ = ObserveSessionExitAsync(_session);
        }
        catch (OperationCanceledException) { _state.Skip(); }
        catch (Exception ex) { _state.ObserveFailure("游戏启动失败：" + ex.Message); }
        finally { _busy = false; SaveReport(); Refresh(); }
        await PollAsync();
    }
    private async Task ObserveSessionExitAsync(GameProcessInfo session)
    {
        try
        {
            var code = await session.ExitTask.ConfigureAwait(false);
            await session.WaitForOutputDrainAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                if (_evidence.Failure is { } fatal) _state.ObserveFailure(fatal);
                else _state.SessionExited(code, _closeAfterApproval);
                SaveReport(); Refresh();
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => { if (_closed) return; _state.ObserveFailure("测试会话状态无法确认：" + ex.Message); SaveReport(); Refresh(); });
        }
    }
    private async Task PollAsync()
    {
        if (_closed || _polling || _session == null) return;
        _polling = true;
        try
        {
            if (_evidence.Failure is { } fatal) _state.ObserveFailure(fatal);
            else if (_session.HasExited) _state.SessionExited(_session.ExitCode, _closeAfterApproval);
            if (_state.Snapshot.Phase is MigrationValidationPhase.WaitingForWorld or MigrationValidationPhase.WaitingForHuman)
            {
                var local = await Task.Run(() => MigrationValidationEvidence.ReadLocal(_plan, _sessionStarted, _stop.Token), _stop.Token);
                if (_closed) return;
                // Recheck session/fatal state after asynchronous filesystem inspection.
                if (_session.HasExited) _state.SessionExited(_session.ExitCode, _closeAfterApproval);
                else if (_evidence.Failure is { } latestFailure) _state.ObserveFailure(latestFailure);
                else
                {
                    var automaticJoin = local.QuickPlayJoined || _evidence.HasSessionJoinEvidence;
                    var manualJoin = local.FreshWorldFile && _evidence.HasSessionOutput && _manualEntry.IsChecked == true;
                    _state.ObserveEvidence(local.FreshWorldFile, automaticJoin || manualJoin, local.SeedMatches, manualJoin && !automaticJoin);
                    _manualEntry.Visibility = local.FreshWorldFile && _evidence.HasSessionOutput && !automaticJoin ? Visibility.Visible : Visibility.Collapsed;
                    _localEvidence.Text = local.Description + (manualJoin && !automaticJoin ?
                        XCL2.App.Services.Loc.T("Str_Legacy_2946e7bb920d7d67", "\n进入目标世界由你手动确认；本次日志已采集，但未自动识别进入标记。") : "");
                }
            }
            _log.Text = DiagnosticRedactionService.Sanitize(_session.GetOutputSnapshot(), 20000);
            SaveReport(); Refresh();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _localEvidence.Text = XCL2.App.Services.Loc.F("Str_Legacy_ba32a93351a5eabb", "本次证据读取未完成，尚不能确认正常：{0}", (ex.Message)); }
        finally { _polling = false; }
    }
    private async Task ConfirmNormalAsync()
    {
        await PollAsync();
        if (_polling) { _localEvidence.Text = XCL2.App.Services.Loc.T("Str_Legacy_756be5c648a7f0d3", "正在更新本次世界证据，请稍后确认。"); return; }
        if (_evidence.Failure is { } fatal) { _state.ObserveFailure(fatal); SaveReport(); Refresh(); return; }
        if (_session == null || _session.HasExited) { _state.ObserveFailure("测试会话已经结束。"); Refresh(); return; }
        try { _state.ConfirmNormal(_seedChecked.IsChecked == true); SaveReport(); Refresh(); }
        catch (InvalidOperationException ex) { _localEvidence.Text = ex.Message; }
    }
    private async Task FinishAsync(bool keepRunning)
    {
        if (_busy || !_state.Snapshot.CanChooseCloseOrKeep || _session == null) return;
        if (_evidence.Failure is { } fatal) { _state.ObserveFailure(fatal); SaveReport(); Refresh(); return; }
        if (_session.HasExited && !_closeAfterApproval) { _state.SessionExited(_session.ExitCode, false); SaveReport(); Refresh(); return; }
        _busy = true; Refresh();
        try
        {
            if (!keepRunning)
            {
                _closeAfterApproval = true;
                if (!await _session.CloseAsync()) { _localEvidence.Text = XCL2.App.Services.Loc.F("Str_Legacy_ff7105260f260f15", "测试游戏未能关闭：{0}。可以重试关闭或选择保持运行。", (_session.CloseError)); return; }
            }
            if (_evidence.Failure is { } finalFailure) { _state.ObserveFailure(finalFailure); SaveReport(); return; }
            if (keepRunning && _session.HasExited) { _state.SessionExited(_session.ExitCode, false); SaveReport(); return; }
            if (_state.Snapshot.Phase == MigrationValidationPhase.Failed) return;
            var completed = _state.Snapshot with { Phase = MigrationValidationPhase.Completed, Message = XCL2.App.Services.Loc.T("Str_Legacy_b23d7bcbbab8fdda", "本次日志及人工画面验证已完成") };
            _report = MigrationValidationReport.Write(_plan, completed, _session.GetOutputSnapshot(), keepRunning, _session.ExitCode);
            _state.Complete();
            _result = new(MigrationValidationStatus.Verified, _report, keepRunning, "本次新 TEST 世界的日志证据与人工画面验证通过。") { Session = _session };
            CloseWith(true);
        }
        catch (Exception ex) { _localEvidence.Text = XCL2.App.Services.Loc.F("Str_Legacy_5a8a07ca7eabeda8", "验证收尾未完成：{0}", (ex.Message)); }
        finally { _busy = false; if (!_closed) Refresh(); }
    }
    private void SaveReport()
    {
        if (_closed) return;
        try { _report = MigrationValidationReport.Write(_plan, _state.Snapshot, _session?.GetOutputSnapshot(), _session is { HasExited: false }, _session?.ExitCode, _localEvidence.Text); }
        catch (Exception ex) { _localEvidence.Text = XCL2.App.Services.Loc.F("Str_Legacy_dc081b0220549784", "本地测试记录保存失败：{0}", (ex.Message)); }
    }
    private void Refresh()
    {
        var state = _state.Snapshot;
        _status.Text = state.Message;
        _start.Visibility = state.Phase == MigrationValidationPhase.Ready ? Visibility.Visible : Visibility.Collapsed;
        _start.IsEnabled = !_busy && state.Phase == MigrationValidationPhase.Ready;
        _cancelLaunch.Visibility = _busy && state.Phase == MigrationValidationPhase.Launching ? Visibility.Visible : Visibility.Collapsed;
        _cancelLaunch.IsEnabled = !_launchCancellationRequested;
        _normal.Visibility = state.CanConfirmNormal ? Visibility.Visible : Visibility.Collapsed;
        _normal.IsEnabled = !_busy && state.CanConfirmNormal;
        _abnormal.Visibility = state.Phase is MigrationValidationPhase.WaitingForWorld or MigrationValidationPhase.WaitingForHuman ? Visibility.Visible : Visibility.Collapsed;
        _abnormal.IsEnabled = !_busy && state.Phase is MigrationValidationPhase.WaitingForWorld or MigrationValidationPhase.WaitingForHuman;
        if (state.Phase is MigrationValidationPhase.Failed or MigrationValidationPhase.Completed or MigrationValidationPhase.Skipped or MigrationValidationPhase.HumanApproved)
            _manualEntry.Visibility = Visibility.Collapsed;
        _seedChecked.Visibility = state.CanConfirmNormal && state.SeedMatches != true ? Visibility.Visible : Visibility.Collapsed;
        _finishClose.Visibility = _finishKeep.Visibility = state.CanChooseCloseOrKeep ? Visibility.Visible : Visibility.Collapsed;
        _finishClose.IsEnabled = _finishKeep.IsEnabled = !_busy;
        _dismiss.Content = state.Phase == MigrationValidationPhase.Failed ? XCL2.App.Services.Loc.T("Str_Legacy_809e189aac9d8988", "结束验证，返回回滚选项") : _session == null ? XCL2.App.Services.Loc.T("Str_Legacy_790f8ba8d5326ab7", "暂不验证") : XCL2.App.Services.Loc.T("Str_Legacy_82275724eb5f4ce2", "结束验证（游戏保持当前状态）");
        _dismiss.IsEnabled = !_busy;
        if (state.Phase == MigrationValidationPhase.Failed)
            _result = new(MigrationValidationStatus.Failed, _report, _session is { HasExited: false }, state.Message) { Session = _session };
    }
    private void CancelPendingLaunch()
    {
        if (!_busy || _state.Snapshot.Phase != MigrationValidationPhase.Launching || _launchCancellationRequested) return;
        _launchCancellationRequested = true;
        _stop.Cancel();
        _cancelLaunch.IsEnabled = false;
        _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_32ae300582171114", "已请求取消，正在等待启动流程结束并确认本次游戏会话状态…");
    }
    public void RequestDismiss()
    {
        if (_busy && _state.Snapshot.Phase == MigrationValidationPhase.Launching) { CancelPendingLaunch(); return; }
        if (_busy) { _localEvidence.Text = XCL2.App.Services.Loc.T("Str_Legacy_5989f55e30abaf4d", "正在处理游戏启动或关闭，请等待当前步骤完成。"); return; }
        if (_state.Snapshot.Phase != MigrationValidationPhase.Failed) _state.Skip();
        SaveReport();
        var failed = _state.Snapshot.Phase == MigrationValidationPhase.Failed;
        _result = new(failed ? MigrationValidationStatus.Failed : MigrationValidationStatus.Skipped, _report,
            _session is { HasExited: false }, _state.Snapshot.Message) { Session = _session };
        CloseWith(false);
    }
}
