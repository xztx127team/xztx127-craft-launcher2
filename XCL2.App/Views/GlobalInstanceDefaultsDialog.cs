using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>A single explicit-save editor shared by Settings and the installed instances page.</summary>
public sealed class GlobalInstanceDefaultsEditor : UserControl
{
    private readonly MainWindow _owner;
    private readonly ComboBox _java = new(), _memoryMode = new();
    private readonly TextBox _minimum = new(), _maximum = new(), _jvm = new(), _width = new(), _height = new(), _world = new(), _backup = new();
    private readonly CheckBox _match = new(), _dynamic = new(), _advanced = new(), _gpu = new(), _isolate = new(), _requireBackup = new(), _cleanMods = new();
    private readonly Dictionary<string, ComboBox> _directory = new();
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    public event EventHandler? Saved;
    public IReadOnlyList<string> LastSavedProperties { get; private set; } = Array.Empty<string>();
    private Dictionary<string,string> _loadedValues = new(StringComparer.Ordinal);
    private InstanceDirectoryIsolationOverrides _loadedDirectory = new();
    internal static readonly string[] ConfigProperties = { nameof(AppConfig.SelectedJavaId),nameof(AppConfig.JavaPath),nameof(AppConfig.EnforceJavaVersionMatch),nameof(AppConfig.MinMemoryMb),nameof(AppConfig.MaxMemoryMb),nameof(AppConfig.EnableMemoryOptimization),nameof(AppConfig.MemoryAllocationMode),nameof(AppConfig.AdvancedMode),nameof(AppConfig.CustomJvmArgs),nameof(AppConfig.UseHighPerformanceGpuForGame),nameof(AppConfig.WindowWidth),nameof(AppConfig.WindowHeight),nameof(AppConfig.IsolateVersionsByDefault),nameof(AppConfig.InstanceDirectoryIsolationDefaults),nameof(AppConfig.DefaultAutoJoinWorldName),nameof(AppConfig.InstanceMigrationBackupDirectory),nameof(AppConfig.InstanceMigrationRequireDurableBackup),nameof(AppConfig.InstanceMigrationCleanModsBeforeTest) };
    private static Dictionary<string,string> Capture(AppConfig config) => ConfigProperties.ToDictionary(name=>name,name=>JsonSerializer.Serialize(typeof(AppConfig).GetProperty(name)!.GetValue(config)),StringComparer.Ordinal);

