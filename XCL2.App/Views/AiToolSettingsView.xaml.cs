using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AiToolSettingsView : UserControl
{
    private readonly List<AiToolSettingsRow> _rows;
    private ICollectionView? _view;
    private bool _batch;
    internal event Action<Dictionary<string,AiToolPreference>>? ApplyRequested;
    internal event Action? CancelRequested;
    internal AiToolSettingsView(AiAssistantConfig config)
    {
        _rows = AiToolRegistry.Default.All.OrderBy(t=>t.Category).ThenBy(t=>t.Name,StringComparer.Ordinal)
            .Select(t=>new AiToolSettingsRow(t,config)).ToList();
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = item => item is AiToolSettingsRow row && Matches(row);
        ToolList.ItemsSource = _view;
        foreach(var row in _rows)row.PropertyChanged += (_,_)=> {if(!_batch)UpdateCount();};
        Loaded += (_,_)=>SearchBox.Focus();
        PreviewKeyDown += (_,e)=>{if(e.Key==Key.Escape){e.Handled=true;CancelRequested?.Invoke();}};
        UpdateCount();
    }
    private bool Matches(AiToolSettingsRow row)
    {
        var category=(CategoryBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var query=SearchBox.Text.Trim();
        return (category.Length==0||category==row.Category)&&(query.Length==0||row.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||row.Description.Contains(query,StringComparison.OrdinalIgnoreCase));
    }
    private void FilterChanged(object sender,RoutedEventArgs e){_view?.Refresh();if(_view!=null)UpdateCount();}
    private void UpdateCount()
    {
        if(_view==null)return;
        CountText.Text=$"已启用 {_rows.Count(r=>r.Enabled)} / {_rows.Count}；完整说明 {_rows.Count(r=>r.Enabled&&r.Full)}，索引 {_rows.Count(r=>r.Enabled&&!r.Full)}；当前显示 {_view.Cast<object>().Count()} 项";
    }
    private void BatchClick(object sender,RoutedEventArgs e)
    {
        var action=(sender as Button)?.Tag as string;_batch=true;
        try{foreach(var row in _rows)
        {
            if(action=="enable")row.Enabled=true;else if(action=="disable")row.Enabled=false;
            else if(action=="index")row.Mode=AiToolDescriptionMode.Index;else if(action=="full")row.Mode=AiToolDescriptionMode.Full;
            else if(action=="reset"){row.Enabled=true;row.Mode=AiToolDescriptionMode.Default;}
        }}finally{_batch=false;UpdateCount();}
    }
    private void ApplyClick(object sender,RoutedEventArgs e)=>ApplyRequested?.Invoke(_rows.Where(r=>!r.Enabled||r.Mode!=AiToolDescriptionMode.Default)
        .ToDictionary(r=>r.Name,r=>new AiToolPreference{Enabled=r.Enabled,DescriptionMode=r.Mode},StringComparer.Ordinal));
    private void CancelClick(object sender,RoutedEventArgs e)=>CancelRequested?.Invoke();
}

public sealed class AiToolSettingsRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name{get;}
    public string Category{get;}
    public string Description{get;}
    public string ScopeLabel{get;}
    private readonly bool _defaultFull;
    private bool _enabled;
    public bool Enabled{get=>_enabled;set{if(_enabled==value)return;_enabled=value;Changed();}}
    private AiToolDescriptionMode _mode;
    public AiToolDescriptionMode Mode{get=>_mode;set{if(_mode==value)return;_mode=value;Changed();}}
    public bool Full=>Mode==AiToolDescriptionMode.Full||Mode==AiToolDescriptionMode.Default&&_defaultFull;
    public string EffectiveLabel=>!Enabled?"已禁用":Full?"本次发送完整说明与参数":"本次发送索引；AI 可按需读取说明";
    internal AiToolSettingsRow(AiToolDefinition tool,AiAssistantConfig config)
    {
        Name=tool.Name;Category=tool.Category;Description=tool.Description;
        ScopeLabel=tool.Category+" · "+(tool.Scope switch{AiToolScope.Pure=>"仅处理输入数据",AiToolScope.WorkspaceRead=>"只读工作目录",AiToolScope.Workspace=>"在工作目录生成文件",_=>"媒体捕获，需授权"});
        _defaultFull=AiToolPreferences.SendsFull(new AiAssistantConfig(),Name);
        _enabled=AiToolPreferences.IsEnabled(config,Name);_mode=config.ToolPreferences?.GetValueOrDefault(Name)?.DescriptionMode??AiToolDescriptionMode.Default;
        if(!Enum.IsDefined(_mode))_mode=AiToolDescriptionMode.Default;
    }
    private void Changed(){PropertyChanged?.Invoke(this,new(null));}
}
