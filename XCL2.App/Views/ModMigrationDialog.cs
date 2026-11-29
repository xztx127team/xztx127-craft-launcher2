using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Read-only planning followed by explicit, idle-only application.</summary>
public sealed class ModMigrationDialog : OverlayDialogControl,IOverlayDialogDismissGuard,IOverlayHostCloseGuard
{
    private readonly MainWindow _owner;
    private readonly string _source,_target,_minecraft,_loader,_loaderVersion;
    private readonly string? _validatedJavaExecutable,_validatedSessionOutput;
    private readonly Func<Task> _ensureIdle;
    private readonly Func<IDisposable>? _acquireMutationLease;
    private readonly TextBox _backup=new() { IsReadOnly=true,TextWrapping=TextWrapping.Wrap },_retention=new() { IsReadOnly=true,TextWrapping=TextWrapping.Wrap };
    private readonly CheckBox _skip=new() { Content=new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_3aadadc10612ccab", "本次不创建额外模组备份（应用前确认两次）"),TextWrapping=TextWrapping.Wrap } };
    private readonly StackPanel _choices=new();
    private readonly TextBlock _status=new() { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,8) };
    private readonly TextBox _planText=new() { IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=220 };
    private readonly Button _preview=new() { Content=XCL2.App.Services.Loc.T("Str_Legacy_8c9e53bd487226a1", "识别与预览"),Margin=new Thickness(0,0,8,4),Padding=new Thickness(12,8,12,8) },_apply=new() { Content=XCL2.App.Services.Loc.T("Str_Legacy_f3ec49e4935c183c", "应用已核验的迁移"),IsEnabled=false,Margin=new Thickness(0,0,8,4),Padding=new Thickness(12,8,12,8) },_close=new() { Content=XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"),Padding=new Thickness(12,8,12,8),Margin=new Thickness(0,0,0,4) };
    private ModMigrationPlan? _plan;
    private CancellationTokenSource? _operation;
    private bool _busy;
    public bool Applied { get; private set; }
    public bool IsHostCloseBlocked=>_busy;

    public ModMigrationDialog(MainWindow owner,string sourceMods,string targetMods,string minecraft,string loader,string loaderVersion,Func<Task> ensureIdle,string? validatedJavaExecutable=null,string? validatedSessionOutput=null,Func<IDisposable>? acquireMutationLease=null)
    {
        _owner=owner;_source=sourceMods;_target=targetMods;_minecraft=minecraft;_loader=loader;_loaderVersion=loaderVersion;_ensureIdle=ensureIdle;_validatedJavaExecutable=validatedJavaExecutable;_validatedSessionOutput=validatedSessionOutput;_acquireMutationLease=acquireMutationLease;
        var root=new Grid { Margin=new Thickness(16) };root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });root.RowDefinitions.Add(new RowDefinition());root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        var title=new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_18562bdc38248fc0", "Mod 迁移 · 先核验，再应用"),FontSize=20,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,12) };root.Children.Add(title);
        var body=new StackPanel();body.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.F("Str_Legacy_b6a02bce2aa16a6f", "目标：Minecraft {0} · {1} {2}\n从操作前救援副本识别原模组，匹配目标版本及加载器，并核验必要依赖。无法确认兼容性的文件单独保留，不凭文件名猜测。", (minecraft), (loader), (loaderVersion)),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12) });
        body.Children.Add(_choices);
        _choices.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_00e2e65832eefbc3", "备份父目录"),Margin=new Thickness(0,4,0,4) });_choices.Children.Add(_backup);
        _backup.Text=owner.ConfigService.Config.InstanceMigrationBackupDirectory ?? "";
        var backupButton=new Button { Content=XCL2.App.Services.Loc.T("Str_Legacy_0360e247601cccc6", "选择模组备份目录…"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,6) };backupButton.Click+=(_,_)=>Choose(_backup,XCL2.App.Services.Loc.T("Str_Legacy_82b2cba4d2fab35c", "选择模组备份父目录"));_choices.Children.Add(backupButton);_choices.Children.Add(_skip);
        _choices.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_fbc85cb3901faa1e", "未匹配 / 不适合模组的保留目录（必选）"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,4) });_choices.Children.Add(_retention);
        var retentionButton=new Button { Content=XCL2.App.Services.Loc.T("Str_Legacy_cddb7a93d930fd46", "选择保留目录…"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,6) };retentionButton.Click+=(_,_)=>Choose(_retention,XCL2.App.Services.Loc.T("Str_Legacy_3a741db77a897311", "选择未匹配模组保留目录"));_choices.Children.Add(retentionButton);
        _choices.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_7e4e35d0f2a3ec34", "两个目录须位于源/目标 mods 目录之外，也不能彼此包含。保留目录必须指定；原救援副本不会被清理。"),TextWrapping=TextWrapping.Wrap,FontSize=12 });
        body.Children.Add(_status);body.Children.Add(_planText);
        var scroll=new ScrollViewer { Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };Grid.SetRow(scroll,1);root.Children.Add(scroll);
        var buttons=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right };buttons.Children.Add(_preview);buttons.Children.Add(_apply);buttons.Children.Add(_close);
        _preview.Click+=Preview_Click;_apply.Click+=Apply_Click;_close.Click+=(_,_)=>RequestDismiss();
        _skip.Checked+=(_,_)=>InvalidatePlan();_skip.Unchecked+=(_,_)=>InvalidatePlan();
        var footer=new ScrollViewer { Content=buttons,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;
        OverlayViewportSizing.Observe(this,owner,a=> { Width=Math.Min(720,a.Width);Height=Math.Min(760,a.Height);root.Margin=new Thickness(Height<300?8:16);title.Visibility=Height<230?Visibility.Collapsed:Visibility.Visible;footer.MaxHeight=Math.Max(1,Height*.35); });
        OverlayClosed+=(_,_)=> { _operation?.Cancel();_plan?.Dispose();_plan=null; };
    }
    private void Choose(TextBox target,string title)
    {
        if(_busy)return;var path=GlobalInstanceDefaultsEditor.ChooseFolder(title);if(path==null)return;target.Text=path;InvalidatePlan();
    }
    private void InvalidatePlan() { _plan?.Dispose();_plan=null;_apply.IsEnabled=false;_planText.Text=""; }
    private void Busy(bool value)
    {
        _busy=value;_choices.IsEnabled=!value;_preview.IsEnabled=!value;_apply.IsEnabled=!value&&_plan!=null;_close.Content=value?XCL2.App.Services.Loc.T("Str_Legacy_01c253bdbd81d54e", "取消操作"):XCL2.App.Services.Loc.T("Str_Common_Close", "关闭");
    }
    private async void Preview_Click(object sender,RoutedEventArgs e)
    {
        if(_busy)return;
        if(_skip.IsChecked!=true&&string.IsNullOrWhiteSpace(_backup.Text)) { Choose(_backup,XCL2.App.Services.Loc.T("Str_Legacy_ce16772e4a6ef145", "先选择模组备份父目录"));if(string.IsNullOrWhiteSpace(_backup.Text))return; }
        if(string.IsNullOrWhiteSpace(_retention.Text)) { Choose(_retention,XCL2.App.Services.Loc.T("Str_Legacy_a41b72b7d329cd7e", "选择无法匹配模组的保留目录"));if(string.IsNullOrWhiteSpace(_retention.Text))return; }
        InvalidatePlan();Busy(true);_operation=new CancellationTokenSource();
        try
        {
            await _ensureIdle();_operation.Token.ThrowIfCancellationRequested();
            _status.Text=XCL2.App.Services.Loc.T("Str_Legacy_25047119ab225a69", "正在识别文件、查询兼容版本并核验下载候选的内部依赖…原模组与目标目录尚未修改。");
            var runtime=await ModMigrationRuntimeContext.ResolveAsync(_validatedJavaExecutable,_validatedSessionOutput,_loader,_loaderVersion,_operation.Token);
            var request=new ModMigrationRequest(_source,_target,_minecraft,_loader,_loaderVersion,_skip.IsChecked==true?null:_backup.Text.Trim(),_retention.Text.Trim(),runtime.JavaVersion,runtime.FmlVersion);
            using var service=new ModMigrationService();
            _plan=await service.PlanAsync(request,_operation.Token);
            await _ensureIdle();_operation.Token.ThrowIfCancellationRequested();
            var replacements=_plan.Items.Count(i=>i.Action==ModMigrationAction.Replace);
            _status.Text=XCL2.App.Services.Loc.F("Str_Legacy_96cdbfac8e90f009", "识别完成：{0} 个可迁移，{1} 个需要单独保留。请阅读原因再应用。", (replacements), (_plan.Items.Count-replacements));
            _planText.Text=$"已验证会话的运行时：Java {runtime.JavaVersion ?? "未知"} · 语言加载器 {runtime.FmlVersion ?? "未知"}\n\n"+string.Join("\n\n",_plan.Items.Select(i=>$"{(i.Action==ModMigrationAction.Replace?"[迁移]":"[保留]")} {Path.GetFileName(i.SourceFile)}\n版本：{i.Version} · 必需依赖：{i.RequiredDependencyCount}\n{i.Reason}"))+
                (_plan.Warnings.Count+runtime.Warnings.Count==0?"":"\n\n注意：\n"+string.Join("\n",runtime.Warnings.Concat(_plan.Warnings)));
        }
        catch(OperationCanceledException) { InvalidatePlan();_status.Text=XCL2.App.Services.Loc.T("Str_Legacy_584ebbf6bd4b941e", "预览已取消，游戏文件未修改。"); }
        catch(Exception error) { InvalidatePlan();_status.Text=XCL2.App.Services.Loc.F("Str_Legacy_1492b643c6979d79", "无法生成模组迁移计划：{0}", (error.Message)); }
        finally { _operation.Dispose();_operation=null;Busy(false); }
    }
    private async void Apply_Click(object sender,RoutedEventArgs e)
    {
        if(_busy||_plan==null)return;
        if(_plan.Request.BackupDirectory==null&&!InstalledVersionComponentsDialog.ConfirmNoBackup())return;
        if(!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_4150285b2dcea358", "按当前预览迁移已核验模组，并将未匹配项写入所选保留目录？游戏必须关闭；原始救援副本会保留。"),XCL2.App.Services.Loc.T("Str_Legacy_9273306ce801e900", "应用模组迁移")))return;
        Busy(true);_operation=new CancellationTokenSource();
        try
        {
            // Keep the cross-process root/instance lease through every await and the atomic publication.
            using var lease=_acquireMutationLease?.Invoke();
            await _ensureIdle();_status.Text=XCL2.App.Services.Loc.T("Str_Legacy_97d22f5622d50d6b", "正在备份、写入已核验模组，并保留未匹配文件…");
            using var service=new ModMigrationService();
            var result=await service.ApplyAsync(_plan,_operation.Token,ensureCurrent:_ensureIdle);
            Applied=true;_status.Text=XCL2.App.Services.Loc.F("Str_Legacy_18534ebf9ec4668d", "已迁移 {0} 个模组，已保留 {1} 个文件。\n保留目录：{2}{3}\n请重新启动测试。原救援副本继续保留。{4}", (result.InstalledCount), (result.RetainedCount), (result.RetentionPath), ((result.BackupPath==null?"":"\n备份："+result.BackupPath)), ((result.Warnings.Count==0?"":"\n"+string.Join("\n",result.Warnings))));
            _plan.Dispose();_plan=null;
        }
        catch(OperationCanceledException) { _status.Text=XCL2.App.Services.Loc.T("Str_Legacy_b24ffc917ff51eaa", "操作已取消。请保留恢复记录；重新预览后再继续。");InvalidatePlan(); }
        catch(Exception error) { _status.Text=XCL2.App.Services.Loc.F("Str_Legacy_796c5cd32728d498", "模组迁移未完成：{0}", (error.Message));InvalidatePlan(); }
        finally { _operation.Dispose();_operation=null;Busy(false); }
    }
    public void RequestDismiss()
    {
        if(!_busy) { CloseWith(Applied);return; }
        _operation?.Cancel();_status.Text=XCL2.App.Services.Loc.T("Str_Legacy_1c5bab8cf7b702b7", "正在取消；请等待当前文件事务安全结束。");
    }
}
