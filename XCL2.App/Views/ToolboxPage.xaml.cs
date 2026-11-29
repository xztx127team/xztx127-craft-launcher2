using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using XCL2.App.Views.Tools;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 「百宝箱」页：正式功能范围内的一批小工具集合（成就图片生成、皮肤头像生成、
/// 自定义文件下载、正版皮肤下载、加载器 Jar 单独下载、清理游戏垃圾、创建快捷方式、
/// 查看启动计数、内存优化），不属于「实验性功能」，参见 ExperimentalGateWindow.xaml
/// 里"不属于实验性功能"那段说明。
///
/// XAML 界面（5 个 Tab）早就搭好了，该文件是把每个按钮点击事件接上对应的、
/// 已经写好并有完整实现的 Service：AchievementImageService / SkinAvatarRenderService /
/// OfficialSkinFetchService / JunkCleanupService / ShortcutService /
/// ClientLoaderInstallService / MemoryOptimizerService，这里只是"胶水代码"，
/// 不重新实现任何一个功能的核心逻辑。
/// </summary>
public partial class ToolboxPage : UserControl
{
    private readonly MainWindow _owner;

    /// <summary>加载页面、用代码设置内存优化时机单选框初始状态时，临时置 true 抑制
    /// RadioButton.Checked 事件里的保存逻辑，避免刚打开页面就多写一次配置文件。</summary>
    private bool _suppressMemOptTimingSave;
    private IReadOnlyList<FeatureSearchEntry> _toolboxSearchEntries = Array.Empty<FeatureSearchEntry>();
    private bool _resumeToolboxSearchOnOpen;

    // ===== Tab 1：成就图片 =====
    private byte[]? _achPreviewBytes;

    // ===== Tab 2：皮肤头像 =====
    private string? _avatarSkinPath;
    private byte[]? _avatarPreviewBytes;

    // ===== Tab 3：文件下载 / 正版皮肤 =====
    private readonly HttpClient _dlHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly OfficialSkinFetchService _officialSkinService = new();
    private OfficialSkinFetchService.OfficialSkinInfo? _lookedUpSkinInfo;
    private bool _dlInProgress;

    // ===== Tab 4：加载器下载 =====
    private ClientLoaderInstallService? _loaderService;
    private string? _selectedLoaderTag;
    private bool _isLoaderDownloadRunning;

    public ToolboxPage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();

