using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class HiddenItemsWindow : OverlayDialogControl
{
    private readonly List<HideGroupViewModel> _featureGroups;
    private readonly List<HideGroupViewModel> _settingGroups;

    /// <summary>点"确定"之后，用户最终勾选的「功能隐藏」key 集合。</summary>
    public HashSet<string> ResultFeatureKeys { get; private set; } = new();

    /// <summary>点"确定"之后，用户最终勾选的「隐藏设置项」key 集合（含大类 key 和单项 key）。</summary>
    public HashSet<string> ResultSettingKeys { get; private set; } = new();

    public HiddenItemsWindow(IEnumerable<string> checkedFeatureKeys, IEnumerable<string> checkedSettingKeys)
    {
        InitializeComponent();

        var featureSet = new HashSet<string>(checkedFeatureKeys);
        var settingSet = new HashSet<string>(checkedSettingKeys);

        // 「功能隐藏」的大类在 FeatureVisibilityService 里没有自己的 key（它只是个分组标题），
        // 所以这里的大项勾选框是纯粹的"全选/全不选"开关，GroupKey 传 null，不会被写进结果集合。
        _featureGroups = FeatureVisibilityService.Groups
            .Select(g => new HideGroupViewModel(
                g.GroupLabel,
                groupKey: null,
                g.Items.Select(i => new HideItemViewModel(i.Label, i.Key, featureSet.Contains(i.Key))),
                OnAnyChanged))
            .ToList();

        // 「隐藏设置项」的大类有自己的 key，勾上表示"整类隐藏"，它本身也要进结果集合。
        _settingGroups = SettingsVisibilityService.Groups
            .Select(g => new HideGroupViewModel(
                g.GroupLabel,
                groupKey: g.Key,
                g.Items.Select(i => new HideItemViewModel(i.Label, i.Key, settingSet.Contains(g.Key) || settingSet.Contains(i.Key))),
                OnAnyChanged,
                groupSelfChecked: settingSet.Contains(g.Key)))
            .ToList();

        if (Application.Current?.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(860, size.Width); Height = Math.Min(640, size.Height); });
        FilterInput.TextChanged += (_,_) => FilterChoices();
        OnlyChosen.Click += (_,_) => FilterChoices();
        ClearSearch.Click += (_,_) => { OnlyChosen.IsChecked = false; FilterInput.Clear(); FilterChoices(); FilterInput.Focus(); };
        FilterChoices();
        RefreshSummary();
    }

    private void FilterChoices()
    {
        var query = FilterInput.Text.Trim();
        IEnumerable<HideGroupViewModel> Filter(IEnumerable<HideGroupViewModel> groups)
        {
            foreach (var group in groups)
            {
                var matchAll = group.GroupLabel.Contains(query, StringComparison.OrdinalIgnoreCase);
                group.VisibleItems = group.Items.Where(i => (OnlyChosen.IsChecked != true || i.IsChecked) &&
                    (matchAll || i.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    i.Key.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
                if (group.VisibleItems.Count != 0) yield return group;
            }
        }
        FeatureGroupList.ItemsSource = Filter(_featureGroups).ToList();
        SettingGroupList.ItemsSource = Filter(_settingGroups).ToList();
    }
    private bool _pendingFilter;
    private void OnAnyChanged()
    {
        RefreshSummary();
        if (OnlyChosen.IsChecked != true || _pendingFilter) return;
        _pendingFilter = true;
        Dispatcher.InvokeAsync(() => { _pendingFilter = false; FilterChoices(); });
    }

    private void RefreshSummary()
    {
        // SummaryText 在 InitializeComponent 之后才存在；构造期间的第一次回调可能早于它，
        // 所以这里容错一下，不然构造大量 VM 时会在第一个子项回调上直接 NRE。
        if (SummaryText == null) return;
        var features = _featureGroups.Sum(g => g.Items.Count(i => i.IsChecked));
        var settings = _settingGroups.Sum(g => g.Items.Count(i => i.IsChecked) + (g.GroupSelfChecked ? 1 : 0));
        SummaryText.Text = features == 0 && settings == 0
            ? XCL2.App.Services.Loc.T("Str_Legacy_602333af40d1e3ea", "当前没有隐藏任何东西。")
            : XCL2.App.Services.Loc.F("Str_Legacy_19d21bd2846849c9", "已勾选：功能 {0} 项、设置 {1} 项。点“确定”回到设置页，再点“保存设置”才会真正生效。", (features), (settings));
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        // 只清当前该标签页，不是两页一起清——用户在"隐藏设置项"页点"全部取消勾选"，
        // 十有八九没打算把另一页的功能隐藏也一并清掉，那属于破坏性的意外。
        var target = Tabs.SelectedIndex == 0 ? _featureGroups : _settingGroups;
        foreach (var group in target) group.GroupChecked = false;
        RefreshSummary();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        ResultFeatureKeys = new HashSet<string>(
            _featureGroups.SelectMany(g => g.Items).Where(i => i.IsChecked).Select(i => i.Key));

        ResultSettingKeys = new HashSet<string>(
            _settingGroups.SelectMany(g => g.Items).Where(i => i.IsChecked).Select(i => i.Key));
        foreach (var group in _settingGroups.Where(g => g.GroupSelfChecked && g.GroupKey != null))
            ResultSettingKeys.Add(group.GroupKey!);

        CloseWith(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWith(false);
}

/// <summary>「隐藏项目」窗口里的一个大项。承载两级勾选框之间的全部联动逻辑。</summary>
public sealed class HideGroupViewModel : INotifyPropertyChanged
{
    private readonly Action _onChanged;

    /// <summary>联动期间置位，避免"父改子 → 子回调改父 → 父再改子"这种来回打架的递归。
    /// 没有该标志，勾一次大项就会在两级之间反复弹跳，子项多的时候能明显卡住。</summary>
    private bool _syncing;

    public string GroupLabel { get; }

    /// <summary>大类自己的 key；为 null 表示该大项只是"全选开关"，不代表一条可保存的隐藏项
    /// （「功能隐藏」那一侧就是这种情况）。</summary>
    public string? GroupKey { get; }

    public List<HideItemViewModel> Items { get; }
    public List<HideItemViewModel> VisibleItems { get; internal set; } = new();

    /// <summary>大类自己是否被勾上（只有 GroupKey 非 null 时才有意义 = 整类隐藏）。</summary>
    public bool GroupSelfChecked { get; private set; }

    public HideGroupViewModel(string groupLabel, string? groupKey,
        IEnumerable<HideItemViewModel> items, Action onChanged, bool groupSelfChecked = false)
    {
        GroupLabel = groupLabel;
        GroupKey = groupKey;
        _onChanged = onChanged;
        GroupSelfChecked = groupSelfChecked;
        Items = items.ToList();

        foreach (var item in Items) item.Owner = this;
        RecomputeGroupState(notify: false);
    }

    private bool? _groupChecked;

    /// <summary>
    /// 三态：true = 这一类全部勾上，false = 全部没勾，null = 只勾了一部分。
    ///
    /// 界面上用户只能在 true/false 之间点（IsThreeState 让中间态可以*显示*出来，
    /// 但 WPF 的点击循环是 false → true → null → false；这里在 setter 里把用户点出来的
    /// null 直接当成 false 处理，因为"部分选中"是子项状态的结果，不该是用户能主动选的一档，
    /// 让它出现在点击循环里只会让人点三下才回到原点）。
    /// </summary>
    public bool? GroupChecked
    {
        get => _groupChecked;
        set
        {
            var target = value == true; // null（用户点出来的中间态）按"取消全选"处理
            if (_syncing)
            {
                // 来自 RecomputeGroupState 的内部更新：直接落值，不要反过来再写子项。
                _groupChecked = value;
                OnPropertyChanged();
                return;
            }

            _syncing = true;
            try
            {
                _groupChecked = target;
                GroupSelfChecked = GroupKey != null && target;
                foreach (var item in Items) item.SetCheckedSilently(target);
            }
            finally { _syncing = false; }

            OnPropertyChanged();
            _onChanged();
        }
    }

    internal void OnItemChanged()
    {
        if (_syncing) return;
        RecomputeGroupState(notify: true);
        _onChanged();
    }

    private void RecomputeGroupState(bool notify)
    {
        var checkedCount = Items.Count(i => i.IsChecked);
        bool? state = Items.Count == 0 ? GroupSelfChecked
            : checkedCount == Items.Count ? true
            : checkedCount == 0 ? false
            : null;

        // 全选时大类自己也算被隐藏（GroupKey 存在的那一侧），跟用户"我把这一整类关掉了"的
        // 心智一致；只勾了一部分时不动大类 key，否则会把没勾的那几条也一起藏掉。
        if (GroupKey != null) GroupSelfChecked = state == true;

        _syncing = true;
        try { GroupChecked = state; }
        finally { _syncing = false; }

        if (notify) OnPropertyChanged(nameof(GroupChecked));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>「隐藏项目」窗口里的一个小项。</summary>
public sealed class HideItemViewModel : INotifyPropertyChanged
{
    private bool _isChecked;

    public string Label { get; }
    public string Key { get; }
    internal HideGroupViewModel? Owner { get; set; }

    public HideItemViewModel(string label, string key, bool isChecked)
    {
        Label = label;
        Key = key;
        _isChecked = isChecked;
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            OnPropertyChanged();
            Owner?.OnItemChanged();
        }
    }

    /// <summary>父项联动时用：改值并通知界面，但**不**回调父项重算——那一轮重算由父项自己做，
    /// 让每个子项都触发一次会变成 O(n²)，正是子项多的大类点起来发卡的原因。</summary>
    internal void SetCheckedSilently(bool value)
    {
        if (_isChecked == value) return;
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
