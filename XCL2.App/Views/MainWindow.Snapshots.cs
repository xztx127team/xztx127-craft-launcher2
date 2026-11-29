using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private bool _restoringModSnapshot;
    public async void OpenModUpdateSnapshots()
    {
        var directory = Path.Combine(App.DataDir, "mod_update_snapshots");
        var store = new ModUpdateSnapshotStore(directory);
        IReadOnlyList<ModUpdateSnapshot> snapshots;
        try { snapshots = await Task.Run(store.List); }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_8b78f8bc126898bf", "无法读取快照：{0}", (ex.Message))); return; }
        if (_isWindowClosed) return;
        var body = new StackPanel { Margin = new Thickness(18), MaxWidth = 620 };
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_fafb4ba2f36f84a3", "模组 / 资源包更新快照"), FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) });
        body.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_162470fb697279fc", "仅在你点击恢复并确认后写入文件；有后续修改的文件会阻止恢复。更新意外中断、尚未就绪的快照请先打开目录核对。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var list = new StackPanel();
        foreach (var snapshot in snapshots)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            var state = snapshot.State switch { "Ready" => XCL2.App.Services.Loc.T("Str_Legacy_25307379c5c0dbc9", "可恢复"), "Restored" => XCL2.App.Services.Loc.T("Str_Legacy_3e58b024a0e3a88f", "已恢复"), "Restoring" => XCL2.App.Services.Loc.T("Str_Legacy_9ab4d517e200bfc3", "恢复中断，可继续"), _ => XCL2.App.Services.Loc.T("Str_Legacy_4af04e481417399b", "未完成，需核对") };
            row.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_0200b74b6e3b9a1d", "{0} · {1} · {2} 个文件", (PresentationPreferencesService.FormatDateTime(new DateTimeOffset(DateTime.SpecifyKind(snapshot.CreatedUtc, DateTimeKind.Utc)))), (state), (snapshot.Files.Count)), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new TextBlock { Text = snapshot.Folder, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 5) });
            var restore = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_5e882e91073f5899", "恢复此快照"), IsEnabled = snapshot.State is "Ready" or "Restoring", HorizontalAlignment = HorizontalAlignment.Left };
            restore.SetResourceReference(StyleProperty, "SecondaryButton");
            restore.Click += async (_, _) =>
            {
                if (_restoringModSnapshot) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_28ea7c34e19a7ba9", "已有快照正在恢复。")); return; }
                bool IsRunning() => ProcessManager.Running.Any(game =>
                {
                    try
                    {
                        var gameDir = Path.GetFullPath(game.GameDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        return snapshot.Folder.Equals(gameDir, StringComparison.OrdinalIgnoreCase)
                            || snapshot.Folder.StartsWith(gameDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                    }
                    catch { return true; }
                });
                _restoringModSnapshot = true; restore.IsEnabled = false;
                var completed = false;
                try
                {
                    await ProcessManager.RefreshAsync();
                    if (_isWindowClosed) return;
                    if (IsRunning()) { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_ab3962b69d20fff8", "请先关闭使用此目录的游戏，再恢复快照。")); return; }
                    if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_9d3512c74a6a05b2", "将恢复更新前的文件，并移除本次更新新增的文件。后续手动修改不会被覆盖。\n\n是否继续？"), XCL2.App.Services.Loc.T("Str_Legacy_62e02dba950caba8", "恢复更新快照"))) return;
                    await ProcessManager.RefreshAsync();
                    if (_isWindowClosed) return;
                    if (IsRunning()) { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_70f1be40abe78173", "游戏仍在运行，未恢复文件。")); return; }
                    await Task.Run(() => store.Restore(snapshot.Id));
                    completed = true;
                    restore.Content = XCL2.App.Services.Loc.T("Str_Legacy_3e58b024a0e3a88f", "已恢复");
                    ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_2dcbf6439089658a", "更新前的文件已恢复，可重新检查模组列表。"));
                }
                catch (Exception ex) { restore.IsEnabled = true; ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_09310e8ec26aa8b5", "未完成恢复：{0}", (ex.Message))); }
                finally { _restoringModSnapshot = false; restore.IsEnabled = !completed; }
            };
            row.Children.Add(restore); list.Children.Add(row);
        }
        if (snapshots.Count == 0) list.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_2ce862878805d1bd", "暂无更新快照。开启更新前快照后，下一次更新模组 / 资源包时会保存。"), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = Math.Clamp(ActualHeight - 260, 100, 300), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var dialog = new OverlayDialogControl
        {
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            MaxHeight = Math.Max(200, ActualHeight - 80)
        };
        var actions = new WrapPanel();
        var open = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_92cd1a41cf6041c9", "打开快照目录"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        open.SetResourceReference(StyleProperty, "SecondaryButton");
        open.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(directory); Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true }); }
            catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_754d8d2aec189c1f", "打开目录失败：{0}", (ex.Message))); }
        };
        actions.Children.Add(open);
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), Margin = new Thickness(10, 12, 0, 0) };
        close.SetResourceReference(StyleProperty, "SecondaryButton");
        close.Click += (_, _) => dialog.Close();
        actions.Children.Add(close); body.Children.Add(actions);
        OverlayDialogService.ShowNonModal(dialog);
    }
}