        InitializeUtilityTools();
        InitializeHongheAssetTools();
        InitializeCaptureTool();
        var windowPinTab = new TabItem();
        windowPinTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Str_WindowPin_Title");
        Selector.AddSelectedHandler(windowPinTab, (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, windowPinTab) && windowPinTab.Content == null)
                windowPinTab.Content = new WindowPinTool(_owner.ConfigService);
        });
        ToolboxTabControl.Items.Add(windowPinTab);
        var nbtTab = new TabItem { Content = new NbtEditorTool(_owner) };
        nbtTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Str_Nbt_Title");
        ToolboxTabControl.Items.Add(nbtTab);
        InitializeToolboxNavigation();
        InitializeToolboxPreferences();

        _dlHttp.DefaultRequestHeaders.UserAgent.ParseAdd("XCL2-Launcher-Toolbox/1.0");

        RefreshAchBedrockDirText();
        // RadioButton.Checked 事件在 IsChecked 被代码设成 true 时也会触发；这里只是初始化
        // UI 状态，先记一个标记避免刚加载页面就把配置写回一遍（值没变，写不写其实无所谓，
        // 但用该标记更干净，跟别处"避免加载阶段触发保存"的写法保持一致）。
        _suppressMemOptTimingSave = true;
        MemOptCheck.IsChecked = _owner.ConfigService.Config.EnableMemoryOptimization;
        if (_owner.ConfigService.Config.MemoryOptimizationTiming == MemoryOptimizationTiming.OnLauncherOpen)
            MemOptTimingOnOpenRadio.IsChecked = true;
        else
            MemOptTimingBeforeLaunchRadio.IsChecked = true;
        _suppressMemOptTimingSave = false;
        BuildColorCodeSwatches();
        ColorCodeInputBox_TextChanged(this, null!);

        // ===== Tab 12：系统内存监视 =====
        // 只在内存监视子页可见时刷新；切换其他工具期间不更新隐藏控件，
        // 返回页面时也会重新启动，避免 Unloaded 停止后永久失效。
        _memMonTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _memMonTimer.Tick += (_, _) => RefreshMemoryMonitor();
        Loaded += (_, _) => UpdateMemoryMonitorActivity();
        IsVisibleChanged += (_, _) => UpdateMemoryMonitorActivity();
        Unloaded += (_, _) => { _memMonTimer.Stop(); _serverPingCancellation?.Cancel(); };

        // ===== Tab 13：离线 UUID 生成器 =====
        OfflineUuidNameBox_TextChanged(this, null!);

        // ===== Tab 14：JVM 参数生成器 =====
        RefreshJvmArgs();

        // ===== Tab 16：快捷键速查表 =====
        BuildKeyRefList();

        // ===== Tab 18：经验等级计算器 =====
        XpLevelBox_TextChanged(this, null!);

        // ===== Tab 19：坐标距离计算器 =====
        RefreshDistanceResult();

        // ===== Tab 20：常用指令生成器 =====
        RefreshCmdGenResult();

        // ===== Tab 21：Base64 编码/解码 =====
        B64PlainBox_TextChanged(this, null!);

        // ===== Tab 22：游戏内时间换算器 =====
        GtTickBox_TextChanged(this, null!);

        // ===== Tab 23：物品堆叠 / 箱子格子计算器 =====
        RefreshStackCalc();

        // ===== Tab 24：RGB 转 MC 文本颜色代码 =====
        RgbConvert_TextChanged(this, null!);

        // ===== Tab 25：红石中继器延时计算器 =====
        RefreshRedstoneCalc();

        // ===== Tab 27：服务器 MOTD 长度检查器 =====
        MotdInputBox_TextChanged(this, null!);

        // ===== Tab 28：时间戳转换器 =====
        TsNow_Click(this, null!);

        // ===== Tab 29：服务器地址解析器 =====
        AddrParseInputBox_TextChanged(this, null!);

        // ===== Tab 30：药水持续时间换算 =====
        PotionSecBox_TextChanged(this, null!);

        // ===== Tab 31：颜色代码速查表 =====
        BuildColorRefList();

        // ===== Tab 32：附魔台书架数量对照 =====
        BookshelfCountBox_TextChanged(this, null!);
    }

    private static string ToolboxTitle(TabItem item)
        => StripLeadingIconGlyph(item.Header?.ToString() ?? XCL2.App.Services.Loc.T("Str_Legacy_49299df8095595a9", "工具"));

    /// <summary>
    /// 部分 Tab 的 Header 语言资源字符串本身就带了图标前缀（比如
    /// Str_Ui_Advancement_Image = "🏆 成就图片"），而 InitializeToolboxNavigation
    /// 拼装按钮/"更多"列表文字时又统一加了一次 ToolboxIcon(idx) 前缀，两者叠在一起
    /// 就是"有些工具会出现两个图标"该 bug 的根因——只有 Header 资源本身带图标的那几个
    /// 工具会踩中，其余工具只有 ToolboxIcon 这一个前缀所以看起来正常。
    /// 这里在拼接图标之前，先把 Header 文字开头那个"看起来像图标"的字符（连同紧跟着的
    /// 一个空格）剥掉，保证不管语言资源里写没写图标前缀，最终显示的图标都只有
    /// ToolboxIcon(idx) 这一份，不做"猜测"式的字符串匹配，按 Unicode 类别判断更稳。
    /// </summary>
    private static string StripLeadingIconGlyph(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        int elementLength = System.Globalization.StringInfo.GetNextTextElementLength(text);
        if (elementLength <= 0 || elementLength >= text.Length) return text;

        var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(text, 0);
        // 只把"符号类"字符（Emoji/箭头/杂项符号等，Unicode 类别 So/Sk）当作图标。
        // 之前用"码位 > 0x2100"判断，而所有汉字码位都大于它，导致没带图标前缀的标题
        // （电脑清理、服务器测速、坐标换算……）第一个汉字被误剥掉，显示成"脑清理""务器测速"。
        bool looksLikeIconGlyph = category == System.Globalization.UnicodeCategory.OtherSymbol
            || category == System.Globalization.UnicodeCategory.ModifierSymbol;
        if (!looksLikeIconGlyph) return text;

        return text.Substring(elementLength).TrimStart(' ', '\u200d');
    }

    private void InitializeToolboxNavigation()
    {
        var tabs = ToolboxTabControl.Items.OfType<TabItem>().ToArray();
        var cfg = _owner.ConfigService.Config;
        var ordered = (cfg.ToolboxPinnedTabOrder ?? new List<int>()).Where(i => i >= 0 && i < tabs.Length).Distinct().ToList();
        ordered.AddRange(Enumerable.Range(0, tabs.Length).Except(ordered));
        PinnedToolboxButtons.Children.Clear();
        foreach (int idx in ordered.Where(i => ToolboxVisibilityPolicy.IsVisible(i, cfg.ToolboxShowAllTools)).Take(Math.Clamp(cfg.ToolboxVisibleCount, 1, 8)))
        {
            var button = new Button
            {
                Content = $"{ToolboxIcon(idx)} {ToolboxTitle(tabs[idx])}",
                Tag = idx, Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(10, 5, 10, 5)
            };
            button.Click += (_, _) => SelectToolboxFeature((int)button.Tag);
            PinnedToolboxButtons.Children.Add(button);
        }
        _toolboxSearchEntries = FeatureSearchCatalog.Load()
            .Where(entry => entry.Id.StartsWith("toolbox.tab.", StringComparison.Ordinal)).ToArray();
        RefreshToolboxSearch(ToolboxTabControl.SelectedIndex);
    }

    public static string ToolboxIcon(int index) => index switch
    {
        ToolboxVisibilityPolicy.NbtTabIndex => "🗂", ToolboxVisibilityPolicy.WindowPinTabIndex => "📌", CaptureToolPolicy.TabIndex => "📹", 0 => "🏆", 1 => "👤", 2 => "⬇", 3 => "🧩", 4 => "⚙", 5 => "🧮", 6 => "🧹",
        7 => "📡", 8 => "🧭", 9 => "🎨", 10 => "📊", 11 => "🔑", 35 => "🎭", _ => "🔧"
    };

    private void ToolboxMore_Click(object sender, RoutedEventArgs e) => ToolboxMorePopup.IsOpen = !ToolboxMorePopup.IsOpen;

    private void ToolboxMorePopup_Opened(object sender, EventArgs e)
    {
        // Reopening after an entry-confirmation dialog must preserve the current query/results.
        if (!_resumeToolboxSearchOnOpen)
        {
            _toolboxSearchEntries = FeatureSearchCatalog.Load()
                .Where(entry => entry.Id.StartsWith("toolbox.tab.", StringComparison.Ordinal)).ToArray();
            ToolboxSearchBox.Clear();
            RefreshToolboxSearch(ToolboxTabControl.SelectedIndex);
        }
        _resumeToolboxSearchOnOpen = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (ToolboxMorePopup.IsOpen) ToolboxSearchBox.Focus();
        }));
    }

    private void ToolboxSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AllToolboxItems == null || ToolboxSearchCountText == null) return;
        RefreshToolboxSearch();
    }

    private void RefreshToolboxSearch(int? preferredTabIndex = null)
    {
        IEnumerable<FeatureSearchEntry> matches = string.IsNullOrWhiteSpace(ToolboxSearchBox.Text) ? _toolboxSearchEntries
            : FeatureSearchMatcher.Match(_toolboxSearchEntries, ToolboxSearchBox.Text, "toolbox");
        var cfg = _owner.ConfigService.Config;
        matches = matches.Where(entry => entry.TabIndex is int tab && ToolboxVisibilityPolicy.IsVisible(tab, cfg.ToolboxShowAllTools));
        if (ToolboxSearchFilter?.SelectedIndex == 1)
            matches = matches.Where(entry => entry.TabIndex is int id && (cfg.FavoriteToolTabs?.Contains(id) ?? false));
        else if (ToolboxSearchFilter?.SelectedIndex == 2)
        {
            var recent = cfg.EnableRecentToolHistory ? cfg.RecentToolTabs ?? new List<int>() : new List<int>();
            matches = matches.Where(entry => entry.TabIndex is int id && recent.Contains(id))
                .OrderBy(entry => recent.IndexOf(entry.TabIndex!.Value));
        }
        AllToolboxItems.Items.Clear();
        int selectedIndex = 0;
        foreach (var entry in matches)
        {
            if (entry.TabIndex is not int index || index < 0 || index >= ToolboxTabControl.Items.Count
                || ToolboxTabControl.Items[index] is not TabItem tab || tab.Visibility != Visibility.Visible || !tab.IsEnabled)
                continue;
            if (index == preferredTabIndex) selectedIndex = AllToolboxItems.Items.Count;
            var row = new ListBoxItem
            {
                Content = $"{((cfg.FavoriteToolTabs?.Contains(index) ?? false) ? "★ " : "")}{ToolboxIcon(index)} {ToolboxTitle(tab)}", Tag = index,
                Padding = new Thickness(8, 7, 8, 7),
                ToolTip = XCL2.App.Services.Loc.F("Str_Legacy_4e8f017f9d215076", "打开 {0}；右键可收藏", (ToolboxTitle(tab))),
                ContextMenu = CreateToolPreferenceMenu(index)
            };
            AllToolboxItems.Items.Add(row);
        }
        AllToolboxItems.SelectedIndex = AllToolboxItems.Items.Count == 0 ? -1 : selectedIndex;
        if (AllToolboxItems.SelectedItem != null) AllToolboxItems.ScrollIntoView(AllToolboxItems.SelectedItem);
        UpdateToolboxSearchSelection();
    }

    private void AllToolboxItems_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateToolboxSearchSelection();

    private void UpdateToolboxSearchSelection()
    {
        if (ToolboxSearchCountText == null || ToolboxSearchEmptyText == null) return;
        int count = AllToolboxItems.Items.Count;
        ToolboxSearchCountText.Text = count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_446e83b7724f4bac", "0 个结果") : XCL2.App.Services.Loc.F("Str_Legacy_cb3bb0a6398ddd1c", "{0} / {1} 个结果", (AllToolboxItems.SelectedIndex + 1), (count));
        ToolboxSearchPreviousButton.IsEnabled = count > 0;
        ToolboxSearchNextButton.IsEnabled = count > 0;
        ToolboxSearchEmptyText.Text = ToolboxSearchFilter?.SelectedIndex switch
        {
            1 => XCL2.App.Services.Loc.T("Str_Legacy_88f6692784640589", "还没有匹配的收藏。可在全部工具中右键选择收藏。"),
            2 when !_owner.ConfigService.Config.EnableRecentToolHistory => XCL2.App.Services.Loc.T("Str_Legacy_ecfeec4e6f2f012e", "最近使用记录默认关闭。可右键「全部工具」按钮开启。"),
            2 => XCL2.App.Services.Loc.T("Str_Legacy_bcfc0720b8c48518", "还没有匹配的使用记录。打开工具后会出现在这里。"),
            _ => _owner.ConfigService.Config.ToolboxShowAllTools ? XCL2.App.Services.Loc.T("Str_Legacy_979ebb4e3ec92cd9", "没有找到匹配的工具，请尝试其他关键词。") : XCL2.App.Services.Loc.T("Str_Legacy_1af4d82edc4f507d", "重要工具中没有匹配项。开启上方“显示所有工具”可查找换算、计算等工具。")
        };
        ToolboxSearchEmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AllToolboxItems.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MoveToolboxSearchSelection(int direction)
    {
        int count = AllToolboxItems.Items.Count;
        if (count == 0) return;
        int current = AllToolboxItems.SelectedIndex;
        AllToolboxItems.SelectedIndex = current < 0 ? (direction > 0 ? 0 : count - 1) : (current + direction + count) % count;
        AllToolboxItems.ScrollIntoView(AllToolboxItems.SelectedItem);
    }

    private void ToolboxSearchPrevious_Click(object sender, RoutedEventArgs e) => JumpToolboxSearchResult(-1);
    private void ToolboxSearchNext_Click(object sender, RoutedEventArgs e) => JumpToolboxSearchResult(1);

    private void JumpToolboxSearchResult(int direction)
    {
        int previousSelection = AllToolboxItems.SelectedIndex;
        MoveToolboxSearchSelection(direction);
        if (AllToolboxItems.SelectedItem is not ListBoxItem { Tag: int index }) return;

        // Ordinary arrow jumps keep the floating search available for the next jump.
        // A Popup is a separate topmost window: close it before the sticky-note modal,
        // then restore it with the same query so it cannot obscure the confirmation.
        bool reopen = ToolboxMorePopup.IsOpen
            && ToolboxTabControl.SelectedIndex != index
            && ToolboxTabControl.Items[index] == StickyNoteTabItem;
        if (reopen) ToolboxMorePopup.IsOpen = false;

        if (!SelectToolboxFeature(index))
        {
            AllToolboxItems.SelectedIndex = previousSelection;
            if (AllToolboxItems.SelectedItem != null) AllToolboxItems.ScrollIntoView(AllToolboxItems.SelectedItem);
            UpdateToolboxSearchSelection();
        }

        if (reopen)
        {
            _resumeToolboxSearchOnOpen = true;
            ToolboxMorePopup.IsOpen = true;
        }
    }

    private void ToolboxSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 筛选下拉框保留系统键盘操作，不能让外层搜索截走方向键与 Enter。
        if (ToolboxSearchFilter?.IsKeyboardFocusWithin == true) return;
        switch (e.Key)
        {
            case Key.Up:
                MoveToolboxSearchSelection(-1);
                break;
            case Key.Down:
                MoveToolboxSearchSelection(1);
                break;
            case Key.Enter:
                OpenSelectedToolboxSearchResult();
                break;
            case Key.Escape:
                ToolboxMorePopup.IsOpen = false;
                ToolboxMoreButton.Focus();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void AllToolboxItems_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // A scrollbar or empty-list click must not open the previously selected item.
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(AllToolboxItems, source) is not ListBoxItem) return;
        OpenSelectedToolboxSearchResult();
    }

    private void OpenSelectedToolboxSearchResult()
    {
        if (AllToolboxItems.SelectedItem is not ListBoxItem { Tag: int index }) return;
        ToolboxMorePopup.IsOpen = false;
        SelectToolboxFeature(index);
    }

    /// <summary>Shared by search and pinned tools; normal selection retains each tool's entry checks.</summary>
    public bool SelectToolboxFeature(int tabIndex)
    {
        if (tabIndex < 0 || tabIndex >= ToolboxTabControl.Items.Count
            || ToolboxTabControl.Items[tabIndex] is not TabItem { Visibility: Visibility.Visible, IsEnabled: true })
            return false;
        ToolboxTabControl.SelectedIndex = tabIndex;
        var selected = ToolboxTabControl.SelectedIndex == tabIndex;
        if (selected) RecordToolVisit(tabIndex);
        return selected;
    }

    // 工具标签切换保留监控启停；桌面便签直接进入，不再弹出旧的故障拦截提示。
    private void ToolboxTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != ToolboxTabControl) return;
        UpdateMemoryMonitorActivity();
    }

    // ============================================================
    // Tab 28：Unix 时间戳 / 日期时间互转
    // ============================================================

    private bool _tsUpdating;

    private void TsNow_Click(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        TsInputBox.Text = now.ToUnixTimeSeconds().ToString();
    }

    private void TsInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_tsUpdating || TsResultText == null) return;
        var text = (TsInputBox.Text ?? "").Trim();
        if (!long.TryParse(text, out var value))
        {
            TsResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_c061dbe96cead558", "请输入一个整数时间戳（自动识别秒级或毫秒级）。");
            return;
        }

        // 13 位左右当作毫秒级，10 位左右当作秒级，粗略按数量级判断，够覆盖常见范围。
        DateTimeOffset dto;
        try
        {
            dto = Math.Abs(value) >= 100_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(value)
                : DateTimeOffset.FromUnixTimeSeconds(value);
        }
        catch
        {
            TsResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_70a29a408555a594", "该数值超出了可换算的时间范围，请检查输入。");
            return;
        }

        _tsUpdating = true;
        try
        {
            var local = dto.ToLocalTime();
            TsDateBox.Text = local.ToString("yyyy-MM-dd HH:mm:ss");
            TsResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_cee6a6a8b73d02aa", "本地时间：{0:yyyy-MM-dd HH:mm:ss}（{1:zzz}）；UTC：{2:yyyy-MM-dd HH:mm:ss}。", (local), (local), (dto.UtcDateTime));
        }
        finally { _tsUpdating = false; }
    }

    private void TsDateBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_tsUpdating || TsResultText == null) return;
        var text = (TsDateBox.Text ?? "").Trim();
        if (!DateTime.TryParse(text, out var dt))
        {
            TsResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a9c8462a44e367a7", "日期时间格式无法识别，建议使用 yyyy-MM-dd HH:mm:ss。");
            return;
        }

        _tsUpdating = true;
        try
        {
            var dto = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Local));
            TsInputBox.Text = dto.ToUnixTimeSeconds().ToString();
            TsResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_f4e1cc973bcd9019", "对应 Unix 秒级时间戳：{0}；毫秒级：{1}。", (dto.ToUnixTimeSeconds()), (dto.ToUnixTimeMilliseconds()));
        }
        finally { _tsUpdating = false; }
    }

    // ============================================================
    // Tab 29：服务器地址解析 / 格式校验
    // ============================================================

    private void AddrParseInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AddrParseHostText == null) return;

        var input = (AddrParseInputBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(input))
        {
            AddrParseHostText.Text = "--";
            AddrParsePortText.Text = "--";
            AddrParseStatusText.Text = "";
            return;
        }

        string host;
        string portText;
        var lastColon = input.LastIndexOf(':');
        if (lastColon > 0 && lastColon < input.Length - 1)
        {
            host = input[..lastColon];
            portText = input[(lastColon + 1)..];
        }
        else
        {
            host = input;
            portText = "25565"; // Java 版默认端口
        }

        AddrParseHostText.Text = host;

        var portOk = int.TryParse(portText, out var port) && port is > 0 and <= 65535;
        AddrParsePortText.Text = portOk ? port.ToString() : XCL2.App.Services.Loc.F("Str_Legacy_c82faf4766f040bb", "{0}（无效）", (portText));

        var hostOk = System.Text.RegularExpressions.Regex.IsMatch(host,
            @"^(([A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)*|(\d{1,3}\.){3}\d{1,3})$");

        if (hostOk && portOk)
        {
            AddrParseStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_bd656a37bdcde01c", "✔ 格式看起来正常，可以直接使用。");
            AddrParseStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessTextBrush");
        }
        else
        {
            var reasons = new List<string>();
            if (!hostOk) reasons.Add("主机名/IP 格式不太对");
            if (!portOk) reasons.Add("端口需要是 1~65535 之间的数字");
            AddrParseStatusText.Text = "✘ " + string.Join("；", reasons) + "。";
            AddrParseStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }
    }

    // ============================================================
    // Tab 30：药水效果持续时间换算
    // ============================================================

    private bool _potionUpdating;

    private void PotionSecBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_potionUpdating || PotionResultText == null) return;
        if (!double.TryParse(PotionSecBox.Text.Trim(), out var seconds) || seconds < 0)
        {
            PotionResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_84192f63c68d057d", "请输入一个非负的秒数。");
            return;
        }
        _potionUpdating = true;
        try
        {
            var ticks = seconds * 20;
            PotionTickBox.Text = ticks.ToString("0");
            PotionResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_245c3c941faff52e", "{0:0.##} 秒 = {1:0} 游戏 tick（/effect give 指令里直接填秒数即可，不需要自己转 tick）。", (seconds), (ticks));
        }
        finally { _potionUpdating = false; }
    }

    private void PotionTickBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_potionUpdating || PotionResultText == null) return;
        if (!double.TryParse(PotionTickBox.Text.Trim(), out var ticks) || ticks < 0)
        {
            PotionResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_643552dad760a653", "请输入一个非负的 tick 数。");
            return;
        }
        _potionUpdating = true;
        try
        {
            var seconds = ticks / 20.0;
            PotionSecBox.Text = seconds.ToString("0.##");
            PotionResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_28de6a2c79777f95", "{0:0} 游戏 tick = {1:0.##} 秒。", (ticks), (seconds));
        }
        finally { _potionUpdating = false; }
    }

    // ============================================================
    // Tab 31：颜色代码速查表
    // ============================================================

    private static readonly (string Code, string Name, string Hex)[] ColorRefData =
    {
        ("§0", XCL2.App.Services.Loc.T("Str_Legacy_c45ee10b58b46be4", "黑色 Black"), "#000000"),
        ("§1", XCL2.App.Services.Loc.T("Str_Legacy_9849b76124c585ac", "深蓝 Dark Blue"), "#0000AA"),
        ("§2", XCL2.App.Services.Loc.T("Str_Legacy_e703f3488b620208", "深绿 Dark Green"), "#00AA00"),
        ("§3", XCL2.App.Services.Loc.T("Str_Legacy_df5594688be90e18", "湖蓝 Dark Aqua"), "#00AAAA"),
        ("§4", XCL2.App.Services.Loc.T("Str_Legacy_60cc3d4085ee9d00", "深红 Dark Red"), "#AA0000"),
        ("§5", XCL2.App.Services.Loc.T("Str_Legacy_dabbec9c4730a2bb", "紫色 Dark Purple"), "#AA00AA"),
        ("§6", XCL2.App.Services.Loc.T("Str_Legacy_546a8929a257feb0", "金色 Gold"), "#FFAA00"),
        ("§7", XCL2.App.Services.Loc.T("Str_Legacy_d33064bcf7bf5beb", "灰色 Gray"), "#AAAAAA"),
        ("§8", XCL2.App.Services.Loc.T("Str_Legacy_0fc0982743e1e9d7", "深灰 Dark Gray"), "#555555"),
        ("§9", XCL2.App.Services.Loc.T("Str_Legacy_ea2c07cd2d986c12", "蓝色 Blue"), "#5555FF"),
        ("§a", XCL2.App.Services.Loc.T("Str_Legacy_6a7461a7cb8822eb", "绿色 Green"), "#55FF55"),
        ("§b", XCL2.App.Services.Loc.T("Str_Legacy_7a1dad0413c65bd1", "天蓝 Aqua"), "#55FFFF"),
        ("§c", XCL2.App.Services.Loc.T("Str_Legacy_bc74e78547a6e142", "红色 Red"), "#FF5555"),
        ("§d", XCL2.App.Services.Loc.T("Str_Legacy_e46fc4bf00954b1b", "粉色 Light Purple"), "#FF55FF"),
        ("§e", XCL2.App.Services.Loc.T("Str_Legacy_dfd81535c0e83762", "黄色 Yellow"), "#FFFF55"),
        ("§f", XCL2.App.Services.Loc.T("Str_Legacy_6bac881ef6ea3c3d", "白色 White"), "#FFFFFF"),
        ("§k", XCL2.App.Services.Loc.T("Str_Legacy_6f8f54f2cef0337b", "随机乱码 Obfuscated"), "--"),
        ("§l", XCL2.App.Services.Loc.T("Str_Legacy_a656ebd0bd394a82", "粗体 Bold"), "--"),
        ("§m", XCL2.App.Services.Loc.T("Str_Legacy_bd406f63d299bedd", "删除线 Strikethrough"), "--"),
        ("§n", XCL2.App.Services.Loc.T("Str_Legacy_1859290075412267", "下划线 Underline"), "--"),
        ("§o", XCL2.App.Services.Loc.T("Str_Legacy_125939b42c2dc6f1", "斜体 Italic"), "--"),
        ("§r", XCL2.App.Services.Loc.T("Str_Legacy_c7fd3fa7cdd17cee", "重置 Reset"), "--"),
    };

    private void BuildColorRefList()
    {
        ColorRefList.Items.Clear();
        foreach (var (code, name, hex) in ColorRefData)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var codeBadge = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("SideBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            codeBadge.Child = new TextBlock { Text = code, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12 };
            Grid.SetColumn(codeBadge, 0);
            row.Children.Add(codeBadge);

            if (hex != "--")
            {
                var swatch = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(3),
                    BorderBrush = (System.Windows.Media.Brush)FindResource("DividerBrush"),
                    BorderThickness = new Thickness(1),
                    Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex))
                };
                Grid.SetColumn(swatch, 1);
                row.Children.Add(swatch);
            }

            var nameText = new TextBlock
            {
                Text = name,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(nameText, 2);
            row.Children.Add(nameText);

            var hexText = new TextBlock
            {
                Text = hex,
                FontSize = 11,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(hexText, 3);
            row.Children.Add(hexText);

            ColorRefList.Items.Add(row);
        }
    }

    // ============================================================
    // Tab 32：附魔台书架数量对照
    // ============================================================

    private void BookshelfCountBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (BookshelfResultText == null) return;

        if (!int.TryParse(BookshelfCountBox.Text.Trim(), out var count))
        {
            BookshelfResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_7351005f820768b7", "请输入一个整数。");
            return;
        }

        if (count < 0) count = 0;
        if (count > 15) count = 15;

        // 附魔台顶层等级 = min(书架数, 15)，最高档等级列表大致按官方数据表呈线性 + 微调，
        // 这里给出的是三个候选项（1~30 级）里能出现的最高等级参考值，足够日常摆放参考使用。
        var maxLevel = count switch
        {
            >= 15 => 30,
            >= 12 => 27,
            >= 9 => 22,
            >= 6 => 17,
            >= 3 => 12,
            >= 1 => 5,
            _ => 1
        };

        BookshelfResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_487959f3370c30af", "{0} 个书架：三个候选附魔中最高档大约能开到 {1} 级左右{2}", (count), (maxLevel), ((count < 15 ? $"（满级 30 需要摆够 15 个书架，还差 {15 - count} 个）。" : "（已达到满级书架数）。")));
    }

    // ============================================================
    // Tab 23：物品堆叠 / 箱子格子计算器
    // ============================================================

    private void StackCalc_TextChanged(object sender, TextChangedEventArgs e) => RefreshStackCalc();
    private void StackCalc_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshStackCalc();

    private void RefreshStackCalc()
    {
        if (StackResultText == null) return;

        if (!long.TryParse(StackCountBox.Text.Trim(), out var count) || count < 0)
        {
            StackResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_f4524f2d8ac9d852", "请输入一个非负整数数量。");
            return;
        }

        var stackSize = StackSizeCombo.SelectedIndex switch
        {
            1 => 16,
            2 => 1,
            _ => 64
        };

        var stacks = (long)Math.Ceiling(count / (double)stackSize);
        var singleChests = (long)Math.Ceiling(stacks / 27.0);
        var doubleChests = (long)Math.Ceiling(stacks / 54.0);

        StackResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_f823f10f3ba79995", "共需要 {0} 组（每组 {1} 个）；需要 {2} 个单箱（27 格）或 {3} 个双箱（54 格）才能一次性装完。", (stacks), (stackSize), (singleChests), (doubleChests));
    }

    // ============================================================
    // Tab 24：RGB / 十六进制 转 Minecraft 文本颜色代码
    // ============================================================

    private void RgbConvert_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (RgbShortText == null) return;

        var hex = (RgbHexBox.Text ?? "").Trim().TrimStart('#');
        if (hex.Length != 6 || !System.Text.RegularExpressions.Regex.IsMatch(hex, "^[0-9A-Fa-f]{6}$"))
        {
            RgbShortText.Text = "--";
            RgbLongText.Text = "--";
            RgbSwatch.Background = System.Windows.Media.Brushes.Transparent;
            return;
        }

        hex = hex.ToUpperInvariant();

        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#" + hex);
            RgbSwatch.Background = new System.Windows.Media.SolidColorBrush(color);
        }
        catch { RgbSwatch.Background = System.Windows.Media.Brushes.Transparent; }

        RgbShortText.Text = $"&#{hex}";

        var longSb = new StringBuilder("&x");
        foreach (var ch in hex)
            longSb.Append('&').Append(ch);
        RgbLongText.Text = longSb.ToString();
    }

    // ============================================================
    // Tab 25：红石中继器延时计算器
    // ============================================================

    private void RedstoneCalc_TextChanged(object sender, TextChangedEventArgs e) => RefreshRedstoneCalc();
    private void RedstoneCalc_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshRedstoneCalc();

    private void RefreshRedstoneCalc()
    {
        if (RedstoneResultText == null) return;

        if (!int.TryParse(RedstoneCountBox.Text.Trim(), out var count) || count < 0)
        {
            RedstoneResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_f4524f2d8ac9d852", "请输入一个非负整数数量。");
            return;
        }

        var tier = RedstoneTickCombo.SelectedIndex + 1; // 1~4
        var redstoneTicksEach = tier; // 每档 1 红石 tick
        var totalRedstoneTicks = (long)count * redstoneTicksEach;
        var totalGameTicks = totalRedstoneTicks * 2; // 1 红石 tick = 2 游戏 tick
        var totalSeconds = totalRedstoneTicks * 0.1;

        RedstoneResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_f4d275bdff7a4b65", "{0} 个中继器，每个 {1} 档（{2} 红石 tick）：总延时 {3} 红石 tick = {4} 游戏 tick ≈ {5:0.#} 秒。", (count), (tier), (redstoneTicksEach), (totalRedstoneTicks), (totalGameTicks), (totalSeconds));
    }

    // ============================================================
    // Tab 26：随机玩家名生成器
    // ============================================================

    private static readonly string[] NameGenPrefixes =
    {
        "Shadow", "Cyber", "Silent", "Frost", "Blaze", "Iron", "Neon", "Ghost",
        "Storm", "Crimson", "Lunar", "Solar", "Dark", "Swift", "Golden", "Void"
    };

    private static readonly string[] NameGenSuffixes =
    {
        "Wolf", "Hunter", "Miner", "Knight", "Fox", "Dragon", "Pixel", "Ranger",
        "Phantom", "Wizard", "Rider", "Falcon", "Reaper", "Nova", "Scout", "Blade"
    };

    private static readonly Random _nameGenRandom = new();

    private void NameGen_Click(object sender, RoutedEventArgs e)
    {
        NameGenList.Items.Clear();
        for (var i = 0; i < 8; i++)
        {
            var prefix = NameGenPrefixes[_nameGenRandom.Next(NameGenPrefixes.Length)];
            var suffix = NameGenSuffixes[_nameGenRandom.Next(NameGenSuffixes.Length)];
            var name = prefix + suffix;

            // 有一定概率加个 2~4 位数字后缀，模拟真实注册时"名字被占用了加数字"的常见样式，
            // 同时顺便控制一下长度，避免固定拼接总是刚好差一点点碰不到 16 位上限。
            if (_nameGenRandom.Next(2) == 0)
                name += _nameGenRandom.Next(10, 9999).ToString();

            if (name.Length > 16) name = name[..16];

            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = name,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 0);
            row.Children.Add(nameText);

            var copyBtn = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_363201971d6658d8", "复制"), Padding = new Thickness(10, 3, 10, 3) };
            copyBtn.Click += (_, _) =>
            {
                try { Clipboard.SetText(name); }
                catch { /* 剪贴板偶尔被占用，忽略即可 */ }
            };
            Grid.SetColumn(copyBtn, 1);
            row.Children.Add(copyBtn);

            NameGenList.Items.Add(row);
        }
    }

    // ============================================================
    // Tab 27：服务器 MOTD 长度 / 换行检查器
    // ============================================================

    // MOTD 每行显示宽度的粗略估算：西文字符按 1 计，中日韩等全角字符按 2 计，
    // 跟客户端多人游戏列表里实际的等宽字体渲染宽度大致对应（不追求逐像素精确，够用做提前预警）。
    private const int MotdMaxWidthPerLine = 45;

    private void MotdInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (MotdLineList == null) return;

        MotdLineList.Items.Clear();
        var raw = MotdInputBox.Text ?? "";
        var lines = raw.Replace("\\n", "\n").Split('\n');

        if (lines.Length > 2)
        {
            MotdLineList.Items.Add(new TextBlock
            {
                Text = XCL2.App.Services.Loc.F("Str_Legacy_f2f778347f226dcf", "⚠ 一共 {0} 行，但多人游戏列表最多只显示两行，第 3 行及以后不会显示。", (lines.Length)),
                Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
        }

        var lineIndex = 0;
        foreach (var line in lines)
        {
            lineIndex++;
            if (lineIndex > 2) break;

            // 去掉 § 颜色/格式代码本身不占显示宽度，只按去码后的可见文本估算宽度。
            var visible = System.Text.RegularExpressions.Regex.Replace(line, "§.", "");
            var width = 0;
            foreach (var ch in visible)
                width += ch > 0x2E80 ? 2 : 1; // 粗略：CJK 及更高码位按全角算

            var over = width > MotdMaxWidthPerLine;

            var row = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
            row.Children.Add(new TextBlock
            {
                Text = XCL2.App.Services.Loc.F("Str_Legacy_67145e96bab03875", "第 {0} 行：{1}", (lineIndex), (line)),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            });
            row.Children.Add(new TextBlock
            {
                Text = over
                    ? XCL2.App.Services.Loc.F("Str_Legacy_5e426648ce227107", "估算宽度 {0}（超过约 {1} 的建议上限，显示时可能被截断或挤压）", (width), (MotdMaxWidthPerLine))
                    : XCL2.App.Services.Loc.F("Str_Legacy_14b6f2e7f3c069ef", "估算宽度 {0}（未超限）", (width)),
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource(over ? "DangerBrush" : "TextSecondaryBrush")
            });

            MotdLineList.Items.Add(row);
        }
    }

    // ============================================================
    // Tab 18：经验等级计算器
    // ============================================================

    // 官方经验等级 <-> 累计经验值换算公式，分三段：0-15 / 16-30 / 31+。
    private static long XpLevelToTotal(long level)
    {
        if (level < 0) level = 0;
        if (level <= 16) return level * level + 6 * level;
        if (level <= 31) return (long)(2.5 * level * level - 40.5 * level + 360);
        return (long)(4.5 * level * level - 162.5 * level + 2220);
    }

    private static long XpLevelToNextLevelCost(long level)
    {
        if (level < 0) level = 0;
        if (level < 16) return 2 * level + 7;
        if (level < 31) return 5 * level - 38;
        return 9 * level - 158;
    }

    // 给定累计经验值，反推等级（简单线性扫描；等级上限实际场景不会很大，够用且不容易出错）。
    private static long XpTotalToLevel(long total, out long remainderIntoLevel)
    {
        if (total <= 0) { remainderIntoLevel = 0; return 0; }
        long level = 0;
        while (XpLevelToTotal(level + 1) <= total && level < 5000)
            level++;
        remainderIntoLevel = total - XpLevelToTotal(level);
        return level;
    }

    private bool _xpUpdating;

    private void XpLevelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_xpUpdating || XpTotalBox == null || XpResultText == null) return; // InitializeComponent 期间
            // TextBox 的 Text="30" 默认值会提前触发一次 TextChanged，此时同一 Tab 里排在后面的
            // 控件还没解析完（字段仍是 null），跳过，等构造函数里显式调用的那一次再处理。
        if (!long.TryParse(XpLevelBox.Text.Trim(), out var level) || level < 0)
        {
            XpResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_f2e8cf51db4934d8", "请输入一个非负整数等级。");
            return;
        }
        _xpUpdating = true;
        try
        {
            var total = XpLevelToTotal(level);
            XpTotalBox.Text = total.ToString();
            var nextCost = XpLevelToNextLevelCost(level);
            XpResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_59f1ff16120e2edd", "等级 {0} 对应累计经验值 {1}；升到等级 {2} 还需要 {3} 点经验。", (level), (total), (level + 1), (nextCost));
        }
        finally { _xpUpdating = false; }
    }

    private void XpTotalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_xpUpdating || XpLevelBox == null || XpResultText == null) return;
        if (!long.TryParse(XpTotalBox.Text.Trim(), out var total) || total < 0)
        {
            XpResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_723dd1d096c8112b", "请输入一个非负整数经验值。");
            return;
        }
        _xpUpdating = true;
        try
        {
            var level = XpTotalToLevel(total, out var remainder);
            XpLevelBox.Text = level.ToString();
            var nextCost = XpLevelToNextLevelCost(level);
            XpResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_502f63dd991ca79a", "累计经验值 {0} 对应等级 {1}（当前等级内已有 {2} 点）；升到等级 {3} 还需要 {4} 点经验。", (total), (level), (remainder), (level + 1), (nextCost - remainder));
        }
        finally { _xpUpdating = false; }
    }

    // ============================================================
    // Tab 19：三维坐标距离计算器
    // ============================================================

    private void DistBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshDistanceResult();

    private void RefreshDistanceResult()
    {
        if (Dist3DText == null) return;

        static bool TryGet(TextBox box, out double value) => double.TryParse(box.Text.Trim(), out value);

        if (!TryGet(DistAxBox, out var ax) || !TryGet(DistAyBox, out var ay) || !TryGet(DistAzBox, out var az) ||
            !TryGet(DistBxBox, out var bx) || !TryGet(DistByBox, out var by) || !TryGet(DistBzBox, out var bz))
        {
            Dist3DText.Text = "--";
            DistXZText.Text = "--";
            return;
        }

        var dx = bx - ax;
        var dy = by - ay;
        var dz = bz - az;

        var dist3D = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        var distXZ = Math.Sqrt(dx * dx + dz * dz);

        Dist3DText.Text = XCL2.App.Services.Loc.F("Str_Legacy_9026d82e2c289b50", "{0:0.##} 格", (dist3D));
        DistXZText.Text = XCL2.App.Services.Loc.F("Str_Legacy_9026d82e2c289b50", "{0:0.##} 格", (distXZ));
    }

    // ============================================================
    // Tab 20：常用指令生成器
    // ============================================================

    private void CmdGenOption_Changed(object sender, SelectionChangedEventArgs e) => RefreshCmdGenResult();
    private void CmdGenOption_TextChanged(object sender, TextChangedEventArgs e) => RefreshCmdGenResult();

    private void RefreshCmdGenResult()
    {
        if (CmdResultText == null) return;

        var panels = new[] { CmdGivePanel, CmdTpPanel, CmdGamemodePanel, CmdTimePanel, CmdWeatherPanel };
        var selectedIndex = CmdTypeCombo.SelectedIndex;
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = i == selectedIndex ? Visibility.Visible : Visibility.Collapsed;

        string result;
        switch (selectedIndex)
        {
            case 0: // /give
                {
                    var player = string.IsNullOrWhiteSpace(CmdGivePlayerBox.Text) ? "@p" : CmdGivePlayerBox.Text.Trim();
                    var item = string.IsNullOrWhiteSpace(CmdGiveItemBox.Text) ? "minecraft:diamond" : CmdGiveItemBox.Text.Trim();
                    var count = int.TryParse(CmdGiveCountBox.Text.Trim(), out var c) && c > 0 ? c : 1;
                    result = $"/give {player} {item} {count}";
                    break;
                }
            case 1: // /tp
                {
                    var player = string.IsNullOrWhiteSpace(CmdTpPlayerBox.Text) ? "@p" : CmdTpPlayerBox.Text.Trim();
                    var x = string.IsNullOrWhiteSpace(CmdTpXBox.Text) ? "0" : CmdTpXBox.Text.Trim();
                    var y = string.IsNullOrWhiteSpace(CmdTpYBox.Text) ? "64" : CmdTpYBox.Text.Trim();
                    var z = string.IsNullOrWhiteSpace(CmdTpZBox.Text) ? "0" : CmdTpZBox.Text.Trim();
                    result = $"/tp {player} {x} {y} {z}";
                    break;
                }
            case 2: // /gamemode
                {
                    var mode = CmdGamemodeCombo.SelectedIndex switch
                    {
                        1 => "creative",
                        2 => "adventure",
                        3 => "spectator",
                        _ => "survival"
                    };
                    var player = CmdGamemodePlayerBox.Text.Trim();
                    result = string.IsNullOrWhiteSpace(player) ? $"/gamemode {mode}" : $"/gamemode {mode} {player}";
                    break;
                }
            case 3: // /time set
                {
                    var time = CmdTimeCombo.SelectedIndex switch
                    {
                        1 => "noon",
                        2 => "night",
                        3 => "midnight",
                        _ => "day"
                    };
                    result = $"/time set {time}";
                    break;
                }
            case 4: // /weather
                {
                    var weather = CmdWeatherCombo.SelectedIndex switch
                    {
                        1 => "rain",
                        2 => "thunder",
                        _ => "clear"
                    };
                    result = $"/weather {weather}";
                    break;
                }
            default:
                result = "";
                break;
        }

        CmdResultText.Text = result;
    }

    private void CmdGenCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(CmdResultText.Text)) return;
        try { Clipboard.SetText(CmdResultText.Text); }
        catch { /* 剪贴板偶尔被占用，忽略即可 */ }
    }

    // ============================================================
    // Tab 21：Base64 编码 / 解码
    // ============================================================

    private bool _b64Updating;

    private void B64PlainBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_b64Updating || B64EncodedBox == null) return;
        _b64Updating = true;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(B64PlainBox.Text ?? "");
            B64EncodedBox.Text = Convert.ToBase64String(bytes);
            B64StatusText.Text = "";
        }
        finally { _b64Updating = false; }
    }

    private void B64EncodedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_b64Updating || B64PlainBox == null) return;
        _b64Updating = true;
        try
        {
            var text = B64EncodedBox.Text ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                B64PlainBox.Text = "";
                B64StatusText.Text = "";
                return;
            }

            var bytes = Convert.FromBase64String(text);
            B64PlainBox.Text = Encoding.UTF8.GetString(bytes);
            B64StatusText.Text = "";
        }
        catch
        {
            // 输入还没打完整的时候（比如漏了 padding）会解不出来，这里只提示不报错，
            // 等用户继续输入或换成合法内容自然就恢复了。
            B64StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_76e9b73b263cccf4", "当前 Base64 内容不完整或不是合法的 Base64，请检查后再试。");
        }
        finally { _b64Updating = false; }
    }

    private void B64CopyEncoded_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(B64EncodedBox.Text ?? ""); }
        catch { /* 忽略 */ }
    }

    private void B64CopyPlain_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(B64PlainBox.Text ?? ""); }
        catch { /* 忽略 */ }
    }

    private void B64Clear_Click(object sender, RoutedEventArgs e)
    {
        B64PlainBox.Text = "";
        B64EncodedBox.Text = "";
        B64StatusText.Text = "";
    }

    // ============================================================
    // Tab 22：游戏内时间 / 现实时间换算器
    // ============================================================

    private bool _gtUpdating;

    private static string DescribeTick(long tick)
    {
        // 0 tick = 日出（早上6点），游戏内一整天 24000 tick 对应现实的 24 小时表盘。
        var hour = ((tick / 1000.0) + 6.0) % 24.0;
        var h = (int)hour;
        var m = (int)((hour - h) * 60);
        string phase = tick switch
        {
            < 12000 => XCL2.App.Services.Loc.T("Str_Legacy_f9d4b5f8430f024d", "白天"),
            < 13000 => XCL2.App.Services.Loc.T("Str_Legacy_acfd59fea275054d", "黄昏"),
            < 23000 => XCL2.App.Services.Loc.T("Str_Legacy_f70ab4140b28e018", "夜晚"),
            _ => XCL2.App.Services.Loc.T("Str_Legacy_597dbeb665b2aac2", "黎明")
        };
        return XCL2.App.Services.Loc.F("Str_Legacy_e3addc93728423ec", "约 {0:00}:{1:00}（{2}）", (h), (m), (phase));
    }

    private void GtTickBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_gtUpdating || GtResultText == null) return;
        if (!double.TryParse(GtTickBox.Text.Trim(), out var tick) || tick < 0)
        {
            GtResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_80dff28ca63d374b", "请输入一个非负的 tick 数值。");
            return;
        }
        _gtUpdating = true;
        try
        {
            var normalizedTick = tick % 24000;
            var minutes = tick / 20.0 / 60.0;
            GtMinuteBox.Text = minutes.ToString("0.##");
            GtResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_7ab7df5b6a48c79a", "Tick {0}（一天内为第 {1:0} tick）对应现实 {2:0.##} 分钟，游戏内时刻{3}。", (tick), (normalizedTick), (minutes), (DescribeTick((long)normalizedTick)));
        }
        finally { _gtUpdating = false; }
    }

    private void GtMinuteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_gtUpdating || GtResultText == null) return;
        if (!double.TryParse(GtMinuteBox.Text.Trim(), out var minutes) || minutes < 0)
        {
            GtResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_8bd67052c37f1442", "请输入一个非负的分钟数。");
            return;
        }
        _gtUpdating = true;
        try
        {
            var tick = minutes * 60.0 * 20.0;
            var normalizedTick = tick % 24000;
            GtTickBox.Text = tick.ToString("0");
            GtResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_380d0cc32c039034", "现实 {0:0.##} 分钟对应 Tick {1:0}（一天内为第 {2:0} tick），游戏内时刻{3}。", (minutes), (tick), (normalizedTick), (DescribeTick((long)normalizedTick)));
        }
        finally { _gtUpdating = false; }
    }

    // ============================================================
    // Tab 1：自定义成就图片生成器
    // ============================================================

    // 生成过程要联网找真实贴图（见 AchievementImageService.DownloadItemTextureFromWeb），
    // 之前是直接在按钮点击事件里同步调用，等于在 UI 线程上跑网络请求——网稍微慢一点，
    // 整个窗口就跟着卡死好几秒，这正是"自定义图像生成器很卡"的根因。
    // 现在整个生成过程搬到后台线程（Task.Run），UI 线程只负责在生成前后切换按钮/提示的
    // 显示状态，界面全程可以正常拖动、点其它 Tab，不会再被网络请求拖住。
    private bool _achGenerating;

    private async void AchPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_achGenerating) return;
        await RunAchGenerationAsync();
    }

    private async Task RunAchGenerationAsync()
    {
        _achGenerating = true;
        AchPreviewButton.IsEnabled = false;
        AchSaveButton.IsEnabled = false;
        AchGeneratingText.Visibility = Visibility.Visible;
        AchStatusText.Text = "";
        AchSuggestPopup.IsOpen = false;

        try
        {
            var rawItemId = string.IsNullOrWhiteSpace(AchItemIdBox.Text) ? "minecraft:diamond" : AchItemIdBox.Text.Trim();

            // 物品 ID 归一化：把 "Diamond Sword" 这种写法规整成合法的 minecraft:diamond_sword，
            // 中文名（比如"钻石剑"）也在这一步查词典转换，并把结果回填到输入框，
            // 让用户看到实际用的是什么 ID。
            var normalized = AchievementImageService.NormalizeItemId(rawItemId);
            var itemId = normalized.FullId;
            var achName = string.IsNullOrWhiteSpace(AchNameBox.Text) ? "Achievement Get!" : AchNameBox.Text.Trim();
            var line1 = AchLine1Box.Text?.Trim() ?? "";
            var line2 = string.IsNullOrWhiteSpace(AchLine2Box.Text) ? null : AchLine2Box.Text.Trim();
            var mcDir = GetCurrentMinecraftDir();
            var versionId = _owner.ConfigService.Config.SelectedVersionId;
            var bedrockDir = _owner.ConfigService.Config.BedrockManualInstallDir;
            var importedIcon = _achievementImportedIcon;
            var importedIconName = _achievementImportedIconName;

            var (bytes, usedRealTexture) = await Task.Run(() =>
            {
                var png = AchievementImageService.Generate(itemId, achName, line1, line2, mcDir, versionId, bedrockDir, importedIcon);
                return (png, AchievementImageService.LastGenerateUsedRealTexture);
            });

            if (normalized.WasChanged) AchItemIdBox.Text = normalized.FullId;
            _achPreviewBytes = bytes;
            AchPreviewImage.Source = BytesToBitmapImage(_achPreviewBytes);

            // 告诉用户这次画的到底是不是真实贴图——"填了个不存在的方块，结果只画出兜底
            // 图标"跟"没生效、还是预设"在观感上很像，加一句明确的状态提示能把两者区分开。
            AchStatusText.Text = importedIcon != null ? XCL2.App.Services.Loc.F("Str_Legacy_5907db8fbdc9951d", "已使用导入的 PNG「{0}」。", (importedIconName)) : usedRealTexture
                ? XCL2.App.Services.Loc.F("Str_Legacy_abf18a116a4df8b9", "已使用「{0}」的真实贴图。", (itemId))
                : XCL2.App.Services.Loc.F("Str_Legacy_f6bf668f83b5fb78", "未找到「{0}」对应的真实贴图，已用示意图标代替——可以点输入框看下拉建议，或检查一下方块/物品名有没有写对（支持直接输入中文名，比如「钻石」「红石块」「橡木原木」）。", (itemId));
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_4f50562ab2e29718", "生成成就预览图失败：{0}", (ex.Message)));
        }
        finally
        {
            _achGenerating = false;
            AchPreviewButton.IsEnabled = true;
            AchSaveButton.IsEnabled = true;
            AchGeneratingText.Visibility = Visibility.Collapsed;
        }
    }

    // ===== Tab 1：中/英文搜索建议下拉 =====

    private void AchItemIdBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshAchSuggestions();

    private void AchItemIdBox_GotFocus(object sender, RoutedEventArgs e) => RefreshAchSuggestions();

    private void RefreshAchSuggestions()
    {
        // 输入框在 XAML 里写了初始文本 Text="minecraft:diamond"，控件树按顺序解析时，
        // TextBox 赋值触发的 TextChanged 会在后面的 Popup/ListBox 还没构造出来之前就先跑一次
        // （AchSuggestPopup/AchSuggestList 此时还是 null），不判空直接用会在 InitializeComponent
        // 阶段就抛 NullReferenceException，导致整个 Toolbox 页打不开。
        if (AchSuggestPopup == null || AchSuggestList == null) return;

        var text = AchItemIdBox.Text;
        var suggestions = AchievementImageService.SearchSuggestions(text);
        if (suggestions.Count == 0 || string.IsNullOrWhiteSpace(text))
        {
            AchSuggestPopup.IsOpen = false;
            return;
        }

        AchSuggestList.ItemsSource = suggestions
            .Select(s => $"{s.Chinese} → {s.Id}")
            .ToList();
        AchSuggestPopup.IsOpen = true;
    }

    private void AchItemIdBox_LostFocus(object sender, RoutedEventArgs e)
    {
        // 点下拉列表本身也会先触发 LostFocus，用一点延迟关闭，避免点建议项时列表先一步收起、
        // 点击事件落空的问题。
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!AchSuggestList.IsMouseOver) AchSuggestPopup.IsOpen = false;
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void AchSuggestList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (AchSuggestList.SelectedItem is not string picked) return;
        var arrow = picked.IndexOf(" → ", StringComparison.Ordinal);
        AchItemIdBox.Text = arrow >= 0 ? picked[(arrow + 3)..] : picked;
        AchItemIdBox.CaretIndex = AchItemIdBox.Text.Length;
        AchSuggestPopup.IsOpen = false;
    }

    // ===== Tab 1：已安装基岩版目录（成就图片用真实贴图）=====

    private void RefreshAchBedrockDirText()
    {
        var dir = _owner.ConfigService.Config.BedrockManualInstallDir;
        AchBedrockDirText.Text = string.IsNullOrWhiteSpace(dir)
            ? XCL2.App.Services.Loc.T("Str_Legacy_b6e8735c5b011172", "尚未设置。设置后成就图片会直接从你安装的 MC 基岩版游戏包里读取真实物品贴图（不再是模拟图形）。")
            : XCL2.App.Services.Loc.F("Str_Legacy_8682816e97f2beeb", "已设置：{0}", (dir));
    }

    private void AchSetBedrockDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new XCL2.App.Services.CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_faf77dccd856b18b", "选择已安装的 MC 基岩版所在文件夹（例如 …\\Minecraft for Windows\\Content）") };
        if (dialog.ShowDialog() != true) return;

        _owner.ConfigService.Config.BedrockManualInstallDir = dialog.FolderName;
        _owner.ConfigService.Save();
        RefreshAchBedrockDirText();
        MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_a6e3986dd790e3e0", "已记录基岩版游戏目录。生成成就图片时会直接从该游戏包里读取真实物品贴图。"), XCL2.App.Services.Loc.T("Str_Legacy_a8e6b315faac9eb6", "已设置"));
    }

    private void AchClearBedrockDir_Click(object sender, RoutedEventArgs e)
    {
        _owner.ConfigService.Config.BedrockManualInstallDir = null;
        _owner.ConfigService.Save();
        RefreshAchBedrockDirText();
    }

    private async void AchSave_Click(object sender, RoutedEventArgs e)
    {
        // 保存前先跑一遍生成逻辑（现在是后台线程 + await，不会卡 UI），
        // 避免用户改完文字忘记点"预览"就直接点"保存图片"，保存的还是上一次的旧内容。
        if (!_achGenerating) await RunAchGenerationAsync();
        if (_achPreviewBytes == null) return;

        var dialog = new SaveFileDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Legacy_91cc15e48f3988ba", "保存成就图片"),
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_c16f14b238ae0147", "PNG 图片|*.png"),
            FileName = $"achievement_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllBytes(dialog.FileName, _achPreviewBytes);
            MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_fb381321275a77be", "已保存到：{0}", (dialog.FileName)));
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_23f1b0daf05c7066", "保存失败：{0}", (ex.Message)));
        }
    }

    // ============================================================
    // Tab 2：皮肤头像生成器
    // ============================================================

    private void AvatarSelectSkin_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_b16cd2f7abb3a984", "选择皮肤文件"), Filter = XCL2.App.Services.Loc.T("Str_Legacy_c16f14b238ae0147", "PNG 图片|*.png") };
        if (dialog.ShowDialog() != true) return;

        _avatarSkinPath = dialog.FileName;
        AvatarSourceText.Text = _avatarSkinPath;
        RenderAvatarPreview();
    }

    private void AvatarSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => RenderAvatarPreview();

    private void RenderAvatarPreview()
    {
        if (string.IsNullOrEmpty(_avatarSkinPath) || !File.Exists(_avatarSkinPath)) return;

        try
        {
            var size = GetSelectedAvatarSize();
            var skinBytes = File.ReadAllBytes(_avatarSkinPath);
            _avatarPreviewBytes = SkinAvatarRenderService.RenderFaceAvatar(skinBytes, size);
            AvatarPreviewImage.Source = BytesToBitmapImage(_avatarPreviewBytes);
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_4d77c9dc779cc61f", "生成头像预览失败：{0}", (ex.Message)));
        }
    }

    private int GetSelectedAvatarSize()
    {
        var content = (AvatarSizeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "64x64";
        var sizeText = content.Split('x')[0];
        return int.TryParse(sizeText, out var size) ? size : 64;
    }

    private void AvatarSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_avatarSkinPath))
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_7e40b8d1ba17515a", "请先选择一个皮肤文件。"));
            return;
        }

        RenderAvatarPreview();
        if (_avatarPreviewBytes == null) return;

        var size = GetSelectedAvatarSize();
        var dialog = new SaveFileDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Legacy_b82b2864be3d17c0", "保存皮肤头像"),
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_c16f14b238ae0147", "PNG 图片|*.png"),
            FileName = $"avatar_{size}x{size}.png"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllBytes(dialog.FileName, _avatarPreviewBytes);
            MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_fb381321275a77be", "已保存到：{0}", (dialog.FileName)));
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_23f1b0daf05c7066", "保存失败：{0}", (ex.Message)));
        }
    }

    // ============================================================
    // Tab 3：下载自定义文件 / 下载正版玩家的皮肤
    // ============================================================

    private void DlBrowseDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new XCL2.App.Services.CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_dca781272ed0ffb6", "选择保存目录") };
        if (!string.IsNullOrWhiteSpace(DlSaveDirBox.Text) && Directory.Exists(DlSaveDirBox.Text))
            dialog.InitialDirectory = DlSaveDirBox.Text;

        if (dialog.ShowDialog() == true)
            DlSaveDirBox.Text = dialog.FolderName;
    }

    private void DlOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = GetDlSaveDirOrDefault();
        Directory.CreateDirectory(dir);
        FolderOpenHelper.Open(dir);
    }

    private string GetDlSaveDirOrDefault()
    {
        if (!string.IsNullOrWhiteSpace(DlSaveDirBox.Text)) return DlSaveDirBox.Text;
        var dir = Path.Combine(AppContext.BaseDirectory, "Downloads");
        DlSaveDirBox.Text = dir;
        return dir;
    }

    private async void DlStart_Click(object sender, RoutedEventArgs e)
    {
        if (_dlInProgress) return;

        var url = DlUrlBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_04e92f64093ec6c5", "请填写下载地址。"));
            return;
        }

        var saveDir = GetDlSaveDirOrDefault();

        _dlInProgress = true;
        DlStartBtn.IsEnabled = false;
        DlStatusText.Text = XCL2.App.Services.Loc.T("Str_Cs_Downloading", "正在下载...");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(DlUserAgentBox.Text))
            {
                request.Headers.Remove("User-Agent");
                request.Headers.TryAddWithoutValidation("User-Agent", DlUserAgentBox.Text.Trim());
            }

            using var response = await _dlHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            var fileName = string.IsNullOrWhiteSpace(DlFileNameBox.Text)
                ? ResolveDownloadFileName(url, response)
                : DlFileNameBox.Text.Trim();

            Directory.CreateDirectory(saveDir);
            var destPath = Path.Combine(saveDir, fileName);

            await using (var fs = File.Create(destPath))
            await using (var stream = await response.Content.ReadAsStreamAsync())
            {
                await stream.CopyToAsync(fs);
            }

            DlStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_6ee788bf77cb9d17", "下载完成：{0}", (destPath));
        }
        catch (Exception ex)
        {
            
            DlStatusText.Text = ex is HttpRequestException httpEx && httpEx.Message.Contains("403")
                ? XCL2.App.Services.Loc.T("Str_Legacy_496c374459fb9001", "下载失败：目标网站返回 403（已禁止），该站点可能不允许程序直接下载，请尝试用浏览器手动下载。")
                : XCL2.App.Services.Loc.F("Str_Legacy_ad086197dedce125", "下载失败：{0}", (ex.Message));
        }
        finally
        {
            _dlInProgress = false;
            DlStartBtn.IsEnabled = true;
        }
    }

    private static string ResolveDownloadFileName(string url, HttpResponseMessage response)
    {
        var contentDisposition = response.Content.Headers.ContentDisposition;
        if (!string.IsNullOrWhiteSpace(contentDisposition?.FileNameStar))
            return contentDisposition.FileNameStar!.Trim('"');
        if (!string.IsNullOrWhiteSpace(contentDisposition?.FileName))
            return contentDisposition.FileName!.Trim('"');

        try
        {
            var uri = new Uri(url);
            var name = Path.GetFileName(uri.LocalPath);
            return string.IsNullOrWhiteSpace(name) ? $"download_{DateTime.Now:yyyyMMdd_HHmmss}" : name;
        }
        catch
        {
            return $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
        }
    }

    private async void OfficialSkinSave_Click(object sender, RoutedEventArgs e)
    {
        var playerName = OfficialPlayerNameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(playerName))
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_95b79e809e83e999", "请输入正版玩家名。"));
            return;
        }

        OfficialSkinStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a223ce11903f0a09", "正在查询玩家信息...");
        try
        {
            _lookedUpSkinInfo = await _officialSkinService.LookupAsync(playerName);
            OfficialSkinStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_5b9b6df2710ab2ef", "已找到玩家 {0}（UUID: {1}），正在下载皮肤...", (_lookedUpSkinInfo.PlayerName), (_lookedUpSkinInfo.Uuid));

            var saveDir = Path.Combine(AppContext.BaseDirectory, "Skins");
            var savedPath = await _officialSkinService.DownloadSkinAsync(_lookedUpSkinInfo, saveDir);
            OfficialSkinStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_fb381321275a77be", "已保存到：{0}", (savedPath));
        }
        catch (Exception ex)
        {
            OfficialSkinStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_a103e03521059134", "获取失败：{0}", (ex.Message));
        }
    }

    // ============================================================
    // Tab 35：下载正版账户皮肤（独立入口）
    // 跟上面 OfficialSkinSave_Click 是同一个 _officialSkinService/同一套查询-下载逻辑，
    // 只是单独开了一个 Tab、单独一套控件名，方便被"置顶工具"直接跳转，不用先切到
    // 「文件下载」Tab 再往下滚才能找到该入口。
    // ============================================================

    private static string StandaloneOfficialSkinSaveDir => Path.Combine(AppContext.BaseDirectory, "Skins");

    private async void StandaloneOfficialSkinDownload_Click(object sender, RoutedEventArgs e)
    {
        var playerName = StandaloneOfficialSkinNameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(playerName))
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_95b79e809e83e999", "请输入正版玩家名。"));
            return;
        }

        StandaloneOfficialSkinStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a223ce11903f0a09", "正在查询玩家信息...");
        try
        {
            var info = await _officialSkinService.LookupAsync(playerName);
            StandaloneOfficialSkinStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_5b9b6df2710ab2ef", "已找到玩家 {0}（UUID: {1}），正在下载皮肤...", (info.PlayerName), (info.Uuid));

            var savedPath = await _officialSkinService.DownloadSkinAsync(info, StandaloneOfficialSkinSaveDir);
            StandaloneOfficialSkinStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_fb381321275a77be", "已保存到：{0}", (savedPath));
        }
        catch (Exception ex)
        {
            StandaloneOfficialSkinStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_a103e03521059134", "获取失败：{0}", (ex.Message));
        }
    }

    private void StandaloneOfficialSkinOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(StandaloneOfficialSkinSaveDir);
            Process.Start(new ProcessStartInfo(StandaloneOfficialSkinSaveDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_754d8d2aec189c1f", "打开目录失败：{0}", (ex.Message)));
        }
    }

    // ============================================================
    // Tab 4：加载器 Jar 单独下载
    // ============================================================

    private ClientLoaderInstallService LoaderService =>
        _loaderService ??= new ClientLoaderInstallService(_owner.ConfigService.Config);

    private async void LoaderListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ((LoaderListBox.SelectedItem as ListBoxItem)?.Tag is not string tag) return;
        var revision = ++_loaderListRevision;
        ++_loaderBuildRevision;
        _selectedLoaderTag = tag;
        LoaderTitleText.Text = tag == "Minecraft" ? XCL2.App.Services.Loc.T("Str_Legacy_59e5e8aa55db9ccc", "Minecraft · 原版文件下载") : XCL2.App.Services.Loc.F("Str_Legacy_75a29013296f72aa", "{0} · 独立文件下载", (tag));
        LoaderDownloadBtn.IsEnabled = false;
        LoaderMcVersionCombo.ItemsSource = null;
        LoaderVersionCombo.ItemsSource = null;
        LoaderVersionCombo.DisplayMemberPath = "";
        LoaderMcVersionCombo.IsEnabled = tag is not ("NeoForge" or "LabyMod");
        LoaderVersionCombo.IsEnabled = tag != "LabyMod";
        if (tag == "LabyMod")
        {
            LoaderStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_806ae66c28e651bd", "下载 LabyMod 官方启动器安装包。");
            LoaderDownloadBtn.IsEnabled = !_isLoaderDownloadRunning;
            return;
        }
        LoaderStatusText.Text = XCL2.App.Services.Loc.T("Str_Ui_Fetching_Versions", "正在获取版本列表…");
        try
        {
            System.Collections.IEnumerable versions = tag switch
            {
                "Minecraft" => await LoadVanillaFileVersionsAsync(revision),
                "Forge" => await LoaderService.GetForgeVersionsAsync(),
                "NeoForge" => await LoaderService.GetNeoForgeVersionsAsync(),
                "Fabric" => await LoaderService.GetFabricMcVersionsAsync(),
                "Quilt" => await LoaderService.GetQuiltMcVersionsAsync(),
                "LiteLoader" => await GetLiteLoaderMcVersionsAsync(),
                "Cleanroom" => new[] { "1.12.2" },
                "OptiFine" => await GetVanillaReleaseVersionsAsync(),
                "LegacyFabric" => await GetLegacyFabricMcVersionsAsync(),
                _ => Array.Empty<string>()
            };
            if (revision != _loaderListRevision) return;
            if (tag == "NeoForge") LoaderVersionCombo.ItemsSource = versions;
            else LoaderMcVersionCombo.ItemsSource = versions;
            LoaderStatusText.Text = tag == "NeoForge" ? XCL2.App.Services.Loc.T("Str_Legacy_85a44aa295920db6", "请选择加载器版本。") : XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Minecraft_Version", "请选择 Minecraft 版本。");
        }
        catch (Exception ex)
        {
            if (revision == _loaderListRevision) LoaderStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_83b1b844e2ec6cf2", "获取版本列表失败：{0}", (ex.Message));
        }
    }

    private async void LoaderMcVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var revision = ++_loaderBuildRevision;
        LoaderDownloadBtn.IsEnabled = false;
        LoaderVersionCombo.ItemsSource = null;
        LoaderVersionCombo.DisplayMemberPath = "";
        if (LoaderMcVersionCombo.SelectedItem is not string mcVersion || string.IsNullOrEmpty(_selectedLoaderTag)) return;
        var tag = _selectedLoaderTag;
        LoaderStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_e69fea6fdf541a00", "正在获取文件列表…");
        try
        {
            System.Collections.IEnumerable versions = tag switch
            {
                "Minecraft" => new[] { "客户端 JAR", "服务端 JAR", "版本 JSON" },
                "Forge" => await LoaderService.GetForgeInstallerVersionsAsync(mcVersion),
                "Fabric" => await LoaderService.GetFabricLoaderVersionsAsync(mcVersion),
                "Quilt" => await LoaderService.GetQuiltLoaderVersionsAsync(mcVersion),
                "LiteLoader" => await GetLiteLoaderArtifactVersionsAsync(mcVersion),
                "Cleanroom" => await GetCleanroomReleaseTagsAsync(),
                "OptiFine" => await LoaderService.GetOptiFineVersionsAsync(mcVersion),
                "LegacyFabric" => await GetLegacyFabricLoaderVersionsAsync(mcVersion),
                _ => Array.Empty<string>()
            };
            if (revision != _loaderBuildRevision || tag != _selectedLoaderTag) return;
            var items = versions.Cast<object>().ToList();
            LoaderVersionCombo.DisplayMemberPath = items.FirstOrDefault() is ServerCoreBuild ? nameof(ServerCoreBuild.DisplayVersion) : "";
            LoaderVersionCombo.ItemsSource = items;
            LoaderStatusText.Text = items.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_26443289483fb519", "该版本没有可下载的文件。") : XCL2.App.Services.Loc.T("Str_Legacy_488f8498ce93f745", "请选择文件类型或构建版本。");
            if (tag == "Minecraft") LoaderVersionCombo.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            if (revision == _loaderBuildRevision) LoaderStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_b94da2051d802ce9", "获取文件列表失败：{0}", (ex.Message));
        }
    }

    private void LoaderVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoaderDownloadBtn.IsEnabled = !_isLoaderDownloadRunning && LoaderVersionCombo.SelectedItem != null;
    }

    private async void LoaderDownload_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedLoaderTag))
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_f28e0b511adefdb4", "请先选择 Minecraft 或加载器。"));
            return;
        }

        if (_isLoaderDownloadRunning || !LoaderDownloadBtn.IsEnabled) return;
        _isLoaderDownloadRunning = true;
        LoaderDownloadBtn.IsEnabled = false;
        LoaderStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_ed0f499d204ea0be", "已加入右上角下载任务栏…");
        var selectedLoader = _selectedLoaderTag;
        var selectedMcVersion = LoaderMcVersionCombo.SelectedItem as string;
        var selectedBuild = LoaderVersionCombo.SelectedItem;
        var vanillaEntry = selectedMcVersion != null && _vanillaFileVersions.TryGetValue(selectedMcVersion, out var entry) ? entry : null;

        try
        {
            var result = await DownloadQueueService.Instance.RunAndWaitAsync(
                selectedLoader == "Minecraft" ? XCL2.App.Services.Loc.F("Str_Legacy_0e96897a400086d9", "下载 Minecraft {0} · {1}", (selectedMcVersion), (selectedBuild)) : XCL2.App.Services.Loc.F("Str_Legacy_2174a5b9a5167bae", "下载 {0} 独立加载器文件", (selectedLoader)), async (item, ct) =>
                {
                    if (selectedLoader == "Minecraft")
                    {
                        if (vanillaEntry == null || selectedBuild is not string kind)
                            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_de40ca821878e996", "请先选择 Minecraft 版本和文件类型。"));
                        var path = await DownloadVanillaFileAsync(vanillaEntry, kind, item.CreateProgress(), ct);
                        item.CompletionText = XCL2.App.Services.Loc.F("Str_Legacy_79405c3785845b95", "Minecraft {0} 已下载", (kind));
                        return path;
                    }
                    var saveDir = GetLoaderDownloadDir();
                    Directory.CreateDirectory(saveDir);

                    string url;
                    string fileName;

                    switch (selectedLoader)
                    {
                        case "Forge":
                        {
                            var mcVersion = selectedMcVersion
                                             ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Minecraft_Version_First", "请先选择 Minecraft 版本。"));
                            var build = selectedBuild as ServerCoreBuild
                                        ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_2c10cc1d950cf951", "请先选择安装器版本。"));
                            var forgeFullVersion = $"{mcVersion}-{build.DisplayVersion}";
                            url = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{forgeFullVersion}/forge-{forgeFullVersion}-installer.jar";
                            fileName = $"forge-{forgeFullVersion}-installer.jar";
                            break;
                        }
                        case "NeoForge":
                        {
                            var build = selectedBuild as string
                                        ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_45b76b856c84ce17", "请先选择加载器版本。"));
                            url = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{build}/neoforge-{build}-installer.jar";
                            fileName = $"neoforge-{build}-installer.jar";
                            break;
                        }
                        case "Fabric":
                        {
                            var mcVersion = selectedMcVersion
                                             ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Minecraft_Version_First", "请先选择 Minecraft 版本。"));
                            var build = selectedBuild as ServerCoreBuild
                                        ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_45b76b856c84ce17", "请先选择加载器版本。"));

                            url = $"https://maven.fabricmc.net/net/fabricmc/fabric-loader/{build.DisplayVersion}/fabric-loader-{build.DisplayVersion}.jar";
                            fileName = $"fabric-loader-{build.DisplayVersion}.jar";
                            break;
                        }
                        case "Quilt":
                        {
                            var build = selectedBuild as ServerCoreBuild
                                        ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_45b76b856c84ce17", "请先选择加载器版本。"));
                            url = $"https://maven.quiltmc.org/repository/release/org/quiltmc/quilt-loader/{build.DisplayVersion}/quilt-loader-{build.DisplayVersion}.jar";
                            fileName = $"quilt-loader-{build.DisplayVersion}.jar";
                            break;
                        }
                        case "LiteLoader":
                        {
                            var mcVersion = selectedMcVersion
                                             ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Minecraft_Version_First", "请先选择 Minecraft 版本。"));
                            var liteVersion = selectedBuild as string
                                               ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_45b76b856c84ce17", "请先选择加载器版本。"));
                            // Maven 坐标形如 com/mumfrey/liteloader/{mcVersion}/liteloader-{liteVersion}.jar，
                            // 跟 dl.liteloader.com 上实际的仓库目录结构一致。
                            url = $"https://dl.liteloader.com/versions/com/mumfrey/liteloader/{mcVersion}/liteloader-{liteVersion}.jar";
                            fileName = $"liteloader-{liteVersion}.jar";
                            break;
                        }
                        case "Cleanroom":
                        {
                            var tag = selectedBuild as string
                                      ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_45b76b856c84ce17", "请先选择加载器版本。"));
                            // Cleanroom 每个 release 下的资产文件名不完全固定，这里现查一次该 release
                            // 的 assets 列表，取名字里带 "installer" 的 jar；没有的话退而求其次拿
                            // 第一个 .jar 资产，避免因为命名规则变化而硬编码 URL 猜错。
                            (url, fileName) = await GetCleanroomAssetAsync(tag, ct);
                            break;
                        }
                        case "OptiFine":
                        {
                            var mcVersion = selectedMcVersion
                                             ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Minecraft_Version_First", "请先选择 Minecraft 版本。"));
                            var build = selectedBuild as ServerCoreBuild
                                        ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_af8cd394adc39ea8", "请先选择构建版本。"));

                            var parts = (build.RawIdentifier ?? "").Split('|', 2);
                            var type = parts.Length > 0 ? parts[0] : "";
                            var patch = parts.Length > 1 ? parts[1] : "";
                            url = $"https://bmclapi2.bangbang93.com/optifine/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(patch)}";
                            fileName = $"OptiFine_{mcVersion}_{build.DisplayVersion}.jar";
                            break;
                        }
                        case "LegacyFabric":
                        {
                            var build = selectedBuild as ServerCoreBuild
                                        ?? throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_45b76b856c84ce17", "请先选择加载器版本。"));
                            // Legacy Fabric 复用了 Fabric 同一套 net.fabricmc:fabric-loader Maven 坐标，
                            // 只是发布到自己独立的仓库（maven.legacyfabric.net），跟上面 Fabric 分支
                            // 拿 loader 本体 jar 的口径一致。
                            url = $"https://maven.legacyfabric.net/net/fabricmc/fabric-loader/{build.DisplayVersion}/fabric-loader-{build.DisplayVersion}.jar";
                            fileName = $"legacyfabric-loader-{build.DisplayVersion}.jar";
                            break;
                        }
                        case "LabyMod":
                        {
                            // 官方启动器安装包直链（win32/x64），不区分 MC 版本，装完之后启动器自己
                            // 联网拉取具体版本组件。
                            url = "https://releases.r2.labymod.net/launcher/win32/x64/LabyModLauncherSetup-latest.exe";
                            fileName = "LabyModLauncherSetup.exe";
                            break;
                        }
                        default:
                            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_5184aa00344b4d41", "暂不支持该加载器的单独下载。"));
                    }

                    using var downloader = new GenericFileDownloadService();
                    var destPath = await downloader.DownloadAsync(new[] { url }, saveDir, fileName, null,
                        item.CreateProgress(), ct, validateFile: fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                            ? ValidateStandaloneLoaderJar : null);
                    item.CompletionText = XCL2.App.Services.Loc.T("Str_Legacy_ed2729094aa64cf6", "独立加载器文件已下载；完整游戏请使用安装入口");
                    return destPath;
                });
            LoaderStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_accf9e5796aa33c5", "独立文件已下载：{0}（完整游戏请使用「安装新版本」）", (result));
        }
        catch (OperationCanceledException)
        {
            LoaderStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_d5571af2f4e97568", "下载已取消。");
        }
        catch (Exception ex)
        {
            LoaderStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_ad086197dedce125", "下载失败：{0}", (ex.Message));
            ErrorPresenter.ShowDownloadFailure(LoaderStatusText.Text, ex.ToString());
        }
        finally
        {
            _isLoaderDownloadRunning = false;
            LoaderDownloadBtn.IsEnabled = _selectedLoaderTag == "LabyMod" || LoaderVersionCombo.SelectedItem != null;
        }
    }

    private static void ValidateStandaloneLoaderJar(string path)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        if (archive.Entries.Count == 0)
            throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_73160cefe312aa4f", "下载的加载器 Jar 不完整或没有内容。"));
    }

    private void LoaderOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = GetLoaderDownloadDir();
        Directory.CreateDirectory(dir);
        FolderOpenHelper.Open(dir);
    }

    private static string GetLoaderDownloadDir() => Path.Combine(AppContext.BaseDirectory, "LoaderJars");

    /// <summary>返回 LiteLoader 官方 versions.json 里"versions"对象下的全部 MC 版本 key，
    /// 跟 LoaderAvailabilityService.IsLiteLoaderSupportedAsync 用的是同一份数据源，
    /// 口径保持一致（能探测到"支持"的版本，这里也一定能查到）。</summary>
    private async Task<List<string>> GetLiteLoaderMcVersionsAsync()
    {
        var json = await _dlHttp.GetStringAsync("https://dl.liteloader.com/versions/versions.json");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var result = new List<string>();
        if (doc.RootElement.TryGetProperty("versions", out var versions))
        {
            foreach (var v in versions.EnumerateObject())
                result.Add(v.Name);
        }
        return result;
    }

    /// <summary>某个 MC 版本下 LiteLoader 实际发布过的 artifact 版本号列表（通常只有一个，
    /// 但保留多版本结构以防个别 MC 版本下有多条历史构建）。</summary>
    private async Task<List<string>> GetLiteLoaderArtifactVersionsAsync(string mcVersion)
    {
        var json = await _dlHttp.GetStringAsync("https://dl.liteloader.com/versions/versions.json");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var result = new List<string>();
        if (doc.RootElement.TryGetProperty("versions", out var versions)
            && versions.TryGetProperty(mcVersion, out var verEntry))
        {
            // 官方 JSON 里该字段用的是英式拼写 "artefacts"；保留一个 "artifacts" 兜底，
            // 以防将来数据源改了拼写。
            var hasArtefacts = verEntry.TryGetProperty("artefacts", out var artefacts)
                                || verEntry.TryGetProperty("artifacts", out artefacts);
            if (hasArtefacts && artefacts.TryGetProperty("com.mumfrey:liteloader", out var liteLoaderArtifact))
            {
                foreach (var build in liteLoaderArtifact.EnumerateObject())
                    result.Add(build.Name);
            }
        }
        // 没查到任何具体构建号时，退而求其次直接用 MC 版本号本身当作 artifact 版本号
        // （LiteLoader 绝大多数版本的构建号跟 MC 版本号是一致的）。
        if (result.Count == 0) result.Add(mcVersion);
        return result;
    }

    /// <summary>Cleanroom 在 GitHub 上已发布的 release tag 列表。</summary>
    private async Task<List<string>> GetCleanroomReleaseTagsAsync()
    {
        var json = await _dlHttp.GetStringAsync("https://api.github.com/repos/CleanroomMC/Cleanroom/releases");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var result = new List<string>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("tag_name", out var tag) && tag.GetString() is { } t)
                result.Add(t);
        }
        return result;
    }

    /// <summary>取某个 Cleanroom release 下可下载的 jar 资产：优先选名字里带"installer"的，
    /// 否则退而求其次选第一个 .jar 资产。</summary>
    private async Task<(string Url, string FileName)> GetCleanroomAssetAsync(string tag, CancellationToken ct = default)
    {
        var json = await _dlHttp.GetStringAsync(
            $"https://api.github.com/repos/CleanroomMC/Cleanroom/releases/tags/{Uri.EscapeDataString(tag)}", ct);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.GetArrayLength() == 0)
            throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_865a7aeb11b4119d", "该 Cleanroom release（{0}）没有可下载的资产。", (tag)));

        System.Text.Json.JsonElement? chosen = null;
        System.Text.Json.JsonElement? firstJar = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            firstJar ??= asset;
            if (name.Contains("installer", StringComparison.OrdinalIgnoreCase)) { chosen = asset; break; }
        }
        var picked = chosen ?? firstJar
            ?? throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_3820ef5d54dc2334", "该 Cleanroom release（{0}）没有 .jar 资产。", (tag)));

        var fileName = picked.GetProperty("name").GetString()!;
        var url = picked.GetProperty("browser_download_url").GetString()!;
        return (url, fileName);
    }

    /// <summary>MC 正式版列表，供 OptiFine 分支的 MC 版本下拉框使用（OptiFine 官方没有可查询
    /// "支持哪些版本"的接口，只能把完整正式版列表摆出来让用户选，具体某个版本有没有构建交给
    /// BMCLAPI 的 /optifine/{mcVersion} 查询结果决定）。走用户在设置里选好的下载源
    /// （官方 Mojang / BMCLAPI），跟"下载中心"页面选版本时的数据源、排序规则保持一致。</summary>
    private async Task<List<string>> GetVanillaReleaseVersionsAsync()
    {
        using var svc = DownloadService.CreateFromConfig(_owner.ConfigService.Config);
        var manifest = await svc.GetVersionManifestAsync();
        return manifest.Versions
            .Where(v => v.GetCategory() == VersionCategory.Release)
            .SortNewestFirst()
            .Select(v => v.Id)
            .ToList();
    }

    private const string LegacyFabricMetaBase = "https://meta.legacyfabric.net/v2";

    /// <summary>Legacy Fabric 自己维护的 Meta API，接口形状跟官方 Fabric 完全一致
    /// （只是覆盖 1.13 之前的老版本），直接查 /versions/game。</summary>
    private async Task<List<string>> GetLegacyFabricMcVersionsAsync()
    {
        var json = await _dlHttp.GetStringAsync($"{LegacyFabricMetaBase}/versions/game");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var result = new List<string>();
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            if (v.TryGetProperty("version", out var ver) && ver.GetString() is { } s)
                result.Add(s);
        }
        return result;
    }

    /// <summary>某个 MC 版本下 Legacy Fabric loader 的可用版本列表，跟官方 Fabric 的
    /// /versions/loader/{mcVersion} 返回结构一致（每项是 {"loader":{"version":...},...}）。</summary>
    private async Task<List<ServerCoreBuild>> GetLegacyFabricLoaderVersionsAsync(string mcVersion)
    {
        var json = await _dlHttp.GetStringAsync(
            $"{LegacyFabricMetaBase}/versions/loader/{Uri.EscapeDataString(mcVersion)}");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var result = new List<ServerCoreBuild>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var version = e.GetProperty("loader").GetProperty("version").GetString();
            if (string.IsNullOrEmpty(version)) continue;
            result.Add(new ServerCoreBuild { DisplayVersion = version, IsRecommended = false, RawIdentifier = version });
        }
        if (result.Count > 0) result[0].IsRecommended = true;
        return result;
    }

    // ============================================================
    // Tab 5：清理游戏垃圾 / 创建快捷方式 / 启动计数 / 内存优化
    // ============================================================

    private JunkCleanupService.JunkScanResult? _junkScanResult;

    private string GetCurrentMinecraftDir()
    {
        var cfg = _owner.ConfigService.Config;
        var folder = cfg.Folders?.FirstOrDefault(f => f.Path == cfg.SelectedFolderPath);
        return folder?.Path ?? cfg.Folders?.FirstOrDefault()?.Path ?? "";
    }

    private async void JunkScan_Click(object sender, RoutedEventArgs e)
    {
        var dir = GetCurrentMinecraftDir();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            JunkStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_d926093498adc1fe", "还没有选择 .minecraft 文件夹，请先去「版本选择」页添加一个。");
            JunkCleanBtn.IsEnabled = false;
            return;
        }

        // 扫描/删除本身没有可预知的总量，这里用不确定进度条（转圈样式）只是为了
        // 给用户"正在处理，没有卡死"的即时反馈，而不是假装能算出百分比。
        // 真正的耗时工作放到 Task.Run 里跑，不阻塞 UI 线程——修复"点了之后界面
        // 未响应一段时间"的问题。
        var progress = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Legacy_e8ebdcdbad00555b", "正在扫描游戏垃圾文件…"), indeterminate: true);
        progress.Show();
        try
        {
            _junkScanResult = await Task.Run(() => JunkCleanupService.Scan(dir));
            JunkStatusText.Text = _junkScanResult.Items.Count == 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_70d28951dfa53a3c", "扫描完成：没有发现可清理的垃圾文件，很干净！")
                : XCL2.App.Services.Loc.F("Str_Legacy_dd18871170b6e315", "扫描完成：发现 {0} 个可清理文件，共 {1}。", (_junkScanResult.Items.Count), (JunkCleanupService.FormatBytes(_junkScanResult.TotalBytes)));
            JunkCleanBtn.IsEnabled = _junkScanResult.Items.Count > 0;
        }
        catch (Exception ex)
        {
            JunkStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_6e81be17a88e4353", "扫描失败：{0}", (ex.Message));
            JunkCleanBtn.IsEnabled = false;
        }
        finally
        {
            progress.Close();
        }
    }

    private async void JunkClean_Click(object sender, RoutedEventArgs e)
    {
        if (_junkScanResult == null || _junkScanResult.Items.Count == 0) return;

        if (!MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.F("Str_Legacy_fd7d4797d8cfa8c6", "即将删除 {0} 个文件，共释放约 {1}。\n不会影响存档/Mod/资源包/设置，确定继续吗？", (_junkScanResult.Items.Count), (JunkCleanupService.FormatBytes(_junkScanResult.TotalBytes)))))
        {
            return;
        }

        var items = _junkScanResult.Items;
        var progress = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Legacy_796cfdae2e7d73ff", "正在清理…"), indeterminate: true);
        progress.Show();
        try
        {
            var (deletedCount, freedBytes) = await Task.Run(() => JunkCleanupService.Delete(items));
            JunkStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_634c1b10db15f1db", "清理完成：删除了 {0} 个文件，释放 {1}。", (deletedCount), (JunkCleanupService.FormatBytes(freedBytes)));
            _junkScanResult = null;
            JunkCleanBtn.IsEnabled = false;
        }
        finally
        {
            progress.Close();
        }
    }

    private SystemJunkCleanupService.JunkScanResult? _sysJunkScanResult;

    private async void SysJunkScan_Click(object sender, RoutedEventArgs e)
    {
        SysJunkStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_44179557dc15a5b9", "正在扫描，文件数量较多时可能需要几秒钟…");
        SysJunkCleanBtn.IsEnabled = false;

        var progress = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Legacy_7dda0a5194e0110d", "正在扫描系统垃圾文件…"), indeterminate: true);
        progress.Show();
        try
        {
            _sysJunkScanResult = await Task.Run(() => SystemJunkCleanupService.Scan());
            SysJunkStatusText.Text = _sysJunkScanResult.Items.Count == 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_70d28951dfa53a3c", "扫描完成：没有发现可清理的垃圾文件，很干净！")
                : XCL2.App.Services.Loc.F("Str_Legacy_9ea452b83cee2f43", "扫描完成：发现 {0} 项可清理内容，共 {1}。", (_sysJunkScanResult.Items.Count), (SystemJunkCleanupService.FormatBytes(_sysJunkScanResult.TotalBytes)));
            SysJunkCleanBtn.IsEnabled = _sysJunkScanResult.Items.Count > 0;
        }
        catch (Exception ex)
        {
            SysJunkStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_6e81be17a88e4353", "扫描失败：{0}", (ex.Message));
            SysJunkCleanBtn.IsEnabled = false;
        }
        finally
        {
            progress.Close();
        }
    }

    private async void SysJunkClean_Click(object sender, RoutedEventArgs e)
    {
        if (_sysJunkScanResult == null || _sysJunkScanResult.Items.Count == 0) return;

        if (!MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.F("Str_Legacy_0b446695c0bf71c4", "即将清理 {0} 项内容，共释放约 {1}。\n只会清理临时/缓存文件，不会影响你的文档、下载、桌面等个人数据，确定继续吗？", (_sysJunkScanResult.Items.Count), (SystemJunkCleanupService.FormatBytes(_sysJunkScanResult.TotalBytes)))))
        {
            return;
        }

        var items = _sysJunkScanResult.Items;
        var progress = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Legacy_796cfdae2e7d73ff", "正在清理…"), indeterminate: true);
        progress.Show();
        try
        {
            var (deletedCount, freedBytes) = await Task.Run(() => SystemJunkCleanupService.Delete(items));
            SysJunkStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1265b8d18bdbcb8d", "清理完成：删除了 {0} 项，释放 {1}。", (deletedCount), (SystemJunkCleanupService.FormatBytes(freedBytes)));
            _sysJunkScanResult = null;
            SysJunkCleanBtn.IsEnabled = false;
        }
        finally
        {
            progress.Close();
        }
    }

    private void CreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = ShortcutService.CreateDesktopShortcut();
            MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_7c5ec4a1cbe5a260", "已在桌面创建快捷方式：{0}", (path)));
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_d6d94b3badd48b11", "创建快捷方式失败：{0}", (ex.Message)));
        }
    }

    private void ShowLaunchCount_Click(object sender, RoutedEventArgs e)
    {
        // 复用 AppConfig.GameLaunchSuccessCount：MainWindow.LaunchInternalAsync 里游戏
        // 每次成功启动都会 ++ 该字段并持久化保存，这里只是读出来展示，不需要另建一套
        // 独立的"启动计数"存储/统计逻辑。
        var count = _owner.ConfigService.Config.GameLaunchSuccessCount;
        MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_d096a611dcdeff35", "累计成功启动游戏 {0} 次。", (count)), XCL2.App.Services.Loc.T("Str_Legacy_af590ac097c27d2e", "启动计数"));
    }

    private void MemOptCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressMemOptTimingSave) return;
        var cfg = _owner.ConfigService.Config;
        cfg.EnableMemoryOptimization = MemOptCheck.IsChecked == true;
        _owner.ConfigService.Save();

        MemOptStatusText.Text = cfg.EnableMemoryOptimization
            ? XCL2.App.Services.Loc.T("Str_Legacy_1a3bb70b69b46ee1", "已开启：每次启动都会按所选动态模式和总物理内存重新计算 -Xms/-Xmx；实例显式手动值优先。")
            : XCL2.App.Services.Loc.T("Str_Legacy_838acd1f3cf95744", "已关闭：启动游戏将使用「设置」页手动填写的固定内存数值。");
    }

    /// <summary>「游戏启动前」/「启动器打开时」二选一单选框变化：只是全局默认时机，
    /// 具体某个版本可以在「版本的单独设置」里单独覆盖（见 InstanceSettingsDialog）。</summary>
    private void MemOptTiming_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressMemOptTimingSave) return;

        var cfg = _owner.ConfigService.Config;
        cfg.MemoryOptimizationTiming = MemOptTimingOnOpenRadio.IsChecked == true
            ? MemoryOptimizationTiming.OnLauncherOpen
            : MemoryOptimizationTiming.BeforeGameLaunch;
        _owner.ConfigService.Save();

        MemOptStatusText.Text = cfg.MemoryOptimizationTiming == MemoryOptimizationTiming.OnLauncherOpen
            ? XCL2.App.Services.Loc.T("Str_Legacy_e37375a57a9f3edd", "已开启额外启动预览：下次打开启动器会预览推荐值，实际启动仍重新计算，不改写手动设置。")
            : XCL2.App.Services.Loc.T("Str_Legacy_ca926b58e27d7bc8", "已关闭额外启动预览：每次启动游戏前重新计算，不改写手动设置。");
    }

    private void MemOptPreview_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _owner.ConfigService.Config;
        var recommendation = MemoryOptimizerService.Calculate(cfg);

        MemOptStatusText.Text = recommendation == null
            ? XCL2.App.Services.Loc.T("Str_Legacy_813463dfba316b33", "无法获取系统内存信息（可能不是 Windows 系统），此功能暂不可用。")
            : recommendation.Explanation;
    }

    // ============================================================
    // 公共工具方法
    // ============================================================

    private static BitmapImage BytesToBitmapImage(byte[] bytes)
    {
        var image = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ============================================================
    // Tab 9：服务器测速（Minecraft Server List Ping 协议实测延迟/MOTD/人数）
    // ============================================================

    // Server probe handlers are kept in ToolboxPage.ServerPing.cs.

    // ============================================================
    // Tab 10：主世界 / 下界坐标换算（1:8 比例，Y 不参与换算）
    // ============================================================

    private bool _coordSyncing;

    private void OverworldCoord_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_coordSyncing) return;
        // XAML 加载阶段：给 OverworldXBox 设置初始 Text="0" 会立即触发本事件，
        // 但此时同一分组里排在它后面的 NetherXBox/NetherZBox/CoordStatusText
        // 还没有被 InitializeComponent 连接完毕（字段仍是 null），
        // 这里直接跳过，等真正的 Loaded 之后用户输入触发的事件再处理。
        if (OverworldXBox == null || OverworldZBox == null || NetherXBox == null ||
            NetherZBox == null || CoordStatusText == null) return;
        if (!double.TryParse(OverworldXBox.Text, out var x) || !double.TryParse(OverworldZBox.Text, out var z))
        {
            CoordStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a17ca9406008c21c", "请输入数字。");
            return;
        }
        _coordSyncing = true;
        NetherXBox.Text = Math.Round(x / 8.0, 2).ToString();
        NetherZBox.Text = Math.Round(z / 8.0, 2).ToString();
        _coordSyncing = false;
        CoordStatusText.Text = "";
    }

    private void NetherCoord_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_coordSyncing) return;
        // 同上：避免 XAML 加载阶段控件尚未全部连接时触发导致空引用。
        if (OverworldXBox == null || OverworldZBox == null || NetherXBox == null ||
            NetherZBox == null || CoordStatusText == null) return;
        if (!double.TryParse(NetherXBox.Text, out var x) || !double.TryParse(NetherZBox.Text, out var z))
        {
            CoordStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_a17ca9406008c21c", "请输入数字。");
            return;
        }
        _coordSyncing = true;
        OverworldXBox.Text = Math.Round(x * 8.0, 2).ToString();
        OverworldZBox.Text = Math.Round(z * 8.0, 2).ToString();
        _coordSyncing = false;
        CoordStatusText.Text = "";
    }

    // ============================================================
    // Tab 11：聊天 / MOTD 颜色代码编辑器（& 转 § 格式代码，带色块插入 + 实时预览）
    // ============================================================

    // Minecraft 官方定义的 16 种聊天颜色，代码 0-9/a-f 对应的十六进制色值（Java 版标准配色表）。
    private static readonly (char Code, string Name, string Hex)[] ColorCodes =
    {
        ('0', XCL2.App.Services.Loc.T("Str_Legacy_4124a87eb58ea0d6", "黑色"), "#000000"), ('1', XCL2.App.Services.Loc.T("Str_Legacy_16de8ddbfefc1968", "深蓝"), "#0000AA"), ('2', XCL2.App.Services.Loc.T("Str_Legacy_5369e53844b4e40a", "深绿"), "#00AA00"), ('3', XCL2.App.Services.Loc.T("Str_Legacy_cce4a3feb80d8004", "深青"), "#00AAAA"),
        ('4', XCL2.App.Services.Loc.T("Str_Legacy_00ceb046ad37355d", "深红"), "#AA0000"), ('5', XCL2.App.Services.Loc.T("Str_Legacy_3e39aa6ed2bed859", "紫色"), "#AA00AA"), ('6', XCL2.App.Services.Loc.T("Str_Legacy_ce66d2629d56cec6", "金色"), "#FFAA00"), ('7', XCL2.App.Services.Loc.T("Str_Legacy_1f7730afe576aa8c", "浅灰"), "#AAAAAA"),
        ('8', XCL2.App.Services.Loc.T("Str_Legacy_a121eebf31a629ad", "深灰"), "#555555"), ('9', XCL2.App.Services.Loc.T("Str_Legacy_b4f5d7e73e616e1b", "蓝色"), "#5555FF"), ('a', XCL2.App.Services.Loc.T("Str_Legacy_ef6230feca0301e4", "绿色"), "#55FF55"), ('b', XCL2.App.Services.Loc.T("Str_Legacy_494e00b98bc51b54", "青色"), "#55FFFF"),
        ('c', XCL2.App.Services.Loc.T("Str_Legacy_54ebe19888a17e9b", "红色"), "#FF5555"), ('d', XCL2.App.Services.Loc.T("Str_Legacy_a4ca0f6ef4ea951f", "粉色"), "#FF55FF"), ('e', XCL2.App.Services.Loc.T("Str_Legacy_08c31042650968fe", "黄色"), "#FFFF55"), ('f', XCL2.App.Services.Loc.T("Str_Legacy_b80330ee2e5631ac", "白色"), "#FFFFFF"),
    };

    private static readonly (char Code, string Label)[] FormatCodes =
    {
        ('l', XCL2.App.Services.Loc.T("Str_Legacy_dce4c8fddcb37f05", "粗体")), ('o', XCL2.App.Services.Loc.T("Str_Legacy_ead33238cf7458f7", "斜体")), ('n', XCL2.App.Services.Loc.T("Str_Legacy_e0d49bdcf9dc0391", "下划线")), ('m', XCL2.App.Services.Loc.T("Str_Legacy_672b4cc3bcbabeb2", "删除线")), ('r', XCL2.App.Services.Loc.T("Str_Common_Reset", "重置")),
    };

    private void BuildColorCodeSwatches()
    {
        foreach (var (code, name, hex) in ColorCodes)
        {
            var swatch = new Button
            {
                Width = 26, Height = 26, Margin = new Thickness(0, 0, 4, 4),
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!,
                ToolTip = $"§{code} {name}",
                Tag = $"&{code}"
            };
            swatch.Click += ColorSwatch_Click;
            ColorSwatchPanel.Children.Add(swatch);
        }
        foreach (var (code, label) in FormatCodes)
        {
            var btn = new Button
            {
                Content = label, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0),
                FontSize = 12, Tag = $"&{code}"
            };
            btn.Click += ColorSwatch_Click;
            FormatSwatchPanel.Children.Add(btn);
        }
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        var code = (string)((Button)sender).Tag;
        var caret = ColorCodeInputBox.CaretIndex;
        ColorCodeInputBox.Text = ColorCodeInputBox.Text.Insert(caret, code);
        ColorCodeInputBox.CaretIndex = caret + code.Length;
        ColorCodeInputBox.Focus();
    }

    private void ColorCodeInputBox_TextChanged(object sender, TextChangedEventArgs? e)
    {
        if (ColorCodePreviewText == null) return; // InitializeComponent 期间可能提前触发一次
        ColorCodePreviewText.Inlines.Clear();

        var text = ColorCodeInputBox.Text;
        var currentColor = "#FFFFFF";
        bool bold = false, italic = false, underline = false, strike = false;
        var buffer = new StringBuilder();

        void Flush()
        {
            if (buffer.Length == 0) return;
            var run = new System.Windows.Documents.Run(buffer.ToString())
            {
                Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(currentColor)!,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
            };
            System.Windows.Documents.Inline inline = run;
            if (underline || strike)
            {
                var decorations = new System.Windows.TextDecorationCollection();
                if (underline) decorations.Add(System.Windows.TextDecorations.Underline[0]);
                if (strike) decorations.Add(System.Windows.TextDecorations.Strikethrough[0]);
                run.TextDecorations = decorations;
            }
            ColorCodePreviewText.Inlines.Add(inline);
            buffer.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            // 玩家常用 & 代替真正的 § 符号书写(键盘打不出 §)，两种都认，跟游戏内插件
            // 常见的"用 & 写、显示时自动转成 §"的习惯一致。
            if ((text[i] == '&' || text[i] == '\u00A7') && i + 1 < text.Length)
            {
                var code = char.ToLowerInvariant(text[i + 1]);
                var colorMatch = ColorCodes.FirstOrDefault(c => c.Code == code);
                if (colorMatch != default)
                {
                    Flush();
                    currentColor = colorMatch.Hex;
                    bold = italic = underline = strike = false;
                    i++;
                    continue;
                }
                switch (code)
                {
                    case 'l': Flush(); bold = true; i++; continue;
                    case 'o': Flush(); italic = true; i++; continue;
                    case 'n': Flush(); underline = true; i++; continue;
                    case 'm': Flush(); strike = true; i++; continue;
                    case 'r': Flush(); currentColor = "#FFFFFF"; bold = italic = underline = strike = false; i++; continue;
                }
            }
            buffer.Append(text[i]);
        }
        Flush();
    }

    private void ColorCodeCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ColorCodeInputBox.Text); }
        catch { /* 剪贴板偶尔被其它程序占用导致写入失败，忽略即可，不影响编辑器本身使用 */ }
    }

    private void ColorCodeClear_Click(object sender, RoutedEventArgs e)
    {
        ColorCodeInputBox.Text = "";
    }

    // ============================================================
    // Tab 12：系统内存监视 / 一键释放
    // ============================================================

    private readonly DispatcherTimer _memMonTimer;

    private void UpdateMemoryMonitorActivity()
    {
        // InitializeComponent 内的初始 SelectionChanged 早于计时器赋值。
        if (_memMonTimer == null) return;
        if (!IsLoaded || !IsVisible || MemoryMonitorTab.IsSelected != true)
        {
            _memMonTimer.Stop();
            return;
        }
        if (_memMonTimer.IsEnabled) return;
        RefreshMemoryMonitor();
        _memMonTimer.Start();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);


    private void RefreshMemoryMonitor()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            MemMonStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_61af7538231af869", "获取系统内存信息失败。");
            return;
        }

        var totalGb = status.ullTotalPhys / 1024.0 / 1024 / 1024;
        var availGb = status.ullAvailPhys / 1024.0 / 1024 / 1024;
        var usedGb = totalGb - availGb;

        MemMonPercentText.Text = $"{status.dwMemoryLoad}%";
        MemMonBar.Value = status.dwMemoryLoad;
        MemMonDetailText.Text = XCL2.App.Services.Loc.F("Str_Legacy_7a3d5ca7f4ddb930", "已用 {0:F1} GB / 总共 {1:F1} GB，可用 {2:F1} GB。", (usedGb), (totalGb), (availGb));
    }

    private void MemMonRefresh_Click(object sender, RoutedEventArgs e) => RefreshMemoryMonitor();

    /// <summary>异步整理工作集，并重新采样当前可用内存。</summary>
    private async void MemMonTrim_Click(object sender, RoutedEventArgs e)
    {
        MemMonTrimBtn.IsEnabled = false;
        MemMonStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_77ce554fb686e584", "正在整理内存…");
        try
        {
            MemMonStatusText.Text = (await WorkingSetOptimizationService.RunAsync()).Summary;
            RefreshMemoryMonitor();
        }
        catch (Exception ex) { ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_31c2f5fe89dad95d", "内存优化未完成"), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_f201388fad5307ab", "XCL 内存优化错误")); }
        finally { MemMonTrimBtn.IsEnabled = true; }
    }

    // ============================================================
    // Tab 13：离线（正版无关）UUID 生成器
    // ============================================================

    /// <summary>按 Minecraft 离线模式的算法算出用户名对应的离线 UUID：
    /// MD5("OfflinePlayer:" + 用户名)，再按 UUID v3（基于名字的 UUID）规则改写
    /// 第 7 个字节的高 4 位为 0x3（版本号）、第 9 个字节的高 2 位为 0x8（变体标识）——
    /// 这两步跟官方离线模式服务端实际使用的算法完全一致，同一个用户名任何时候、
    /// 任何机器上算出来的结果都相同，纯本地计算不需要联网。</summary>
    private static Guid ComputeOfflineUuid(string username)
    {
        var bytes = Encoding.UTF8.GetBytes("OfflinePlayer:" + username);
        var hash = MD5.HashData(bytes);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        // .NET 的 Guid(byte[]) 构造函数对前 3 段是小端序，跟 Java UUID 的大端书写顺序不一致，
        // 这里手动按大端顺序拼十六进制字符串再解析，保证跟游戏内/Java 版算出来的结果一字不差。
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return Guid.Parse(hex);
    }

    private void OfflineUuidNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (OfflineUuidDashedText == null || OfflineUuidPlainText == null) return; // InitializeComponent 期间
            // TextBox 的 Text="Steve" 默认值会提前触发一次 TextChanged，此时同一 Tab 里排在后面的
            // 结果文本控件还没解析完（字段仍是 null），直接跳过，等构造函数里显式调用的那一次再处理。

        var name = OfflineUuidNameBox.Text;
        if (string.IsNullOrWhiteSpace(name))
        {
            OfflineUuidDashedText.Text = "";
            OfflineUuidPlainText.Text = "";
            return;
        }

        var uuid = ComputeOfflineUuid(name);
        OfflineUuidDashedText.Text = uuid.ToString("D");
        OfflineUuidPlainText.Text = uuid.ToString("N");
    }

    private void OfflineUuidCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(OfflineUuidDashedText.Text)) return;
        try { Clipboard.SetText(OfflineUuidDashedText.Text); }
        catch { /* 剪贴板偶尔被其它程序占用导致写入失败，忽略即可 */ }
    }

    // ============================================================
    // Tab 14：JVM 参数生成器
    // ============================================================

    /// <summary>按内存/核数/版本三个维度拼一套 G1GC 调优参数（Aikar's Flags 的简化版，
    /// 这套参数是社区多年验证过的通用最佳实践，不是本项目自己发明的数值）。
    /// 内存低于 4G 时 G1GC 的分代/停顿调优反而不划算（新生代空间太小，参数越多开销越大），
    /// 所以 &lt;4G 只给最基础的 -Xms/-Xmx + 默认回收器，不堆砌一堆对小内存没意义的参数。</summary>
    private void JvmGenOption_Changed(object sender, SelectionChangedEventArgs e) => RefreshJvmArgs();

    private void RefreshJvmArgs()
    {
        if (JvmResultText == null) return; // InitializeComponent 期间 ComboBox 的 IsSelected="True" 会提前触发一次
                                            // SelectionChanged，此时后面的控件可能还没解析完，直接跳过等构造函数
                                            // 里显式调用的那一次。
        if (JvmMemCombo?.SelectedItem is not ComboBoxItem memItem) return;
        if (JvmCoreCombo?.SelectedItem is not ComboBoxItem coreItem) return;
        if (JvmVersionCombo?.SelectedItem is not ComboBoxItem verItem) return;

        var mem = int.Parse((string)memItem.Tag);
        var cores = int.Parse((string)coreItem.Tag);
        var modern = (string)verItem.Tag == "modern";

        var xms = Math.Max(1, mem / 2);
        var sb = new StringBuilder();
        sb.Append($"-Xms{xms}G -Xmx{mem}G ");

        if (mem < 4)
        {
            // 内存太小，G1GC 一堆分代参数反而添乱，只给最基本的堆大小设置。
            sb.Append("-XX:+UseSerialGC");
        }
        else
        {
            sb.Append("-XX:+UseG1GC -XX:+ParallelRefProcEnabled -XX:MaxGCPauseMillis=200 ");
            sb.Append("-XX:+UnlockExperimentalVMOptions -XX:+DisableExplicitGC -XX:+AlwaysPreTouch ");
            sb.Append("-XX:G1NewSizePercent=30 -XX:G1MaxNewSizePercent=40 -XX:G1HeapRegionSize=8M ");
            sb.Append("-XX:G1ReservePercent=20 -XX:G1HeapWastePercent=5 -XX:G1MixedGCCountTarget=4 ");
            sb.Append("-XX:InitiatingHeapOccupancyPercent=15 -XX:G1MixedGCLiveThresholdPercent=90 ");
            sb.Append("-XX:G1RSetUpdatingPauseTimePercent=5 -XX:SurvivorRatio=32 ");
            sb.Append("-XX:+PerfDisableSharedMem -XX:MaxTenuringThreshold=1 ");
            sb.Append($"-XX:ParallelGCThreads={Math.Max(2, cores)} ");
            if (modern) sb.Append("-XX:+UseStringDeduplication");
        }

        JvmResultText.Text = sb.ToString().Trim();
    }

    private void JvmGenCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(JvmResultText.Text)) return;
        try { Clipboard.SetText(JvmResultText.Text); }
        catch { /* 剪贴板偶尔被其它程序占用导致写入失败，忽略即可 */ }
    }

    // ============================================================
    // Tab 15：资源包完整性校验
    // ============================================================

    private void RpVerifyBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_2980cd1d1eb9a5cf", "资源包 (*.zip)|*.zip"), Title = XCL2.App.Services.Loc.T("Str_Legacy_7ccf66cc4069bd8d", "选择资源包文件") };
        if (dlg.ShowDialog() != true) return;

        RpVerifyFileText.Text = Path.GetFileName(dlg.FileName);
        RpVerifyFormatText.Text = XCL2.App.Services.Loc.T("Str_Legacy_0f8cd86f6906f7c2", "读取中…");
        RpVerifySha1Text.Text = XCL2.App.Services.Loc.T("Str_Legacy_5b90dadf5d7b1e51", "计算中…");
        RpVerifyResultText.Text = "";

        try
        {
            using var fs = File.OpenRead(dlg.FileName);
            using var sha1 = SHA1.Create();
            var hashBytes = sha1.ComputeHash(fs);
            var hash = Convert.ToHexString(hashBytes).ToLowerInvariant();
            RpVerifySha1Text.Text = hash;

            RpVerifyFormatText.Text = ReadPackFormat(dlg.FileName) ?? XCL2.App.Services.Loc.T("Str_Legacy_0af60c3894a8649f", "未在包内找到 pack.mcmeta，或 pack_format 字段缺失");
        }
        catch (Exception ex)
        {
            RpVerifySha1Text.Text = XCL2.App.Services.Loc.T("Str_Legacy_8f5b46cdd75efac8", "计算失败");
            RpVerifyResultText.Text = XCL2.App.Services.Loc.F("Str_Legacy_b1bc9eceb9c5601b", "读取文件失败：{0}", (ex.Message));
            return;
        }

        RpVerifyExpectedBox_TextChanged(this, null!);
    }

    /// <summary>从资源包 zip 里读出 pack.mcmeta 的 pack_format 字段，只做最基础的字符串定位，
    /// 不引入完整 JSON 解析库——pack.mcmeta 结构很简单，够用了，也避免该纯本地小工具
    /// 依赖额外的包。</summary>
    private static string? ReadPackFormat(string zipPath)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var entry = archive.GetEntry("pack.mcmeta");
        if (entry == null) return null;

        using var reader = new StreamReader(entry.Open());
        var json = reader.ReadToEnd();
        var idx = json.IndexOf("\"pack_format\"", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var colonIdx = json.IndexOf(':', idx);
        if (colonIdx < 0) return null;

        var numStart = colonIdx + 1;
        while (numStart < json.Length && !char.IsDigit(json[numStart])) numStart++;
        var numEnd = numStart;
        while (numEnd < json.Length && char.IsDigit(json[numEnd])) numEnd++;

        return numEnd > numStart ? json.Substring(numStart, numEnd - numStart) : null;
    }

    private void RpVerifyExpectedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var expected = RpVerifyExpectedBox.Text.Trim().ToLowerInvariant();
        var actual = RpVerifySha1Text.Text;

        if (string.IsNullOrEmpty(expected) || actual == "--" || actual == "计算中…" || actual == "计算失败")
        {
            RpVerifyResultText.Text = "";
            RpVerifyResultText.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
            return;
        }

        if (expected == actual)
        {
            RpVerifyResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_f9b629896d323640", "✔ 校验通过：文件内容跟期望的 SHA1 一致，没有损坏或被改动。");
            RpVerifyResultText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessTextBrush");
        }
        else
        {
            RpVerifyResultText.Text = XCL2.App.Services.Loc.T("Str_Legacy_74d6ec2bcb0dca6e", "✘ 校验不一致：文件内容跟期望的 SHA1 对不上，可能下载不完整或被改动过，建议重新下载。");
            RpVerifyResultText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }
    }

    // ============================================================
    // Tab 16：快捷键速查表
    // ============================================================

    private static readonly (string Category, string Key, string Desc)[] KeyRefData =
    {
        (XCL2.App.Services.Loc.T("Str_Legacy_107a3dee7b46ec5d", "移动"), "W / A / S / D", XCL2.App.Services.Loc.T("Str_Legacy_4e6445b8a41c0353", "前 / 左 / 后 / 右移动")),
        (XCL2.App.Services.Loc.T("Str_Legacy_107a3dee7b46ec5d", "移动"), XCL2.App.Services.Loc.T("Str_Legacy_7cacef84894a43a6", "空格"), XCL2.App.Services.Loc.T("Str_Legacy_7365cbcab7e8c7b9", "跳跃 / 飞行上升（创造/旁观模式）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_107a3dee7b46ec5d", "移动"), XCL2.App.Services.Loc.T("Str_Legacy_8116d691abb5be6e", "Shift（按住）"), XCL2.App.Services.Loc.T("Str_Legacy_364fb24fee2f60b0", "潜行 / 飞行下降（创造/旁观模式）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_107a3dee7b46ec5d", "移动"), XCL2.App.Services.Loc.T("Str_Legacy_89dfe762d1e86f54", "Ctrl（按住）+ W"), XCL2.App.Services.Loc.T("Str_Legacy_f46946fccd3675a3", "疾跑")),
        (XCL2.App.Services.Loc.T("Str_Legacy_107a3dee7b46ec5d", "移动"), XCL2.App.Services.Loc.T("Str_Legacy_d471584e734c0e4b", "双击空格"), XCL2.App.Services.Loc.T("Str_Legacy_b22595d5978669bb", "切换飞行状态（创造/旁观模式）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_c2ff19302daabd43", "交互"), XCL2.App.Services.Loc.T("Str_Legacy_0c69bc51521e5ff2", "鼠标左键"), XCL2.App.Services.Loc.T("Str_Legacy_8e778899da2694f6", "攻击 / 挖掘")),
        (XCL2.App.Services.Loc.T("Str_Legacy_c2ff19302daabd43", "交互"), XCL2.App.Services.Loc.T("Str_AiPermission_MouseRightClick", "鼠标右键"), XCL2.App.Services.Loc.T("Str_Legacy_87b7ca9d6ea49dbd", "使用物品 / 放置方块 / 交互")),
        (XCL2.App.Services.Loc.T("Str_Legacy_c2ff19302daabd43", "交互"), XCL2.App.Services.Loc.T("Str_Legacy_de545e0e54c006c0", "鼠标中键"), XCL2.App.Services.Loc.T("Str_Legacy_bd5b38ba36b6cb12", "选取方块（创造模式）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_c2ff19302daabd43", "交互"), "Q", XCL2.App.Services.Loc.T("Str_Legacy_0dc31e2bcd85a232", "丢弃手中物品（Ctrl+Q 丢弃整组）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_2b4cba986ba47cba", "界面"), "E", XCL2.App.Services.Loc.T("Str_Legacy_3dbbbf0ad654aad7", "打开/关闭物品栏")),
        (XCL2.App.Services.Loc.T("Str_Legacy_2b4cba986ba47cba", "界面"), "T", XCL2.App.Services.Loc.T("Str_Legacy_16b865a910a5c063", "打开聊天栏")),
        (XCL2.App.Services.Loc.T("Str_Legacy_2b4cba986ba47cba", "界面"), "/", XCL2.App.Services.Loc.T("Str_Legacy_5a350b1fcb49b0a1", "打开聊天栏并自动填入 \"/\"（输入指令）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_2b4cba986ba47cba", "界面"), "Tab", XCL2.App.Services.Loc.T("Str_Legacy_4d3335d386e20ab0", "玩家列表（多人游戏）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_2b4cba986ba47cba", "界面"), "F1", XCL2.App.Services.Loc.T("Str_Legacy_8246e36df00b69d4", "隐藏/显示界面（截图常用）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_601bfef7a415ec47", "调试"), "F3", XCL2.App.Services.Loc.T("Str_Legacy_3018bd78eed8f769", "调试信息面板（坐标/朝向/FPS等）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_601bfef7a415ec47", "调试"), "F3 + C", XCL2.App.Services.Loc.T("Str_Legacy_69f6a85b28e94a0a", "复制当前坐标对应的 /tp 指令")),
        (XCL2.App.Services.Loc.T("Str_Legacy_601bfef7a415ec47", "调试"), "F3 + A", XCL2.App.Services.Loc.T("Str_Legacy_03d885da2b855807", "重新加载所有区块")),
        (XCL2.App.Services.Loc.T("Str_Legacy_601bfef7a415ec47", "调试"), "F3 + T", XCL2.App.Services.Loc.T("Str_Legacy_d7225eaf3b2eff25", "重新加载材质包")),
        (XCL2.App.Services.Loc.T("Str_Legacy_601bfef7a415ec47", "调试"), "F3 + G", XCL2.App.Services.Loc.T("Str_Legacy_4c1d4ffdcc60fb21", "显示/隐藏区块边界线")),
        (XCL2.App.Services.Loc.T("Str_Legacy_ccd7df3c205a2557", "截图/录制"), "F2", XCL2.App.Services.Loc.T("Str_Legacy_9ea2acf14f23e67f", "截图（保存到 screenshots 文件夹）")),
        (XCL2.App.Services.Loc.T("Str_Legacy_ccd7df3c205a2557", "截图/录制"), "F5", XCL2.App.Services.Loc.T("Str_Legacy_f52e07dcd0dde171", "切换视角（第一/第三人称）")),
        (XCL2.App.Services.Loc.T("Str_Ui_Creative", "创造模式"), XCL2.App.Services.Loc.T("Str_Legacy_538e59c43ed85d32", "双击 E 后选中物品栏空位"), XCL2.App.Services.Loc.T("Str_Legacy_d4fe9dd2adff1f4f", "创造模式物品栏直接搜索/拖拽取物品")),
        (XCL2.App.Services.Loc.T("Str_Ui_Creative", "创造模式"), XCL2.App.Services.Loc.T("Str_Legacy_770c8bb864c5ef07", "T 后输入指令"), XCL2.App.Services.Loc.T("Str_Legacy_0118c6c52188c1a1", "常用：/gamemode、/tp、/give、/time set")),
    };

    private void BuildKeyRefList()
    {
        KeyRefList.Items.Clear();
        string? lastCategory = null;
        foreach (var (category, key, desc) in KeyRefData)
        {
            if (category != lastCategory)
            {
                KeyRefList.Items.Add(new TextBlock
                {
                    Text = category,
                    FontWeight = FontWeights.Bold,
                    FontSize = 13,
                    Margin = new Thickness(0, lastCategory == null ? 0 : 14, 0, 4)
                });
                lastCategory = category;
            }

            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyBadge = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("SideBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            keyBadge.Child = new TextBlock { Text = key, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12 };
            Grid.SetColumn(keyBadge, 0);
            row.Children.Add(keyBadge);

            var descText = new TextBlock
            {
                Text = desc,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(descText, 1);
            row.Children.Add(descText);

            KeyRefList.Items.Add(row);
        }
    }

    // ============================================================
    // Tab 17：随机种子生成器
    // ============================================================

    private static readonly Random _seedRandom = new();
    private static readonly Random _doNotClickRandom = new();

    private const string DoNotClickVideoA = "https://www.bilibili.com/video/BV12rMQ6yEP2";
    private const string DoNotClickVideoB = "https://www.bilibili.com/video/BV1GJ411x7h7";
    private const string DoNotClickVideoC = "https://www.bilibili.com/video/BV1XUoEBDEek";
    private const string SeedStringChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private void SeedTypeRadio_Changed(object sender, RoutedEventArgs e) { /* 只影响下一次点「生成种子」的结果，这里不用做任何事 */ }

    private void SeedGen_Click(object sender, RoutedEventArgs e)
    {
        if (SeedNumericRadio.IsChecked == true)
        {
            // Minecraft 的世界种子内部是 64 位长整型，这里在 long 的完整范围内取随机值，
            // 跟游戏内"留空随机生成"时实际用到的种子范围一致。
            var buffer = new byte[8];
            System.Security.Cryptography.RandomNumberGenerator.Fill(buffer);
            var seed = BitConverter.ToInt64(buffer, 0);
            SeedResultText.Text = seed.ToString();
        }
        else
        {
            var sb = new StringBuilder();
            for (var i = 0; i < 12; i++)
                sb.Append(SeedStringChars[_seedRandom.Next(SeedStringChars.Length)]);
            SeedResultText.Text = sb.ToString();
        }
    }

    private void SeedCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(SeedResultText.Text) || SeedResultText.Text.StartsWith("点下面")) return;
        try { Clipboard.SetText(SeedResultText.Text); }
        catch { /* 剪贴板偶尔被其它程序占用导致写入失败，忽略即可 */ }
    }

    // ============================================================
    // 百宝箱右下角：“千万别点那按钮”
    // ============================================================

    private async void DoNotClickButton_Click(object sender, RoutedEventArgs e)
    {
        var choice = MessageBoxDialog.ShowDangerFourChoice(
            XCL2.App.Services.Loc.T("Str_Legacy_7cc9bc5d972932ab", "警告：该按钮可能会触发一些不可预料的 Bug。\n\n如果真的发生了奇怪的问题，不用向作者提供反馈。"),
            XCL2.App.Services.Loc.T("Str_Legacy_f9919eeeca124cf8", "千万别点"));

        switch (choice)
        {
            case XclDangerFourChoiceResult.Cancel:
                // 取消：严格什么都不做。
                return;

            case XclDangerFourChoiceResult.Confirm1:
                // 第一个“确定”：10% -> BV12rMQ6yEP2；90% -> BV1GJ411x7h7。
                await OpenDoNotClickUrlAsync(_doNotClickRandom.Next(100) < 10 ? DoNotClickVideoA : DoNotClickVideoB);
                return;

            case XclDangerFourChoiceResult.Confirm2:
                // 第二个“确定”：20% -> BV1GJ411x7h7；70% -> BV12rMQ6yEP2；10% -> BV1XUoEBDEek。
                var roll = _doNotClickRandom.Next(100);
                await OpenDoNotClickUrlAsync(roll < 20 ? DoNotClickVideoB : roll < 90 ? DoNotClickVideoA : DoNotClickVideoC);
                return;

            case XclDangerFourChoiceResult.Confirm3:
                // 红色“确定”：不再固定跳视频，而是无视当前日期，随机启用一个正常只会在
                // 4 月 1 日出现的彩蛋。状态仅保存在本次启动器进程中，重启后自动消失；
                // 小白旗/F1 和10秒后的提醒中心消息沿用正式愚人节逻辑，不创建原生恢复弹窗。
                AprilFoolsService.ActivateRandomSessionEffect();
                return;
        }
    }

    private static async Task OpenDoNotClickUrlAsync(string url)
    {
        try
        {
            var destination = await EasterEggVideoLink.ResolveAsync(url);
            XCL2.App.Services.ExternalLinkService.OpenInBrowser(destination);
        }
        catch
        {
            // 这是彩蛋入口；没有默认浏览器等极端环境下静默失败，不影响百宝箱其它功能。
        }
    }

}

/// <summary>用 Windows 资源管理器打开一个文件夹，多处 Tab（文件下载/加载器下载）
/// 的"打开文件夹"按钮共用，避免每个按钮各自写一遍 Process.Start。</summary>
internal static class FolderOpenHelper
{
    public static void Open(string dir)
    {
        try
        {
            ShellLocationService.OpenDirectory(dir);
        }
        catch
        {
            // 极端情况下打不开资源管理器（比如目录被删了）不应该抛异常打断用户操作，
            // 静默失败即可——用户能直接看到状态文字里已经显示的完整路径，自己手动导航过去。
        }
    }

}
