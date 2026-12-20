using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Services.Plugins;
using XCL2.App.Services.Preview;
using XCL2.Preview;

namespace XCL2.App.Views;

public partial class PreviewWorkspacePage : UserControl
{
    public static readonly DependencyProperty StackedRowsProperty = DependencyProperty.Register(
        nameof(StackedRows), typeof(bool), typeof(PreviewWorkspacePage), new PropertyMetadata(false));
    public bool StackedRows
    {
        get => (bool)GetValue(StackedRowsProperty);
        private set => SetValue(StackedRowsProperty, value);
    }

    private const int PageSize = 24;
    private readonly MainWindow _owner;
    private readonly PreviewStyleResources _workspaceStyle = new();
    private PreviewStylePreferences? _appliedStyle;
    private (bool Dark, bool HighContrast, bool LowPerformance, bool Compatibility, int WallpaperOpacity) _appliedEnvironment;
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private CancellationTokenSource? _scan;
    private PreviewLibraryQuery _library = PreviewLibraryQuery.Empty;
    private string[] _roots = Array.Empty<string>();
    private PreviewCard[] _cards = Array.Empty<PreviewCard>();
    private PreviewAppearance? _appearance;
    private int _pageIndex;
    private bool _resettingFilters, _checkingInstance;
    private string? _scanStatus;

    public PreviewWorkspacePage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        WorkspaceBoard.Configure(owner.ConfigService, "workspace", card => card.Name, card =>
            card == LibraryCard ? Loc.T("Str_Preview_Library", "实例库") :
            card == LaunchCard ? Loc.T("Str_Preview_LiveSummary", "当前实例与启动状态") : Loc.T("Str_Nav_Toolbox", "百宝箱"),
            workspace: true);
        WorkspaceBoard.SetActive(true);
        LayoutEditorHost.Content = new PreviewCardLayoutEditor(WorkspaceBoard);
        QuickTools.SizeChanged += (_, _) => ArrangeToolButtons();
        LibraryCard.SizeChanged += (_, _) => StackedRows = LibraryCard.ActualWidth - LibraryCard.Padding.Left - LibraryCard.Padding.Right < 400;
        BindOwnerText(CurrentInstance, "CurrentVersionText");
        BindOwnerText(CurrentAccount, "CurrentAccountText");
        BindOwnerText(CurrentStatus, "LaunchStatusText");

