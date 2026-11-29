using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class InstanceMigrationHistoryDialog : OverlayDialogControl,IOverlayDialogDismissGuard,IOverlayHostCloseGuard
{
    private readonly MainWindow _owner;
    private readonly string _root,_id;
    private readonly Func<Task> _ensureIdle;
    private readonly ListBox _records=new() { DisplayMemberPath="Label",HorizontalContentAlignment=HorizontalAlignment.Stretch };
    private readonly TextBlock _state=new() { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8) };
    private readonly Button _rollback=new() { Content=XCL2.App.Services.Loc.T("Str_Legacy_1b2292aa14581313", "回滚所选记录…"),Margin=new Thickness(0,0,8,4),Padding=new Thickness(12,7,12,7) };
    private bool _busy;
    public bool RolledBack { get; private set; }
    public bool IsHostCloseBlocked=>_busy;
    private sealed record Row(InstanceMigrationRecord Record,string Label);
    public InstanceMigrationHistoryDialog(MainWindow owner,string root,string id,Func<Task> ensureIdle)
    {
        _owner=owner;_root=root;_id=id;_ensureIdle=ensureIdle;
        var grid=new Grid { Margin=new Thickness(16) };grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });grid.RowDefinitions.Add(new RowDefinition());grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        var heading=new TextBlock { Text=XCL2.App.Services.Loc.F("Str_Legacy_323a8627cb110747", "迁移记录与回滚 · {0}", (id)),FontSize=18,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12) };grid.Children.Add(heading);
        var body=new StackPanel();body.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_7ea69f4ad153102c", "回滚会恢复所选操作之前的游戏、加载器和数据，并以完全独立实例使用；不会反向覆盖共享目录。恢复记录一直保留。"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10) });body.Children.Add(_records);_records.MaxHeight=360;body.Children.Add(_state);
        var scroll=new ScrollViewer { Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };Grid.SetRow(scroll,1);grid.Children.Add(scroll);
        var buttons=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right };var open=new Button { Content=XCL2.App.Services.Loc.T("Str_Legacy_1875e2485734cb87", "打开恢复记录"),Margin=new Thickness(0,0,8,4),Padding=new Thickness(12,7,12,7) };open.Click+=(_,_)=>OpenSelected();buttons.Children.Add(open);_rollback.Click+=Rollback_Click;buttons.Children.Add(_rollback);
        var close=new Button { Content=XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"),Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,0,4) };close.Click+=(_,_)=>RequestDismiss();buttons.Children.Add(close);
        var footer=new ScrollViewer { Content=buttons,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };Grid.SetRow(footer,2);grid.Children.Add(footer);Content=grid;
        OverlayViewportSizing.Observe(this,owner,a=> { Width=Math.Min(660,a.Width);Height=Math.Min(620,a.Height);grid.Margin=new Thickness(Height<300?8:16);heading.Visibility=Height<230?Visibility.Collapsed:Visibility.Visible;footer.MaxHeight=Math.Max(1,Height*.35); });
        _records.SelectionChanged+=(_,_)=>_rollback.IsEnabled=!_busy&&_records.SelectedItem is Row { Record.FilesVerified:true };
        Refresh();
    }
    private void Refresh()
    {
        try { _records.ItemsSource=InstanceMigrationService.ListHistory(_root,_id).OrderByDescending(x=>x.CreatedAtUtc).Select(x=>new Row(x,$"{x.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {StateLabel(x.State)}{(x.IsCurrent?" · 当前实例":"")} · {(x.GameplayVerified?"已完成游玩验证":"未完成游玩验证")}\n{x.TransactionId}")).ToArray();_records.SelectedIndex=0;_state.Text=_records.Items.Count==0?XCL2.App.Services.Loc.T("Str_Legacy_7554d9662a3d1aaf", "尚无迁移恢复记录。"):XCL2.App.Services.Loc.T("Str_Legacy_3ee7e851b1f5c7f6", "先选一条记录；打开记录可查看其完整路径。"); }
        catch(Exception e) { _state.Text=XCL2.App.Services.Loc.F("Str_Legacy_46e22e4f9ceb73f5", "读取记录失败：{0}", (e.Message)); }
        _rollback.IsEnabled=_records.SelectedItem is Row { Record.FilesVerified:true };
    }
    private static string StateLabel(string state)=>state switch { "Committed"=>XCL2.App.Services.Loc.T("Str_Legacy_732e01723a4f91dc", "已提交"),"Staging"=>XCL2.App.Services.Loc.T("Str_Legacy_3134910a0e294b77", "正在准备"),"Prepared"=>XCL2.App.Services.Loc.T("Str_Legacy_771a423c39baac1a", "已校验待提交"),"Committing"=>XCL2.App.Services.Loc.T("Str_Legacy_f587d2817e53a77e", "正在提交"),"Recovered"=>XCL2.App.Services.Loc.T("Str_Legacy_0147e8ea0ef02bc8", "已恢复原状态"),"Aborted"=>XCL2.App.Services.Loc.T("Str_Legacy_08e1e16da049218b", "已中止"),_=>state };
    private void OpenSelected()
    {
        if(_records.SelectedItem is not Row row)return;
        try { ArchiveImportSafety.CheckLinks(row.Record.JournalDirectory);if(Directory.Exists(row.Record.JournalDirectory))Process.Start(new ProcessStartInfo(row.Record.JournalDirectory) { UseShellExecute=true }); }
        catch(Exception error) { _state.Text=error.Message; }
    }
    private async void Rollback_Click(object sender,RoutedEventArgs e)
    {
        if(_busy||_records.SelectedItem is not Row row||!row.Record.FilesVerified)return;
        if(!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_7e0ea4de369ed7ee", "恢复 {0:yyyy-MM-dd HH:mm} 这次迁移前的实例？\n当前游戏必须关闭。迁移后的存档与配置会保存在新的回滚事务救援副本中，不会合并进旧版本。恢复后实例使用独立目录。", (row.Record.CreatedAtUtc.ToLocalTime())),XCL2.App.Services.Loc.T("Str_Legacy_81b836a0098427fc", "确认回滚")))return;
        _busy=true;_rollback.IsEnabled=false;_records.IsEnabled=false;
        try
        {
            await _ensureIdle();
            var progress=new Progress<ProgressInfo>(p=>_state.Text=p.Stage+(string.IsNullOrEmpty(p.CurrentFile)?"":"\n"+p.CurrentFile));
            await new InstanceMigrationService(_owner.ConfigService.Config).RollbackAsync(_root,_id,row.Record.TransactionId,progress,default,_ensureIdle);
            RolledBack=true;Refresh();_state.Text=XCL2.App.Services.Loc.T("Str_Legacy_3c75b35ecf1892ee", "已恢复迁移前的独立实例，当前记录已更新。关闭后版本列表会刷新。");
        }
        catch(Exception error) { _state.Text=XCL2.App.Services.Loc.F("Str_Legacy_8b2b9882dcc6e1d0", "未能回滚：{0}", (error.Message)); }
        finally { _busy=false;_records.IsEnabled=true;_rollback.IsEnabled=_records.SelectedItem is Row { Record.FilesVerified:true }; }
    }
    public void RequestDismiss() { if(!_busy)CloseWith(RolledBack);else _state.Text=XCL2.App.Services.Loc.T("Str_Legacy_8b214c2e44f4ca3f", "正在恢复实例，请等待事务安全结束。"); }
}
