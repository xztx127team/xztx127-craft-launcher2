using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views;

/// <summary>Read-only inspection and explicit, backed-up metadata recovery for client/server Java saves.</summary>
public sealed class WorldRepairDialog : OverlayDialogControl, IOverlayDialogDismissGuard, IOverlayHostCloseGuard
{
    private readonly MainWindow _owner;
    private readonly string _directory;
    private readonly TextBox _report = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 180, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ComboBox _candidates = new() { DisplayMemberPath = nameof(CandidateRow.Label), MinWidth = 240 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _restore = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_03f1ea5bbfee117a", "备份并恢复元数据"), IsEnabled = false };
    private readonly Button _scan = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_f72af84fb04eeeda", "重新检查") };
    private readonly Button _backups = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_60876a8e7e024b76", "完整备份与恢复副本") };
    private bool _busy;
    private bool _closed;
    private bool _initialScan;
    public bool IsHostCloseBlocked => _busy;
    private readonly CancellationTokenSource _scanStop = new();
    public bool Repaired { get; private set; }
    private sealed record CandidateRow(WorldRepairCandidate Candidate)
    { public string Label => Candidate.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " · " + Candidate.Name; }

    public WorldRepairDialog(MainWindow owner, string directory)
    {
        _owner = owner; _directory = Path.GetFullPath(directory);
        Width = 690; MaxWidth = Math.Max(360, owner.ActualWidth - 64);
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_808488584b35246a", "存档健康检查与修复"), FontSize = 22, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = _directory, TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(0, 8, 0, 16) });
        body.Children.Add(_report);
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_4894b5f6a898a428", "选择此世界的元数据备份"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) });
        body.Children.Add(_candidates);
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_c0f86cd74c6096c8", "恢复只替换 level.dat，并先保存原始文件。它会回退世界设置、时间和 level.dat 中的单人玩家数据；服务器 playerdata、区块和维度数据均保留。区块损坏请使用完整备份恢复为副本。"), TextWrapping = TextWrapping.Wrap, Opacity = .75, Margin = new Thickness(0, 10, 0, 16) });
        var actions = new WrapPanel();
        StyleButton(_scan, false); _scan.Click += async (_, _) => await ScanAsync(); actions.Children.Add(_scan);
        _scan.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_abd2d0cac5321751", "只读取世界元数据与备份，检查文件是否损坏，不修改任何存档内容。");
        StyleButton(_restore, true); _restore.Click += async (_, _) => await RestoreAsync(); actions.Children.Add(_restore);
        StyleButton(_backups, false); _backups.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_490349fff8012741", "备份整个世界，或将完整备份恢复成一个独立副本。");
        _backups.Click += async (_, _) =>
        {
            try { await OverlayDialogService.ShowModalAsync(new SaveBackupsDialog(owner, _directory, Path.GetFileName(_directory))); }
            catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_42c921a972c3009d", "无法打开备份管理：{0}", (ex.Message)); }
        }; actions.Children.Add(_backups);
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Finish", "完成") }; StyleButton(close, false); close.Click += (_, _) => RequestDismiss(); actions.Children.Add(close);
        body.Children.Add(actions); body.Children.Add(_status);
        _candidates.SelectionChanged += (_, _) => _restore.IsEnabled = !_busy && _candidates.SelectedItem is CandidateRow;
        Content = new ScrollViewer { Content = body, MaxHeight = Math.Max(280, owner.ActualHeight - 100), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        OverlayClosed += (_, _) => { _closed = true; _scanStop.Cancel(); };
        Loaded += async (_, _) => { if (_initialScan) return; _initialScan = true; await ScanAsync(); };
    }
    public void RequestDismiss()
    {
        if (_busy) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_5b15a9cf689a44e5", "正在处理存档，请等待当前操作完成后关闭。"); return; }
        Close();
    }
    private static void StyleButton(Button button, bool primary)
    { button.SetResourceReference(StyleProperty, primary ? "PrimaryButton" : "CompactActionButton"); button.Padding = new Thickness(11, 5, 11, 5); button.MinHeight = 32; button.FontSize = 13; button.FontWeight = FontWeights.Normal; button.HorizontalAlignment = HorizontalAlignment.Left; button.Margin = new Thickness(0, 0, 6, 4); }
    private async Task ScanAsync()
    {
        if (_closed) return;
        if (_busy) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_7bceb6e9a3f2d721", "正在处理存档，请等待当前操作完成。"); return; }
        _busy = true; _scan.IsEnabled = _restore.IsEnabled = _backups.IsEnabled = _candidates.IsEnabled = false; _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_75daa440087a8e63", "正在只读检查…");
        _candidates.ItemsSource = null; _report.Text = XCL2.App.Services.Loc.T("Str_Legacy_68b426e2c82a8e17", "正在检查 level.dat、元数据备份与世界目录…");
        try
        {
            var report = await Task.Run(() => WorldArchiveService.Inspect(_directory, _scanStop.Token));
            if (_closed) return;
            _report.Text = string.Join("\n\n", report.Findings); _candidates.ItemsSource = report.Candidates.Select(c => new CandidateRow(c)).ToArray();
            _candidates.SelectedIndex = report.Candidates.Count > 0 ? 0 : -1;
            _status.Text = report.Candidates.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_f7720bf2c245dd33", "检查完成，没有可用元数据备份，因此恢复按钮不可用；可打开完整备份与恢复副本。") : XCL2.App.Services.Loc.T("Str_Legacy_88b0c0c00a016de6", "检查完成。选择备份后可恢复；执行前请退出游戏或停止服务器。");
            _restore.ToolTip = report.Candidates.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_e7f44cc1430af28b", "此世界没有验证通过的 level.dat_old 或 xcl2-backups 元数据备份。") : XCL2.App.Services.Loc.T("Str_Legacy_15a40ac2823b8833", "先保存当前元数据，再恢复选中的备份。");
            ToolTipService.SetShowOnDisabled(_restore, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_4849d9550a72ec26", "检查未完成：{0}", (ex.Message)); }
        finally { _busy = false; _scan.IsEnabled = _backups.IsEnabled = _candidates.IsEnabled = !_closed; _restore.IsEnabled = !_closed && _candidates.SelectedItem is CandidateRow; }
    }
    private async Task RestoreAsync()
    {
        if (_closed) return;
        if (_busy) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_7bceb6e9a3f2d721", "正在处理存档，请等待当前操作完成。"); return; }
        if (_candidates.SelectedItem is not CandidateRow row) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_e0a647f3574603a8", "请先选择一份通过检查的元数据备份。"); return; }
        _busy = true; _scan.IsEnabled = _restore.IsEnabled = _backups.IsEnabled = _candidates.IsEnabled = false;
        try
        {
            await _owner.ProcessManager.RefreshAsync();
            if (ScheduledSaveBackupService.IsWorldRunning(_owner, _directory))
            { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_fe6ba6811c74ced1", "此存档所属的游戏或服务器仍在运行，请先关闭后再恢复。"); return; }
            if (_closed) return;
            if (await MessageBoxDialog.ShowConfirmAsync(XCL2.App.Services.Loc.F("Str_Legacy_5a25ec8293934523", "恢复来源：{0}\n\n先备份当前 level.dat，再恢复这份元数据。世界设置、时间和单人玩家数据将回到备份状态。请确认服务器和游戏都已关闭。", (row.Label)), XCL2.App.Services.Loc.T("Str_Legacy_88ea0962d8f8f76e", "确认恢复存档元数据"), XCL2.App.Services.Loc.T("Str_Legacy_68c0ea5389d65aa3", "备份并恢复")) != true) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_c4a08da0afe794d0", "已取消恢复，存档保持不变。"); return; }
            await _owner.ProcessManager.RefreshAsync();
            if (_closed) return;
            if (ScheduledSaveBackupService.IsWorldRunning(_owner, _directory))
            { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_9319bf6fcc8b47b4", "确认期间检测到游戏或服务器启动，已停止恢复。请关闭后重试。"); return; }
            _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_05ff187c8d7fd855", "正在备份原始元数据并恢复…");
            var backup = await Task.Run(() => WorldArchiveService.RestoreMetadata(_directory, row.Candidate));
            Repaired = true; _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_a63ce5f13252f235", "元数据已恢复。修改前的原文件保存在：{0}", (backup)); _report.Text += XCL2.App.Services.Loc.T("Str_Legacy_c002f1ca08658911", "\n\n✓ 恢复完成，可关闭此窗口并重新选择存档。");
        }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_b012ece5bf720235", "恢复未完成：{0}", (ex.Message)); }
        finally { _busy = false; _scan.IsEnabled = _backups.IsEnabled = _candidates.IsEnabled = !_closed; _restore.IsEnabled = !_closed && _candidates.SelectedItem is CandidateRow; }
    }
}