    public GlobalInstanceDefaultsEditor(MainWindow owner)
    {
        _owner = owner;
        var panel = new StackPanel(); Content = panel;
        panel.Children.Add(Note(XCL2.App.Services.Loc.T("Str_Legacy_dc1c784f40026000", "以下是所有实例的默认值。实例已有的单独设置继续优先；保存只影响下次启动，不会搬动现有文件。")));
        var java = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_8c8fe4727cf030a3", "1 · Java 运行环境"));
        _java.DisplayMemberPath = "DisplayText";
        _java.Items.Add(new JavaListItem { Entry = null });
        foreach (var item in owner.ConfigService.Config.InstalledJavas) _java.Items.Add(new JavaListItem { Entry = item });
        Field(java, XCL2.App.Services.Loc.T("Str_Legacy_75806fd8fd330aab", "默认 Java（不指定时自动匹配）"), _java);
        Toggle(java, _match, XCL2.App.Services.Loc.T("Str_Legacy_35bcda0bacc0364a", "要求 Java 主版本与游戏需求匹配"));
        var memory = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_9419a2c080d8b5df", "2 · 内存分配"));
        Field(memory, XCL2.App.Services.Loc.T("Str_Legacy_fb95279eea00e7fb", "初始内存（MB，可输入 2GB）"), _minimum); Field(memory, XCL2.App.Services.Loc.T("Str_Legacy_a5f620a5e37ddbfd", "最大内存（MB）"), _maximum);
        Toggle(memory, _dynamic, XCL2.App.Services.Loc.T("Str_Legacy_d668e729eb6a6b50", "启用动态内存分配（每次启动重新计算）"));
        foreach (var mode in Enum.GetValues<MemoryAllocationMode>()) _memoryMode.Items.Add(new ComboBoxItem { Tag = mode, Content = mode switch { MemoryAllocationMode.FixedRange => XCL2.App.Services.Loc.T("Str_Legacy_d6ac78975bbb7afa", "固定容量范围"), MemoryAllocationMode.TotalPercentage => XCL2.App.Services.Loc.T("Str_Legacy_a6df2a08fa8b8041", "总物理内存百分比"), _ => mode.ToString() } });
        Field(memory, XCL2.App.Services.Loc.T("Str_Legacy_bb7b717aae84c2b1", "动态分配方式（详细范围沿用主设置）"), _memoryMode);
        memory.Children.Add(Note(XCL2.App.Services.Loc.T("Str_Legacy_4e15d32fe0373896", "实例手动内存优先于全局动态分配；32 位 Java 与可用物理内存仍会在启动前复核。")));
        var jvm = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_b43fa737fb5a5264", "3 · JVM 参数")); Toggle(jvm, _advanced, XCL2.App.Services.Loc.T("Str_Legacy_42aff9bb389837cd", "启用高级模式（自定义 JVM 参数在此模式生效）"));
        _jvm.AcceptsReturn = true; _jvm.TextWrapping = TextWrapping.Wrap; _jvm.MinHeight = 72;
        Field(jvm, XCL2.App.Services.Loc.T("Str_Legacy_8a2c3b735dd54fdc", "全局自定义 JVM 参数"), _jvm);
        JvmHelp.Attach(_jvm, _advanced);
        jvm.Children.Add(Note(XCL2.App.Services.Loc.T("Str_Legacy_87120d5a3cc7f089", "请保留正确的参数引号；每个实例仍可覆盖这些参数。安全参数整理在启动前执行。")));
        var display = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_4bdaf010316c51b6", "4 · 显卡与游戏窗口")); Toggle(display, _gpu, XCL2.App.Services.Loc.T("Str_Legacy_bd94d0c88ed97157", "优先使用高性能独立显卡"));
        Field(display, XCL2.App.Services.Loc.T("Str_Legacy_cd40deb83f739782", "默认游戏窗口宽度"), _width); Field(display, XCL2.App.Services.Loc.T("Str_Legacy_9d7d8b4571b5a992", "默认游戏窗口高度"), _height);
        var folders = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_ef75fe2610410b86", "5 · 目录隔离")); Toggle(folders, _isolate, XCL2.App.Services.Loc.T("Str_Legacy_38741f035f030df3", "默认使用独立实例目录"));
        foreach (var (key,label) in DirectoryLabels)
        {
            var combo = MakeIsolationCombo(); _directory.Add(key,combo); Field(folders,label,combo);
        }
        folders.Children.Add(Note(XCL2.App.Services.Loc.T("Str_Legacy_81c1a2d15a8e8adc", "“跟随整体”使用上方默认隔离开关；混合布局会在实例内引用共享目录。若目标已有文件，启动会报告冲突路径；请先保留两边文件并整理目录，不会静默覆盖。")));
        var world = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_3003ca87a5f6b28c", "6 · 启动后进入世界")); Field(world, XCL2.App.Services.Loc.T("Str_Legacy_87a1e687e38d2f9d", "默认存档文件夹名（留空关闭）"), _world);
        world.Children.Add(Note(XCL2.App.Services.Loc.T("Str_Legacy_4fb974f38a16ae7f", "仅对实际存在的同名存档生效。游戏须支持官方 Quick Play；旧版本、缺失存档或连接服务器时需要手动选择。这里不创建世界。")));
        var migration = Group(panel, XCL2.App.Services.Loc.T("Str_Legacy_fb327cbf5311bdcf", "7 · 实例迁移与恢复"));
        Field(migration, XCL2.App.Services.Loc.T("Str_Legacy_3dd49613b651edce", "默认备份父目录（执行迁移前仍可更改）"), _backup);
        var browse = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_0a0f6129ca171508", "选择备份目录…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,4,0,8) };
        browse.Click += (_,_) => { var path = ChooseFolder(XCL2.App.Services.Loc.T("Str_Legacy_c33e1b2b8d7bc76b", "选择实例迁移备份父目录")); if (path != null) _backup.Text=path; }; migration.Children.Add(browse);
        Toggle(migration,_requireBackup,XCL2.App.Services.Loc.T("Str_Legacy_d33b261a648d3ac2", "默认要求创建实例和用户数据备份")); Toggle(migration,_cleanMods,XCL2.App.Services.Loc.T("Str_Legacy_488d8e85818514be", "迁移验证先使用干净的 mods 目录（原模组移入救援副本）"));
        migration.Children.Add(Note(XCL2.App.Services.Loc.T("Str_Legacy_ea25cc25fa1714c3", "跳过实例和用户数据备份仍须在每次迁移时确认两次；事务救援副本与回滚记录不会省略。")));
        var save = new Button { Content=XCL2.App.Services.Loc.T("Str_Legacy_0e28b8a8df136bf4", "保存全局实例默认设置"), HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,14,0,0), Padding=new Thickness(14,8,14,8) };
        save.SetResourceReference(StyleProperty,"PrimaryButton"); save.Click += (_,_)=> Save(); panel.Children.Add(save); panel.Children.Add(_state);
        Reload();
    }

    internal static readonly (string Key,string Label)[] DirectoryLabels = { ("Mods",XCL2.App.Services.Loc.T("Str_Legacy_a3aa7822a091ca66", "模组 mods")),("Saves",XCL2.App.Services.Loc.T("Str_Legacy_b5122a1a29b31fbb", "存档 saves")),("ResourcePacks",XCL2.App.Services.Loc.T("Str_Legacy_9600bbc8f80e448a", "资源包 resourcepacks")),("ShaderPacks",XCL2.App.Services.Loc.T("Str_Legacy_7637b8483da00844", "光影 shaderpacks")),("Config",XCL2.App.Services.Loc.T("Str_Legacy_a0be2904ab3ab15a", "配置 config")) };
    internal static ComboBox MakeIsolationCombo()
    {
        var c=new ComboBox(); c.Items.Add(new ComboBoxItem { Content=XCL2.App.Services.Loc.T("Str_Legacy_493be795bdf860a2", "跟随整体 / 全局"), Tag="Follow" });
        c.Items.Add(new ComboBoxItem { Content=XCL2.App.Services.Loc.T("Str_Legacy_db09c22a66ec4e27", "独立目录"), Tag="Private" }); c.Items.Add(new ComboBoxItem { Content=XCL2.App.Services.Loc.T("Str_Legacy_48d56c8ba4664781", "共享目录"), Tag="Shared" }); return c;
    }
    internal static bool? ReadIsolation(ComboBox c) => ((c.SelectedItem as ComboBoxItem)?.Tag as string) switch { "Private"=>true,"Shared"=>false,_=>null };
    internal static void SelectIsolation(ComboBox c,bool? v) => c.SelectedIndex=v switch { true=>1,false=>2,_=>0 };
    internal static string? ChooseFolder(string title)
    {
        var dialog = new CompatibleFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
    private static TextBlock Note(string s) { var t=new TextBlock { Text=s,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,10),FontSize=12 }; t.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondaryBrush");return t; }
    private static StackPanel Group(Panel p,string title) { var s=new StackPanel(); var e=new Expander { Header=title,Content=s,IsExpanded=false,Margin=new Thickness(0,5,0,5),Padding=new Thickness(0,5,0,5) };p.Children.Add(e);return s; }
    private static void Field(Panel p,string label,Control c) { AutomationProperties.SetName(c,label);p.Children.Add(new TextBlock { Text=label,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4) });c.MinHeight=32;p.Children.Add(c); }
    private static void Toggle(Panel p,CheckBox c,string label) { AutomationProperties.SetName(c,label);c.Content=new TextBlock { Text=label,TextWrapping=TextWrapping.Wrap }; c.Margin=new Thickness(0,8,0,4);p.Children.Add(c); }
    public void Reload()
    {
        var c=_owner.ConfigService.Config;
        _java.SelectedItem=_java.Items.Cast<JavaListItem>().FirstOrDefault(x=>x.Entry?.Id==c.SelectedJavaId) ?? _java.Items[0];
        _match.IsChecked=c.EnforceJavaVersionMatch;_minimum.Text=c.MinMemoryMb.ToString();_maximum.Text=c.MaxMemoryMb.ToString();_dynamic.IsChecked=c.EnableMemoryOptimization;
        _memoryMode.SelectedItem=_memoryMode.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,c.MemoryAllocationMode));
        _advanced.IsChecked=c.AdvancedMode;_jvm.Text=c.CustomJvmArgs ?? "";_gpu.IsChecked=c.UseHighPerformanceGpuForGame;_width.Text=c.WindowWidth.ToString();_height.Text=c.WindowHeight.ToString();
        _isolate.IsChecked=c.IsolateVersionsByDefault;
        foreach(var (key,_) in DirectoryLabels) SelectIsolation(_directory[key],(bool?)typeof(InstanceDirectoryIsolationOverrides).GetProperty(key)!.GetValue(c.InstanceDirectoryIsolationDefaults ?? new InstanceDirectoryIsolationOverrides()));
        _world.Text=c.DefaultAutoJoinWorldName ?? "";_backup.Text=c.InstanceMigrationBackupDirectory ?? "";_requireBackup.IsChecked=c.InstanceMigrationRequireDurableBackup;_cleanMods.IsChecked=c.InstanceMigrationCleanModsBeforeTest;
        _loadedValues=Capture(c);_loadedDirectory=(c.InstanceDirectoryIsolationDefaults ?? new InstanceDirectoryIsolationOverrides()).Copy();
    }
    public bool Save()
    {
        try
        {
            if(!InputExperiencePolicy.TryParseMemoryMb(_minimum.Text,true,out var min)||!InputExperiencePolicy.TryParseMemoryMb(_maximum.Text,true,out var max)||min>max)
                throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_f584ab20087da249", "请输入有效内存，且初始内存不得大于最大内存。"));
            if(!int.TryParse(_width.Text,out var width)||!int.TryParse(_height.Text,out var height)||width<320||height<240||width>16384||height>16384)
                throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_f08cfe1bcaba9644", "游戏窗口宽度应为 320–16384，高度应为 240–16384。"));
            var world=_world.Text.Trim(); ValidateWorldName(world);
            if(!string.IsNullOrWhiteSpace(_backup.Text)&&!Path.IsPathFullyQualified(_backup.Text.Trim())) throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_b931baf6ea812174", "备份目录需要使用完整路径。"));
            if(!string.IsNullOrWhiteSpace(_jvm.Text)) LauncherService.SplitArgsRespectingQuotes(_jvm.Text);
            var c=_owner.ConfigService.Config;
            var before=ConfigProperties.ToDictionary(name=>name,name=>typeof(AppConfig).GetProperty(name)!.GetValue(c),StringComparer.Ordinal);
            var old=(c.SelectedJavaId,c.JavaPath,c.EnforceJavaVersionMatch,c.MinMemoryMb,c.MaxMemoryMb,c.EnableMemoryOptimization,c.MemoryAllocationMode,c.AdvancedMode,c.CustomJvmArgs,c.UseHighPerformanceGpuForGame,c.WindowWidth,c.WindowHeight,c.IsolateVersionsByDefault,c.InstanceDirectoryIsolationDefaults,c.DefaultAutoJoinWorldName,c.InstanceMigrationBackupDirectory,c.InstanceMigrationRequireDurableBackup,c.InstanceMigrationCleanModsBeforeTest);
            try
            {
                var java=(_java.SelectedItem as JavaListItem)?.Entry;c.SelectedJavaId=java?.Id;
                if(!_loadedValues.TryGetValue(nameof(AppConfig.SelectedJavaId),out var loadedJava)||loadedJava!=JsonSerializer.Serialize(java?.Id))c.JavaPath=java?.JavawPath;
                c.EnforceJavaVersionMatch=_match.IsChecked==true;c.MinMemoryMb=min;c.MaxMemoryMb=max;c.EnableMemoryOptimization=_dynamic.IsChecked==true;
                c.MemoryAllocationMode=(_memoryMode.SelectedItem as ComboBoxItem)?.Tag is MemoryAllocationMode mode?mode:MemoryAllocationMode.FixedRange;
                c.AdvancedMode=_advanced.IsChecked==true;c.CustomJvmArgs=string.IsNullOrWhiteSpace(_jvm.Text)?null:_jvm.Text.Trim();c.UseHighPerformanceGpuForGame=_gpu.IsChecked==true;c.WindowWidth=width;c.WindowHeight=height;c.IsolateVersionsByDefault=_isolate.IsChecked==true;
                var dirs=new InstanceDirectoryIsolationOverrides();
                foreach(var(key,_)in DirectoryLabels)
                {
                    var property=typeof(InstanceDirectoryIsolationOverrides).GetProperty(key)!;
                    var draftValue=ReadIsolation(_directory[key]);
                    var value=Equals(draftValue,property.GetValue(_loadedDirectory)) ? property.GetValue(c.InstanceDirectoryIsolationDefaults ?? new InstanceDirectoryIsolationOverrides()) : draftValue;
                    property.SetValue(dirs,value);
                }
                c.InstanceDirectoryIsolationDefaults=dirs;
                c.DefaultAutoJoinWorldName=world.Length==0?null:world;c.InstanceMigrationBackupDirectory=string.IsNullOrWhiteSpace(_backup.Text)?null:_backup.Text.Trim();c.InstanceMigrationRequireDurableBackup=_requireBackup.IsChecked!=false;c.InstanceMigrationCleanModsBeforeTest=_cleanMods.IsChecked!=false;
                // Apply only edits made in this editor; a later save elsewhere wins over untouched fields.
                var draft=Capture(c);
                var changed=InstanceDefaultsEditPolicy.ChangedKeys(_loadedValues,draft,before.ToDictionary(pair=>pair.Key,pair=>JsonSerializer.Serialize(pair.Value),StringComparer.Ordinal));
                foreach(var name in ConfigProperties)
                {
                    var property=typeof(AppConfig).GetProperty(name)!;
                    if(_loadedValues.TryGetValue(name,out var loaded) && draft[name]==loaded) property.SetValue(c,before[name]);
                    else if(!changed.Contains(name)) property.SetValue(c,before[name]);
                }
                _owner.ConfigService.Save();LastSavedProperties=changed;

            }
            catch { (c.SelectedJavaId,c.JavaPath,c.EnforceJavaVersionMatch,c.MinMemoryMb,c.MaxMemoryMb,c.EnableMemoryOptimization,c.MemoryAllocationMode,c.AdvancedMode,c.CustomJvmArgs,c.UseHighPerformanceGpuForGame,c.WindowWidth,c.WindowHeight,c.IsolateVersionsByDefault,c.InstanceDirectoryIsolationDefaults,c.DefaultAutoJoinWorldName,c.InstanceMigrationBackupDirectory,c.InstanceMigrationRequireDurableBackup,c.InstanceMigrationCleanModsBeforeTest)=old;throw; }
            Reload();_state.Text=XCL2.App.Services.Loc.T("Str_Legacy_b26352556418615c", "已保存。未设置单独覆盖的实例将在下次启动使用这些默认值。");Saved?.Invoke(this,EventArgs.Empty);return true;
        }
        catch(Exception error) { _state.Text=XCL2.App.Services.Loc.F("Str_Legacy_e1b05a819f173f9c", "未保存：{0}", (error.Message));return false; }
    }
    internal static void ValidateWorldName(string value)
    {
        if(!InstanceDefaultsEditPolicy.IsWorldFolderName(value)) throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_1b5894bb1c800e2f", "世界名称只填写 saves 下的文件夹名，不能包含路径分隔符、相对路径或 Windows 保留名称。"));
    }
}

