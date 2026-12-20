using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 本地 Mod 管理：选择文件夹 + 版本后，扫描该版本生效的 mods 目录（跟随"版本隔离"设置，
/// 与 LauncherService.BuildArguments 里 EffectiveGameDir 的计算逻辑保持一致——隔离开启时是
/// versions/&lt;id&gt;/mods，关闭时是 .minecraft 根目录下的 mods，否则管理的目录和实际游戏读取
/// 的目录对不上，会出现"这里删了/禁用了，游戏里还在"的错乱）。
///
/// 同时提供整合包导入导出入口，导出/导入的目标目录同样是该"生效版本目录"，
/// 而不是 .minecraft 根目录，逻辑与本地 Mod 管理保持一致。
/// </summary>
public partial class ModManagerPage : UserControl
{
    private readonly MainWindow _owner;
    private readonly FolderService _folderService = new();
    private readonly LocalModService _localModService = new();
    private readonly ModpackService _modpackService = new();
    private readonly ModDependencyAnalysisService _dependencyAnalysisService = new();

    private readonly ObservableCollection<GameFolder> _folders = new();
    private IReadOnlyList<GameVersion> _versions = Array.Empty<GameVersion>();
    private IReadOnlyList<LocalModDisplayItem> _mods = Array.Empty<LocalModDisplayItem>();
    private CancellationTokenSource? _versionScanCancellation;
    private CancellationTokenSource? _modScanCancellation;
    private CancellationTokenSource? _dependencyAnalysisCancellation;
    private int _versionScanGeneration;
    private int _modScanGeneration;
    private int _dependencyAnalysisGeneration;
    private bool _updatingSelection;
    private bool _isLoadingVersions;
    private bool _isLoadingMods;
    private bool _checkingBatchUpdates;
    private bool _versionScanFailed;
    private bool _modScanFailed;
    private string? _lastDirectoryPathError;

    // 监视当前实例的 mods 文件夹：不管是拖拽导入、下载、还是用户手动往文件夹里丢文件，
    // 只要内容变了就自动刷新列表。防抖是因为复制一个 jar 会连续触发好几次文件事件。
    private FileSystemWatcher? _modsWatcher;
    private FileSystemWatcher? _modsParentWatcher;
    private string? _watchedModsDir;
    private readonly System.Windows.Threading.DispatcherTimer _watchDebounce;

    public ModManagerPage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();

        _watchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _watchDebounce.Tick += (_, _) =>
        {
            _watchDebounce.Stop();
            RefreshMods();
        };
        // 先让页面的轻量框架完成入树。构造函数不扫描磁盘，也不打开任何 JAR。
        Loaded += (_, _) => LoadFolders();
        Unloaded += (_, _) =>
        {
            CancelVersionScan();
            CancelModScan();
            StopWatchingMods();
        };

