using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>基岩版页面按需打开的市场。查询随页面取消；已入队的下载独立继续。</summary>
public partial class BedrockMarketplacePage : UserControl
{
    private readonly Action _onBack;
    private readonly BedrockMarketplaceService _service = new();
    private readonly CancellationTokenSource _pageLifetime = new();
    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _filesCancellation;
    private int _searchGeneration;
    private int _filesGeneration;
    private bool _started;
    private bool _disposed;
    private bool _searching;
    private bool _loadingFiles;
    private bool _updatingFilters;
    private BedrockMarketSearchOptions _searchOptions = new();
    private IReadOnlyList<BedrockMarketFile> _loadedFiles = Array.Empty<BedrockMarketFile>();
    private IReadOnlyList<BedrockMarketPublicationPage> _publicationPages = Array.Empty<BedrockMarketPublicationPage>();
    private bool _hasSelectedProject;
    private int _page = 1;
    private int _totalPages = 1;
    private string? _lastSaveDirectory;

    public BedrockMarketplacePage(string entryContext, Action onBack)
    {
        _onBack = onBack;
        InitializeComponent();
        MarketViewport.SizeChanged += (_, _) => ArrangeMarketPanes();
        FileFiltersExpander.Expanded += (_, _) => ArrangeMarketPanes();
        FileFiltersExpander.Collapsed += (_, _) => ArrangeMarketPanes();
        Loaded += (_, _) => ArrangeMarketPanes();
        EntryContextText.Text = XCL2.App.Services.Loc.F("Str_Legacy_850e4c727d5a400a", "从基岩版{0}进入 · 社区资源", (entryContext));
        CommandBindings.Add(new CommandBinding(NavigationCommands.BrowseBack,
            (_, e) => { e.Handled = true; ReturnToBedrock(); },
            (_, e) => { e.CanExecute = !_disposed; e.Handled = true; }));
        InputBindings.Add(new KeyBinding(NavigationCommands.BrowseBack, new KeyGesture(Key.Left, ModifierKeys.Alt)));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find,
            (_, e) => { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, new KeyGesture(Key.F, ModifierKeys.Control)));
        PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.XButton1) return;
            e.Handled = true;
            ReturnToBedrock();
        };
        Loaded += OnLoaded;
        Unloaded += (_, _) => DisposePage();
    }

    private void ArrangeMarketPanes()
    {
        bool narrow = MarketViewport.ActualWidth < 600;
        var columns = MarketPanes.ColumnDefinitions;
        columns[0].Width = new GridLength(narrow ? 1 : 11, GridUnitType.Star);
        columns[1].Width = new GridLength(narrow ? 0 : 16);
        columns[2].Width = narrow ? new GridLength(0) : new GridLength(12, GridUnitType.Star);
        Grid.SetColumn(DetailPane, narrow ? 0 : 2);
        Grid.SetRow(DetailPane, narrow ? 1 : 0);
        MarketPanes.RowDefinitions[0].Height = narrow ? new GridLength(320) : new GridLength(1, GridUnitType.Star);
        MarketPanes.RowDefinitions[1].Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        DetailPane.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(0);
        MarketBody.MinHeight = (narrow ? 920 : 570) + (FileFiltersExpander.IsExpanded ? 140 : 0);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_started || _disposed) return;
        _started = true;
        SearchBox.Focus();
        RefreshSearchClearButton();
        ApplyFileFilters();
        await LoadProjectsAsync(ReadSearchOptions("", 1));
    }

    private void ReturnToBedrock()
    {
        if (_disposed) return;
        DisposePage();
        _onBack();
    }

    private void DisposePage()
    {
        if (_disposed) return;
        _disposed = true;
        _searchGeneration++;
        _filesGeneration++;
        CancelAndDispose(ref _searchCancellation);
        CancelAndDispose(ref _filesCancellation);
        _pageLifetime.Cancel();
        _pageLifetime.Dispose();
        _service.Dispose();
    }

    private static void CancelAndDispose(ref CancellationTokenSource? source)
    {
        var old = source;
        source = null;
        old?.Cancel();
        old?.Dispose();
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
        => await LoadProjectsAsync(ReadSearchOptions(SearchBox.Text.Trim(), 1));

    private async void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
        await LoadProjectsAsync(ReadSearchOptions("", 1));
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_started && !_disposed) RefreshSearchClearButton();
    }

    private void RefreshSearchClearButton()
    {
        // 模板可在无搜索词时隐藏清空按钮；不依赖可选装饰元素的生成字段。
        if (FindName("SearchClearButton") is Button clear)
            clear.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) SearchBox.Clear();
        await LoadProjectsAsync(ReadSearchOptions(SearchBox.Text.Trim(), 1));
    }

    private async void ProjectFilters_Changed(object sender, RoutedEventArgs e)
    {
        if (!_started || _disposed || _updatingFilters) return;
        await LoadProjectsAsync(ReadSearchOptions(SearchBox.Text.Trim(), 1));
    }

    private async void ResetProjectFilters_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        _updatingFilters = true;
        try
        {
            CategoryFilter.SelectedIndex = 0;
            StatusFilter.SelectedIndex = 0;
            ProjectSortFilter.SelectedIndex = 0;
            FuzzySearchFilter.IsChecked = false;
        }
        finally { _updatingFilters = false; }
        await LoadProjectsAsync(ReadSearchOptions(SearchBox.Text.Trim(), 1));
    }

    private BedrockMarketSearchOptions ReadSearchOptions(string query, int page) => new()
    {
        Query = query,
        Page = page,
        Category = int.TryParse(SelectedTag(CategoryFilter), out var category) ? category : 0,
        Status = int.TryParse(SelectedTag(StatusFilter), out var status) ? status : 0,
        Sort = Enum.TryParse<BedrockMarketSort>(SelectedTag(ProjectSortFilter), out var sort) ? sort : BedrockMarketSort.Default,
        FuzzySearch = FuzzySearchFilter.IsChecked == true
    };

    private BedrockMarketSearchOptions SearchPage(int page) => new()
    {
        Query = _searchOptions.Query,
        Page = page,
        Category = _searchOptions.Category,
        Status = _searchOptions.Status,
        Sort = _searchOptions.Sort,
        FuzzySearch = _searchOptions.FuzzySearch
    };

    private static string SelectedTag(ComboBox control)
        => (control.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";

    private void FileFilters_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_started || _disposed || _updatingFilters) return;
        ApplyFileFilters();
    }

    private void FileVersionFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_started || _disposed || _updatingFilters) return;
        ApplyFileFilters();
    }

    private void ResetFileFilters_Click(object sender, RoutedEventArgs e)
    {
        _updatingFilters = true;
        try
        {
            SourceFilter.SelectedIndex = 0;
            FileTypeFilter.SelectedIndex = 0;
            FileSortFilter.SelectedIndex = 0;
            GameVersionFilter.Clear();
        }
        finally { _updatingFilters = false; }
        ApplyFileFilters();
    }

    private void ApplyFileFilters()
    {
        var selectedUrl = (FileList.SelectedItem as BedrockMarketFile)?.DownloadUrl;
        var filtered = BedrockMarketFileFilter.Apply(_loadedFiles, SelectedTag(SourceFilter),
            SelectedTag(FileTypeFilter), GameVersionFilter.Text, SelectedTag(FileSortFilter));
        FileList.ItemsSource = filtered;
        FileList.SelectedItem = selectedUrl == null ? null
            : filtered.FirstOrDefault(file => file.DownloadUrl == selectedUrl);
        FileFilterStatusText.Text = !_hasSelectedProject ? XCL2.App.Services.Loc.T("Str_Legacy_8f3a0063a467633b", "选择资源后，可筛选已加载的文件")
            : _loadingFiles ? XCL2.App.Services.Loc.T("Str_Legacy_974a09df9351b146", "正在加载文件…")
            : XCL2.App.Services.Loc.F("Str_Legacy_75d8a723f1f2c08f", "已加载文件：显示 {0} / {1} 个{2}", (filtered.Count), (_loadedFiles.Count), ((GameVersionFilter.Text.Trim().Length > 0 ? " · 仅匹配作者已标注的游戏版本" : "")));
        FileEmptyState.Visibility = _hasSelectedProject && !_loadingFiles && filtered.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Previous_Click(object sender, RoutedEventArgs e)
    {
        if (!_searching && _page > 1) await LoadProjectsAsync(SearchPage(_page - 1));
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (!_searching && _page < _totalPages) await LoadProjectsAsync(SearchPage(_page + 1));
    }

    private void CancelLoading_Click(object sender, RoutedEventArgs e)
    {
        _searchCancellation?.Cancel();
        _filesCancellation?.Cancel();
    }

    private async Task LoadProjectsAsync(BedrockMarketSearchOptions options)
    {
        if (_disposed) return;
        CancelAndDispose(ref _searchCancellation);
        CancelAndDispose(ref _filesCancellation);
        var generation = ++_searchGeneration;
        ++_filesGeneration;
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        var ct = cancellation.Token;
        _searchOptions = options;
        var query = options.Query;
        var page = options.Page;
        _searching = true;
        _loadingFiles = false;
        _page = page;
        _totalPages = page;
        ProjectList.ItemsSource = null;
        ProjectEmptyState.Visibility = Visibility.Collapsed;
        ResetProjectDetails();
        SearchStatusText.Text = string.IsNullOrWhiteSpace(query) ? XCL2.App.Services.Loc.T("Str_Legacy_43eeac4b4da56cac", "正在加载基岩版资源…") : XCL2.App.Services.Loc.F("Str_Legacy_850464d63d9b7646", "正在搜索“{0}”…", (query));
        PageText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c57ebd3df2d6db8e", "第 {0} 页", (page));
        RefreshLoadingState();

        try
        {
            var result = await _service.SearchAsync(options, ct);
            if (_disposed || generation != _searchGeneration) return;
            ct.ThrowIfCancellationRequested();
            _page = Math.Max(1, result.Page);
            _totalPages = Math.Max(1, result.TotalPages);
            ProjectList.ItemsSource = result.Projects;
            ProjectEmptyState.Visibility = result.Projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SearchStatusText.Text = result.Projects.Count == 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_6063676f21c147fa", "没有找到符合搜索与筛选条件的基岩版资源。")
                : XCL2.App.Services.Loc.F("Str_Legacy_c03b16b3121afc60", "本页 {0} 项 · 筛选结果共 {1} 项", (result.Projects.Count), (result.TotalCount));
            PageText.Text = $"{_page} / {_totalPages}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_disposed && generation == _searchGeneration) SearchStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_035859f42298d8bc", "已取消加载，可重新搜索。");
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _searchGeneration) return;
            SearchStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_7f519020b65ede67", "加载失败：{0} 可点击搜索重试。", (ex.Message));
            LauncherLogService.AppendLine("[基岩版市场] 查询失败：" + ex.Message);
        }
        finally
        {
            if (!_disposed && generation == _searchGeneration)
            {
                _searching = false;
                RefreshLoadingState();
            }
            if (ReferenceEquals(_searchCancellation, cancellation)) _searchCancellation = null;
            cancellation.Dispose();
        }
    }

    private void ResetProjectDetails()
    {
        _hasSelectedProject = false;
        SelectionHint.Visibility = Visibility.Visible;
        SelectedProjectDetails.Visibility = Visibility.Collapsed;
        _loadedFiles = Array.Empty<BedrockMarketFile>();
        _publicationPages = Array.Empty<BedrockMarketPublicationPage>();
        ProjectHeaderPanel.DataContext = null;
        ApplyFileFilters();
        ProjectNameText.Text = XCL2.App.Services.Loc.T("Str_Legacy_37bc9a7351966b88", "选择一个资源");
        ProjectSummaryText.Text = XCL2.App.Services.Loc.T("Str_Legacy_d8775624793b444f", "选择左侧项目后，可查看可下载的版本和文件。");
        FileNoticeText.Text = "";
        FileSizeText.Text = "";
        DownloadStatusText.Text = "";
        DownloadButton.IsEnabled = false;
        RetryFilesButton.Visibility = Visibility.Collapsed;
        RefreshPublicationPageButton();
        OpenEncyclopediaPageButton.IsEnabled = false;
    }

    private async void ProjectPublicationPage_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_disposed || sender is not Button button || button.DataContext is not BedrockMarketProject project ||
            !project.CanOpenPublicationPage) return;
        var generation = _searchGeneration;
        var unavailable = false;
        // Keep state on the item so recycled controls cannot enable a second open action.
        project.SetPublicationPageState(resolving: true);
        try
        {
            var pages = await _service.GetPublicationPagesAsync(project, _pageLifetime.Token);
            if (_disposed || generation != _searchGeneration) return;
            var page = pages.FirstOrDefault();
            if (page == null)
            {
                unavailable = true;
                ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_7ef8b012af0f79fa", "此资源未提供可识别的发布页面，可在资源详情中打开百科页面查看其他来源。"));
                return;
            }
            ExternalLinkService.Open(page.Url);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex)
        {
            if (!_disposed && generation == _searchGeneration) ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_813ad41b9a3c2155", "无法读取发布页面：{0}", (ex.Message)));
        }
        finally
        {
            project.SetPublicationPageState(resolving: false, unavailable: unavailable);
        }
    }

    private void RefreshPublicationPageButton()
    {
        var file = FileList.SelectedItem as BedrockMarketFile;
        var release = file == null ? "" : BedrockMarketplaceParser.PublicationPageUrl(file.ReleasePageUrl, file.Source);
        var page = _publicationPages.FirstOrDefault(value => value.Source == file?.Source) ?? _publicationPages.FirstOrDefault();
        var url = release.Length > 0 ? release : page?.Url;
        OpenPublicationPageButton.Tag = url;
        OpenPublicationPageButton.IsEnabled = ExternalLinkService.TryGetWebUri(url, out _);
        OpenPublicationPageButton.Content = XCL2.App.Services.Loc.T("Str_Legacy_368ea7578af71384", "打开发布页面");
        OpenPublicationPageButton.ToolTip = release.Length > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_51357501c82ae33d", "在浏览器中打开所选版本的发布网页：{0}", (release))
            : page == null ? XCL2.App.Services.Loc.T("Str_Legacy_5d44c5ce805b1255", "此资源尚未提供可识别的发布网页。") : XCL2.App.Services.Loc.F("Str_Legacy_62620a76b1d7e2da", "在浏览器中打开 {0} 项目网页：{1}", (page.Source), (page.Url));
        PublicationPageStatusText.Text = !_hasSelectedProject ? ""
            : release.Length > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_efaae689a250f72e", "所选版本的发布页 · {0}", (file!.Source))
            : page != null ? XCL2.App.Services.Loc.F("Str_Legacy_4888eb0ed9bb0593", "{0} 项目发布页", (page.Source))
            : _loadingFiles ? XCL2.App.Services.Loc.T("Str_Legacy_0347a50e20900d37", "正在查找发布页面…") : XCL2.App.Services.Loc.T("Str_Legacy_38ffa5b2a1e17960", "未提供可识别的发布页面，可查看百科中的其他来源。");
    }

    private void OpenPublicationPage_Click(object sender, RoutedEventArgs e)
    {
        if (!_disposed && OpenPublicationPageButton.IsEnabled && OpenPublicationPageButton.Tag is string url)
            ExternalLinkService.Open(url);
    }

    private void OpenEncyclopediaPage_Click(object sender, RoutedEventArgs e)
    {
        if (!_disposed && ProjectHeaderPanel.DataContext is BedrockMarketProject project &&
            ExternalLinkService.TryGetWebUri(project.PageUrl, out _)) ExternalLinkService.Open(project.PageUrl);
    }

    private async void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProjectList.SelectedItem is BedrockMarketProject project) await LoadFilesAsync(project);
    }

    private async void RetryFiles_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectList.SelectedItem is BedrockMarketProject project) await LoadFilesAsync(project);
    }

    private async Task LoadFilesAsync(BedrockMarketProject project)
    {
        if (_disposed) return;
        CancelAndDispose(ref _filesCancellation);
        var generation = ++_filesGeneration;
        var cancellation = new CancellationTokenSource();
        _filesCancellation = cancellation;
        var ct = cancellation.Token;
        _loadingFiles = true;
        _hasSelectedProject = true;
        SelectionHint.Visibility = Visibility.Collapsed;
        SelectedProjectDetails.Visibility = Visibility.Visible;
        _loadedFiles = Array.Empty<BedrockMarketFile>();
        _publicationPages = Array.Empty<BedrockMarketPublicationPage>();
        ProjectHeaderPanel.DataContext = project;
        OpenEncyclopediaPageButton.IsEnabled = ExternalLinkService.TryGetWebUri(project.PageUrl, out _);
        ApplyFileFilters();
        ProjectNameText.Text = project.Name;
        ProjectSummaryText.Text = string.IsNullOrWhiteSpace(project.Summary)
            ? project.EnglishName : project.Summary;
        FileNoticeText.Text = XCL2.App.Services.Loc.T("Str_Legacy_5f7e7e3bc51b7c7d", "正在查找可下载的版本与文件…");
        FileSizeText.Text = "";
        DownloadStatusText.Text = "";
        DownloadButton.IsEnabled = false;
        RetryFilesButton.Visibility = Visibility.Collapsed;
        RefreshLoadingState();
        RefreshPublicationPageButton();

        try
        {
            var publicationPages = await _service.GetPublicationPagesAsync(project, ct);
            if (_disposed || generation != _filesGeneration) return;
            ct.ThrowIfCancellationRequested();
            _publicationPages = publicationPages;
            project.SetPublicationPageState(project.IsResolvingPublicationPage, publicationPages.Count == 0);
            RefreshPublicationPageButton();
            var result = await _service.GetFilesAsync(project, ct);
            if (_disposed || generation != _filesGeneration) return;
            ct.ThrowIfCancellationRequested();
            _loadedFiles = result.Files;
            FileNoticeText.Text = !string.IsNullOrWhiteSpace(result.Notice) ? result.Notice
                : result.Files.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_07e12e8fe92788b7", "该项目暂时没有可直接下载的公开包文件。")
                : XCL2.App.Services.Loc.F("Str_Legacy_a3161d1a533d2aed", "找到 {0} 个文件，选择需要的版本。", (result.Files.Count));
            RetryFilesButton.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_disposed && generation == _filesGeneration)
            {
                FileNoticeText.Text = XCL2.App.Services.Loc.T("Str_Legacy_99fae06c2f10e774", "已取消文件加载。");
                RetryFilesButton.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _filesGeneration) return;
            FileNoticeText.Text = XCL2.App.Services.Loc.F("Str_Legacy_6bf65f5af3bf4786", "文件加载失败：{0}", (ex.Message));
            RetryFilesButton.Visibility = Visibility.Visible;
            LauncherLogService.AppendLine("[基岩版市场] 文件查询失败：" + ex.Message);
        }
        finally
        {
            if (!_disposed && generation == _filesGeneration)
            {
                _loadingFiles = false;
                ApplyFileFilters();
                RefreshLoadingState();
                RefreshPublicationPageButton();
            }
            if (ReferenceEquals(_filesCancellation, cancellation)) _filesCancellation = null;
            cancellation.Dispose();
        }
    }

    private void RefreshLoadingState()
    {
        var busy = _searching || _loadingFiles;
        LoadingProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelLoadingButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = !_searching && _page > 1;
        NextButton.IsEnabled = !_searching && _page < _totalPages;
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var file = FileList.SelectedItem as BedrockMarketFile;
        DownloadButton.IsEnabled = file != null;
        FileSizeText.Text = file == null ? "" : $"{FormatSize(file.Size)} · {file.Source}";
        DownloadStatusText.Text = "";
        RefreshPublicationPageButton();
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        <= 0 => XCL2.App.Services.Loc.T("Str_Legacy_d24c560b06c24c3f", "大小未知"),
        < 1024 => XCL2.App.Services.Loc.F("Str_Legacy_72c3513afb3bd858", "{0} 字节", (bytes)),
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MiB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.#} GiB"
    };

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || FileList.SelectedItem is not BedrockMarketFile selected) return;
        var dialog = new XCL2.App.Services.CompatibleFolderDialog
        {
            Title = XCL2.App.Services.Loc.F("Str_Legacy_11688edca5a9280e", "选择“{0}”的保存位置", (selected.Name)),
            InitialDirectory = _lastSaveDirectory != null && Directory.Exists(_lastSaveDirectory)
                ? _lastSaveDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            DownloadStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_c487368fd558227a", "已取消选择保存位置。");
            return;
        }

        var destination = dialog.FolderName;
        _lastSaveDirectory = destination;
        try
        {
            // 捕获文件和目录快照；下载器由任务拥有，页面返回/释放不影响队列。
            DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Plugin_ModDownloadName", "下载 {0}", (selected.Name)), async (item, ct) =>
            {
                using var downloader = new BedrockMarketplaceDownloadService();
                var path = await downloader.DownloadAsync(selected, destination, item.CreateProgress(), ct);
                item.CompletionText = XCL2.App.Services.Loc.F("Str_Legacy_0dca1ead0fa000dc", "已保存：{0}", (path));
            }, originPage: XCL2.App.Services.Loc.T("Str_Legacy_2112b4957d5d72cd", "基岩版市场"));
            DownloadStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_31784e93850debe2", "已加入下载列表，保存到：{0}", (destination));
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_bdba71ec3e5c0a73", "无法开始下载：{0}", (ex.Message));
        }
    }
}