public sealed class GlobalInstanceDefaultsDialog : OverlayDialogControl
{
    public GlobalInstanceDefaultsDialog(MainWindow owner)
    {
        var root=new Grid { Margin=new Thickness(16) };root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });root.RowDefinitions.Add(new RowDefinition());root.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        var title=new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_6165a3139dd1636b", "全局实例默认设置"),FontSize=20,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,12) };root.Children.Add(title);
        var editor=new GlobalInstanceDefaultsEditor(owner);var scroll=new ScrollViewer { Content=editor,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };Grid.SetRow(scroll,1);root.Children.Add(scroll);
        var close=new Button { Content=XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"),HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0),Padding=new Thickness(14,7,14,7) };close.Click+=(_,_)=>CloseWith(null);var footer=new ScrollViewer { Content=close,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;
        OverlayViewportSizing.Observe(this,owner,available=> { Width=Math.Min(650,available.Width);Height=Math.Min(740,available.Height);root.Margin=new Thickness(Height<300?8:16);title.Visibility=Height<240?Visibility.Collapsed:Visibility.Visible;footer.MaxHeight=Math.Max(1,Height*.35); });
    }
    public static Expander CreateSettingsExpander(MainWindow owner, EventHandler? saved = null)
    {
        var expander=new Expander { Header=new TextBlock { Text=XCL2.App.Services.Loc.T("Str_Legacy_c66b87a7cf89b15c", "全局实例默认设置 · Java、内存、目录、启动与迁移"),TextWrapping=TextWrapping.Wrap },Margin=new Thickness(0,8,0,8) };
        expander.Expanded+=(_,_)=> { if(expander.Content==null) { var editor=new GlobalInstanceDefaultsEditor(owner); if(saved!=null)editor.Saved+=saved; expander.Content=editor; } };return expander;
    }
}
