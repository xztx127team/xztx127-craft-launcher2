using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class DownloadCenterPage : UserControl
{
    /// <summary>按当前实例及内容类别记住保存目录；切换目标不沿用另一实例的目录。
    /// 返回 null 表示取消，本次取消不改变记忆。</summary>
    private string? PromptSaveDirectory(string defaultDir, string itemName)
    {
        var suggestedDir = _downloadDirectoryMemory.Resolve(defaultDir);

        var title = Loc.F("Str_Legacy_11688edca5a9280e", "选择“{0}”的保存位置", itemName);
        var choice = NativeApprovalService.ShouldUseNative
            ? MessageBoxDialog.ShowYesNoCancel(Loc.F("Str_Legacy_c629c7e33390a7a1",
                "「{0}」将下载到：\n{1}\n\n点击「是」使用该目录，点击「否」选择其他目录，点击「取消」放弃本次下载。", itemName, suggestedDir), title)
            : MessageBoxDialog.ShowThreeChoice(suggestedDir, title,
                Loc.T("Str_Common_Cancel", "取消"), Loc.T("Str_Ui_Browse_Another_Location", "选择其他位置…"),
                Loc.T("Str_Ui_Start_Download", "开始下载"));

        if (choice == XclMessageResult.Cancel) return null;
        if (choice == XclMessageResult.Yes)
        {
            _downloadDirectoryMemory.Remember(defaultDir, suggestedDir);
            return suggestedDir;
        }

        // 选择其他位置时调起 Windows 原生资源管理器文件夹选择框，起始位置用当前建议目录，
        // 而不是每次都回到默认目录——同一会话内连续下载多个东西到同一个自定义目录时，
        // 不用每次都重新点好几层文件夹。
        var dialog = new XCL2.App.Services.CompatibleFolderDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Legacy_795fc93207655c22", "选择下载保存目录"),
            InitialDirectory = Directory.Exists(suggestedDir) ? suggestedDir : string.Empty
        };
        if (dialog.ShowDialog(_owner) != true) return null;

        _downloadDirectoryMemory.Remember(defaultDir, dialog.FolderName);
        return dialog.FolderName;
    }


    private readonly MainWindow _owner;
    private readonly ObservableCollection<VersionListItem> _online = new();
    private VersionManifestRoot? _manifestCache;

    private readonly ModrinthService _modrinth = new();
    private readonly FolderService _folderService = new();
    /// <summary>材质包/数据包/光影包结果列表：原来只装 Modrinth 的 ModrinthSearchHit，
    /// 现在改成统一的 UnifiedResourceItem，才能同时展示 Modrinth + CurseForge 两个来源的结果
    /// （对应 CurseForgeService.SearchResourcesAsync 补上的搜索能力）。</summary>
    private readonly ObservableCollection<UnifiedResourceItem> _resources = new();
    private ModrinthResourceType _currentResourceType = ModrinthResourceType.ResourcePack;
    private ModSource _currentResourceSource = ModSource.Combined;

    private readonly ObservableCollection<VersionListItem> _favorites = new();
    /// <summary>"我的收藏"面板里的三个社区资源分组：Mod / (材质包+数据包+光影包合并展示) / 地图。
    /// 分开成三个集合而不是复用 _mods/_resources/_maps，是因为那三个字段是"搜索结果"，
    /// 会被下一次搜索整体清空重填；收藏内容需要独立维护，不应该被搜索行为影响。</summary>
    private readonly ObservableCollection<UnifiedModItem> _favoriteMods = new();
    private readonly ObservableCollection<UnifiedResourceItem> _favoriteResources = new();
    private readonly ObservableCollection<FavoriteItem> _favoriteMaps = new();

    private readonly CurseForgeKeyService _curseForgeKeyService = new();
    private CurseForgeService? _curseForge;
    private readonly ObservableCollection<CurseForgeMod> _maps = new();

    private ModSearchService? _modSearch;
    private readonly ObservableCollection<UnifiedModItem> _mods = new();
    private readonly ObservableCollection<McModSearchHit> _mcModHits = new();
    private ModSource _currentModSource = ModSource.Combined;

    /// <summary>
    /// 是否已经跑完构造函数里的 InitializeComponent()。
    ///
    /// 崩溃根因：XAML 里左侧分类栏的 CatVersion 写了 IsChecked="True"，这会在
    /// InitializeComponent() 解析 XAML 树的过程中同步触发 Checked 事件——但此时
    /// InitializeComponent() 还没解析到下面"右侧内容区"里的 VersionPanel 等节点，
    /// 对应的自动生成字段还是 null，Category_Checked 里一读就是 NullReferenceException。
    /// 之前"游戏版本"恰好是唯一默认选中项时没触发过该问题，这次新增"我的收藏""地图"
    /// 分类后，生成的控件连接顺序变化，把该一直存在的时序隐患暴露了出来。
    ///
    /// 这里不依赖"调整 XAML 节点顺序"这种脆弱的偶然规避，而是显式跳过初始化阶段的事件：
    /// 构造函数在 InitializeComponent() 之后手动把 _initialized 置 true 并调用一次
    /// Category_Checked，补上被跳过的那次面板显隐，行为与之前完全一致。
    /// </summary>
    private bool _initialized;

    /// <summary>保存位置记忆按默认目标目录分组，避免实例或内容类别互相污染。</summary>
    private readonly DownloadDirectoryMemory _downloadDirectoryMemory = new();

    /// <summary>
    /// 记录每个分类是否已经自动加载过一次数据。切分类回来时（比如 游戏版本→Mod→游戏版本）
    /// 已经拉取过的数据没必要重新请求一次网络——用户没改任何筛选条件，列表内容不会变，
    /// 只是徒增等待和流量；只有"第一次进入该分类"才需要自动拉取。
    /// 手动点击各面板的"手动刷新/搜索"按钮，或改动筛选条件，会绕开该标记强制重新请求。
    /// </summary>
    private readonly HashSet<string> _autoLoadedCategories = new();

    /// <summary>
    /// 修复"在版本框输入版本后，进入模组下载页面不会自动匹配到该版本"的 bug：
    /// Mod/材质包(资源)/地图 三个分类各自有一个独立的游戏版本输入框，互相之间完全不同步。
    /// 用共享字段记录"用户最后一次手动填的版本号"，切换分类时同步到目标分类的版本框
    /// （仅当目标框为空时才填，不覆盖用户已有输入）。
    /// </summary>
    private string? _lastTypedGameVersion;

    private void SyncGameVersionBox(TextBox box)
    {
        if (string.IsNullOrWhiteSpace(box.Text) && !string.IsNullOrWhiteSpace(_lastTypedGameVersion))
            box.Text = _lastTypedGameVersion;
    }

    /// <summary>
    /// 筛选条件(搜索框文字/游戏版本号/加载器下拉框)变化时的统一防抖计时器：
    /// 用户连续打字时只在停顿 500ms 后真正发起一次网络请求，避免每敲一个字都请求一次接口。
    /// 同一时刻只会有一个筛选面板处于焦点，所以一个计时器 + 一个"待执行动作"字段就够用，
    /// 不需要给每个面板各自维护一份。
    /// </summary>
    private readonly DispatcherTimer _debounceTimer;
    private Action? _pendingDebouncedAction;

    /// <summary>
    /// 竞态保护：自动触发的搜索现在可能被连续、快速地发起（打字防抖后又切换分类等），
    /// 网络请求的返回顺序不保证和发出顺序一致——例如"a" "ap" "app" 三次搜索里，"a" 的请求
    /// 因为网络抖动比 "app" 后返回，如果不加保护，界面最终会错误地停留在 "a" 的搜索结果上。
    /// 每次真正发起请求前给对应序号自增并记录"这次发起时的序号"，写回结果前比对序号是否还是
    /// 最新的一次，不是最新的就丢弃这次结果，不更新界面。三个搜索面板（Mod/资源/地图）各自独立计数。
    /// </summary>
    private int _modSearchSeq;
    private int _resourceSearchSeq;
    private int _mapSearchSeq;
    private int _manifestRequestGeneration;
    private CancellationTokenSource? _manifestCancellation;

    /// <summary>
    /// 四个面板（Mod / 资源包 / 地图 / 游戏版本）各自独立的当前页码，从 0 开始，页大小固定 20。
    /// Mod/资源包/地图三个走真 API 分页（offset = pageIndex * PageSize，直接传给
    /// ModSearchService/CurseForgeService）；游戏版本面板数据本身是本地缓存的整份 manifest，
    /// 分页是纯本地 Skip/Take，不发网络请求，见 ApplyVersionFilter。
    /// </summary>
    private const int PageSize = 20;
    private int _modPageIndex;
    private int _resourcePageIndex;
    private int _mapPageIndex;
    private int _versionPageIndex;
    private IInputElement? _detailReturnFocus;

    /// <summary>Retain the list instance and its scroll/filter state while the detail
    /// page owns focus. Hidden content cannot receive clicks or keyboard traversal.</summary>
    private void ShowDetail(ModDetailPage page)
    {
        if (DetailHost.Visibility != Visibility.Visible) _detailReturnFocus = Keyboard.FocusedElement;
        ListPanelsHost.Visibility = Visibility.Hidden;
        page.UseHostPageTransition();
        PageTransitionBehavior.SetTransitionDirection(DetailHost, 1);
        DetailHost.Content = page;
        PreviewFluentTheme.ApplyTo(page);
        DetailHost.Visibility = Visibility.Visible;
    }

    private void HideDetail() => HideDetail(restoreFocus: true);

    private void HideDetail(bool restoreFocus)
    {
        DetailHost.Visibility = Visibility.Collapsed;
        DetailHost.Content = null;
        foreach (var panel in ListPanelsHost.Children.OfType<FrameworkElement>())
            PageTransitionBehavior.SetTransitionDirection(panel, -1);
        ListPanelsHost.Visibility = Visibility.Visible;
        if (restoreFocus && _detailReturnFocus is UIElement { IsVisible: true, IsEnabled: true } focus) Keyboard.Focus(focus);
        _detailReturnFocus = null;
    }

    public DownloadCenterPage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        InitializeWorkers();
        InitializeContextHints();
        InitializePreviewDownloads();
        KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None
                || DetailHost.Visibility != Visibility.Visible) return;
            HideDetail();
            e.Handled = true;
        };
        OnlineListBox.ItemsSource = _online;
        ResourceListBox.ItemsSource = _resources;
        FavoritesListBox.ItemsSource = _favorites;
        FavoriteModsListBox.ItemsSource = _favoriteMods;
        FavoriteResourcesListBox.ItemsSource = _favoriteResources;
        FavoriteMapsListBox.ItemsSource = _favoriteMaps;
        MapListBox.ItemsSource = _maps;
        ModListBox.ItemsSource = _mods;
        McModListBox.ItemsSource = _mcModHits;

        // 「显示预览版资源」勾选框：从配置恢复上次的选择，并同步给资源详情页做默认值。
        InitPreviewToggleFromConfig();

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            var action = _pendingDebouncedAction;
            _pendingDebouncedAction = null;
            action?.Invoke();
        };

        InitializeSearchExperience();
        _initialized = true;
        InitializeContinuousLists();
        InitializePluginSources();
        InitializeJavaDownloads();
        Category_Checked(CatVersion, new RoutedEventArgs()); // 补上初始化阶段被跳过的那次面板显隐
        Loaded += (_, _) =>
        {
            if (_manifestCache == null && _manifestCancellation == null && CatVersion.IsChecked == true)
                _ = FetchOnlineAsync();
        };
        Unloaded += (_, _) =>
        {
            ++_manifestRequestGeneration;
            BackgroundCatalogRequest.Cancel(_manifestCancellation);
            // Detach even when refreshing an existing cache: reloading this page must
            // never retain a canceled request as its active request.
            _manifestCancellation = null;
            if (_manifestCache == null) _autoLoadedCategories.Remove("version");
            VersionLoadingHost.Visibility = Visibility.Collapsed;
            VersionRefreshButton.IsEnabled = true;
            SetVersionCatalogStatus(null);
            ++_modSearchSeq;
            ++_resourceSearchSeq;
            ++_mapSearchSeq;
            _debounceTimer.Stop();
            _pendingDebouncedAction = null;
        };
    }

    /// <summary>
    /// 重置防抖计时器并把 action 设为"停顿后要执行的动作"，用于筛选条件变化时的自动重新请求。
    ///
    /// 崩溃根因：XAML 里筛选相关控件(游戏版本分类下拉框等)的默认选中项/默认值，会在
    /// InitializeComponent() 解析阶段同步触发 SelectionChanged/TextChanged，从而调用到这里——
    /// 但此时构造函数还没走到 "_debounceTimer = new DispatcherTimer(...)" 那一行，字段还是
    /// null，Stop() 直接空引用。同 Category_Checked 的时序问题，这里用同一个 _initialized
    /// 标记短路跳过，构造函数末尾会补跑一次真正需要的动作。
    /// </summary>
    private void Debounce(Action action)
    {
        if (!_initialized || _debounceTimer == null || _applyingSearchPreset) return;
        InvalidateExperienceSearches();
        if (IsSearchComposing) { _debounceTimer.Stop(); return; }
        _pendingDebouncedAction = action;
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void QuickStartWizard_Click(object sender, RoutedEventArgs e)
    {
        var wizard = new QuickStartWizardWindow(_owner);
        wizard.ShowDialog();
    }

    /// <summary>本地 Mod 管理入口：首页磁贴改版后（Mod 管理磁贴换成了"一键开始游戏"），
    /// ModManagerPage 需要一个可达的入口，放在下载中心顶部，紧邻"一键开始游戏"。
    /// 直接复用 MainWindow.NavigateToModManager，不重复实现导航逻辑。</summary>
    private void OpenModManager_Click(object sender, RoutedEventArgs e) => _owner.NavigateToModManager();

    private void Category_Checked(object sender, RoutedEventArgs e)
    {
        if (!_initialized) return; // InitializeComponent() 过程中触发的事件：控件树还没解析完，直接跳过
        if (sender is not RadioButton rb) return;
        var tag = rb.Tag as string ?? "";
        if (DetailHost.Visibility == Visibility.Visible) HideDetail(restoreFocus: false);
        foreach (var panel in ListPanelsHost.Children.OfType<FrameworkElement>())
            PageTransitionBehavior.SetTransitionDirection(panel, 1);

        VersionPanel.Visibility = Visibility.Collapsed;
        ModPanel.Visibility = Visibility.Collapsed;
        ResourcePanel.Visibility = Visibility.Collapsed;
        MapPanel.Visibility = Visibility.Collapsed;
        MapKeyMissingPanel.Visibility = Visibility.Collapsed;
        FavoritesPanel.Visibility = Visibility.Collapsed;
        BedrockDownloadHost.Visibility = Visibility.Collapsed;
        JavaPanel.Visibility = Visibility.Collapsed;

        switch (tag)
        {
            case "version":
                VersionPanel.Visibility = Visibility.Visible;
                if (ContinuousGames && _versionWindowInvalid && _manifestCache != null) ApplyVersionFilter();
                if (_autoLoadedCategories.Add("version")) _ = FetchOnlineAsync();
                break;
            case "java":
                JavaPanel.Visibility = Visibility.Visible;
                if (_javaCatalogCancellation == null && JavaAssetList.Items.Count == 0) _ = LoadJavaCatalogAsync();
                break;
            case "bedrock":
                OpenBedrockDownloads();
                break;
            case "mod":
                ModPanel.Visibility = Visibility.Visible;
                {
                    var hadNoText = string.IsNullOrWhiteSpace(ModGameVersionBox.Text);
                    SyncGameVersionBox(ModGameVersionBox);
                    var justFilled = hadNoText && !string.IsNullOrWhiteSpace(ModGameVersionBox.Text);
                    if (!_applyingSearchPreset && (_autoLoadedCategories.Add("mod") || justFilled || (ContinuousResources && _continuousMods.NeedsReset))) _ = RunModSearchAsync();
                }
                break;
            case "resourcepack":
                SwitchResourceCategory(ModrinthResourceType.ResourcePack, XCL2.App.Services.Loc.T("Str_Ui_Resource_Pack_Downloads", "材质包下载"));
                break;
            case "datapack":
                SwitchResourceCategory(ModrinthResourceType.DataPack, XCL2.App.Services.Loc.T("Str_Legacy_98ccc015ae47b58d", "数据包下载"));
                break;
            case "shader":
                SwitchResourceCategory(ModrinthResourceType.Shader, XCL2.App.Services.Loc.T("Str_Legacy_ff2f0ee2b05f5634", "光影包下载"));
                break;
            case "modpack":
                SwitchResourceCategory(ModrinthResourceType.Modpack, XCL2.App.Services.Loc.T("Str_Legacy_f7756ce4b609109d", "整合包下载"));
                break;
            case "map":
                if (_curseForgeKeyService.HasKey())
                {
                    MapPanel.Visibility = Visibility.Visible;
                    var hadNoText = string.IsNullOrWhiteSpace(MapGameVersionBox.Text);
                    SyncGameVersionBox(MapGameVersionBox);
                    var justFilled = hadNoText && !string.IsNullOrWhiteSpace(MapGameVersionBox.Text);
                    if (_autoLoadedCategories.Add("map") || justFilled || (ContinuousResources && _continuousMaps.NeedsReset)) _ = RunMapSearchAsync();
                }
                else
                {
                    MapKeyMissingPanel.Visibility = Visibility.Visible;
                }
                break;
            case "favorites":
                FavoritesPanel.Visibility = Visibility.Visible;
                RefreshFavorites();
                break;
        }
    }

    private void GoToSettingsForKey_Click(object sender, RoutedEventArgs e) => _owner.NavigateToSettings();

    /// <summary>
    /// 供其他页面跳转时调用：切到「Mod」分类，把搜索框填成给定关键词，并立即触发一次搜索。
    /// 目前用于「联机」页"一键搜索安装红石联机模组"的入口——不重新实现下载逻辑，
    /// 直接复用这里现成的 Modrinth 综合搜索 + 卡片内联展开下载。
    /// </summary>
    public void SelectModCategoryAndSearch(string keyword)
    {
        CatMod.IsChecked = true; // 触发 Category_Checked，切换到 Mod 面板
        _autoLoadedCategories.Add("mod"); // 标记已加载，避免 Category_Checked 里再触发一次空关键词搜索
        ModSearchBox.Text = keyword;
        _modPageIndex = 0;
        _ = RunModSearchAsync(showHints: true);
    }

    /// <summary>
    /// 供命令行参数 --d --版本 X --加载器 Y 调用：切到「版本」分类（下载中心默认分类，
    /// 这里显式点一下保证从其它分类跳过来时也能正确切回），把版本搜索框填成给定的
    /// 版本号并按版本筛选出结果。加载器目前只做提示（弹一句 Toast 告诉用户点开
    /// "下载安装"后要选哪个加载器）——真正的加载器选择需要走 LoaderChoiceDialog 该
    /// 交互式弹窗，不适合在命令行这种无人值守场景里代替用户点掉，保留由用户在看到
    /// 筛选好的版本列表后自己点选，避免命令行一步操作就把游戏目录悄悄改成跟预期不符的
    /// 加载器版本。
    /// </summary>
    public void PrepareVersionSelection(string mcVersion, string? loader)
    {
        CatVersion.IsChecked = true; // 触发 Category_Checked，确保切到版本面板
        VersionSearchBox.Text = mcVersion;
        ApplyVersionFilterFromOutside();

        if (!string.IsNullOrWhiteSpace(loader))
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_81d81e6a28ed196f", "已按版本号「{0}」筛选，点击下载安装后请选择「{1}」加载器。", (mcVersion), (loader)));
        }
    }

    /// <summary>ApplyVersionFilter 是 private，命令行入口在页面外部调用，包一层 public 转发。</summary>
    private void ApplyVersionFilterFromOutside() => ApplyVersionFilter();

    public void SelectResourceCategoryAndSearch(ModrinthResourceType type, string keyword)
    {
        var radio = type switch
        {
            ModrinthResourceType.DataPack => CatDataPack,
            ModrinthResourceType.Shader => CatShader,
            _ => CatResourcePack
        };
        // 关键词要先填好，再触发 RadioButton 选中——IsChecked=true 会同步触发
        // Category_Checked -> SwitchResourceCategory 并可能立即发起一次搜索，
        // 顺序反了会先拿旧关键词/空关键词搜一次、白白多打一次请求。
        ResourceSearchBox.Text = keyword;
        _resourcePageIndex = 0;
        radio.IsChecked = true;
        // 保险起见再显式跑一次，覆盖"类型没变、SwitchResourceCategory 内部判断命中
        // _lastLoadedResourceType 未变而跳过搜索"这种边界情况（比如收藏面板里连续两次
        // 点同一类型的不同资源"去下载"）。
        _ = RunResourceSearchAsync(showEmptyHint: true);
    }

    /// <summary>供"我的收藏"面板里"地图"卡片"去下载"按钮调用，逻辑跟
    /// SelectResourceCategoryAndSearch/SelectModCategoryAndSearch 对称。</summary>
    public void SelectMapCategoryAndSearch(string keyword)
    {
        MapSearchBox.Text = keyword;
        _mapPageIndex = 0;
        CatMap.IsChecked = true; // 触发 Category_Checked，没有 Key 时会自动展示"未配置 Key"提示面板
        _autoLoadedCategories.Add("map");
        _ = RunMapSearchAsync(showHints: true);
    }

    private ModrinthResourceType? _lastLoadedResourceType;

    private void SwitchResourceCategory(ModrinthResourceType type, string title)
    {
        _currentResourceType = type;
        ResourcePanelTitle.Text = title;
        ResourcePanel.Visibility = Visibility.Visible;

        // 同步面板内"类型"下拉框的选中项，让左侧导航栏切换分类时，面板内的下拉框显示保持一致，
        // 不会出现"标题写着数据包下载，类型下拉框却还停在材质包"这种不一致。用 _syncingResourceType
        // 短路 ResourceTypeCombo_SelectionChanged 里会再次触发的 SwitchResourceCategory，避免死循环。
        _syncingResourceType = true;
        foreach (ComboBoxItem candidate in ResourceTypeCombo.Items)
        {
            if (candidate.Tag is string tag && Enum.TryParse<ModrinthResourceType>(tag, out var candidateType) && candidateType == type)
            {
                ResourceTypeCombo.SelectedItem = candidate;
                break;
            }
        }
        _syncingResourceType = false;

        var hadNoText = string.IsNullOrWhiteSpace(ResourceGameVersionBox.Text);
        SyncGameVersionBox(ResourceGameVersionBox);
        var justFilled = hadNoText && !string.IsNullOrWhiteSpace(ResourceGameVersionBox.Text);

        if (_lastLoadedResourceType != type || justFilled || (ContinuousResources && _continuousResources.NeedsReset))
        {
            _lastLoadedResourceType = type;
            _resourcePageIndex = 0;
            _ = RunResourceSearchAsync();
        }
    }

    private bool _syncingResourceType;

    /// <summary>面板内"类型"下拉框直接切换材质包/数据包/光影包，不需要用户回到左侧导航栏。
    /// 顺带把左侧对应的 RadioButton 也勾上，保持两处入口的选中状态一致。</summary>
    private void ResourceTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _syncingResourceType) return;
        if (ResourceTypeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (!Enum.TryParse<ModrinthResourceType>(tag, out var type)) return;

        switch (type)
        {
            case ModrinthResourceType.ResourcePack: CatResourcePack.IsChecked = true; break;
            case ModrinthResourceType.DataPack: CatDataPack.IsChecked = true; break;
            case ModrinthResourceType.Shader: CatShader.IsChecked = true; break;
            case ModrinthResourceType.Modpack: CatModpack.IsChecked = true; break;
        }
    }

    /// <summary>"重置条件"：清空名称/游戏版本输入框，重新按当前类型搜索一次（浏览热门资源）。
    /// 不重置"类型"和"来源"——这两个是这次要看哪一类资源的主要选择，重置筛选条件不应该
    /// 连带把用户特意选的类型也弹回默认值。</summary>
    private void ResourceFilterReset_Click(object sender, RoutedEventArgs e)
    {
        ResourceSearchBox.Text = "";
        ResourceGameVersionBox.Text = "";
        _resourcePageIndex = 0;
        _debounceTimer.Stop();
        _ = RunResourceSearchAsync(showEmptyHint: true);
    }

    /// <summary>
    /// 刷新"我的收藏"列表。收藏只存了版本 ID，实际条目要从 _manifestCache（游戏版本清单缓存）里查出来——
    /// 所以如果用户还没在"游戏版本"分类点过"刷新版本列表"，这里没有清单可查，只能提示先去刷新一次，
    /// 而不是在收藏页里重新发一次网络请求（收藏页本身不需要联网，除非缓存是空的）。
    /// </summary>
    /// <summary>
    /// 刷新"我的收藏"里的四个分组：游戏版本 / Mod / 材质包+数据包+光影包 / 地图。
    /// 版本收藏跟之前一样要靠 _manifestCache 反查条目详情；社区资源收藏在收藏时已经存了
    /// 一份展示快照（标题/作者/图标/下载量），不需要联网就能直接展示，只有真正点"下载安装"
    /// 才会按 SourceId 重新向 Modrinth/CurseForge 查询最新版本列表。
    /// </summary>
    private void RefreshFavorites()
    {
        _favorites.Clear();
        _favoriteMods.Clear();
        _favoriteResources.Clear();
        _favoriteMaps.Clear();

        var items = _owner.ConfigService.Config.FavoriteItems;
        var versionItems = items.Where(f => f.Type == FavoriteItemType.Version).ToList();

        if (_manifestCache != null)
        {
            foreach (var f in versionItems)
            {
                var entry = _manifestCache.Versions.FirstOrDefault(v => v.Id == f.SourceId);
                if (entry != null) _favorites.Add(new VersionListItem(entry, true));
            }
        }

        foreach (var f in items.Where(f => f.Type == FavoriteItemType.Mod))
            _favoriteMods.Add(FavoriteItemToModDisplay(f));

        foreach (var f in items.Where(f => f.Type is FavoriteItemType.ResourcePack or FavoriteItemType.DataPack or FavoriteItemType.Shader))
            _favoriteResources.Add(FavoriteItemToResourceDisplay(f));

        foreach (var f in items.Where(f => f.Type == FavoriteItemType.Map))
            _favoriteMaps.Add(f);

        var showEmpty = items.Count == 0;
        var showManifestHint = versionItems.Count > 0 && _manifestCache == null;

        FavoritesEmptyHint.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        FavoritesEmptyHint.Text = showManifestHint
            ? XCL2.App.Services.Loc.T("Str_Legacy_f22fee01782bac8e", "已收藏版本，但还没拉取过版本清单，请先去「游戏版本」分类点一次「刷新版本列表」。")
            : XCL2.App.Services.Loc.T("Str_Ui_Nothing_Saved_Yet_Try_The_Button_In_The_", "还没有收藏任何内容，去「游戏版本」/「Mod」/「材质包」等分类点击 ☆ 收藏 试试。");
        if (showManifestHint) FavoritesEmptyHint.Visibility = Visibility.Visible;

        FavoritesListBox.Visibility = _favorites.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FavoriteModsListBox.Visibility = _favoriteMods.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FavoriteResourcesListBox.Visibility = _favoriteResources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FavoriteMapsListBox.Visibility = _favoriteMaps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        FavoriteModsHeader.Visibility = _favoriteMods.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FavoriteResourcesHeader.Visibility = _favoriteResources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FavoriteMapsHeader.Visibility = _favoriteMaps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshBedrockFavorites();
    }

    /// <summary>把一条 FavoriteItem(Mod) 还原成 UnifiedModItem 展示用（用收藏时存的快照字段，
    /// 不重新联网查询）。RawItem 留空——"我的收藏"面板的 Mod 卡片不支持直接展开下载版本，
    /// 只做展示+取消收藏，要下载的话引导用户去「Mod」分类重新搜索一次（真实文件列表可能已更新）。</summary>
    private static UnifiedModItem FavoriteItemToModDisplay(FavoriteItem f) => new()
    {
        Source = f.Source,
        SourceId = f.SourceId,
        Title = f.Title,
        Description = f.Description,
        Author = f.Author,
        IconUrl = f.IconUrl,
        Downloads = f.Downloads,
        IsFavorite = true
    };

    private static UnifiedResourceItem FavoriteItemToResourceDisplay(FavoriteItem f) => new()
    {
        Source = f.Source,
        SourceId = f.SourceId,
        Title = f.Title,
        Description = f.Description,
        Author = f.Author,
        IconUrl = f.IconUrl,
        Downloads = f.Downloads,
        FavoriteType = f.Type,
        IsFavorite = true
    };

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _pluginSourcesUpdating) return;
        if (_owner?.ConfigService?.Config == null) return; // 控件初始化早于字段赋值时的防御
        var providerTag = (SourceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _owner.ConfigService.Config.PluginDownloadProviderId = providerTag?.StartsWith("plugin:", StringComparison.Ordinal) == true ? providerTag[7..] : null;
        if (_owner.ConfigService.Config.PluginDownloadProviderId == null)
            _owner.ConfigService.Config.Source = SourceCombo.SelectedIndex == 1 ? DownloadSource.BMCLAPI : DownloadSource.Official;
        _owner.ConfigService.Save();
        _ = FetchOnlineAsync();
    }

    private async void FetchOnline_Click(object sender, RoutedEventArgs e) => await FetchOnlineAsync();

    /// <summary>
    /// 拉取（或重新拉取）版本清单。由三处触发："游戏版本"分类第一次打开时自动调用一次、
    /// 切换来源下拉框时自动调用、用户点"手动刷新"按钮时调用——三处共用同一份逻辑。
    /// </summary>
    private async Task FetchOnlineAsync()
    {
        if (!IsLoaded)
        {
            _autoLoadedCategories.Remove("version");
            return;
        }
        _autoLoadedCategories.Add("version");
        var generation = ++_manifestRequestGeneration;
        BackgroundCatalogRequest.Cancel(_manifestCancellation);
        using var cancellation = new CancellationTokenSource();
        _manifestCancellation = cancellation;
        VersionLoadingHost.Content ??= LoadingPlaceholderFactory.CreateList(XCL2.App.Services.Loc.T("Str_Legacy_afca5c02b8aed28a", "正在获取游戏版本列表"));
        VersionLoadingHost.Visibility = _manifestCache == null ? Visibility.Visible : Visibility.Collapsed;
        VersionRefreshButton.IsEnabled = false;
        SetContextHint(OnlineListBox, null);
        SetVersionCatalogStatus(_manifestCache == null ? null : XCL2.App.Services.Loc.T("Str_Legacy_0c8bcbdba77e54c8", "正在刷新版本列表，当前列表仍可使用…"));
        try
        {
            var source = _owner.ConfigService.Config.Source;
            var manifest = await BackgroundCatalogRequest.RunAsync(async token =>
            {
                using var svc = new DownloadService(source);
                return await svc.GetVersionManifestAsync(token).ConfigureAwait(false);
            }, TimeSpan.FromSeconds(30), cancellation.Token);
            if (manifest.Versions == null || manifest.Versions.Count == 0)
                throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_b29a5d9415f5ac2c", "下载源返回的游戏版本列表为空。"));
            await Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || generation != _manifestRequestGeneration || cancellation.IsCancellationRequested) return;
                _manifestCache = manifest;
                SetVersionCatalogStatus(null);
                ApplyVersionFilter();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsLoaded && generation == _manifestRequestGeneration)
            {
                _autoLoadedCategories.Remove("version");
                var message = ex is TimeoutException ? XCL2.App.Services.Loc.T("Str_Legacy_1102626e878aae61", "获取游戏版本列表超时。请检查网络或切换下载来源后重试。")
                    : XCL2.App.Services.Loc.T("Str_Legacy_fe122367085f6cc7", "暂时无法获取游戏版本列表。请检查网络或切换上方下载来源后重试。");
                SetVersionCatalogStatus(message + (_manifestCache == null ? "" : XCL2.App.Services.Loc.T("Str_Legacy_6c43cc7aefc98f9b", " 当前仍显示上次成功获取的列表。")));
                SetContextHint(OnlineListBox, message, XCL2.App.Services.Loc.T("Str_Legacy_d4da73234281e938", "重新获取"), () => _ = FetchOnlineAsync());
                // A network failure is a page state, never a modal nested Dispatcher loop
                // during navigation. Keep retry/source selection/sidebar available.
                LauncherLogService.AppendLine($"[获取版本列表失败] {ex}");
            }
        }
        finally
        {
            if (ReferenceEquals(_manifestCancellation, cancellation))
            {
                _manifestCancellation = null;
                if (IsLoaded && generation == _manifestRequestGeneration)
                {
                    VersionLoadingHost.Visibility = Visibility.Collapsed;
                    VersionRefreshButton.IsEnabled = true;
                }
            }
        }
    }

    /// <summary>
    /// 搜索框/分类下拉框内容变化：走防抖，停顿 500ms 后才真正重新过滤，
    /// 避免用户每敲一个字符就重新渲染一次列表。过滤是纯本地操作（基于已缓存的 _manifestCache），
    /// 不发网络请求，防抖主要是为了避免频繁重建 ListBox 内容造成的界面抖动。
    /// </summary>
    private void VersionFilter_Changed(object sender, RoutedEventArgs e)
    {
        _versionPageIndex = 0; // 筛选条件变了，之前翻到的页码对新结果集没有意义，回到第一页
        if (OnlineListBox != null && VersionSearchBox != null && string.IsNullOrWhiteSpace(VersionSearchBox.Text)) SetContextHint(OnlineListBox, null);
        Debounce(ApplyVersionFilter);
    }

    private void VersionPrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_versionPageIndex <= 0) return;
        _versionPageIndex--;
        ApplyVersionFilter();
    }

    private void VersionNextPage_Click(object sender, RoutedEventArgs e)
    {
        _versionPageIndex++;
        ApplyVersionFilter();
    }

    /// <summary>根据分类下拉框(正式版/快照/远古版/愚人节版)和搜索框内容过滤已缓存的版本清单，
    /// 再按 _versionPageIndex 做纯本地分页（数据本身已经整份缓存在 _manifestCache，不需要、
    /// 也不能对 manifest 做真 API 分页——manifest 接口本身不支持分页参数）。</summary>
    private void ApplyVersionFilter()
    {
        if (_manifestCache == null || IsSearchComposing) return;

        var selectedTag = (VersionTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Release";
        if (!Enum.TryParse<VersionCategory>(selectedTag, out var category)) category = VersionCategory.Release;

        var keyword = VersionSearchBox.Text?.Trim() ?? "";
        VersionSearchBox.Tag = _owner.ConfigService.Config.Ux50SearchHighlight;

        // 显式按 releaseTime 倒序（新→旧）重排，不依赖 manifest 数据源自带顺序，
        // 保证界面列表任何数据源下都严格"从上到下从新到旧"。
        var filtered = _manifestCache.Versions
            .Where(v => v.GetCategory() == category)
            .Where(v => ExperienceSearchState.Matches(v.Id, keyword, _owner.ConfigService.Config.Ux50SearchMultipleKeywords))
            .SortNewestFirst();
        filtered = OrderExperienceVersions(filtered);

        if (ContinuousGames)
        {
            ResetContinuousVersions(filtered);
            UpdateVersionEmptyState(filtered.Count, keyword);
            return;
        }

        var totalPages = filtered.Count == 0 ? 0 : (int)Math.Ceiling(filtered.Count / (double)PageSize);
        if (_versionPageIndex < 0 || totalPages == 0) _versionPageIndex = 0;
        if (totalPages > 0 && _versionPageIndex > totalPages - 1) _versionPageIndex = totalPages - 1;

        var page = filtered.Skip(_versionPageIndex * PageSize).Take(PageSize);

        _online.Clear();
        var favoriteIds = _owner.ConfigService.Config.FavoriteItems
            .Where(f => f.Type == FavoriteItemType.Version).Select(f => f.SourceId).ToHashSet();
        foreach (var v in page) _online.Add(new VersionListItem(v, favoriteIds.Contains(v.Id)));

        UpdateVersionEmptyState(filtered.Count, keyword);
        VersionPageSummaryText.Text = _owner.ConfigService.Config.Ux50SearchLoadedCounts
            ? XCL2.App.Services.Loc.F("Str_Legacy_71aa091aeb9f181b", "本页已加载 {0} 条 · 共 {1} 条 · {2} · 第 {3} 页", (_online.Count), (filtered.Count), (VersionSortCaption), (_versionPageIndex + 1))
            : totalPages > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_66095d58b8934505", "第 {0} 页 / 共 {1} 页", (_versionPageIndex + 1), (totalPages)) : XCL2.App.Services.Loc.T("Str_Legacy_87711348266ca3ee", "第 1 页");
        VersionPrevPageButton.IsEnabled = _versionPageIndex > 0;
        VersionNextPageButton.IsEnabled = _versionPageIndex < totalPages - 1;
    }

    private void OnlineListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private async void InstallVersion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not VersionListItem item) return;
        var entry = item.Entry;

        if (AprilFoolsUi.TryInterceptLaunchOrDownload(Window.GetWindow(this) ?? _owner)) return;

        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();

        if (folder == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Add_A_Minecraft_Folder_On_The_Versions_P", "请先去「版本选择」页添加一个 .minecraft 文件夹。"));
            return;
        }

        var choiceDialog = new LoaderChoiceDialog(entry.Id);
        if (OverlayDialogService.ShowModal(choiceDialog) != true) return; // 用户点了"取消"
        if (choiceDialog.SelectedPluginLoaderId != null)
        {
            await OverlayDialogService.ShowModalAsync(new PluginLoaderInstallDialog(_owner, choiceDialog.SelectedPluginLoaderId, entry.Id));
            return;
        }

        // LiteLoader/Cleanroom/LabyMod 目前只在 LoaderChoiceDialog 里做了"能不能装"的探测和置灰，
        // InstallClientLoaderWindow 那边的三级联动安装流程还没有对应实现（不像 Fabric/Forge/
        // NeoForge/Quilt/OptiFine 那样有完整的下载安装代码），选中这几项直接告知用户暂不支持，
        // 而不是误落进下面 Forge/NeoForge 分支报出一个看不懂的错误。
        if (choiceDialog.SelectedLoader is ServerCoreType.LiteLoader or ServerCoreType.Cleanroom or ServerCoreType.LabyMod)
        {
            MessageBoxDialog.ShowInfo(
                XCL2.App.Services.Loc.F("Str_Legacy_3ff95ddd385236eb", "{0} 的自动安装还在开发中，暂时需要前往对应官网手动下载安装。", (choiceDialog.SelectedLoader)),
                Loc.T("Str_Status_Tip", "提示"));
            return;
        }

        // 选了 Fabric/Forge/NeoForge/Quilt/OptiFine：跳转到 InstallClientLoaderWindow，预选好加载器
        // 类型 + 这一行的 MC 版本号，复用现成的三级联动安装逻辑，不在这里重新实现一遍加载器安装。
        if (choiceDialog.SelectedLoader != ServerCoreType.Vanilla)
        {
            var loaderWindow = new InstallClientLoaderWindow(_owner, choiceDialog.SelectedLoader, entry.Id);
            if (loaderWindow.ShowDialog() == true && loaderWindow.InstalledVersionId != null)
            {
                _owner.EnsureVisibleForDialog();

                _owner.ConfigService.Config.SelectedVersionId = loaderWindow.InstalledVersionId;
                _owner.ConfigService.Save();
                _owner.RefreshSidebar();
                MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_20d5ef3df92c0a9b", "版本「{0}」安装完成，已自动选中。", (loaderWindow.InstalledVersionId)));
            }
            return;
        }

        ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_68497427947046f4", "已开始下载「{0}」，可在标题栏下载列表查看进度", (entry.Id)));

        DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Legacy_20b3aa576541df45", "安装 {0}", (entry.Id)), async (item, ct) =>
        {
            // 用 CreateFromConfig 而不是直接 new：这里是真正会下载大批 libraries/assets 文件的
            // 场景，应该按设置页里的"多线程下载/限速/智能限速"配置来，而不是永远单线程不限速。
            using var svc = DownloadService.CreateFromConfig(_owner.ConfigService.Config);
            // 下载队列条目的百分比/状态文字同步更新，供标题栏列表展示。
            await svc.InstallVersionAsync(folder.Path, entry, item.CreateProgress(), ct);

            await _owner.Dispatcher.InvokeAsync(() =>
            {
                _owner.EnsureVisibleForDialog();

                if (folder.Path == _owner.ConfigService.Config.SelectedFolderPath)
                {
                    _owner.ConfigService.Config.SelectedVersionId = entry.Id;
                    _owner.ConfigService.Save();
                    _owner.RefreshSidebar();
                }
                MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_3d42ffcf9275d8e9", "{0} 安装完成{1}", (entry.Id), ((folder.Path == _owner.ConfigService.Config.SelectedFolderPath ? "，已自动选中。" : "！"))));
            });
        },

        targetVersionId: entry.Id, targetFolderPath: folder.Path,
        recoveryRequest: new DownloadRecoveryRequest(folder.Path, entry.Id, entry.Url, entry.Type));
    }

    /// <summary>右键菜单"在中文 Minecraft Wiki 中查看"（下载中心的"游戏版本"列表）：
    /// 复用 VersionSelectPage.OpenMinecraftWiki 的跳转逻辑，两处右键菜单行为保持一致。</summary>
    private void ViewVersionOnWiki_Click(object sender, RoutedEventArgs e)
    {
        // 该处理器同时挂在右键菜单(MenuItem)和行内常驻按钮(Button)上，
        // 两者都把当前行的 VersionListItem 放在 Tag 里，取 FrameworkElement.Tag 统一处理，
        // 而不是只认 MenuItem——之前只判断 MenuItem 导致点按钮完全没反应。
        if (sender is not FrameworkElement { Tag: VersionListItem item }) return;
        VersionSelectPage.OpenMinecraftWiki(item.Id);
    }

    /// <summary>收藏/取消收藏一个游戏版本，写入 AppConfig.FavoriteItems 并持久化。</summary>
    private void FavoriteVersion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not VersionListItem item) return;
        var cfg = _owner.ConfigService.Config;

        var existing = cfg.FavoriteItems.FirstOrDefault(f => f.MatchesKey(FavoriteItemType.Version, item.Entry.Id, ModSource.Combined));
        if (existing != null)
        {
            cfg.FavoriteItems.Remove(existing);
            item.IsFavorite = false;
        }
        else
        {
            cfg.FavoriteItems.Add(new FavoriteItem { Type = FavoriteItemType.Version, Source = ModSource.Combined, SourceId = item.Entry.Id });
            item.IsFavorite = true;
        }
        _owner.ConfigService.Save();

        // 版本列表(OnlineListBox)和"我的收藏"面板可能同时展示同一个版本对应的两个不同
        // VersionListItem 实例(各自 ObservableCollection 独立包装)，切换其中一处的收藏状态后，
        // 另一处的按钮文案/状态需要跟着同步，不能只改点击的这一个实例。
        SyncFavoriteVersionState(item.Entry.Id, item.IsFavorite);

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }

    /// <summary>把某个版本 ID 的收藏状态同步到 _online 和 _favorites 里所有匹配的 VersionListItem 实例上。</summary>
    private void SyncFavoriteVersionState(string versionId, bool isFavorite)
    {
        foreach (var v in _online.Where(v => v.Id == versionId)) v.IsFavorite = isFavorite;
        foreach (var v in _favorites.Where(v => v.Id == versionId)) v.IsFavorite = isFavorite;
    }

    private void FavoriteMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not UnifiedModItem item) return;
        ToggleCommunityFavorite(FavoriteItemType.Mod, item.Source, item.SourceId,
            item.Title, item.Description, item.Author, item.IconUrl, item.Downloads, out var nowFavorite);

        // 同步所有集合里同一个 (Source, SourceId) 对应的卡片实例。
        foreach (var m in _mods.Where(m => m.Source == item.Source && m.SourceId == item.SourceId)) m.IsFavorite = nowFavorite;
        foreach (var m in _favoriteMods.Where(m => m.Source == item.Source && m.SourceId == item.SourceId)) m.IsFavorite = nowFavorite;

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }

    /// <summary>收藏/取消收藏一条材质包/数据包/光影包资源。</summary>
    private void FavoriteResource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not UnifiedResourceItem item) return;
        ToggleCommunityFavorite(item.FavoriteType, item.Source, item.SourceId,
            item.Title, item.Description, item.Author, item.IconUrl, item.Downloads, out var nowFavorite);

        foreach (var r in _resources.Where(r => r.Source == item.Source && r.SourceId == item.SourceId)) r.IsFavorite = nowFavorite;
        foreach (var r in _favoriteResources.Where(r => r.Source == item.Source && r.SourceId == item.SourceId)) r.IsFavorite = nowFavorite;

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }

    /// <summary>收藏/取消收藏一张地图（CurseForge 搜索结果）。</summary>
    private void FavoriteMap_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not CurseForgeMod item) return;
        ToggleCommunityFavorite(FavoriteItemType.Map, ModSource.CurseForge, item.Id.ToString(),
            item.Name, item.Summary, item.AuthorsDisplay, item.Logo?.ThumbnailUrl, item.DownloadCount, out var nowFavorite);

        item.IsFavorite = nowFavorite;
        foreach (var m in _maps.Where(m => m.Id == item.Id)) m.IsFavorite = nowFavorite;

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }

    /// <summary>"我的收藏"面板里点某条社区资源的"取消收藏"：直接按 FavoriteItem 记录移除，
    /// 不需要反查 _mods/_resources/_maps（那些是搜索结果集合，收藏面板打开时未必有对应搜索结果）。</summary>
    private void UnfavoriteItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        FavoriteItemType type; ModSource source; string sourceId;
        switch (btn.Tag)
        {
            case UnifiedModItem m: type = FavoriteItemType.Mod; source = m.Source; sourceId = m.SourceId; break;
            case UnifiedResourceItem r: type = r.FavoriteType; source = r.Source; sourceId = r.SourceId; break;
            case FavoriteItem f: type = f.Type; source = f.Source; sourceId = f.SourceId; break;
            default: return;
        }

        var cfg = _owner.ConfigService.Config;
        var existing = cfg.FavoriteItems.FirstOrDefault(x => x.MatchesKey(type, sourceId, source));
        if (existing != null)
        {
            cfg.FavoriteItems.Remove(existing);
            _owner.ConfigService.Save();
        }

        // 同步搜索结果集合里对应卡片的收藏按钮状态（如果用户之前搜索过同一条资源）。
        foreach (var m in _mods.Where(m => m.Source == source && m.SourceId == sourceId && type == FavoriteItemType.Mod)) m.IsFavorite = false;
        foreach (var r in _resources.Where(r => r.Source == source && r.SourceId == sourceId && r.FavoriteType == type)) r.IsFavorite = false;
        foreach (var mp in _maps.Where(mp => type == FavoriteItemType.Map && mp.Id.ToString() == sourceId)) mp.IsFavorite = false;

        RefreshFavorites();
    }

    /// <summary>收藏/取消收藏一条社区资源的公共逻辑：存在则移除(取消收藏)，不存在则新增并拷贝展示快照。</summary>
    private void ToggleCommunityFavorite(FavoriteItemType type, ModSource source, string sourceId,
        string title, string description, string author, string? iconUrl, long downloads, out bool nowFavorite)
    {
        var cfg = _owner.ConfigService.Config;
        var existing = cfg.FavoriteItems.FirstOrDefault(f => f.MatchesKey(type, sourceId, source));
        if (existing != null)
        {
            cfg.FavoriteItems.Remove(existing);
            nowFavorite = false;
        }
        else
        {
            cfg.FavoriteItems.Add(new FavoriteItem
            {
                Type = type,
                Source = source,
                SourceId = sourceId,
                Title = title,
                Description = description,
                Author = author,
                IconUrl = iconUrl,
                Downloads = downloads
            });
            nowFavorite = true;
        }
        _owner.ConfigService.Save();
    }

    private async void ResourceSearch_Click(object sender, RoutedEventArgs e) => await RunResourceSearchAsync(showEmptyHint: true);

    /// <summary>
    /// 版本快捷选择条点击：把按钮 Tag（版本号，""代表"全部"/清空）填进"版本"输入框。
    /// 不需要在这里自己再调一次搜索——TextBox.Text 赋值会触发 TextChanged，走原有的
    /// ResourceFilter_Changed → Debounce → RunResourceSearchAsync 那条路径，
    /// 跟用户手打版本号触发搜索是完全同一套逻辑，这里只是"代打字"。
    /// </summary>
    private void ResourceVersionChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        ResourceGameVersionBox.Text = btn.Tag as string ?? "";
    }

    private void ResourceShowPreview_Changed(object sender, RoutedEventArgs e)
    {
        var show = ResourceShowPreviewCheck.IsChecked == true;

        _owner.ConfigService.Config.ShowPreviewVersions = show;
        try { _owner.ConfigService.Save(); } catch { /* 存不下不影响本次会话生效 */ }

        ModDetailPage.DefaultShowPreview = show;

        _resourcePageIndex = 0;
        _ = RunResourceSearchAsync();
    }

    /// <summary>把配置里的「显示预览版资源」同步到勾选框和 ModDetailPage 的默认值。
    /// 页面构造时调用一次，保证刷新/重开页面后勾选状态跟配置一致。</summary>
    private void InitPreviewToggleFromConfig()
    {
        var show = _owner.ConfigService.Config.ShowPreviewVersions;
        ResourceShowPreviewCheck.IsChecked = show;
        ModDetailPage.DefaultShowPreview = show;
    }

    /// <summary>
    /// 搜索框/游戏版本号输入变化：走防抖，不打断用户打字，也不在每次搜索为空时弹提示框打扰（
    /// 静默完成即可，只有用户主动点"手动刷新"按钮时才在无结果时弹提示，见 showEmptyHint 参数）。
    /// </summary>
    private void ResourceFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ResourceGameVersionBox.Text))
            _lastTypedGameVersion = ResourceGameVersionBox.Text.Trim();
        _resourcePageIndex = 0;
        Debounce(() => _ = RunResourceSearchAsync());
    }

    private void ResourcePrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_resourcePageIndex <= 0) return;
        _resourcePageIndex--;
        _ = RunResourceSearchAsync();
    }

    private void ResourceNextPage_Click(object sender, RoutedEventArgs e)
    {
        _resourcePageIndex++;
        _ = RunResourceSearchAsync();
    }

    /// <summary>
    /// 材质包/数据包/光影包三个分类共用同一个搜索方法（靠 _currentResourceType 区分接口参数）。
    /// 现在改用 ModSearchService.SearchResourcesAsync 综合查询 Modrinth + CurseForge（原来只查
    /// Modrinth，CurseForge 完全搜不到材质包/光影包/数据包，见 CurseForgeService 新增的
    /// SearchResourcesAsync）。由四处触发：对应分类第一次打开时自动调用一次（留空关键词=浏览热门）、
    /// 切换分类时自动调用、搜索框/游戏版本号变化后防抖自动调用、用户点"手动刷新"按钮时调用。
    /// </summary>
    private async Task RunResourceSearchAsync(bool showEmptyHint = false)
    {
        if (IsSearchComposing || _applyingSearchPreset) return;
        if (ContinuousResources) { await LoadContinuousResourcesAsync(true, showEmptyHint); return; }
        using var searchCancellation = BeginSearch(ref _resourceSearchCancellation);
        var searchToken = searchCancellation.Token;
        var requestedPageIndex = _resourcePageIndex;
        var seq = ++_resourceSearchSeq;
        _pendingSearchScopes.Add("resources");
        if (showEmptyHint) CommitExperienceSearch(ResourceSearchBox);
        RefreshExperiencePageButtons();
        ResourcePrevPageButton.IsEnabled = false;
        ResourceNextPageButton.IsEnabled = false;
        ResourcePageSummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c859b309b4ca1fec", "正在加载第 {0} 页…", ((requestedPageIndex + 1)));
        SetContextHint(ResourceListBox, XCL2.App.Services.Loc.T("Str_Legacy_bb48c75914f2a296", "正在搜索资源…"));
        try
        {
            var keyword = ResourceSearchBox.Text?.Trim() ?? "";
            var gameVersion = ResourceGameVersionBox.Text?.Trim();
            var outcome = await GetModSearch().SearchResourcesAsync(_currentResourceSource, _currentResourceType,
                keyword, string.IsNullOrEmpty(gameVersion) ? null : gameVersion, requestedPageIndex, PageSize, searchToken, firstSource: (source, rows) =>
                {
                    if (searchToken.IsCancellationRequested || seq != _resourceSearchSeq || !IsLoaded) return;
                    _resources.Clear();
                    foreach (var row in rows)
                    {
                        row.ShowIcon = _owner.ConfigService.Config.ShowModIcons;
                        _resources.Add(row);
                    }
                    ResourcePageSummaryText.Text = $"已显示 {source}，正在等待另一平台…";
                });

            searchToken.ThrowIfCancellationRequested();
            if (seq != _resourceSearchSeq) return; // 期间已有更新的搜索发出，这次结果已过时，丢弃

            _resources.Clear();
            var showIcons = _owner.ConfigService.Config.ShowModIcons;
            var favoriteType = _currentResourceType switch
            {
                ModrinthResourceType.DataPack => FavoriteItemType.DataPack,
                ModrinthResourceType.Shader => FavoriteItemType.Shader,
                _ => FavoriteItemType.ResourcePack
            };
            var favorites = _owner.ConfigService.Config.FavoriteItems;
            foreach (var item in outcome.Items)
            {
                item.ShowIcon = showIcons;
                item.FavoriteType = favoriteType;
                item.IsFavorite = favorites.Any(f => f.MatchesKey(favoriteType, item.SourceId, item.Source));
                _resources.Add(item);
            }

            RecordDisplayedSearchPage("resources", requestedPageIndex, _resources.Count, outcome.ModrinthTotal, outcome.CurseForgeTotal);
            UpdatePageSummary(ResourcePageSummaryText, requestedPageIndex, outcome.ModrinthTotal, outcome.CurseForgeTotal, _resources.Count);
            if (_currentResourceSource == ModSource.Combined && outcome.CurseForgeFailed != outcome.ModrinthFailed)
                ResourcePageSummaryText.Text += PartialPlatformNotice(outcome.CurseForgeFailed ? "Modrinth" : "CurseForge", outcome.Warnings);
            ResourcePrevPageButton.IsEnabled = _resourcePageIndex > 0;
            ResourceNextPageButton.IsEnabled = HasMorePages(_resourcePageIndex, outcome.ModrinthTotal, outcome.CurseForgeTotal);

            if (showEmptyHint && outcome.Warnings.Count > 0)
                ReminderCenterService.Publish("download-resource-source-warning", XCL2.App.Services.Loc.T("Str_Legacy_75c73d43a331e8c9", "部分资源来源暂不可用"), string.Join("\n", outcome.Warnings));
            SetContextHint(ResourceListBox, outcome.Warnings.Count > 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_88621b496b068df4", "资源来源暂时未返回结果。可以更换来源或稍后重试。")
                : XCL2.App.Services.Loc.T("Str_Legacy_a43be6bc936d8e91", "没有找到匹配的资源。可以更换关键词，或清除名称和游戏版本筛选。"),
                XCL2.App.Services.Loc.T("Str_Legacy_60814e869d97b7b8", "清除筛选"), () => ResourceFilterReset_Click(this, new RoutedEventArgs()));
        }
        catch (OperationCanceledException) { if (seq == _resourceSearchSeq) RestoreCanceledSearch("resources"); return; }
        catch (Exception ex)
        {
            if (seq != _resourceSearchSeq) return;
            _pendingSearchScopes.Remove("resources");
            ResourcePrevPageButton.IsEnabled = requestedPageIndex > 0;
            ResourceNextPageButton.IsEnabled = false;
            ResourcePageSummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1a329e3daf3aecd7", "加载失败；保留原结果 {0} 条", (_resources.Count));
            SetContextHint(ResourceListBox, XCL2.App.Services.Loc.T("Str_Legacy_f72e2d8d3acb1996", "暂时无法获取结果。请检查网络或更换下载来源后重试。"), XCL2.App.Services.Loc.T("Str_Legacy_e2445c1c69e06c11", "重新搜索"), () => _ = RunResourceSearchAsync());
            if (showEmptyHint)
                ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Search_Failed_Most_Likely_A_Network_Prob", "搜索失败，可能是网络连接问题，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_4769d633e35795fa", "[搜索失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Search_Failed", "搜索失败"));
            // 自动触发的搜索静默失败即可：切换分类/防抖引发的请求本来就是"锦上添花"，
            // 网络抖动没必要每次都弹窗打扰用户，用户仍可点"手动刷新"重试并看到明确错误。
        }
    }

    /// <summary>资源面板的来源切换（综合/仅 Modrinth/仅 CurseForge），跟 Mod 面板的
    /// ModSourceCombo_SelectionChanged 是同一个思路。</summary>
    private void ResourceSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized) return;
        _currentResourceSource = ((ResourceSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "modrinth" => ModSource.Modrinth,
            "curseforge" => ModSource.CurseForge,
            _ => ModSource.Combined
        };
        _resourcePageIndex = 0;
        _ = RunResourceSearchAsync();
    }

    private async void OpenSelectedResource_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || e.OriginalSource is Button || sender is not ListBox list) return;
        if (list.SelectedItem is UnifiedResourceItem resource)
        {
            e.Handled = true;
            await OpenResourceDetailAsync(resource);
        }
        else if (list.SelectedItem is UnifiedModItem mod)
        {
            e.Handled = true;
            await OpenModDetailAsync(mod);
        }
    }

    private void ResourceListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private async void ResourceListItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || grid.Tag is not UnifiedResourceItem item) return;
        await OpenResourceDetailAsync(item);
    }

    private string GetEffectiveResourceDir(string folderPath, string category)
    {
        var cfg = _owner.ConfigService.Config;
        var versionId = cfg.SelectedVersionId;
        if (string.IsNullOrEmpty(versionId)) return folderPath;

        return InstanceDirectoryPaths.CategoryParent(cfg, folderPath, versionId, category);
    }

    /// <summary>
    /// Mod downloads share the exact effective game directory used by the launcher
    /// and the installed-mod manager, including per-instance isolation overrides.
    /// The returned path already ends in mods because installers use it verbatim.
    /// </summary>
    private string GetEffectiveModDir(string folderPath, out bool hasSelectedVersion)
    {
        var config = _owner.ConfigService.Config;
        var versionId = config.SelectedVersionId;
        hasSelectedVersion = !string.IsNullOrWhiteSpace(versionId);
        return InstanceDirectoryPaths.ForCategory(config, folderPath, versionId, "mods");
    }

    /// <summary>
    /// 点击资源条目：整页跳转到 ModDetailPage（取代原来的原地手风琴展开），逻辑跟
    /// OpenModDetailAsync 对称。数据包场景需要先扫描存档列表并检查非空，检查通不过就不打开详情页
    /// （跟原来 ToggleResourceExpandAsync 里"展开前先校验"的顺序保持一致，不让用户先看到
    /// 详情页再被弹窗打断）。
    /// </summary>
    private async Task OpenResourceDetailAsync(UnifiedResourceItem item)
    {
        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();

        if (folder == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Add_A_Minecraft_Folder_On_The_Versions_P", "请先去「版本选择」页添加一个 .minecraft 文件夹。"));
            return;
        }

        item.IsDataPack = _currentResourceType == ModrinthResourceType.DataPack;
        if (item.IsDataPack && item.SaveNames.Count == 0)
        {
            try { foreach (var name in _folderService.ScanSaves(GetEffectiveResourceDir(folder.Path, "saves"))) item.SaveNames.Add(name); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_4b2acc70e9ef6e86", "无法确定存档目录，请先修复实例目录设置。"), ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_f1706f5ff0b66fc6", "存档目录")); return; }
            if (item.SaveNames.Count == 0)
            {
                MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_1776dff017266e03", "当前文件夹下还没有任何存档，数据包必须安装到具体存档里，请先创建一个存档再来下载。"));
                return;
            }
            item.SelectedSaveName = item.SaveNames[0];
        }

        var sourceUrl = item.RawItem switch
        {
            ModrinthSearchHit h => $"https://modrinth.com/{ModrinthProjectTypeSlug(_currentResourceType)}/{h.Slug}",
            CurseForgeMod m => m.Links?.WebsiteUrl,
            _ => null
        };

        var detail = new ModDetailPage(
            ModDetailPage.DetailMode.DirectDownload,
            item.Title, item.Description, item.IconUrl, item.Author, item.Downloads,
            item.SourceLabel, sourceUrl, item, item.IsFavorite,
            onFavoriteToggle: nowFavorite => FavoriteResource_Toggle(item, nowFavorite),
            onBack: HideDetail,
            onDownload: entry => DownloadResourceInlineAsync(item, entry),
            isDataPack: item.IsDataPack,
            saveNames: item.SaveNames);

        ShowDetail(detail);

        if (item.VersionsLoaded)
        {
            detail.SetFlatEntries(item.Versions);
            detail.ShowGroups(item.Groups);
            return;
        }

        detail.ShowLoading();
        await LoadResourceVersionsAsync(item, ResourceGameVersionBox.Text?.Trim());
        detail.SetFlatEntries(item.Versions);
        detail.ShowGroups(item.Groups);
    }

    /// <summary>Modrinth 项目页 URL 里的类型段（用于拼"转到来源"按钮的链接），跟 project_type
    /// 在 Modrinth 网站路由里的写法一致：资源包/光影包走 resourcepack/shader，数据包本质上是
    /// project_type=mod 打了 datapack 分类标签，页面路由仍然是 /mod/{slug}。</summary>
    private static string ModrinthProjectTypeSlug(ModrinthResourceType type) => type switch
    {
        ModrinthResourceType.ResourcePack => "resourcepack",
        ModrinthResourceType.Shader => "shader",
        ModrinthResourceType.DataPack => "mod",
        ModrinthResourceType.Modpack => "modpack",
        _ => "mod"
    };

    /// <summary>拉取一个资源条目的版本列表并分组，从原来 ToggleResourceExpandAsync 里抽出来的
    /// 共享逻辑，供整页详情复用。</summary>
    private async Task LoadResourceVersionsAsync(UnifiedResourceItem item, string? gameVersion)
    {
        item.IsLoadingVersions = true;
        try
        {
            item.Versions.Clear();
            if (item.Source == ModSource.Modrinth)
            {
                var versions = await _modrinth.GetVersionsAsync(item.SourceId, string.IsNullOrEmpty(gameVersion) ? null : gameVersion);
                foreach (var v in versions) item.Versions.Add(new InlineVersionEntry(v));
            }
            else if (item.Source == ModSource.CurseForge)
            {
                var modId = int.Parse(item.SourceId);
                var files = await GetCurseForge().GetFilesAsync(modId, string.IsNullOrEmpty(gameVersion) ? null : gameVersion);
                foreach (var f in files) item.Versions.Add(new InlineVersionEntry(f));
            }
            item.HasNoResults = item.Versions.Count == 0;

            item.Groups.Clear();
            foreach (var g in ModVersionGrouping.Group(item.Versions)) item.Groups.Add(g);
            if (item.Groups.Count > 0) item.Groups[0].IsExpanded = true;

            item.VersionsLoaded = true;
        }
        catch (CurseForgeKeyMissingException ex)
        {
            MessageBoxDialog.ShowInfo(ex.Message, Loc.T("Str_Cs_No_Api_Key_Configured", "未配置 Key"));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Couldn_T_Fetch_The_Version_List_This_Is_", "获取版本列表失败，可能是网络连接问题或下载源暂时不可用，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_31bc3bf2c0773f8d", "[获取版本列表失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Couldn_T_Fetch_Versions", "获取版本列表失败"));
        }
        finally
        {
            item.IsLoadingVersions = false;
        }
    }

    /// <summary>ModDetailPage 收藏按钮回调专用，逻辑跟 FavoriteMod_Toggle 对称。</summary>
    private void FavoriteResource_Toggle(UnifiedResourceItem item, bool nowFavorite)
    {
        var cfg = _owner.ConfigService.Config;
        var existing = cfg.FavoriteItems.FirstOrDefault(f => f.MatchesKey(item.FavoriteType, item.SourceId, item.Source));
        if (nowFavorite && existing == null)
        {
            cfg.FavoriteItems.Add(new FavoriteItem
            {
                Type = item.FavoriteType,
                Source = item.Source,
                SourceId = item.SourceId,
                Title = item.Title,
                Description = item.Description,
                Author = item.Author,
                IconUrl = item.IconUrl,
                Downloads = item.Downloads
            });
        }
        else if (!nowFavorite && existing != null)
        {
            cfg.FavoriteItems.Remove(existing);
        }
        _owner.ConfigService.Save();

        item.IsFavorite = nowFavorite;
        foreach (var r in _resources.Where(r => r.Source == item.Source && r.SourceId == item.SourceId)) r.IsFavorite = nowFavorite;
        foreach (var r in _favoriteResources.Where(r => r.Source == item.Source && r.SourceId == item.SourceId)) r.IsFavorite = nowFavorite;

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }

    /// <summary>展开面板里点"下载"：按钮的 DataContext 是 InlineVersionEntry，
    /// 需要顺着可视化树找到外层承载的 UnifiedModItem/UnifiedResourceItem 才知道下载到哪个目录/
    /// 用哪个资源类型——这里靠 FrameworkElement.DataContext 沿着 Parent 链往上找第一个非
    /// InlineVersionEntry 的 DataContext，等价于原来弹窗构造函数里已经绑定好的 _type/_kind 字段，
    /// 只是从"构造函数参数"变成"运行时沿可视化树查找"，因为现在同一个模板要同时服务
    /// Mod 面板(DownloadCenterPage)、资源面板(DownloadCenterPage)、服务端资源面板
    /// (ServerManagerPage)三处不同的宿主，各自的目录解析逻辑不一样，不能写死在共享模板里。</summary>
    private async void InlineVersionDownload_Click(object sender, RoutedEventArgs e)
    {
        // 该处理器现在挂在 ListBox 上，通过 Button.Click 路由事件冒泡触发（因为按钮所在的
        // DataTemplate 定义在 App.xaml 全局资源里，直接在按钮上写 Click= 会被解析成 App 类的方法，
        // 找不到就编译报错。所以改成在按钮的宿主 ListBox 上订阅冒泡的 Button.Click，
        // 真正被点击的按钮要从 e.OriginalSource 沿可视化树网上找。
        if (FindAncestorButton(e.OriginalSource as DependencyObject) is not Button btn) return;
        if (btn.Tag is not InlineVersionEntry entry) return;
        var host = FindHostItem(btn);
        if (host is UnifiedModItem modItem) { await DownloadModInlineAsync(modItem, entry); return; }
        if (host is UnifiedResourceItem resItem) { await DownloadResourceInlineAsync(resItem, entry); return; }
    }

    /// <summary>从事件的原始来源（可能是 Button 内部的 TextBlock/ContentPresenter 等子元素）
    /// 沿可视化树向上找到最近的 Button 本身。</summary>
    private static Button? FindAncestorButton(DependencyObject? start)
    {
        var current = start;
        while (current != null)
        {
            if (current is Button btn) return btn;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    /// <summary>沿可视化树向上找到第一个 DataContext 是 UnifiedModItem 或 UnifiedResourceItem 的祖先元素，
    /// 即该"下载"按钮所属的外层卡片条目。</summary>
    private static object? FindHostItem(DependencyObject start)
    {
        var current = System.Windows.Media.VisualTreeHelper.GetParent(start);
        while (current != null)
        {
            if (current is FrameworkElement fe && fe.DataContext is (UnifiedModItem or UnifiedResourceItem))
                return fe.DataContext;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private async Task DownloadResourceInlineAsync(UnifiedResourceItem item, InlineVersionEntry entry)
    {
        // 整合包走完全独立的安装流程：不是"下载单文件丢进固定目录"，而是"弹窗选/建目标版本
        // 目录，再解析 .mrpack 清单逐个下载 mod、展开 overrides"——跟下面材质包/光影包/数据包
        // 共用的通用下载逻辑（GetEffectiveResourceDir + PromptSaveDirectory + DownloadResourceAsync）
        // 完全不是一回事，必须在最前面单独分支拦下，不能落到下面通用逻辑里
        // （ModrinthService.DownloadResourceAsync 对 type==Modpack 会直接抛异常，就是为了防止误用）。
        if (_currentResourceType == ModrinthResourceType.Modpack)
        {
            await DownloadModpackInlineAsync(item, entry);
            return;
        }

        if (item.IsDataPack && string.IsNullOrEmpty(item.SelectedSaveName))
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Choose_Which_World_To_Install_Into_First", "请先选择要安装到哪个存档（数据包必须放进具体存档才会生效）。"));
            return;
        }

        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();
        if (folder == null) return; // 展开阶段已经校验过，这里理论上不会触发

        var category = item.IsDataPack ? "saves" : _currentResourceType == ModrinthResourceType.Shader ? "shaderpacks" : "resourcepacks";
        string effectiveDir;
        try { effectiveDir = GetEffectiveResourceDir(folder.Path, category); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_0849d425a64628e9", "无法确定资源目录，请先修复实例目录设置。"), ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_db402233109d647f", "资源目录")); return; }

        if (!item.IsDataPack)
        {
            var chosen = PromptSaveDirectory(effectiveDir, entry.Name);
            if (chosen == null) return; // 用户取消
            effectiveDir = chosen;
        }

        var resourceType = _currentResourceType;
        var isDataPack = item.IsDataPack;
        var selectedSaveName = item.SelectedSaveName;

        DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Plugin_ModDownloadName", "下载 {0}", (entry.Name)), async (queueItem, ct) =>
        {
            var progress = new Progress<string>(msg => queueItem.StatusText = msg);
            string path;
            if (entry.Source == ModSource.Modrinth)
            {

                path = await _modrinth.DownloadResourceAsync(effectiveDir, resourceType,
                    (ModrinthVersion)entry.RawVersion, progress, isDataPack ? selectedSaveName : null,
                    appendCategorySubdir: true, ct: ct);
            }
            else
            {
                var kind = resourceType switch
                {
                    ModrinthResourceType.ResourcePack => CurseForgeResourceKind.ResourcePack,
                    ModrinthResourceType.Shader => CurseForgeResourceKind.Shader,
                    ModrinthResourceType.DataPack => CurseForgeResourceKind.DataPack,
                    _ => throw new ArgumentOutOfRangeException()
                };
                // 同上：CurseForgeService.DownloadResourceAsync 内部结构跟 Modrinth 那份完全一致，
                // 同样的 `!item.IsDataPack` 反了会导致同样的"数据包落进 .minecraft 根目录"问题。
                path = await GetCurseForge().DownloadResourceAsync(effectiveDir, kind,
                    (CurseForgeFile)entry.RawVersion, progress, isDataPack ? selectedSaveName : null,
                    appendCategorySubdir: true, ct: ct);
            }

            await _owner.Dispatcher.InvokeAsync(() =>
            {
                _owner.EnsureVisibleForDialog();
                MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_35eb4f13682cd64c", "下载完成：\n{0}", (path)));
            });
        });
    }

    private async Task DownloadModpackInlineAsync(UnifiedResourceItem item, InlineVersionEntry entry)
    {
        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();
        if (folder == null) return; // 展开阶段已经校验过，这里理论上不会触发

        var folderPath = folder.Path;
        var existingVersions = await Task.Run(() => _folderService.ScanVersions(folderPath));
        if (!IsLoaded) return;

        var targetDialog = new ModpackTargetVersionDialog(ModpackInstallService.MakeUniqueInstanceName(folderPath, item.Title), existingVersions);
        if (OverlayDialogService.ShowModal(targetDialog) != true) return; // 用户取消

        // 装进已有版本目录时，跟 ModManagerPage.ImportModpack_Click 一致，二次确认一下——
        // 整合包内容会合并覆盖同名文件，用户需要明确知道这一点，而不是选完目录就悄悄覆盖。
        if (!targetDialog.IsNewVersion)
        {
            var confirm = MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.F("Str_Legacy_a7402bbcca6038cc", "整合包「{0}」会合并安装到版本目录「{1}」，\n同名的 mod/config 文件会被覆盖，可能和已有 Mod 冲突。确定要继续吗？", (item.Title), (targetDialog.TargetVersionId)), XCL2.App.Services.Loc.T("Str_Legacy_20e074c848ba19d8", "确认安装"));
            if (!confirm) return;
        }

        var targetId = targetDialog.TargetVersionId;
        var existing = targetDialog.IsNewVersion ? null : existingVersions.Single(v => v.Id == targetId);
        var selectedMc = ResourceGameVersionBox.Text.Trim();
        var installer = new ModpackInstallService(_owner.ConfigService.Config);
        var curse = GetCurseForge();
        DownloadQueueService.Instance.StartNew(Loc.F("Str_Legacy_c12ddf9ceed3c889", "整合包 {0}", item.Title), async (queueItem, ct) =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"xcl2-pack-{Guid.NewGuid():N}.zip");
            try
            {
                var progress = queueItem.CreateProgress();
                var req = await FetchPackAsync(entry, installer, curse, path, selectedMc, existing, progress, ct);
                var id = targetId;
                if (existing == null)
                {
                    var installed = await installer.InstallNewAsync(req, folderPath, targetId, null, progress, ct,
                        dir => installer.ImportContentsAsync(path, dir, progress, ct), path);
                    id = installed.InstanceId;
                }
                else
                {
                    var layout = await _owner.PreparePackTargetAsync(folder, existing, req, progress, ct);
                    await installer.ImportContentsAsync(path, layout.GameDirectory, progress, ct);
                }
                await _owner.Dispatcher.InvokeAsync(() => _owner.NotifyInstanceImported(folderPath, id));
            }
            finally { File.Delete(path); }
        }, targetVersionId: targetId, targetFolderPath: folderPath);
    }

    private static async Task<ModpackInstallService.ModpackRequirements> FetchPackAsync(InlineVersionEntry entry,
        ModpackInstallService installer, CurseForgeService curse, string path, string preferredMc, GameVersion? existing,
        IProgress<ProgressInfo> progress, CancellationToken ct)
    {
        if (entry.RawVersion is CurseForgeFile cf)
        {
            progress.Report(new ProgressInfo("下载作者整合包", 0, 1, cf.FileName));
            await curse.DownloadFileAsync(cf, path, ct);
            return installer.ReadRequirements(path);
        }
        var version = (ModrinthVersion)entry.RawVersion;
        bool Full(ModrinthFile file) => new[] { "full", "complete", "offline", "standalone", "完整", "离线", "自包含" }
            .Any(label => file.Filename.Contains(label, StringComparison.OrdinalIgnoreCase));
        var candidates = version.Files.Where(f => new[] { ".zip", ".mrpack", ".xclpack" }.Contains(
                Path.GetExtension(f.Filename), StringComparer.OrdinalIgnoreCase)
                && !new[] { "server", "服务端", "patch", "incremental", "补丁", "增量" }
                    .Any(label => f.Filename.Contains(label, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(Full).ThenByDescending(f => f.Primary).ThenByDescending(f => f.Filename.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)).ToArray();
        using var http = LauncherHttpClientFactory.Create(TimeSpan.FromMinutes(15));
        for (var i = 0; i < candidates.Length; i++)
        {
            var file = candidates[i];
            try
            {
                progress.Report(new ProgressInfo("下载作者整合包", 0, 1, file.Filename));
                await DownloadEndpoints.DownloadFileWithFallbackAsync(http, file.Url, DownloadEndpoints.PreferMirror,
                    path, "整合包下载失败", progress, ct, expectedSha1: file.Hashes?.Sha1,
                    expectedSha512: file.Hashes?.Sha512, expectedSize: file.Size > 0 ? file.Size : null);
                var req = installer.ReadRequirements(path);
                if (!string.IsNullOrWhiteSpace(req.McVersion))
                {
                    if (!ModpackService.IsMrpack(path) && !ModpackService.IsCurseForgePack(path))
                    {
                        using var full = ZipFile.OpenRead(path);
                        _ = ModpackService.FullPackFiles(full);
                    }
                    return req;
                }
                // A full ZIP can omit its own index. Only infer unambiguous release metadata.
                using var zip = ZipFile.OpenRead(path);
                var mc = version.GameVersions.Contains(preferredMc) ? preferredMc :
                    existing != null && version.GameVersions.Contains(existing.McVersion) ? existing.McVersion :
                    version.GameVersions.Count == 1 ? version.GameVersions[0] : null;
                var loaders = new[] { "Fabric", "Quilt", "Forge", "NeoForge" }.Where(loader =>
                    version.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (mc != null && loaders.Length == 1 && ModpackService.FullPackFiles(zip).Any(item =>
                    item.Relative.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)))
                    return new(version.Name, mc, loaders[0], null);
                throw new InvalidDataException("无法确定整合包的 Minecraft 或加载器版本。");
            }
            catch (Exception ex) when (i + 1 < candidates.Length && !ct.IsCancellationRequested &&
                ex is IOException or InvalidDataException or System.Net.Http.HttpRequestException)
            {
                File.Delete(path);
            }
        }
        throw new InvalidDataException("该版本没有可用的客户端整合包。");
    }

    private void UpdatePageSummary(TextBlock text, int pageIndex, int modrinthTotal, int curseForgeTotal, int loaded)
    {
        if (_owner.ConfigService.Config.Ux50SearchLoadedCounts)
        {
            text.Text = ExperienceSearchState.LoadedSummary(pageIndex, loaded, modrinthTotal, curseForgeTotal, PageSize);
            text.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_6c035004760b1636", "仅统计当前页实际显示的项目；综合来源可能包含同一个项目，不把来源总数相加。");
            return;
        }
        var totalPages = Math.Max(
            modrinthTotal > 0 ? (int)Math.Ceiling(modrinthTotal / (double)PageSize) : 0,
            curseForgeTotal > 0 ? (int)Math.Ceiling(curseForgeTotal / (double)PageSize) : 0);
        text.Text = totalPages > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_66095d58b8934505", "第 {0} 页 / 共 {1} 页", (pageIndex + 1), (totalPages)) : XCL2.App.Services.Loc.F("Str_Legacy_c57ebd3df2d6db8e", "第 {0} 页", (pageIndex + 1));
    }

    /// <summary>是否还有下一页：只要任意一个来源的总条数大于"下一页的起始 offset"就有。</summary>
    private static bool HasMorePages(int pageIndex, int modrinthTotal, int curseForgeTotal)
    {
        var nextOffset = (pageIndex + 1) * PageSize;
        return nextOffset < modrinthTotal || nextOffset < curseForgeTotal;
    }

    private CurseForgeService GetCurseForge() => _curseForge ??= new CurseForgeService(_curseForgeKeyService);

    /// <summary>同理，ModSearchService 内部持有 CurseForgeService，每次搜索前重建以拿到最新 key。</summary>
    private ModSearchService GetModSearch() => _modSearch ??= new ModSearchService(_modrinth, GetCurseForge());

    private static string PartialPlatformNotice(string available, IEnumerable<string> warnings) =>
        warnings.Any(w => w.Contains("API Key", StringComparison.OrdinalIgnoreCase))
            ? $" · 缺少 API Key，暂时只显示 {available}"
            : $" · 另一平台连接失败，请检查网络。暂时只显示 {available}";

    private void ModSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _modSourceSelectionUpdating) return;
        if ((ModSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string == "plugin-mod")
        {
            _ = OpenPluginModSourcesAsync();
            return;
        }
        _currentModSource = ((ModSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "modrinth" => ModSource.Modrinth,
            "curseforge" => ModSource.CurseForge,
            _ => ModSource.Combined
        };
        _modPageIndex = 0; // 换来源后结果集完全不同，页码回到第一页
        _ = RunModSearchAsync(); // 切换来源后用同一个关键词立即重新搜索一次，不需要用户再点搜索按钮
    }

    
    private void ModVersionChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        ModGameVersionBox.Text = btn.Tag as string ?? "";
    }

    /// <summary>搜索框/游戏版本号/加载器下拉框变化：走防抖，停顿后自动重新搜索。筛选条件变了，
    /// 之前翻到的页码对新结果集没有意义，回到第一页。</summary>
    private void ModFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ModGameVersionBox.Text))
            _lastTypedGameVersion = ModGameVersionBox.Text.Trim();
        _modPageIndex = 0;
        Debounce(() => _ = RunModSearchAsync());
    }

    private void ModFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized) return;
        _modPageIndex = 0;
        Debounce(() => _ = RunModSearchAsync());
    }

    private async void ModSearch_Click(object sender, RoutedEventArgs e) => await RunModSearchAsync(showHints: true);

    /// <summary>"重置条件"：清空名称/游戏版本输入框，加载器下拉恢复到"不限加载器"，
    /// 然后立即按重置后的条件重新搜索一次（回到"浏览热门 Mod"的状态）。
    /// 改控件值会顺带触发 ModFilter_Changed/ModFilter_SelectionChanged，把防抖计时器又启动一次；
    /// 这里先停掉计时器再立即搜索，避免 500ms 后计时器到点又重复搜一次。</summary>
    private void ModFilterReset_Click(object sender, RoutedEventArgs e)
    {
        ModSearchBox.Text = "";
        ModGameVersionBox.Text = "";
        ModLoaderCombo.SelectedIndex = 0;
        _modPageIndex = 0;
        _debounceTimer.Stop();
        _ = RunModSearchAsync(showHints: true);
    }

    private void ModPrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_modPageIndex <= 0) return;
        _modPageIndex--;
        _ = RunModSearchAsync();
    }

    private void ModNextPage_Click(object sender, RoutedEventArgs e)
    {
        _modPageIndex++;
        _ = RunModSearchAsync();
    }

    /// <summary>
    /// Mod 综合搜索（Modrinth + CurseForge，支持中英文关键词）。由五处触发：
    /// "Mod"分类第一次打开时自动调用一次（留空关键词=浏览热门）、切换来源/加载器/防抖后的关键词变化、
    /// 用户点"手动刷新"按钮时调用。showHints 控制是否在无结果/失败时弹提示——自动触发的场景
    /// 静默完成即可，只有用户主动点按钮时才弹窗，避免打字过程中或切分类时被提示框打断。
    /// </summary>
    private async Task RunModSearchAsync(bool showHints = false)
    {
        if (IsSearchComposing || _applyingSearchPreset) return;
        WikiResults.Visibility = WikiOnly ? Visibility.Visible : Visibility.Collapsed;
        ModListBox.Visibility = ModPageFooter.Visibility = WikiOnly ? Visibility.Collapsed : Visibility.Visible;
        ModLoaderCombo.IsEnabled = ModGameVersionBox.IsEnabled = !WikiOnly;
        if (WikiOnly)
        {
            ModTranslationHintText.Visibility = Visibility.Collapsed;
            await SearchWikiAsync(showHints);
            return;
        }
        if (ContinuousResources) { await LoadContinuousModsAsync(true, showHints); return; }
        using var searchCancellation = BeginSearch(ref _modSearchCancellation);
        var searchToken = searchCancellation.Token;
        var requestedPageIndex = _modPageIndex;
        var seq = ++_modSearchSeq;
        _pendingSearchScopes.Add("mods");
        if (showHints) CommitExperienceSearch(ModSearchBox);
        RefreshExperiencePageButtons();
        ModPrevPageButton.IsEnabled = false;
        ModNextPageButton.IsEnabled = false;
        ModPageSummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c859b309b4ca1fec", "正在加载第 {0} 页…", ((requestedPageIndex + 1)));
        SetContextHint(ModListBox, XCL2.App.Services.Loc.T("Str_Legacy_db4f88932aa9b621", "正在搜索模组…"));
        var keyword = ModSearchBox.Text?.Trim() ?? "";
        var gameVersion = ModGameVersionBox.Text?.Trim();
        var loaderTag = (ModLoaderCombo.SelectedItem as ComboBoxItem)?.Tag as string;

        try
        {
            var outcome = await GetModSearch().SearchAsync(_currentModSource, keyword,
                string.IsNullOrEmpty(gameVersion) ? null : gameVersion,
                string.IsNullOrEmpty(loaderTag) ? null : loaderTag,
                requestedPageIndex, PageSize, searchToken, firstSource: (source, rows) =>
                {
                    if (searchToken.IsCancellationRequested || seq != _modSearchSeq || !IsLoaded) return;
                    _mods.Clear();
                    foreach (var row in rows)
                    {
                        row.ShowIcon = _owner.ConfigService.Config.ShowModIcons;
                        _mods.Add(row);
                    }
                    ModPageSummaryText.Text = $"已显示 {source}，正在等待另一平台…";
                });

            searchToken.ThrowIfCancellationRequested();
            if (seq != _modSearchSeq) return; // 期间已有更新的搜索发出，这次结果已过时，丢弃

            _mods.Clear();
            var showIcons = _owner.ConfigService.Config.ShowModIcons;
            var favorites = _owner.ConfigService.Config.FavoriteItems;
            foreach (var item in outcome.Items)
            {
                item.ShowIcon = showIcons;
                item.IsFavorite = favorites.Any(f => f.MatchesKey(FavoriteItemType.Mod, item.SourceId, item.Source));
                _mods.Add(item);
            }

            RecordDisplayedSearchPage("mods", requestedPageIndex, _mods.Count, outcome.ModrinthTotal, outcome.CurseForgeTotal);
            UpdatePageSummary(ModPageSummaryText, requestedPageIndex, outcome.ModrinthTotal, outcome.CurseForgeTotal, _mods.Count);
            if (_currentModSource == ModSource.Combined && outcome.CurseForgeFailed != outcome.ModrinthFailed)
                ModPageSummaryText.Text += PartialPlatformNotice(outcome.CurseForgeFailed ? "Modrinth" : "CurseForge", outcome.Warnings);
            ModPrevPageButton.IsEnabled = _modPageIndex > 0;
            ModNextPageButton.IsEnabled = HasMorePages(_modPageIndex, outcome.ModrinthTotal, outcome.CurseForgeTotal);

            // 命中中文名词典时提示用户实际搜索用的英文名，避免看着结果全是英文标题却不知道为什么。
            var hasChinese = keyword.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
            if (outcome.TranslatedFrom != null)
            {
                ModTranslationHintText.Text = !string.IsNullOrWhiteSpace(outcome.TranslatedKeyword)
                    ? XCL2.App.Services.Loc.F("Str_Legacy_f53665eab30af669", "“{0}” 已自动转换为 “{1}” 后优先搜索 Modrinth / CurseForge。", (outcome.TranslatedFrom), (outcome.TranslatedKeyword))
                    : XCL2.App.Services.Loc.F("Str_Legacy_9129551f7c5a48a6", "“{0}” 已自动按对应的英文名搜索。", (outcome.TranslatedFrom));
                ModTranslationHintText.Visibility = Visibility.Visible;
            }
            else if (hasChinese && outcome.Items.Count == 0)
            {
                ModTranslationHintText.Text = XCL2.App.Services.Loc.T("Str_Legacy_168ba39d0ab5c0b0", "没有找到匹配结果：已尝试内置中文名静态源及英文兜底搜索，可以换一个更具体的关键词再试。");
                ModTranslationHintText.Visibility = Visibility.Visible;
            }
            else
            {
                ModTranslationHintText.Visibility = Visibility.Collapsed;
            }

            if (showHints && outcome.Warnings.Count > 0)
                ReminderCenterService.Publish("download-mod-source-warning", XCL2.App.Services.Loc.T("Str_Legacy_4bcfdae51adcb740", "部分模组来源暂不可用"), string.Join("\n", outcome.Warnings));
            SetContextHint(ModListBox, outcome.Warnings.Count > 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_8aadf0861e58634f", "模组来源暂时未返回结果。可以更换来源或稍后重试。")
                : XCL2.App.Services.Loc.T("Str_Legacy_435dfb5e0e2a3007", "没有找到匹配的模组。可以更换关键词，或清除名称、版本和加载器筛选。"),
                XCL2.App.Services.Loc.T("Str_Legacy_60814e869d97b7b8", "清除筛选"), () => ModFilterReset_Click(this, new RoutedEventArgs()));
        }
        catch (OperationCanceledException) { if (seq == _modSearchSeq) RestoreCanceledSearch("mods"); return; }
        catch (Exception ex)
        {
            if (seq != _modSearchSeq) return;
            _pendingSearchScopes.Remove("mods");
            ModPrevPageButton.IsEnabled = requestedPageIndex > 0;
            ModNextPageButton.IsEnabled = false;
            ModPageSummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1a329e3daf3aecd7", "加载失败；保留原结果 {0} 条", (_mods.Count));
            SetContextHint(ModListBox, XCL2.App.Services.Loc.T("Str_Legacy_f72e2d8d3acb1996", "暂时无法获取结果。请检查网络或更换下载来源后重试。"), XCL2.App.Services.Loc.T("Str_Legacy_e2445c1c69e06c11", "重新搜索"), () => _ = RunModSearchAsync());
            if (showHints)
                ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Search_Failed_Most_Likely_A_Network_Prob", "搜索失败，可能是网络连接问题，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_4769d633e35795fa", "[搜索失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Search_Failed", "搜索失败"));
        }

        if (seq != _modSearchSeq) return; // 主搜索已过时，配套的MC百科辅助搜索也不必再跑

        // MC百科中文名搜索辅助：与上面的下载结果并行展示，互不影响成败
        try
        {
            var mcHits = await GetModSearch().SearchMcModAsync(keyword, searchToken);
            if (seq != _modSearchSeq) return;
            _mcModHits.Clear();
            foreach (var hit in mcHits) _mcModHits.Add(hit);
        }
        catch
        {
            // MC百科没有官方 API，解析失败是预期可能发生的情况，静默跳过不打扰用户，
            // 反正它只是辅助来源，主下载列表(Modrinth/CurseForge)不受影响。
            if (seq == _modSearchSeq) _mcModHits.Clear();
        }
    }

    private void McModOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not McModSearchHit hit) return;
        try
        {
            XCL2.App.Services.ExternalLinkService.OpenInBrowser(hit.PageUrl);
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(Loc.T("Str_Cs_Couldn_T_Open_Your_Browser_N", "无法打开浏览器：\n") + ex.Message);
        }
    }

    private void ModListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    /// <summary>
    /// 整行点击：切换卡片内联展开（仿 PCL），取代原来弹出 ModrinthVersionPickerWindow/
    /// CurseForgeModPickerWindow 独立窗口的做法。
    ///
    /// 之所以能跟 Button 的 Click 共存不冲突：WPF 里 Button 在按下时会把鼠标事件标记为
    /// Handled=true（内置行为），Handled 的路由事件不会再向上冒泡触发外层 Grid 的
    /// MouseLeftButtonUp，所以点在展开面板里"下载"按钮上时只会触发 InlineVersionDownload_Click，
    /// 不会重复触发这里；点在按钮以外的任何位置（图标/标题/描述/作者/下载量）才会触发这里。
    /// </summary>
    private async void ModListItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || grid.Tag is not UnifiedModItem item) return;
        await OpenModDetailAsync(item);
    }

    /// <summary>
    /// 点击 Mod 条目：整页跳转到 ModDetailPage（取代原来的原地手风琴展开）。
    /// 详情页构造好之后立即塞进 DetailHost 并显示"加载中"，再异步拉取版本列表——
    /// 跟原来 ToggleModExpandAsync 的"先展开、后台拉取"体验一致，只是载体从"卡片下方
    /// 内联面板"换成了"整页详情"。
    /// </summary>
    private async Task OpenModDetailAsync(UnifiedModItem item)
    {
        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();

        if (folder == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Add_A_Minecraft_Folder_On_The_Versions_P", "请先去「版本选择」页添加一个 .minecraft 文件夹。"));
            return;
        }

        var sourceUrl = item.RawItem switch
        {
            ModrinthSearchHit h => $"https://modrinth.com/mod/{h.Slug}",
            CurseForgeMod m => m.Links?.WebsiteUrl,
            _ => null
        };

        var detail = new ModDetailPage(
            ModDetailPage.DetailMode.DirectDownload,
            item.Title, item.Description, item.IconUrl, item.Author, item.Downloads,
            item.SourceLabel, sourceUrl, item, item.IsFavorite,
            onFavoriteToggle: nowFavorite => FavoriteMod_Toggle(item, nowFavorite),
            onBack: HideDetail,
            onDownload: entry => DownloadModInlineAsync(item, entry),

            isMod: true);

        ShowDetail(detail);

        if (item.VersionsLoaded)
        {
            detail.SetFlatEntries(item.Versions);
            detail.ShowGroups(item.Groups);
            return;
        }

        detail.ShowLoading();
        await LoadModVersionsAsync(item, ModGameVersionBox.Text?.Trim());
        detail.SetFlatEntries(item.Versions);
        detail.ShowGroups(item.Groups);
    }

    /// <summary>拉取一个 Mod 条目的版本列表并按"加载器+游戏版本"分组，填进 item.Groups——
    /// 从原来 ToggleModExpandAsync 里抽出来的共享逻辑，供整页详情复用，不需要重复实现
    /// "按 Source 拉版本 + 分组"这段。失败时用 MessageBox/ErrorPresenter 提示，但不再需要
    /// 收起手风琴（详情页场景下没有"收起"的概念，出错留在详情页上即可，用户点返回箭头即可离开）。</summary>
    private async Task LoadModVersionsAsync(UnifiedModItem item, string? gameVersion)
    {
        item.IsLoadingVersions = true;
        try
        {
            item.Versions.Clear();
            if (item.Source == ModSource.Modrinth)
            {
                var versions = await _modrinth.GetVersionsAsync(item.SourceId, string.IsNullOrEmpty(gameVersion) ? null : gameVersion);
                foreach (var v in versions) item.Versions.Add(new InlineVersionEntry(v));
            }
            else if (item.Source == ModSource.CurseForge)
            {
                var modId = int.Parse(item.SourceId);
                var files = await GetCurseForge().GetFilesAsync(modId, string.IsNullOrEmpty(gameVersion) ? null : gameVersion);
                foreach (var f in files) item.Versions.Add(new InlineVersionEntry(f));
            }
            item.HasNoResults = item.Versions.Count == 0;

            item.Groups.Clear();
            foreach (var g in ModVersionGrouping.Group(item.Versions)) item.Groups.Add(g);
            if (item.Groups.Count > 0) item.Groups[0].IsExpanded = true;

            item.VersionsLoaded = true;
        }
        catch (CurseForgeKeyMissingException ex)
        {
            MessageBoxDialog.ShowInfo(ex.Message, Loc.T("Str_Cs_No_Api_Key_Configured", "未配置 Key"));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Couldn_T_Fetch_The_Version_List_This_Is_", "获取版本列表失败，可能是网络连接问题或下载源暂时不可用，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_31bc3bf2c0773f8d", "[获取版本列表失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Couldn_T_Fetch_Versions", "获取版本列表失败"));
        }
        finally
        {
            item.IsLoadingVersions = false;
        }
    }

    /// <summary>ModDetailPage 收藏按钮回调专用：按目标收藏状态直接设置（不是"翻转"），
    /// 因为详情页自己已经翻转过一次本地按钮文案，这里只需要把结果同步进 FavoriteItems +
    /// 各集合里对应卡片实例，逻辑复用 ToggleCommunityFavorite。</summary>
    private void FavoriteMod_Toggle(UnifiedModItem item, bool nowFavorite)
    {
        var cfg = _owner.ConfigService.Config;
        var existing = cfg.FavoriteItems.FirstOrDefault(f => f.MatchesKey(FavoriteItemType.Mod, item.SourceId, item.Source));
        if (nowFavorite && existing == null)
        {
            cfg.FavoriteItems.Add(new FavoriteItem
            {
                Type = FavoriteItemType.Mod,
                Source = item.Source,
                SourceId = item.SourceId,
                Title = item.Title,
                Description = item.Description,
                Author = item.Author,
                IconUrl = item.IconUrl,
                Downloads = item.Downloads
            });
        }
        else if (!nowFavorite && existing != null)
        {
            cfg.FavoriteItems.Remove(existing);
        }
        _owner.ConfigService.Save();

        item.IsFavorite = nowFavorite;
        foreach (var m in _mods.Where(m => m.Source == item.Source && m.SourceId == item.SourceId)) m.IsFavorite = nowFavorite;
        foreach (var m in _favoriteMods.Where(m => m.Source == item.Source && m.SourceId == item.SourceId)) m.IsFavorite = nowFavorite;

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }

    private void VersionGroupHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || grid.Tag is not VersionGroup group) return;
        group.IsExpanded = !group.IsExpanded;
    }

    private Task DownloadModInlineAsync(UnifiedModItem item, InlineVersionEntry entry)
    {
        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();
        if (folder == null) return Task.CompletedTask; 

        string effectiveModDir; bool hasSelectedVersion;
        try { effectiveModDir = GetEffectiveModDir(folder.Path, out hasSelectedVersion); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_1bfd563bd6985b77", "无法确定模组目录，请先修复实例目录设置。"), ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_4e4f59117d1bbacc", "模组目录")); return Task.CompletedTask; }
        if (!hasSelectedVersion)
        {
            MessageBoxDialog.ShowInfo(
                XCL2.App.Services.Loc.T("Str_Legacy_fbfcb3c92ff6345c", "当前没有选中任何已安装版本，该 Mod 将下载到 .minecraft 根目录下的 mods 文件夹，游戏不一定能读到——建议先在「版本选择」页选中要装该 Mod 的具体版本再下载。"),
                Loc.T("Str_Status_Tip", "提示"));
        }
        var targetDir = PromptSaveDirectory(effectiveModDir, entry.Name);
        if (targetDir == null) return Task.CompletedTask; // 用户取消

        // 下载前先查一次中文名：跟 item.Title 复用 UnifiedModItem 上已有的 Source/SourceId，
        // Modrinth 用 slug（RawItem 里的 ModrinthSearchHit.Slug），CurseForge 目前查不到 slug，
        // GetChineseName 会直接返回 null——查不到就按原始文件名下载，不影响正常下载流程。
        var slug = item.Source == ModSource.Modrinth ? (item.RawItem as ModrinthSearchHit)?.Slug : null;
        var chineseName = ModDisplayNameResolver.GetChineseName(item.Source, slug);
        var namingStyle = _owner.ConfigService.Config.ModFileNamingStyle;

        // 同 DownloadResourceInlineAsync：接入全局下载队列，不再用独占的模态弹窗。
        DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Plugin_ModDownloadName", "下载 {0}", (entry.Name)), async (queueItem, ct) =>
        {
            var progress = new Progress<string>(msg => queueItem.StatusText = msg);
            string path;
            if (entry.Source == ModSource.Modrinth)
                path = await _modrinth.DownloadResourceAsync(targetDir, ModrinthResourceType.Mod, (ModrinthVersion)entry.RawVersion, progress,
                    appendCategorySubdir: false, ct: ct);
            else
                path = await GetCurseForge().DownloadModAsync(targetDir, (CurseForgeFile)entry.RawVersion, progress,
                    appendCategorySubdir: false, ct: ct);

            // 按用户设置的命名样式，把中文名拼进落地文件名里；查不到中文名或用户选了"保持原名"
            // 时 BuildFileName 原样返回，下面这步等于没改名。
            var desiredName = ModFileNamingHelper.BuildFileName(Path.GetFileName(path), chineseName, namingStyle);
            if (!string.Equals(desiredName, Path.GetFileName(path), StringComparison.Ordinal))
            {
                var renamedPath = Path.Combine(Path.GetDirectoryName(path)!, desiredName);
                try
                {
                    if (File.Exists(renamedPath)) File.Delete(renamedPath);
                    File.Move(path, renamedPath);
                    path = renamedPath;
                }
                catch
                {
                    // 改名失败（比如文件名里出现了非法字符）不影响下载本身：保留原文件名，
                    // 用户仍然拿到了正确的 Mod 文件，只是没有中文名前缀。
                }
            }

            await _owner.Dispatcher.InvokeAsync(() =>
            {
                _owner.EnsureVisibleForDialog();
                MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_6076febebc971e7f", "Mod 已安装到：\n{0}", (path)));
            });
        });
        return Task.CompletedTask;
    }

    private async void MapSearch_Click(object sender, RoutedEventArgs e)
    {
        _mapPageIndex = 0;
        await RunMapSearchAsync(showHints: true);
    }

    
    private void MapVersionChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        MapGameVersionBox.Text = btn.Tag as string ?? "";
    }

    /// <summary>搜索框/游戏版本号变化：走防抖，停顿后自动重新搜索。</summary>
    private void MapFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(MapGameVersionBox.Text))
            _lastTypedGameVersion = MapGameVersionBox.Text.Trim();
        _mapPageIndex = 0;
        Debounce(() => _ = RunMapSearchAsync());
    }

    private void MapPrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_mapPageIndex <= 0) return;
        _mapPageIndex--;
        _ = RunMapSearchAsync();
    }

    private void MapNextPage_Click(object sender, RoutedEventArgs e)
    {
        _mapPageIndex++;
        _ = RunMapSearchAsync();
    }

    /// <summary>
    /// 地图搜索（CurseForge）。由三处触发："地图"分类第一次打开时自动调用一次、
    /// 搜索框/游戏版本号变化后防抖自动调用、用户点"手动刷新"按钮时调用。
    /// </summary>
    private async Task RunMapSearchAsync(bool showHints = false)
    {
        if (IsSearchComposing || _applyingSearchPreset) return;
        if (ContinuousResources) { await LoadContinuousMapsAsync(true, showHints); return; }
        using var searchCancellation = BeginSearch(ref _mapSearchCancellation);
        var searchToken = searchCancellation.Token;
        var requestedPageIndex = _mapPageIndex;
        var seq = ++_mapSearchSeq;
        _pendingSearchScopes.Add("maps");
        if (showHints) CommitExperienceSearch(MapSearchBox);
        RefreshExperiencePageButtons();
        MapPrevPageButton.IsEnabled = false;
        MapNextPageButton.IsEnabled = false;
        MapPageSummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c859b309b4ca1fec", "正在加载第 {0} 页…", ((requestedPageIndex + 1)));
        SetContextHint(MapListBox, XCL2.App.Services.Loc.T("Str_Legacy_288cce366a32d3dd", "正在搜索地图…"));
        try
        {
            var keyword = MapSearchBox.Text?.Trim() ?? "";
            var gameVersion = MapGameVersionBox.Text?.Trim();
            var result = await GetCurseForge().SearchMapsAsync(keyword, string.IsNullOrEmpty(gameVersion) ? null : gameVersion,
                checked(requestedPageIndex * PageSize), PageSize, searchToken);

            searchToken.ThrowIfCancellationRequested();
            if (seq != _mapSearchSeq) return; // 期间已有更新的搜索发出，这次结果已过时，丢弃

            _maps.Clear();
            var showIcons = _owner.ConfigService.Config.ShowModIcons;
            var favorites = _owner.ConfigService.Config.FavoriteItems;
            foreach (var mod in result.Data)
            {
                mod.ShowIcon = showIcons;
                mod.IsFavorite = favorites.Any(f => f.MatchesKey(FavoriteItemType.Map, mod.Id.ToString(), ModSource.CurseForge));
                _maps.Add(mod);
            }

            var mapTotal = result.Pagination?.TotalCount ?? result.Data.Count;
            RecordDisplayedSearchPage("maps", requestedPageIndex, _maps.Count, mapTotal, 0);
            UpdatePageSummary(MapPageSummaryText, requestedPageIndex, mapTotal, 0, _maps.Count);
            MapPrevPageButton.IsEnabled = _mapPageIndex > 0;
            MapNextPageButton.IsEnabled = HasMorePages(_mapPageIndex, mapTotal, 0);

            SetContextHint(MapListBox, XCL2.App.Services.Loc.T("Str_Legacy_c0a840a8e5a6bed0", "没有找到匹配的地图。可以更换关键词，或清除名称和版本筛选。"),
                XCL2.App.Services.Loc.T("Str_Legacy_60814e869d97b7b8", "清除筛选"), ResetMapSearch);
        }
        catch (OperationCanceledException) { if (seq == _mapSearchSeq) RestoreCanceledSearch("maps"); return; }
        catch (CurseForgeKeyMissingException ex)
        {
            if (seq != _mapSearchSeq) return;
            _pendingSearchScopes.Remove("maps");
            MapPrevPageButton.IsEnabled = requestedPageIndex > 0;
            MapNextPageButton.IsEnabled = false;
            MapPageSummaryText.Text = XCL2.App.Services.Loc.T("Str_Legacy_12f72ffead633c06", "地图下载需要配置 CurseForge Key。");
            SetContextHint(MapListBox, XCL2.App.Services.Loc.T("Str_Legacy_4f106a555b3713cb", "地图下载需要配置 CurseForge Key。可在下载设置中填写后重试。"),
                XCL2.App.Services.Loc.T("Str_Legacy_e3e24e640d40b19f", "打开设置"), () => _owner.NavigateToSettings());
            if (showHints)
            {
                MessageBoxDialog.ShowInfo(ex.Message, Loc.T("Str_Cs_No_Api_Key_Configured", "未配置 Key"));
                Category_Checked(CatMap, new RoutedEventArgs()); // 重新走一遍分类切换逻辑，切到"未配置key"提示面板
            }
        }
        catch (Exception ex)
        {
            if (seq != _mapSearchSeq) return;
            _pendingSearchScopes.Remove("maps");
            MapPrevPageButton.IsEnabled = requestedPageIndex > 0;
            MapNextPageButton.IsEnabled = false;
            MapPageSummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1a329e3daf3aecd7", "加载失败；保留原结果 {0} 条", (_maps.Count));
            SetContextHint(MapListBox, XCL2.App.Services.Loc.T("Str_Legacy_f72e2d8d3acb1996", "暂时无法获取结果。请检查网络或更换下载来源后重试。"), XCL2.App.Services.Loc.T("Str_Legacy_e2445c1c69e06c11", "重新搜索"), () => _ = RunMapSearchAsync());
            if (showHints)
                ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Search_Failed_Most_Likely_A_Network_Prob", "搜索失败，可能是网络连接问题，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_4769d633e35795fa", "[搜索失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Search_Failed", "搜索失败"));
        }
    }

    /// <summary>整行点击进详情页，同 ModListItem_Click 的思路。地图原来是弹
    /// CurseForgeMapPickerDialog（原 CurseForgeMapPickerWindow 独立窗口迁移而来）弹窗，
    /// 现在改成走 ModDetailPage 整页详情，CurseForgeMapPickerDialog.xaml(.cs) 文件本身保留不删，只是不再从该入口调用。</summary>
    private async void MapListItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || grid.Tag is not CurseForgeMod mod) return;
        await OpenMapDetailAsync(mod);
    }

    private async void ViewMapVersions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not CurseForgeMod mod) return;
        await OpenMapDetailAsync(mod);
    }

    /// <summary>点击地图条目：整页跳转到 ModDetailPage。地图只有 CurseForge 一个来源，
    /// 不需要像 Mod/资源那样按 Source 区分拉取哪一边的接口，直接调用 GetFilesAsync。</summary>
    private async Task OpenMapDetailAsync(CurseForgeMod mod)
    {
        var folder = _owner.ConfigService.Config.Folders
            .FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
            ?? _owner.ConfigService.Config.Folders.FirstOrDefault();

        if (folder == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Add_A_Minecraft_Folder_On_The_Versions_P", "请先去「版本选择」页添加一个 .minecraft 文件夹。"));
            return;
        }

        var detail = new ModDetailPage(
            ModDetailPage.DetailMode.DirectDownload,
            mod.Name, mod.Summary, mod.Logo?.ThumbnailUrl, mod.AuthorsDisplay, mod.DownloadCount,
            "CurseForge", mod.Links?.WebsiteUrl, mod, mod.IsFavorite,
            onFavoriteToggle: nowFavorite => FavoriteMap_Toggle(mod, nowFavorite),
            onBack: HideDetail,
            onDownload: entry => DownloadMapInlineAsync(folder.Path, mod, entry));

        ShowDetail(detail);
        detail.ShowLoading();

        try
        {
            var gameVersion = MapGameVersionBox.Text?.Trim();
            var files = await GetCurseForge().GetFilesAsync(mod.Id, string.IsNullOrEmpty(gameVersion) ? null : gameVersion);
            var entries = files.Select(f => new InlineVersionEntry(f)).ToList();
            var groups = ModVersionGrouping.Group(entries).ToList();
            if (groups.Count > 0) groups[0].IsExpanded = true;
            detail.SetFlatEntries(entries);
            detail.ShowGroups(groups);
        }
        catch (CurseForgeKeyMissingException ex)
        {
            detail.ShowGroups(Enumerable.Empty<VersionGroup>());
            MessageBoxDialog.ShowInfo(ex.Message, Loc.T("Str_Cs_No_Api_Key_Configured", "未配置 Key"));
        }
        catch (Exception ex)
        {
            detail.ShowGroups(Enumerable.Empty<VersionGroup>());
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_4416502e633ce0fb", "获取文件列表失败，可能是网络连接问题，请检查网络后重试。"), XCL2.App.Services.Loc.F("Str_Legacy_8a8f9ec4bb75fb38", "[获取文件列表失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Legacy_fb022f02f68f5b21", "获取文件列表失败"));
        }
    }

    private async Task DownloadMapInlineAsync(string folderPath, CurseForgeMod mod, InlineVersionEntry entry)
    {
        var file = (CurseForgeFile)entry.RawVersion;
        var versions = file.GameVersions.Where(VersionInfoResolver.LooksLikeMcVersion).Distinct().ToArray();
        var preferred = MapGameVersionBox.Text.Trim();
        var mc = versions.Contains(preferred) ? preferred : versions.OrderByDescending(v =>
            Version.TryParse(v, out var parsed) ? parsed : null).FirstOrDefault();
        var loaders = CurseForgeMapInstall.SupportedLoaders(file);
        var targets = await Task.Run(() => _folderService.ScanVersions(folderPath).Where(v =>
            (versions.Length == 0 || versions.Contains(v.McVersion)) &&
            (loaders.Length == 0 || loaders.Contains(v.ModLoader, StringComparer.OrdinalIgnoreCase))).ToList());
        if (!IsLoaded) return;
        var dialog = new ModpackTargetVersionDialog(ModpackInstallService.MakeUniqueInstanceName(folderPath, mod.Name),
            targets, mapVersion: mc ?? "");
        if (OverlayDialogService.ShowModal(dialog) != true) return;
        var target = dialog.TargetVersionId;
        var existing = dialog.IsNewVersion ? null : targets.Single(v => v.Id == target);
        var game = existing?.McVersion ?? mc;
        if (string.IsNullOrWhiteSpace(game))
        {
            MessageBoxDialog.ShowInfo("地图没有声明游戏版本，请选择已有实例。");
            return;
        }
        var service = GetCurseForge();
        var config = _owner.ConfigService.Config;
        var folder = config.Folders.First(f => f.Path == folderPath);
        DownloadQueueService.Instance.StartNew("地图 " + mod.Name, async (item, ct) =>
        {
            var progress = item.CreateProgress();
            var text = item.CreateTextProgress();
            text.Report("解析地图依赖");
            var plan = await CurseForgeMapInstall.ResolveAsync(service, file, game, existing, ct);
            var id = target;
            if (existing == null)
            {
                var installer = new ModpackInstallService(config);
                var installed = await installer.InstallNewAsync(plan.Requirements, folderPath, target, null, progress, ct,
                    dir => plan.InstallAsync(service, Path.Combine(dir, "mods"), Path.Combine(dir, "saves"), text, ct));
                id = installed.InstanceId;
            }
            else
            {
                var layout = await _owner.PreparePackTargetAsync(folder, existing, plan.Requirements, progress, ct, map: true);
                await plan.InstallAsync(service, layout.DirectoryFor("mods"), layout.DirectoryFor("saves"), text, ct);
            }
            await _owner.Dispatcher.InvokeAsync(() => _owner.NotifyInstanceImported(folderPath, id));
        }, targetVersionId: target, targetFolderPath: folderPath);
    }

    /// <summary>ModDetailPage 收藏按钮回调专用（地图），逻辑跟 FavoriteMod_Toggle 对称。</summary>
    private void FavoriteMap_Toggle(CurseForgeMod mod, bool nowFavorite)
    {
        var cfg = _owner.ConfigService.Config;
        var existing = cfg.FavoriteItems.FirstOrDefault(f => f.MatchesKey(FavoriteItemType.Map, mod.Id.ToString(), ModSource.CurseForge));
        if (nowFavorite && existing == null)
        {
            cfg.FavoriteItems.Add(new FavoriteItem
            {
                Type = FavoriteItemType.Map,
                Source = ModSource.CurseForge,
                SourceId = mod.Id.ToString(),
                Title = mod.Name,
                Description = mod.Summary,
                Author = mod.AuthorsDisplay,
                IconUrl = mod.Logo?.ThumbnailUrl,
                Downloads = mod.DownloadCount
            });
        }
        else if (!nowFavorite && existing != null)
        {
            cfg.FavoriteItems.Remove(existing);
        }
        _owner.ConfigService.Save();

        mod.IsFavorite = nowFavorite;
        foreach (var m in _maps.Where(m => m.Id == mod.Id)) m.IsFavorite = nowFavorite;

        if (FavoritesPanel.Visibility == Visibility.Visible) RefreshFavorites();
    }
}

/// <summary>下载中心版本列表的显示包装：把 VersionManifestEntry 和"是否已收藏"状态放在一起，
/// 便于 XAML 直接绑定收藏按钮的文案，不需要在虚拟化 ListBox 里做视觉树查找。</summary>
public class VersionListItem : System.ComponentModel.INotifyPropertyChanged
{
    public VersionManifestEntry Entry { get; }
    public string Id => Entry.Id;
    public string ReleaseTime => PresentationPreferencesService.FormatDateTime(Entry.ReleaseTime);

    public void RefreshPresentationText() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ReleaseTime)));

    private bool _isFavorite;
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            _isFavorite = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsFavorite)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FavoriteLabel)));
        }
    }

    public string FavoriteLabel => IsFavorite ? XCL2.App.Services.Loc.T("Str_Legacy_7e093b8b5b6f7902", "★ 已收藏") : XCL2.App.Services.Loc.T("Str_Ui_Favorite", "☆ 收藏");

    public VersionListItem(VersionManifestEntry entry, bool isFavorite)
    {
        Entry = entry;
        _isFavorite = isFavorite;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
