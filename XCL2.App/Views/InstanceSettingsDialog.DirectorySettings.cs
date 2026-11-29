using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class InstanceSettingsDialog
{
    private readonly Dictionary<string,ComboBox> _directoryOverrides = new();
    private readonly ComboBox _worldMode = new();
    private readonly ComboBox _worldFolder = new() { IsEditable=true,IsTextSearchEnabled=false };

    private void LoadDirectorySettings(InstanceSettings settings)
    {
        VersionIsolationOverrideCheckDlg.IsChecked=settings.IsolateVersion;
        if(!settings.IsolateVersion.HasValue && !settings.FollowGlobalIsolationDefault &&
            (_config.VersionIsolationOverrides.ContainsKey(_version.Id) || File.Exists(Path.Combine(_folderPath,"versions",_version.Id,"xcl-import-origin.json"))))
            VersionIsolationOverrideCheckDlg.IsChecked=InstanceIsolationPolicy.Resolve(_folderPath,_version.Id,_config.IsolateVersionsByDefault,_config.VersionIsolationOverrides);
        foreach(var (key,label) in GlobalInstanceDefaultsEditor.DirectoryLabels)
        {
            DirectorySettingsPanelDlg.Children.Add(new TextBlock { Text=label,Margin=new Thickness(0,7,0,4) });
            var combo=GlobalInstanceDefaultsEditor.MakeIsolationCombo();AutomationProperties.SetName(combo,XCL2.App.Services.Loc.F("Str_Legacy_1c3c5a05c16f437f", "{0}目录隔离", (label)));_directoryOverrides.Add(key,combo);
            GlobalInstanceDefaultsEditor.SelectIsolation(combo,(bool?)typeof(InstanceDirectoryIsolationOverrides).GetProperty(key)!.GetValue(settings.DirectoryIsolation ?? new InstanceDirectoryIsolationOverrides()));
            DirectorySettingsPanelDlg.Children.Add(combo);
            combo.SelectionChanged+=(_,_)=> { if(IsLoaded)RefreshPreviewJavaAsync(); };
        }
        DirectorySettingsPanelDlg.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_1846f7e6620619f4", "已有内容不会静默搬动或覆盖。切换独立/共享后若目录有冲突，请先保留两边文件并整理冲突路径，然后再迁移。"),TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,7,0,4) });
        AutomationProperties.SetName(_worldMode,XCL2.App.Services.Loc.T("Str_Legacy_71bf981ae2295f11", "启动后进入世界的方式"));AutomationProperties.SetName(_worldFolder,XCL2.App.Services.Loc.T("Str_Legacy_b71667d0d6ea3e7c", "存档文件夹名"));
        _worldMode.Items.Add("跟随全局默认世界");_worldMode.Items.Add("此实例不自动进入世界");_worldMode.Items.Add("进入此实例的指定存档");
        _worldMode.SelectedIndex=settings.AutoJoinWorldName==null?0:settings.AutoJoinWorldName.Length==0?1:2;
        _worldFolder.Text=settings.AutoJoinWorldName ?? "";
        _worldFolder.IsEnabled=_worldMode.SelectedIndex==2;
        _worldMode.SelectionChanged+=(_,_)=>_worldFolder.IsEnabled=_worldMode.SelectedIndex==2;
        WorldSettingsPanelDlg.Children.Add(_worldMode);
        WorldSettingsPanelDlg.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_bd36e39f1d4af5d3", "saves 下的存档文件夹名"),Margin=new Thickness(0,8,0,4) });WorldSettingsPanelDlg.Children.Add(_worldFolder);
        var refresh=new Button { Content=XCL2.App.Services.Loc.T("Str_Legacy_5775a95c0aebf7a3", "刷新已有存档"),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,6) };
        refresh.Click+=(_,_)=>RefreshWorldChoices();WorldSettingsPanelDlg.Children.Add(refresh);
        WorldSettingsPanelDlg.Children.Add(new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_dc958f0ef2830f41", "只会打开已有世界，不会新建。仅支持官方 Quick Play 的版本可自动进入；旧版本需在游戏中手动选择。连接服务器和进入世界不能同时启用。"),TextWrapping=TextWrapping.Wrap,FontSize=11 });
        RefreshWorldChoices();
    }
    private InstanceSettings DirectoryDraft()
    {
        var draft=InstanceConfigService.TryLoad(Path.Combine(_folderPath,"versions",_version.Id)) ?? new InstanceSettings();
        draft.IsolateVersion=VersionIsolationOverrideCheckDlg.IsChecked;
        draft.FollowGlobalIsolationDefault=!draft.IsolateVersion.HasValue;
        var directories=new InstanceDirectoryIsolationOverrides();
        foreach(var(key,combo) in _directoryOverrides)typeof(InstanceDirectoryIsolationOverrides).GetProperty(key)!.SetValue(directories,GlobalInstanceDefaultsEditor.ReadIsolation(combo));
        draft.DirectoryIsolation=directories;draft.AutoJoinWorldName=_worldMode.SelectedIndex switch { 0=>null,1=>"",_=>_worldFolder.Text.Trim() };return draft;
    }
    private void RefreshWorldChoices()
    {
        var current=_worldFolder.Text;_worldFolder.Items.Clear();
        try
        {
            var saves=InstanceDirectoryLayout.Resolve(_config,_folderPath,_version.Id,DirectoryDraft()).DirectoryFor("saves");
            if(Directory.Exists(saves))
                foreach(var dir in Directory.EnumerateDirectories(saves).Where(d=>(File.GetAttributes(d)&FileAttributes.ReparsePoint)==0 && File.Exists(Path.Combine(d,"level.dat"))).OrderBy(Path.GetFileName,StringComparer.OrdinalIgnoreCase))
                    _worldFolder.Items.Add(Path.GetFileName(dir));
        }
        catch(Exception error) { _worldFolder.ToolTip=XCL2.App.Services.Loc.F("Str_Legacy_f6d7150a1b46be27", "无法列出存档：{0}", (error.Message)); }
        _worldFolder.Text=current;
    }
    private void ValidateDirectorySettings()
    {
        if(_worldMode.SelectedIndex!=2)return;
        var name=_worldFolder.Text.Trim();GlobalInstanceDefaultsEditor.ValidateWorldName(name);
        if(name.Length==0)throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_13526708db836068", "请选择或填写已有存档的文件夹名。"));
        if(AutoJoinServerCheckDlg.IsChecked==true)throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_c78cbefcde288517", "进入本地世界与连接服务器不能同时启用，请关闭其中一个。"));
        var saves=InstanceDirectoryLayout.Resolve(_config,_folderPath,_version.Id,DirectoryDraft()).DirectoryFor("saves");
        var world=Path.Combine(saves,name);ArchiveImportSafety.CheckLinks(world);
        if(!File.Exists(Path.Combine(world,"level.dat")))throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_284ad8536871298f", "所选存档目录没有 level.dat。请选已有世界，或在游戏内创建后再设置。"));
    }
    private void WriteDirectorySettings(InstanceSettings settings)
    {
        settings.DirectoryIsolation=DirectoryDraft().DirectoryIsolation;
        settings.FollowGlobalIsolationDefault=!VersionIsolationOverrideCheckDlg.IsChecked.HasValue;
        settings.AutoJoinWorldName=_worldMode.SelectedIndex switch { 0=>null,1=>"",_=>_worldFolder.Text.Trim() };
    }
}