        AddShortcut("Str_Preview_ManageWorlds", "IconGlobe", owner.NavigateToWorlds);
        AddShortcut("Str_Legacy_48f9487728d3bfed", "IconToolbox", owner.NavigateToPreviewCapture);
        AddShortcut("Str_Preview_DownloadCenter", "IconDownload", owner.NavigateToDownloadCenter);
        AddShortcut("Str_Preview_Ai", "IconAI", owner.NavigateToAiAssistant);
        AddShortcut("Str_Nav_Versions", "IconFolder", owner.NavigateToVersions, restrictedAllowed: true);
        AddShortcut("Str_Preview_PluginManager", "IconPuzzle", owner.OpenPluginManager);
        AddShortcut("Str_Preview_SettingsTitle", "IconSettings", () => OverlayDialogService.ShowModal(new PluginApiSettingsDialog()));

        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RenderRows(); };
        SizeChanged += (_, _) => ArrangeColumns();
        PreviewKeyDown += HandleShortcuts;
        Loaded += PageLoaded;
        Unloaded += PageUnloaded;
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded) QueueWorkspaceRefresh(style: true, plugins: true); };
    }

    private void BindOwnerText(TextBlock target, string name)
    {
        if (_owner.FindName(name) is TextBlock source)
            target.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source });
    }

    private void AddShortcut(string labelKey, string iconKey, Action navigate, bool restrictedAllowed = false)
    {
        var row = new DockPanel();
        var icon = new System.Windows.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
            Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center
        };
        icon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, iconKey);
        icon.SetResourceReference(Shape.StrokeProperty, "TextPrimaryBrush");
        row.Children.Add(icon);
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.TextProperty, labelKey);
        row.Children.Add(label);
        var button = new Button { Content = row, Tag = restrictedAllowed };
        button.SetResourceReference(StyleProperty, "WorkspaceShortcut");
        button.SetResourceReference(AutomationProperties.NameProperty, labelKey);
        button.Click += (_, _) => { if (restrictedAllowed || !_owner.ConfigService.Config.RestrictedMode) navigate(); };
        ToolLinks.Children.Add(button);
    }

    private void ArrangeColumns()
    {
        var inset = PreviewResponsiveLayoutPolicy.PagePadding(ActualWidth, ActualHeight);
        Body.Margin = new Thickness(inset);
        var width = Math.Max(0, Math.Min(Body.MaxWidth, ActualWidth - inset * 2 - SystemParameters.VerticalScrollBarWidth));
        bool narrowHeader = width < 540;
        Grid.SetColumnSpan(Heading, narrowHeader ? 2 : 1);
        Grid.SetColumn(HeaderActions, narrowHeader ? 0 : 1);
        Grid.SetColumnSpan(HeaderActions, narrowHeader ? 2 : 1);
        Grid.SetRow(HeaderActions, narrowHeader ? 1 : 0);
        HeaderActions.Margin = narrowHeader ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
        var padding = new Thickness(width < 460 || _appearance?.Compact == true ? 12 : 18);
        QuickTools.Padding = LibraryCard.Padding = LaunchCard.Padding = padding;
        ArrangeToolButtons();
    }

    private void ArrangeToolButtons()
    {
        var padding = QuickTools.Padding;
        double availableTools = Math.Max(36, QuickTools.ActualWidth - padding.Left - padding.Right - 4);
        var columns = Math.Max(1, (int)(availableTools / 166));
        var spacing = columns == 1 ? 0 : 6;
        ToolLinks.ItemWidth = availableTools / columns;
        foreach (Button button in ToolLinks.Children)
            button.Margin = new Thickness(0, 0, spacing, 5);
    }

    private void CardWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer card || e.Handled || e.Delta == 0) return;
        if ((e.Delta > 0 && card.VerticalOffset > .5)
            || (e.Delta < 0 && card.VerticalOffset < card.ScrollableHeight - .5)) return;
        if (Viewport.ScrollableHeight <= 0) return;
        double distance = SystemParameters.WheelScrollLines < 0 ? Viewport.ViewportHeight
            : SystemParameters.WheelScrollLines * 16d;
        Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset - e.Delta / 120d * distance);
        e.Handled = true;
    }

    private void PageLoaded(object sender, RoutedEventArgs e)
    {
        if (_workspaceSubscribed) return;
        _workspaceSubscribed = true;
        _owner.NativePreviewStateChanged += ApplyWorkspaceStyle;
        _owner.ConfigService.Saved += ConfigurationSaved;
        ThemeService.AppearanceChanged += AppearanceChanged;
        SystemParameters.StaticPropertyChanged += SystemAppearanceChanged;
        PluginPreviewService.Changed += PluginPreviewChanged;
        _owner.Plugins.Changed += PluginPreviewChanged;
        ApplyWorkspaceStyle();
        LocalizationService.LanguageChanged += LanguageChanged;
        ArrangeColumns();
        UpdateAccess();
        QueueWorkspaceRefresh(plugins: true);
        _ = RefreshLibraryAsync();
    }

    private void PageUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_workspaceSubscribed) return;
        _workspaceSubscribed = false;
        _owner.NativePreviewStateChanged -= ApplyWorkspaceStyle;
        _owner.ConfigService.Saved -= ConfigurationSaved;
        ThemeService.AppearanceChanged -= AppearanceChanged;
        SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged;
        PluginPreviewService.Changed -= PluginPreviewChanged;
        _owner.Plugins.Changed -= PluginPreviewChanged;
        _workspaceStyle.Restore();
        _appliedStyle = null;
        LocalizationService.LanguageChanged -= LanguageChanged;
        _searchDelay.Stop();
        CancelWorkspaceRefresh();
        CancelLibraryFilter();
        _scan?.Cancel();
    }

    private void ApplyWorkspaceStyle()
    {
        var config = _owner.ConfigService.Config;
        if (_owner.IsNativePreviewOpen && !SystemParameters.HighContrast) Background = Brushes.Transparent;
        else SetResourceReference(BackgroundProperty, "SideBrush");
        var environment = (ThemeService.CurrentIsDarkMode, SystemParameters.HighContrast,
            config.LowPerformanceMode, WindowsCompatibilityService.Current.IsEnabled, ThemeService.WallpaperPanelOpacityPercent);
        if (_appliedStyle != null && environment == _appliedEnvironment &&
            PreviewStylePolicy.Equivalent(_appliedStyle, config.PreviewStyle)) return;
        _workspaceStyle.Apply(this, config.PreviewStyle, enabled: true,
            lowPerformance: config.LowPerformanceMode, publishFallbacks: false);
        _appliedStyle = PreviewStylePolicy.Normalize(config.PreviewStyle);
        _appliedEnvironment = environment;
    }

    private void AppearanceChanged() => QueueWorkspaceRefresh(style: true, plugins: true);

    private void SystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.HighContrast)) AppearanceChanged();
    }

    private void ConfigurationSaved() => QueueWorkspaceRefresh(configuration: true);

    private void LanguageChanged() => QueueWorkspaceRefresh(language: true);

    private void UpdateAccess()
    {
        bool restricted = _owner.ConfigService.Config.RestrictedMode;
        Create.IsEnabled = !restricted;
        foreach (Button button in ToolLinks.Children) button.IsEnabled = !restricted || Equals(button.Tag, true);
        foreach (Button button in PluginLinks.Children) button.IsEnabled = !restricted || button.Tag is "home" or "instances";
    }

    private string[] ConfiguredRoots() => _owner.ConfigService.Config.Folders.Select(folder => folder.Path)
        .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private async Task RefreshLibraryAsync()
    {
        if (!IsLoaded) return;
        _scan?.Cancel();
        using var scan = new CancellationTokenSource();
        _scan = scan;
        var roots = ConfiguredRoots();
        if (!_roots.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase))
        {
            CancelLibraryFilter();
            _library = PreviewLibraryQuery.Empty;
            _pageIndex = 0;
            RenderRows();
        }
        _roots = roots;
        Refresh.IsEnabled = false;
        _scanStatus = Loc.T("Str_Legacy_117928b47f6c5ddd", "正在加载…");
        if (_publishedView is { } view) _publishedView = view with { ScanStatus = _scanStatus };
        ShowMessage(_scanStatus);
        // A single requested scan traverses every game directory in the background.
        // Plugin/launcher state updates and typing do not trigger more disk reads.
        try
        {
            string unknownVersion = Loc.T("Str_Preview_UnknownVersion", "未知版本");
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            var result = await Task.Run(() =>
            {
                var folders = new FolderService();
                var instances = new List<PreviewInstance>();
                var errors = new List<string>();
                foreach (var root in roots)
                {
                    scan.Token.ThrowIfCancellationRequested();
                    try
                    {
                        if (!Directory.Exists(root))
                        {
                            errors.Add(Loc.F("Str_Legacy_a00b548a811dc64a", "文件夹路径不存在：\n{0}", root));
                            continue;
                        }
                        foreach (var item in folders.ScanVersions(root, scan.Token))
                            instances.Add(new(item.Id, root, item.McVersion ?? unknownVersion, item.ModLoader ?? "Vanilla", item.IsInstalled, false)
                            {
                                HealthSummary = item.HealthSummary, HealthUnknown = item.HealthUnknown
                            });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        errors.Add(root + " — " + ex.Message);
                    }
                }
                return (Index: PreviewLibraryQuery.Create(instances, culture, scan.Token), Errors: errors);
            }, scan.Token);
            if (scan.IsCancellationRequested || !IsLoaded) return;
            _library = result.Index;
            _scanStatus = result.Errors.Count == 0 ? null : string.Join(Environment.NewLine, result.Errors);
            BuildLoaderOptions();
            RenderRows();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!scan.IsCancellationRequested && IsLoaded)
            {
                _scanStatus = Loc.F("Str_Legacy_279ff08fae703ba5", "读取失败：{0}", ex.Message);
                ShowMessage(_scanStatus);
                LauncherLogService.AppendLine("[预览实例库] " + ex);
            }
        }
        finally
        {
            if (ReferenceEquals(_scan, scan))
            {
                _scan = null;
                Refresh.IsEnabled = true;
            }
        }
    }

    private void BuildLoaderOptions()
    {
        var previous = Loader.SelectedIndex > 0 ? (string?)Loader.SelectedItem : null;
        _resettingFilters = true;
        try
        {
            var choices = _library.Loaders.ToList();
            choices.Insert(0, Loc.T("Str_Preview_AllLoaders", "全部加载器"));
            Loader.ItemsSource = choices;
            Loader.SelectedIndex = previous == null ? 0 : Math.Max(0, choices.IndexOf(previous));
        }
        finally { _resettingFilters = false; }
    }

    private void ShowMessage(string? text)
    {
        LibraryMessage.Text = text;
        LibraryMessage.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FiltersChanged()
    {
        if (!IsLoaded || _resettingFilters) return;
        _pageIndex = 0;
        LibraryPager.IsEnabled = false;
        CancelLibraryFilter();
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => FiltersChanged();
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => FiltersChanged();
    private void Installed_Changed(object sender, RoutedEventArgs e) => FiltersChanged();
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshLibraryAsync();
    private void Create_Click(object sender, RoutedEventArgs e) { if (!_owner.ConfigService.Config.RestrictedMode) _owner.NavigateToDownloadCenter(); }
    private void ChangeLibraryPage_Click(object sender, RoutedEventArgs e)
    {
        if (!LibraryPager.IsEnabled || _completedFilter == null || sender is not Button button) return;
        var next = Math.Clamp(_pageIndex + (button == NextPage ? 1 : -1), 0, LastLibraryPage);
        if (next == _pageIndex) return;
        var hadFocus = button.IsKeyboardFocusWithin;
        _pageIndex = next;
        PublishRows(_completedFilter);
        if (hadFocus && !button.IsEnabled) (button == NextPage ? PreviousPage : NextPage).Focus();
        LibraryScroll.ScrollToTop();
        LibraryPager.BringIntoView();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _resettingFilters = true;
        try { Search.Clear(); Loader.SelectedIndex = 0; Sort.SelectedIndex = 0; InstalledOnly.IsChecked = false; }
        finally { _resettingFilters = false; }
        _pageIndex = 0;
        _searchDelay.Stop();
        RenderRows();
        Search.Focus();
    }

    private void HandleShortcuts(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Search.Focus();
            Search.SelectAll();
            Search.BringIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (Refresh.IsEnabled) _ = RefreshLibraryAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Search.IsKeyboardFocused && Search.Text.Length > 0)
        {
            Search.Clear();
            e.Handled = true;
        }
    }

    private async void Instance_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingInstance || sender is not Button { DataContext: PreviewInstance instance } || instance.HealthUnknown) return;
        _checkingInstance = true;
        try
        {
            // Recheck the target after the user clicks. It may have been moved or
            // hidden while the library was open, especially on removable drives.
            bool exists = await Task.Run(() => Directory.Exists(System.IO.Path.Combine(instance.Root, "versions", instance.Name)));
            if (!IsLoaded) return;
            var config = _owner.ConfigService.Config;
            var folder = config.Folders.FirstOrDefault(f => string.Equals(f.Path, instance.Root, StringComparison.OrdinalIgnoreCase));
            if (!exists || folder == null || InstanceDeletionService.IsHidden(config, instance.Root, instance.Name))
            {
                ToastService.ShowWarning(Loc.T("Str_Preview_InstanceUnavailable", "实例已不可用。"));
                await RefreshLibraryAsync();
                return;
            }
            if (!instance.Installed)
            {
                if (config.RestrictedMode) return;
                _owner.EnqueueInstanceRepair(folder, instance.Name, () => { if (IsLoaded) _ = RefreshLibraryAsync(); });
                return;
            }
            if (!_owner.CanLaunchFromNativePreview)
            {
                ToastService.ShowInfo(Loc.T("Str_Preview_LaunchBusy", "已有启动任务，请稍后再试。"));
                return;
            }
            var oldRoot = config.SelectedFolderPath;
            var oldVersion = config.SelectedVersionId;
            config.SelectedFolderPath = folder.Path;
            config.SelectedVersionId = instance.Name;
            try { _owner.ConfigService.Save(); }
            catch
            {
                config.SelectedFolderPath = oldRoot;
                config.SelectedVersionId = oldVersion;
                throw;
            }
            _owner.RefreshSidebar();
            _owner.Launch_Click(this, new RoutedEventArgs());
            RenderRows();
        }
        catch (Exception ex) { if (IsLoaded) ToastService.ShowWarning(ex.Message); }
        finally { _checkingInstance = false; }
    }

    private void RefreshPluginCards() => RefreshWorkspacePluginCards();

    private void OpenCardDestination(string destination)
    {
        if (_owner.ConfigService.Config.RestrictedMode && destination is not ("home" or "instances")) return;
        switch (destination)
        {
            case "home": _owner.NavigateToHome(); break;
            case "instances": Search.Focus(); Search.BringIntoView(); break;
            case "worlds": _owner.NavigateToWorlds(); break;
            case "settings": _owner.NavigateToSettings(); break;
            case "ai": _owner.NavigateToAiAssistant(); break;
            case "downloads": _owner.NavigateToDownloadCenter(); break;
            case "plugins": _owner.OpenPluginManager(); break;
        }
    }
}