        FolderCombo.ItemsSource = _folders;
        VersionCombo.ItemsSource = _versions;
        VersionCombo.DisplayMemberPath = nameof(GameVersion.Id);
        ModsListBox.ItemsSource = _mods;
        LoadingHost.Content = LoadingPlaceholderFactory.CreateList(XCL2.App.Services.Loc.T("Str_Legacy_4e379e0cf29e2840", "正在读取版本与模组信息"));
    }

    private void LoadFolders()
    {
        if (!IsLoaded) return;
        _updatingSelection = true;
        try
        {
            _folders.Clear();
            foreach (var f in _owner.ConfigService.Config.Folders ?? new List<GameFolder>()) _folders.Add(f);
            FolderCombo.SelectedItem = _folders.FirstOrDefault(f => f.Path == _owner.ConfigService.Config.SelectedFolderPath)
                ?? _folders.FirstOrDefault();
        }
        finally { _updatingSelection = false; }
        if (FolderCombo.SelectedItem is GameFolder selected &&
            !string.Equals(_owner.ConfigService.Config.SelectedFolderPath, selected.Path, StringComparison.OrdinalIgnoreCase))
        {
            _owner.ConfigService.Config.SelectedFolderPath = selected.Path;
            _owner.ConfigService.Save();
        }
        RefreshVersions();
    }

    private void RefreshVersions() => _ = RefreshVersionsAsync();

    private async Task RefreshVersionsAsync()
    {
        if (!IsLoaded) return;
        CancelVersionScan();
        CancelModScan();
        StopWatchingMods();
        _versionScanFailed = false;
        _modScanFailed = false;
        SetVersions(Array.Empty<GameVersion>(), null);
        SetMods(Array.Empty<LocalModInfo>());

        var folder = FolderCombo.SelectedItem as GameFolder;
        if (folder == null || string.IsNullOrEmpty(folder.Path))
        {
            UpdateEmptyHint();
            return;
        }

        // 路径和配置必须在 UI 线程取快照；后台只处理普通数据，不访问控件/集合。
        var folderPath = folder.Path;
        var selectedId = _owner.ConfigService.Config.SelectedVersionId;
        var generation = _versionScanGeneration;
        var cancellation = new CancellationTokenSource();
        _versionScanCancellation = cancellation;
        _isLoadingVersions = true;
        UpdateEmptyHint();
        try
        {
            var versions = await Task.Run(() => _folderService.ScanVersions(folderPath, cancellation.Token), cancellation.Token);
            if (!IsLoaded || cancellation.IsCancellationRequested || generation != _versionScanGeneration) return;
            SetVersions(versions, selectedId);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsLoaded && !cancellation.IsCancellationRequested && generation == _versionScanGeneration)
            {
                _versionScanFailed = true;
                ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_8f322979bd583f01", "扫描已安装版本失败，可能是该文件夹不是有效的 .minecraft 目录，或权限不足。"),
                    ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_83ad340c01f63581", "扫描版本失败"));
            }
        }
        finally
        {
            if (generation == _versionScanGeneration)
            {
                _versionScanCancellation = null;
                _isLoadingVersions = false;
                UpdateEmptyHint();
            }
            cancellation.Dispose();
        }
        if (IsLoaded && generation == _versionScanGeneration) RefreshMods();
    }

    private void SetVersions(IReadOnlyList<GameVersion> versions, string? selectedId)
    {
        _updatingSelection = true;
        try
        {
            _versions = versions;
            VersionCombo.ItemsSource = _versions;
            VersionCombo.SelectedItem = _versions.FirstOrDefault(v => v.Id == selectedId) ?? _versions.FirstOrDefault();
        }
        finally { _updatingSelection = false; }
    }

    private void SetMods(IEnumerable<LocalModInfo> mods)
    {
        // 一次更换数据源，避免每个模组分别触发集合通知/布局；列表仍使用虚拟化。
        _mods = mods.Select(m => new LocalModDisplayItem(m)).ToArray();
        ApplyModExperience();
    }

    private void CancelVersionScan()
    {
        CancelDependencyAnalysis();
        ++_versionScanGeneration;
        _versionScanCancellation?.Cancel();
        _versionScanCancellation = null;
        _isLoadingVersions = false;
    }

    private void CancelModScan()
    {
        ++_modScanGeneration;
        _modScanCancellation?.Cancel();
        _modScanCancellation = null;
        _isLoadingMods = false;
    }

    private void CancelDependencyAnalysis()
    {
        ++_dependencyAnalysisGeneration;
        _dependencyAnalysisCancellation?.Cancel();
        _dependencyAnalysisCancellation = null;
    }

    private string? GetEffectiveGameDir()
    {
        var folder = FolderCombo.SelectedItem as GameFolder;
        var version = VersionCombo.SelectedItem as GameVersion;
        if (folder == null || version == null) return null;

        var cfg = _owner.ConfigService.Config;
        try
        {
            var path = InstanceDirectoryPaths.CategoryParent(cfg, folder.Path, version.Id, "mods");
            _lastDirectoryPathError = null;
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ReportDirectoryPathError(ex); return null; }
    }

    private InstanceDirectoryLayout? GetSelectedDirectoryLayout()
    {
        if (FolderCombo.SelectedItem is not GameFolder folder || VersionCombo.SelectedItem is not GameVersion version) return null;
        try { return InstanceDirectoryLayout.Resolve(_owner.ConfigService.Config, folder.Path, version.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ReportDirectoryPathError(ex); return null; }
    }

    private void ReportDirectoryPathError(Exception error)
    {
        _modScanFailed = true;
        if (_lastDirectoryPathError == error.Message) return;
        _lastDirectoryPathError = error.Message;
        ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_6cfa10a88b17768a", "无法确定模组目录：{0}", (error.Message)));
    }

    /// <summary>供主窗口调用：拖拽导入等操作装完文件后，如果用户正停在该页面，立刻刷新列表。</summary>
    public void RefreshFromExternalChange()
    {
        if (Dispatcher.CheckAccess()) RefreshMods();
        else _ = Dispatcher.BeginInvoke(new Action(RefreshMods));
    }

    /// <summary>实例导入后刷新目录和版本选项，使新实例立即可选。</summary>
    internal void RefreshVersionsFromExternalChange()
    {
        if (Dispatcher.CheckAccess()) LoadFolders();
        else _ = Dispatcher.BeginInvoke(new Action(LoadFolders));
    }

    private void WatchModsDir(string gameDir)
    {
        var modsDir = Path.Combine(gameDir, "mods");
        var watchRoot = ModManagementPresentation.WatchDirectory(modsDir);
        if (_modsWatcher != null && string.Equals(_watchedModsDir, modsDir, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_modsWatcher.Path, watchRoot, StringComparison.OrdinalIgnoreCase)) return;

        StopWatchingMods();
        if (watchRoot == null) return;
        try
        {
            var watcher = new FileSystemWatcher(watchRoot)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                // Only the next missing path component needs monitoring. Its
                // creation schedules a scan and narrows the watcher again;
                // recursively watching .minecraft would also see every asset.
                IncludeSubdirectories = false,
            };
            void QueueRefresh(bool recreateWatcher = false)
            {
                if (Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // Old queued events cannot restart polling after leaving this page.
                    if (!IsLoaded || !ReferenceEquals(_modsWatcher, watcher)) return;
                    if (recreateWatcher) StopWatchingMods();
                    _watchDebounce.Stop();
                    _watchDebounce.Start();
                }));
            }
            void OnChanged(object sender, FileSystemEventArgs args)
            {
                if (ModManagementPresentation.AffectsMods(args.FullPath, modsDir)) QueueRefresh();
            }
            watcher.Created += OnChanged;
            watcher.Deleted += OnChanged;
            watcher.Changed += OnChanged;
            watcher.Renamed += (_, args) =>
            {
                if (ModManagementPresentation.AffectsMods(args.FullPath, modsDir)
                    || ModManagementPresentation.AffectsMods(args.OldFullPath, modsDir)) QueueRefresh();
            };
            watcher.Error += (_, _) => QueueRefresh(recreateWatcher: true);
            _modsWatcher = watcher;
            _watchedModsDir = modsDir;
            watcher.EnableRaisingEvents = true;
            if (string.Equals(watchRoot, modsDir, StringComparison.OrdinalIgnoreCase)
                && Path.GetDirectoryName(modsDir) is { } parentDirectory)
            {
                // A watcher on mods sees files, but renaming the watched directory
                // itself is reported by its parent. Keep the empty state current.
                var parentWatcher = new FileSystemWatcher(parentDirectory)
                {
                    NotifyFilter = NotifyFilters.DirectoryName,
                    IncludeSubdirectories = false
                };
                parentWatcher.Created += (_, args) =>
                {
                    if (ModManagementPresentation.AffectsMods(args.FullPath, modsDir)) QueueRefresh(recreateWatcher: true);
                };
                parentWatcher.Deleted += (_, args) =>
                {
                    if (ModManagementPresentation.AffectsMods(args.FullPath, modsDir)) QueueRefresh(recreateWatcher: true);
                };
                parentWatcher.Renamed += (_, args) =>
                {
                    if (ModManagementPresentation.AffectsMods(args.FullPath, modsDir)
                        || ModManagementPresentation.AffectsMods(args.OldFullPath, modsDir)) QueueRefresh(recreateWatcher: true);
                };
                parentWatcher.Error += (_, _) => QueueRefresh(recreateWatcher: true);
                _modsParentWatcher = parentWatcher;
                parentWatcher.EnableRaisingEvents = true;
            }
        }
        catch
        {
            StopWatchingMods();
            // Network shares and restricted directories still support manual refresh.
        }
    }

    private void StopWatchingMods()
    {
        _watchDebounce.Stop();
        if (_modsWatcher != null)
        {
            _modsWatcher.EnableRaisingEvents = false;
            _modsWatcher.Dispose();
            _modsWatcher = null;
        }
        if (_modsParentWatcher != null)
        {
            _modsParentWatcher.EnableRaisingEvents = false;
            _modsParentWatcher.Dispose();
            _modsParentWatcher = null;
        }
        _watchedModsDir = null;
    }

    private void RefreshMods() => _ = RefreshModsAsync();

    private async Task RefreshModsAsync()
    {
        if (!IsLoaded || _isLoadingVersions) return;
        // 显式刷新会取消还在排队的"文件变化"刷新，避免同一件事刷两遍。
        _watchDebounce.Stop();
        CancelModScan();
        _modScanFailed = false;
        var gameDir = GetEffectiveGameDir();
        if (gameDir == null)
        {
            StopWatchingMods();
            SetMods(Array.Empty<LocalModInfo>());
            UpdateEmptyHint();
            return;
        }

        var generation = _modScanGeneration;
        var cancellation = new CancellationTokenSource();
        _modScanCancellation = cancellation;
        _isLoadingMods = true;
        UpdateEmptyHint();
        try
        {
            // 先订阅变更，再读快照，避免扫描过程中复制/删除的文件漏掉后续刷新。
            WatchModsDir(gameDir);
            var mods = await Task.Run(() => _localModService.ScanMods(gameDir, cancellation.Token), cancellation.Token);
            if (!IsLoaded || cancellation.IsCancellationRequested || generation != _modScanGeneration) return;
            SetMods(mods);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsLoaded && !cancellation.IsCancellationRequested && generation == _modScanGeneration)
            {
                _modScanFailed = true;
                SetMods(Array.Empty<LocalModInfo>());
                ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Couldn_T_Scan_The_Mod_List_A_File_May_Be", "扫描 Mod 列表失败，可能是文件被占用或权限不足，请重试。"),
                    ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_143af78e2431e603", "扫描 Mod 列表失败"));
            }
        }
        finally
        {
            if (generation == _modScanGeneration)
            {
                _modScanCancellation = null;
                _isLoadingMods = false;
                UpdateEmptyHint();
            }
            cancellation.Dispose();
        }
    }

    private void UpdateEmptyHint()
    {
        VersionCombo.IsEnabled = !_isLoadingVersions;
        ApplyModFilter();
    }

    private void UpdateModPresentation(int visibleCount)
    {
        if (EmptyModsState == null || EmptyHint == null || LoadingHost == null) return;
        var state = ModManagementPresentation.Resolve(_isLoadingVersions || _isLoadingMods,
            FolderCombo.SelectedItem is GameFolder && VersionCombo.SelectedItem is GameVersion,
            _versionScanFailed || _modScanFailed, _mods.Count, visibleCount);
        LoadingHost.Visibility = state == ModManagementState.Loading ? Visibility.Visible : Visibility.Collapsed;
        EmptyModsState.Visibility = state == ModManagementState.Empty ? Visibility.Visible : Visibility.Collapsed;
        ModsListBox.Visibility = state is ModManagementState.Ready or ModManagementState.FilterEmpty
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = state is ModManagementState.SelectionRequired or ModManagementState.FilterEmpty or ModManagementState.Failed
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = state switch
        {
            ModManagementState.Failed => _versionScanFailed
                ? XCL2.App.Services.Loc.T("Str_Legacy_5590242fe938c338", "未能读取已安装版本，请检查文件夹权限后点击刷新。")
                : XCL2.App.Services.Loc.T("Str_Legacy_61fd0f44b9018d58", "未能读取模组列表，请检查文件占用或权限后点击刷新。"),
            ModManagementState.FilterEmpty => XCL2.App.Services.Loc.T("Str_Legacy_122097b544b7d361", "没有符合筛选条件的模组。清空关键词可显示全部；已选项目仍然保留。"),
            _ => XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Folder_And_A_Version_Fir", "请先选择一个文件夹和版本。")
        };
    }

    private void AddMods_Click(object sender, RoutedEventArgs e)
    {
        if (FolderCombo.SelectedItem is not GameFolder folder || VersionCombo.SelectedItem is not GameVersion version) return;
        try
        {
            // Download targets are resolved from the global selected instance.
            // Keep it aligned with the instance whose empty state was clicked.
            _owner.ConfigService.Config.SelectedFolderPath = folder.Path;
            _owner.ConfigService.Config.SelectedVersionId = version.Id;
            _owner.ConfigService.Save();
            _owner.RefreshSidebar();
            _owner.NavigateToModDownloads(version.McVersion, version.ModLoader);
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_0b03edac4bb2306a", "无法打开该版本的模组下载页，请重试。"), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_3f1fa666b3cf91f6", "添加模组"));
        }
    }

    private void FolderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection) return;
        if (FolderCombo.SelectedItem is GameFolder folder)
        {
            _owner.ConfigService.Config.SelectedFolderPath = folder.Path;
            _owner.ConfigService.Save();
        }
        RefreshVersions();
    }

    private void VersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection) return;
        CancelDependencyAnalysis();
        RefreshMods();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_versionScanFailed || VersionCombo.SelectedItem == null) RefreshVersions();
        else RefreshMods();
    }

    private void MoreActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu != null)
        { button.ContextMenu.PlacementTarget = button; button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; button.ContextMenu.IsOpen = true; }
    }

    private async void PreviewCompatibility_Click(object sender, RoutedEventArgs e)
    {
        var gameDir = GetEffectiveGameDir(); var version = VersionCombo.SelectedItem as GameVersion;
        if (gameDir == null || version == null) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_7d4a5133ecd46e86", "请先选择游戏目录和实例。")); return; }
        CancelDependencyAnalysis(); var generation = _dependencyAnalysisGeneration; var cancellation = new CancellationTokenSource(); _dependencyAnalysisCancellation = cancellation;
        var button = sender as Button; if (button != null) button.IsEnabled = false;
        var id = version.Id; var mc = version.McVersion; var loader = version.ModLoader;
        try
        {
            var report = await Task.Run(() => ModCompatibilityPreviewService.Analyze(_localModService.ScanMods(gameDir, cancellation.Token), mc, loader, cancellation.Token), cancellation.Token);
            if (!IsLoaded || cancellation.IsCancellationRequested || generation != _dependencyAnalysisGeneration
                || (VersionCombo.SelectedItem as GameVersion)?.Id != id || !string.Equals(GetEffectiveGameDir(), gameDir, StringComparison.OrdinalIgnoreCase)) return;
            var dialog = new ModCompatibilityPreviewDialog(_owner, report); dialog.ShowDialog();
            if (dialog.OpenUpdateCheckRequested && !cancellation.IsCancellationRequested) BatchUpdateMods_Click(sender, e);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_706acfaee025e4c0", "兼容性预览未完成：{0}", (ex.Message))); }
        finally { if (ReferenceEquals(_dependencyAnalysisCancellation, cancellation)) _dependencyAnalysisCancellation = null; cancellation.Dispose(); if (button != null) button.IsEnabled = true; }
    }

    private async void AnalyzeDependencies_Click(object sender, RoutedEventArgs e)
    {
        var gameDir = GetEffectiveGameDir();
        var selectedVersion = VersionCombo.SelectedItem as GameVersion;
        if (gameDir == null || selectedVersion == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Please_Choose_A_Folder_And_A_Version_Fir", "请先选择一个文件夹和版本。"));
            return;
        }

        // 切换实例后，旧分析既不能弹窗，也不能拿新实例的加载器为旧实例下载前置。
        var selectedId = selectedVersion.Id;
        var mcVersion = selectedVersion.McVersion;
        var modLoader = selectedVersion.ModLoader;
        CancelDependencyAnalysis();
        var generation = _dependencyAnalysisGeneration;
        var cancellation = new CancellationTokenSource();
        _dependencyAnalysisCancellation = cancellation;
        var button = sender as Button;
        if (button != null) button.IsEnabled = false;
        bool IsCurrentRequest() => IsLoaded && !cancellation.IsCancellationRequested &&
            generation == _dependencyAnalysisGeneration &&
            (VersionCombo.SelectedItem as GameVersion)?.Id == selectedId &&
            string.Equals(GetEffectiveGameDir(), gameDir, StringComparison.OrdinalIgnoreCase);
        try
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_4b1bab949acba3b9", "正在检查前置模组…"));
            var result = await Task.Run(() =>
            {
                var enabledMods = _localModService.ScanMods(gameDir, cancellation.Token)
                    .Where(m => m.IsEnabled).ToList();
                cancellation.Token.ThrowIfCancellationRequested();
                var analysis = _dependencyAnalysisService.Analyze(enabledMods);
                cancellation.Token.ThrowIfCancellationRequested();
                return (EnabledMods: enabledMods, Analysis: analysis);
            }, cancellation.Token);
            if (!IsCurrentRequest()) return;
            if (!result.Analysis.HasMissingDependencies)
            {
                MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_bfe17cf2d89969d0", "没有发现缺失的前置模组。"), XCL2.App.Services.Loc.T("Str_Legacy_3513fbc0c2eb92cb", "检查完成"));
                return;
            }

            // 使用请求发起时的游戏版本与加载器；后台工作仅返回普通数据。
            var warnWin = new ModDependencyWarningWindow(result.Analysis, gameDir, result.EnabledMods,
                mcVersion, modLoader);
            warnWin.ModsChanged += (_, _) => RefreshMods();
            warnWin.ShowDialog();
            RefreshMods();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrentRequest())
                ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Couldn_T_Scan_The_Mod_List_A_File_May_Be", "扫描 Mod 列表失败，可能是文件被占用或权限不足，请重试。"),
                    ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_32d60d4f074a34bf", "检查前置模组失败"));
        }
        finally
        {
            if (ReferenceEquals(_dependencyAnalysisCancellation, cancellation))
                _dependencyAnalysisCancellation = null;
            cancellation.Dispose();
            if (button != null) button.IsEnabled = true;
        }
    }

    /// <summary>
    /// 一键批量升级：扫描当前实例 mods 文件夹里所有能在 Modrinth 上按哈希识别出来的 mod，
    /// 有更新的列出来给用户确认一次（避免用户明明只想升一个却被连带升级了别的），
    /// 确认后逐个下载替换，全程不影响不认识的/没有更新的文件，也不影响 mods 文件夹里
    /// 已经存在的其它内容（存档/资源包等不在该文件夹里，天然不受影响）。
    /// </summary>
    private async void BatchUpdateMods_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingBatchUpdates) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_d698e950fe0082cb", "正在检查或更新模组，请稍候。")); return; }
        var gameDir = GetEffectiveGameDir();
        var version = VersionCombo.SelectedItem as GameVersion;
        if (gameDir == null || version == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Please_Choose_A_Folder_And_A_Version_Fir", "请先选择一个文件夹和版本。"));
            return;
        }

        if (!_owner.ConfigService.Config.AllowManualModUpdateNetworkChecks)
        { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_eb0bb868f86c944e", "手动联网检查已关闭，可在“兼容性预览 → 联网检查设置”中开启。")); return; }

        var modsDir = Path.Combine(gameDir, "mods");
        if (!Directory.Exists(modsDir))
        {
            MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_4d7a5d67719a0d33", "该实例还没有 mods 文件夹，没有可检查的模组。"));
            return;
        }

        _checkingBatchUpdates = true;
        try
        {
        using var batchUpdate = new BatchUpdateService();
        List<UpdateCandidate> candidates;
        try
        {
            // 简单进度提示：检查过程可能要跑几十次网络请求（每个 mod 至少 2 次），
            // 用 Toast 提示一下"正在检查"，避免用户以为按钮没反应。
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_b32483c27a86d653", "正在检查模组更新，可能需要一点时间…"));
            candidates = await batchUpdate.CheckAsync(modsDir, "*.jar",
                version.McVersion, version.ModLoader, progress: null, ct: default);
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_35fd10a88409008b", "检查更新失败，请检查网络连接后重试。"), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_cb45aeb160773e91", "检查更新失败"));
            return;
        }

        if (!IsLoaded || !string.Equals(GetEffectiveGameDir(), gameDir, StringComparison.OrdinalIgnoreCase) || (VersionCombo.SelectedItem as GameVersion)?.Id != version.Id) return;
        ModUpdatePreferenceService.Remember(gameDir, candidates);
        RefreshModMetadataStatus();
        var ignoredCount = candidates.Count(candidate => ModUpdatePreferenceService.IsIgnored(_owner.ConfigService.Config, gameDir, candidate));
        candidates = candidates.Where(candidate => !ModUpdatePreferenceService.IsIgnored(_owner.ConfigService.Config, gameDir, candidate)).ToList();
        if (candidates.Count == 0)
        {
            MessageBoxDialog.ShowInfo(ignoredCount > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_3bba0da1046b934e", "本次发现的 {0} 个更新版本已被你忽略。可在“更多 → 已忽略的更新版本”恢复提醒。", (ignoredCount)) : XCL2.App.Services.Loc.T("Str_Legacy_ca16a5cdb84ed43c", "没有发现可升级的模组（可能都已是最新版本，或者这些 mod 无法通过 Modrinth 识别）。"), XCL2.App.Services.Loc.T("Str_Legacy_3513fbc0c2eb92cb", "检查完成"));
            return;
        }

        var selectionDlg = new ModUpdateSelectionDialog(candidates, candidate =>
        {
            var before = _owner.ConfigService.Config.Ux50IgnoredModUpdateVersions.ToArray();
            ModUpdatePreferenceService.Ignore(_owner.ConfigService.Config, gameDir, candidate);
            try { _owner.ConfigService.Save(); }
            catch { _owner.ConfigService.Config.Ux50IgnoredModUpdateVersions = before.ToList(); throw; }
        });
        if (selectionDlg.ShowDialog() != true) return;

        List<string> succeeded;
        List<(string name, string error)> failed;
        try { (succeeded, failed) = await batchUpdate.ApplyAsync(modsDir, candidates, progress: null, ct: default); }
        catch (OperationCanceledException) { TaskResultHistoryService.Record(TaskResultKind.ModUpdate, TaskResultOutcome.Canceled); ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_955d9028dbf8b641", "模组更新已取消，原文件快照仍可查看。")); return; }
        catch (Exception ex)
        {
            TaskResultHistoryService.Record(TaskResultKind.ModUpdate, TaskResultOutcome.Failed);
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.F("Str_Legacy_86d16dd778590b30", "更新已停止：{0}\n可在设置的「提醒、启动检查与恢复」中查看快照或调整保留空间。", (ex.Message)),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_0bfff05dc293486e", "模组更新未完成"));
            RefreshMods();
            return;
        }

        RefreshMods();
        TaskResultHistoryService.Record(TaskResultKind.ModUpdate, failed.Count == 0 ? TaskResultOutcome.Completed : TaskResultOutcome.Failed);

        if (failed.Count == 0)
        {
            ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_8b2c8278359434ec", "已成功升级 {0} 个模组。", (succeeded.Count)));
        }
        else
        {
            var failText = string.Join("\n", failed.Select(f => $"「{f.name}」：{f.error}"));
            MessageBoxDialog.ShowWarning(
                XCL2.App.Services.Loc.F("Str_Legacy_b588c7b788980eba", "成功升级 {0} 个，{1} 个失败：\n\n{2}", (succeeded.Count), (failed.Count), (failText)),
                XCL2.App.Services.Loc.T("Str_Legacy_0546cfa98c7d808a", "升级完成（部分失败）"));
        }
        }
        finally { _checkingBatchUpdates = false; }
    }

    private void EnableMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not LocalModDisplayItem item) return;
        try
        {
            _localModService.Enable(item.Info.FilePath);
            RefreshMods();
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_64fb730275fb2503", "启用该 Mod 失败，可能是文件正被占用（比如游戏还在运行），请关闭游戏后重试。"),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_50ad3e90e7793c6c", "启用 Mod 失败"));
        }
    }

    private void DisableMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not LocalModDisplayItem item) return;
        try
        {
            _localModService.Disable(item.Info.FilePath);
            RefreshMods();
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_8592dedbedaba93c", "禁用该 Mod 失败，可能是文件正被占用（比如游戏还在运行），请关闭游戏后重试。"),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_bec547d42051bf72", "禁用 Mod 失败"));
        }
    }

    /// <summary>
    /// 删除是不可撤销的破坏性操作，删除前必须弹二次确认——这跟本次任务里「服务端管理」模块
    /// 的破坏性操作要求二次确认是同一个原则，本地 Mod 删除虽然影响范围小得多，但同样不留
    /// "点一下就永久丢失文件"的操作。
    /// </summary>
    private void DeleteMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not LocalModDisplayItem item) return;

        var confirm = MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_e1ed987ba3e7c51d", "确定要删除「{0}」吗？此操作无法撤销。", (item.DisplayName)),
            XCL2.App.Services.Loc.T("Str_Cs_Confirm_Deletion", "确认删除"));
        if (!confirm) return;

        try
        {
            _localModService.Delete(item.Info.FilePath);
            RefreshMods();
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_d44cfb659510d571", "删除该 Mod 失败，可能是文件正被占用（比如游戏还在运行），请关闭游戏后重试。"),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_38c9f7049afde7d1", "删除 Mod 失败"));
        }
    }

    private async void ExportModpack_Click(object sender, RoutedEventArgs e)
    {
        var gameDir = GetEffectiveGameDir();
        var directoryLayout = GetSelectedDirectoryLayout();
        var version = VersionCombo.SelectedItem as GameVersion;
        if (gameDir == null || version == null || directoryLayout == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Please_Choose_A_Folder_And_A_Version_Fir", "请先选择一个文件夹和版本。"));
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Ui_Export_Modpack", "导出整合包"),
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_3e71b751034e322e", "XCL2 整合包 (*.xclpack)|*.xclpack|Modrinth 整合包 (*.mrpack)|*.mrpack"),
            FilterIndex = 1,
            FileName = $"{version.Id}.xclpack"
        };
        if (dialog.ShowDialog() != true) return;

        // 用户可能只在 FilterIndex=2 时手动改了文件名但没带扩展名，或者反过来在 FilterIndex=1
        // 时手动打了 .mrpack 扩展名——统一以实际文件名的扩展名为准，比只看 FilterIndex 更可靠。
        var exportAsMrpack = string.Equals(Path.GetExtension(dialog.FileName), ".mrpack", StringComparison.OrdinalIgnoreCase);

        // 修复"导出整合包时界面卡顿"：之前 _modpackService.Export(...) 是同步方法，直接在
        // UI 线程上跑完整个复制+压缩过程，期间界面完全没响应，进度条弹窗虽然弹出来了，
        // 但因为 UI 线程本身被占满，Progress.Report 的回调也排不上队，看起来跟没弹一样。
        // 现在用 Task.Run 把真正的文件复制/压缩工作丢到后台线程，UI 线程只负责接收
        // ProgressDialog.Progress 的回调刷新界面，导出过程中窗口可以正常拖动/看到实时进度。
        var progressWin = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Legacy_a621cddef4ce16d1", "正在导出整合包 ..."));
        progressWin.Show();
        try
        {
            var manifest = new ModpackManifest
            {
                Name = version.Id,
                McVersion = version.McVersion,
                ModLoader = version.ModLoader,
                ModLoaderVersion = version.ModLoaderVersion
            };
            // ProgressDialog.Progress 本身就是 IProgress<ProgressInfo>，直接传给新版
            // Export/ExportMrpack 重载即可拿到"已复制文件数/总数 + 当前文件名"的真实进度，
            // 不再需要用 IProgress<string> 中转成只有一句阶段文字的假进度。
            await Task.Run(() =>
            {
                var snapshot = Path.Combine(Path.GetTempPath(), "xcl2-modpack-layout-" + Guid.NewGuid().ToString("N"));
                try
                {
                    InstanceDirectorySnapshot.Create(directoryLayout!, snapshot, modpackOnly: true);
                    if (exportAsMrpack)
                        _modpackService.ExportMrpack(snapshot, dialog.FileName, manifest, progressWin.Progress);
                    else
                        _modpackService.Export(snapshot, dialog.FileName, manifest, progressWin.Progress);
                }
                finally { InstanceDirectorySnapshot.DeleteWithoutFollowingLinks(snapshot); }
            });
            MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_6db168b44d923d64", "整合包已导出到：\n{0}", (dialog.FileName)));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_8ed2416bb2ad3b7c", "导出整合包失败，可能是磁盘空间不足或目标位置没有写入权限。"),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_2e1af7413d802095", "导出整合包失败"));
        }
        finally
        {
            progressWin.Close();
        }
    }

    private async void ImportModpack_Click(object sender, RoutedEventArgs e)
    {
        var gameDir = GetEffectiveGameDir();
        if (gameDir == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Please_Choose_A_Folder_And_A_Version_Fir", "请先选择一个文件夹和版本。"));
            return;
        }
        var layout = GetSelectedDirectoryLayout();
        if (layout == null) return;
        if (layout.Scopes.Any(scope => !InstanceDirectoryPathSafety.Same(scope.PhysicalPath, scope.RuntimePath)))
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_141fefb3fbb1afbe", "此实例按目录共享数据。为避免整合包合并覆盖其他实例正在使用的数据，请先通过实例迁移创建完全隔离的副本，再导入整合包。模组单独下载和整合包导出仍可使用当前目录设置。"), XCL2.App.Services.Loc.T("Str_Legacy_5128894b0fb4a36a", "请先隔离整合包导入目标"));
            return;
        }
        gameDir = layout.GameDirectory;

        var dialog = new OpenFileDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Ui_Import_Modpack", "导入整合包"),
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_5cc5d25109b5f2e7", "所有支持的整合包 (*.xclpack;*.mrpack;*.zip)|*.xclpack;*.mrpack;*.zip|XCL2 整合包 (*.xclpack)|*.xclpack|Modrinth 整合包 (*.mrpack)|*.mrpack|所有文件 (*.*)|*.*")
        };
        if (dialog.ShowDialog() != true) return;

        // 格式判断：先看扩展名是不是 .mrpack，再兜底用 ModpackService.IsMrpack 探测 zip 包内部
        // 有没有 modrinth.index.json——这样即使用户把 .mrpack 文件手动改名成 .zip，或者反过来
        // 某些来源打包时用了 .zip 后缀但内容其实是标准 mrpack 结构，也能正确识别，不会走错分支
        // 导致"解压出来空空如也"这种误导性失败。
        var isMrpack = string.Equals(Path.GetExtension(dialog.FileName), ".mrpack", StringComparison.OrdinalIgnoreCase)
            || ModpackService.IsMrpack(dialog.FileName);

        if (!await ImportPreviewDialog.ConfirmAsync(dialog.FileName, gameDir, (VersionCombo.SelectedItem as GameVersion)?.Id ?? "当前实例", ImportPreviewKind.ModpackArchive)) return;
        var confirmMsg = isMrpack
            ? "这是一个 Modrinth 整合包(.mrpack)。导入会解压其中的附带文件(config/资源包等)，\n" +
              "并按清单逐个下载 mod 到当前选中的版本目录，同名文件会被覆盖。\n" +
              "部分 mod 下载源如果暂时不可用，会跳过并在导入完成后提示，不影响其余内容导入。确定要继续吗？"
            : "导入会把整合包内的 mods/config/resourcepacks/shaderpacks 合并覆盖到当前选中的版本目录，\n" +
              "同名文件会被整合包内容覆盖。确定要继续吗？";
        var confirm = _owner.ConfigService.Config.Ux50ImportPreview || MessageBoxDialog.ShowConfirm(confirmMsg, Loc.T("Str_Cs_Confirm_Import", Loc.T("Str_Cs_Confirm_Import", "确认导入")));
        if (!confirm) return;

        var progressWin = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Legacy_14095c1a555c0a19", "正在导入整合包 ..."));
        progressWin.Show();
        try
        {
            var progress = new Progress<string>(msg => progressWin.Progress.Report(new ProgressInfo("导入中", 0, 1, msg)));
            if (isMrpack)
            {
                var result = await _modpackService.ImportMrpackAsync(dialog.FileName, gameDir, progress);
                var failedInfo = result.FailedFiles.Count > 0
                    ? $"\n\n有 {result.FailedFiles.Count} 个文件下载失败，可能是下载源暂时不可用，\n" +
                      $"可以之后去「Mod 管理」页手动补装：\n" + string.Join("\n", result.FailedFiles.Take(10)) +
                      (result.FailedFiles.Count > 10 ? $"\n... 等共 {result.FailedFiles.Count} 个" : "")
                    : "";
                if (failedInfo.Length > 0)
                    MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_05253161e9e4de4b", "整合包已导入。\n整合包名称：{0}{1}", (result.Name), (failedInfo)), XCL2.App.Services.Loc.T("Str_Status_Success", "成功"));
                else
                    MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_05253161e9e4de4b", "整合包已导入。\n整合包名称：{0}{1}", (result.Name), (failedInfo)));
            }
            else
            {
                var manifest = _modpackService.Import(dialog.FileName, gameDir, progress);
                var nameInfo = manifest != null ? $"\n整合包名称：{manifest.Name}" : "";
                MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_8090187ac2240ce1", "整合包已导入。{0}", (nameInfo)));
            }
            RefreshMods();
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_c3590ee59d41b34b", "导入整合包失败，可能是整合包文件已损坏，或格式不受支持。"),
                ex.ToString(), Loc.T("Str_Cs_Modpack_Import_Failed", "导入整合包失败"));
        }
        finally
        {
            progressWin.Close();
        }
    }
}

/// <summary>本地 Mod 列表项的显示包装：根据启用/禁用状态决定"启用"/"禁用"两个按钮谁可见，
/// 避免在一个已启用的 mod 上还显示多余的"启用"按钮造成困惑。</summary>
public class LocalModDisplayItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isBatchSelected;
    public bool IsBatchSelected { get => _isBatchSelected; set { if (_isBatchSelected == value) return; _isBatchSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsBatchSelected))); } }
    private bool _batchToolsVisible;
    public bool BatchToolsVisible { get => _batchToolsVisible; set { _batchToolsVisible = value; PropertyChanged?.Invoke(this, new(nameof(BatchSelectionVisibility))); } }
    public Visibility BatchSelectionVisibility => BatchToolsVisible ? Visibility.Visible : Visibility.Collapsed;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public LocalModInfo Info { get; }
    public string DisplayName => Info.DisplayName;
    public string FileName => Info.FileName;
    public string SizeDisplay => Info.SizeDisplay;
    public string StatusLabel => Info.StatusLabel;

    public Visibility EnableButtonVisibility => Info.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DisableButtonVisibility => Info.IsEnabled ? Visibility.Visible : Visibility.Collapsed;

    public LocalModDisplayItem(LocalModInfo info) => Info = info;
}
