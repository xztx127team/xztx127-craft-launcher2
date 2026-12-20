using System.Diagnostics;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class VersionSelectPage
{
    private sealed record InstanceBrowseState(string Query, int Scope, double Offset);
    private static readonly Dictionary<string, InstanceBrowseState> InstanceBrowseStates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object InstanceUxMenuTag = new();
    private bool _instanceUxReady;
    private bool _restoringInstanceBrowse;
    private bool _restoringInstanceScroll;
    private string? _browseFolder;
    private long _filterGeneration;
    private CancellationTokenSource? _filterCancellation;

    public static void ClearRememberedBrowsePositions() => InstanceBrowseStates.Clear();

    private void InitializeInstanceUx()
    {
        _instanceUxReady = true;
        SwitchInstanceBrowseFolder(GetSelectedFolderPath());
        InstalledListBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, args) =>
        {
            if (!_refreshingItems && !_restoringInstanceScroll && !_restoringInstanceBrowse && args.VerticalChange != 0) SaveInstanceBrowseState();
        }));
        Unloaded += (_, _) => SaveInstanceBrowseState();
        Loaded += (_, _) => { SubscribeOwnershipTasks(); RefreshBackgroundTaskOwnership(); };
        Unloaded += (_, _) => UnsubscribeOwnershipTasks();
    }

    private static ScrollViewer? FindInstanceScroller(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindInstanceScroller(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private void SaveInstanceBrowseState(double? offsetOverride = null)
    {
        if (!_instanceUxReady || string.IsNullOrWhiteSpace(_browseFolder) || !_owner.ConfigService.Config.RememberInstanceBrowsePosition) return;
        if (InstanceBrowseStates.Count > 50 && !InstanceBrowseStates.ContainsKey(_browseFolder)) InstanceBrowseStates.Clear();
        InstanceBrowseStates[_browseFolder] = new(InstanceFilterBox.Text, Math.Max(0, InstanceScopeBox.SelectedIndex),
            offsetOverride ?? FindInstanceScroller(InstalledListBox)?.VerticalOffset ?? 0);
    }

    private void SwitchInstanceBrowseFolder(string? folder)
    {
        if (!_instanceUxReady || string.Equals(_browseFolder, folder, StringComparison.OrdinalIgnoreCase)) return;
        SaveInstanceBrowseState();
        _browseFolder = folder;
        _restoringInstanceScroll = true;
        InstanceBrowseState? state = null;
        if (!string.IsNullOrWhiteSpace(folder) && _owner.ConfigService.Config.RememberInstanceBrowsePosition)
            InstanceBrowseStates.TryGetValue(folder, out state);
        _restoringInstanceBrowse = true;
        try
        {
            InstanceFilterBox.Text = state?.Query ?? "";
            InstanceScopeBox.SelectedIndex = Math.Clamp(state?.Scope ?? 0, 0, 2);
            UpdateInstanceSearchControls();
        }
        finally { _restoringInstanceBrowse = false; }
    }

    private void UpdateInstanceSearchControls()
    {
        ClearInstanceFilterButton.IsEnabled = InstanceFilterBox.Text.Length > 0 || InstanceScopeBox.SelectedIndex > 0;
    }

    private void InstanceFilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || InstanceFilterBox.Text.Length == 0) return;
        InstanceFilterBox.Clear();
        e.Handled = true;
    }

    private async void ClearInstanceFilter_Click(object sender, RoutedEventArgs e)
    {
        _restoringInstanceBrowse = true;
        try { InstanceFilterBox.Clear(); InstanceScopeBox.SelectedIndex = 0; }
        finally { _restoringInstanceBrowse = false; }
        SaveInstanceBrowseState(0);
        InstanceFilterBox.Focus();
        await ApplyInstanceFilterAsync();
    }

    private async void InstanceFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_instanceUxReady || _restoringInstanceBrowse) return;
        SaveInstanceBrowseState(0);
        await ApplyInstanceFilterAsync(debounce: sender == InstanceFilterBox);
    }

    private static List<GameVersion> FilterRows(List<GameVersion> source, string query, int scope,
        Dictionary<string, DateTime>? recent, CancellationToken token)
    {
        if (scope == 0 && query.Length == 0) return source;
        var shown = new List<GameVersion>();
        var phrase = query.Contains(' ');
        foreach (var row in source)
        {
            token.ThrowIfCancellationRequested();
            if (scope == 1 && !row.IsFavorite || scope == 2 && recent?.ContainsKey(row.Id) != true) continue;
            // Ordinary queries need no composite string allocation. Preserve cross-field phrase matching.
            if (query.Length > 0 && !row.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.McVersion.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                row.ModLoader?.Contains(query, StringComparison.OrdinalIgnoreCase) != true &&
                row.ModLoaderVersion?.Contains(query, StringComparison.OrdinalIgnoreCase) != true &&
                !row.MetadataSummary.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.PersonalNotes.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !(row.IsFavorite && query == "★") && !(row.ModLoader != null && query == "·") &&
                !(phrase && string.Concat(row.DisplayTitle, " ", row.Id, " ", row.Details, " ", row.MetadataSummary, " ", row.PersonalNotes)
                    .Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
            shown.Add(row);
        }
        if (scope == 2 && recent != null)
            shown.Sort((left, right) =>
            {
                var order = recent[right.Id].CompareTo(recent[left.Id]);
                return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(left.Id, right.Id);
            });
        return shown;
    }

    private async Task ApplyInstanceFilterAsync(bool restoreScroll = false, string? selectedId = null,
        bool debounce = false)
    {
        if (!_instanceUxReady) return;
        _filterCancellation?.Cancel();
        var generation = ++_filterGeneration;
        UpdateInstanceSearchControls();
        var cfg = _owner.ConfigService.Config;
        var folder = GetSelectedFolderPath() ?? "";
        var query = InstanceFilterBox.Text.Trim();
        var scope = InstanceScopeBox.SelectedIndex;
        var source = _installed;
        var recent = scope == 2 ? (cfg.RecentInstances ?? new()).Where(r => r != null && !string.IsNullOrEmpty(r.VersionId) &&
                string.Equals(r.FolderPath, folder, StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => r.VersionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(r => r.LaunchedAtUtc), StringComparer.OrdinalIgnoreCase) : null;
        List<GameVersion> shown;
        if (source.Count >= 256 && (query.Length != 0 || scope != 0))
        {
            using var cancellation = new CancellationTokenSource();
            _filterCancellation = cancellation;
            try
            {
                if (debounce) await Task.Delay(140, cancellation.Token);
                shown = await Task.Run(() => FilterRows(source, query, scope, recent, cancellation.Token), cancellation.Token);
                if (cancellation.IsCancellationRequested || !IsLoaded) return;
            }
            catch (OperationCanceledException) { return; }
            finally { if (ReferenceEquals(_filterCancellation, cancellation)) _filterCancellation = null; }
        }
        else shown = FilterRows(source, query, scope, recent, CancellationToken.None);

        var offset = FindInstanceScroller(InstalledListBox)?.VerticalOffset ?? 0;
        if (restoreScroll && cfg.RememberInstanceBrowsePosition && InstanceBrowseStates.TryGetValue(folder, out var state)) offset = state.Offset;
        selectedId ??= (InstalledListBox.SelectedItem as GameVersion)?.Id ?? cfg.SelectedVersionId;
        var refreshing = _refreshingItems;
        _refreshingItems = true;
        _restoringInstanceScroll = true;
        try
        {
            if (!ReferenceEquals(InstalledListBox.ItemsSource, shown) &&
                (InstalledListBox.ItemsSource is not IEnumerable<GameVersion> currentRows || !currentRows.SequenceEqual(shown)))
                InstalledListBox.ItemsSource = shown;
            InstalledListBox.SelectedItem = shown.FirstOrDefault(v => string.Equals(v.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        }
        finally { _refreshingItems = refreshing; }
        RefreshBackgroundTaskOwnership();
        InstanceEmptyMessage.Text = string.IsNullOrWhiteSpace(folder) ? XCL2.App.Services.Loc.T("Str_Legacy_fd7b82c314b17823", "还没有游戏文件夹。请先在左侧添加已有文件夹。") :
            _installed.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_79c873e8670c10c5", "该文件夹还没有实例。可以安装新版本，或从左侧导入已有实例。") :
            InstanceScopeBox.SelectedIndex == 2 && !cfg.EnableRecentInstanceHistory ? XCL2.App.Services.Loc.T("Str_Legacy_8f7cf02668c4e7ee", "最近使用记录默认关闭。可以在设置中开启；开启前的启动不会补记。") :
            XCL2.App.Services.Loc.T("Str_Legacy_51de8c8ffe8fb8bb", "没有符合条件的实例。可以修改关键词或点击“清除”。");
        InstanceEmptyMessage.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var targetOffset = restoreScroll ? offset : 0;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (generation != _filterGeneration) return;
            try { if (IsLoaded) FindInstanceScroller(InstalledListBox)?.ScrollToVerticalOffset(targetOffset); }
            finally { _restoringInstanceScroll = false; }
        }), DispatcherPriority.Loaded);
    }

    private void RefreshInstancePresentation(string folder, string id)
    {
        ++_presentationRevision;
        var row = _installed.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
        if (row == null || !string.Equals(GetSelectedFolderPath(), folder, StringComparison.OrdinalIgnoreCase)) return;
        var cfg = _owner.ConfigService.Config;
        var value = InstanceUxService.Get(cfg, folder, id);
        row.MetadataSummary = value?.Tags == null ? "" : string.Join(" · ", value.Tags);
        row.PersonalNotes = value?.Notes ?? "";
        row.IsFavorite = InstanceUxService.IsFavorite(cfg, folder, id);
        row.CustomIconPath = InstanceUxService.GetIconPath(value?.IconFileName);
        row.NotifyPresentationChanged();
        _ = ApplyInstanceFilterAsync(restoreScroll: true);
    }

    private MenuItem InstanceUxAction(string title, Action action)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_a213ff5f2c05705f", "操作没有完成，请检查目录权限或稍后重试。"), ex.Message, title); }
        };
        return item;
    }

    private void PopulateInstanceUxMenu(ContextMenu menu, GameVersion version)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(item => ReferenceEquals(item.Tag, InstanceUxMenuTag)).ToArray()) menu.Items.Remove(old);
        var folder = GetSelectedFolderPath();
        if (string.IsNullOrWhiteSpace(folder)) return;
        var cfg = _owner.ConfigService.Config;
        var personal = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_94e54ebdf9a18f5c", "收藏与个性化"), Tag = InstanceUxMenuTag };
        personal.Items.Add(InstanceUxAction(InstanceUxService.IsFavorite(cfg, folder, version.Id) ? XCL2.App.Services.Loc.T("Str_Ui_Unfavorite", "取消收藏") : XCL2.App.Services.Loc.T("Str_Legacy_5484315de4587248", "收藏实例"), () =>
        {
            InstanceUxService.ToggleFavorite(cfg, folder, version.Id); _owner.ConfigService.Save(); RefreshInstancePresentation(folder, version.Id);
        }));
        personal.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_10f5d1831b7ae0cd", "备注与标签…"), () =>
        {
            var dialog = new InstancePersonalizationDialog(version.Id, InstanceUxService.Get(cfg, folder, version.Id));
            if (dialog.ShowDialog() != true) return;
            InstanceUxService.Set(cfg, folder, version.Id, dialog.Notes, dialog.Tags); _owner.ConfigService.Save(); RefreshInstancePresentation(folder, version.Id);
        }));
        personal.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_0d75cd68787845d2", "选择并裁剪图标…"), () => ChooseInstanceIcon(folder, version.Id)));
        var restore = InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_f14f84cd1281e045", "恢复原始图标"), () =>
        {
            var oldPath = InstanceUxService.GetIconPath(cfg, folder, version.Id);
            InstanceUxService.SetIconFile(cfg, folder, version.Id, null); _owner.ConfigService.Save(); RefreshInstancePresentation(folder, version.Id);
            if (oldPath != null) { try { File.Delete(oldPath); } catch { } }
        });
        restore.IsEnabled = InstanceUxService.GetIconPath(cfg, folder, version.Id) != null;
        personal.Items.Add(restore);
        menu.Items.Add(personal);

        var files = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_634cc71fa37be115", "文件与存档"), Tag = InstanceUxMenuTag };
        files.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_becce975200980ef", "打开实例文件夹"), () => OpenExistingInstanceDirectory(InstanceUxService.GetVersionDirectory(folder, version.Id))));
        InstanceDirectoryLayout layout;
        try { layout = InstanceDirectoryLayout.Resolve(cfg, folder, version.Id); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            files.Items.Add(new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_f1ebde4d5ee64745", "数据目录设置需要修复"), IsEnabled = false, ToolTip = ex.Message });
            menu.Items.Add(files);
            return;
        }
        var gameDirectory = layout.GameDirectory;
        foreach (var entry in new[] { (XCL2.App.Services.Loc.T("Str_Legacy_723072bd01eed14a", "存档文件夹"), "saves"), (XCL2.App.Services.Loc.T("Str_Legacy_f51abd5b7aee7d4d", "模组文件夹"), "mods"), (XCL2.App.Services.Loc.T("Str_Legacy_5a3022102154a729", "资源包文件夹"), "resourcepacks") })
        {
            files.Items.Add(InstanceUxAction(entry.Item1, () => OpenExistingInstanceDirectory(layout.DirectoryFor(entry.Item2))));
        }
        files.Items.Add(new Separator());
        files.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_1a7641bef56d6820", "查看截图…"), () => ScreenshotBrowserDialog.Show(gameDirectory)));
        files.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_60b6c9bfbdbf6738", "存档备份与恢复…"), () => _owner.OpenSaveBackupFolder(Path.GetDirectoryName(layout.DirectoryFor("saves"))!)));
        files.Items.Add(new Separator());
        files.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_81d00faefbbf4dd5", "创建实例文件夹桌面快捷方式"), () =>
        {
            var created = InstanceUxService.CreateFolderDesktopShortcut(folder, version.Id);
            ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_64a436a551073326", "已创建桌面文件夹快捷方式：{0}", (Path.GetFileName(created))));
        }));
        menu.Items.Add(files);
        files.Items.Add(new Separator());
        files.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_1778264640dfcd0b", "复制环境摘要"), async () =>
        {
            try
            {
                var mods = await Task.Run(() => new LocalModService().ScanMods(Path.GetDirectoryName(layout.DirectoryFor("mods"))!));
                var isolated = !string.Equals(Path.GetFullPath(gameDirectory), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
                Clipboard.SetText(InstanceExperienceService.EnvironmentSummary(version, isolated, mods.Count(m => m.IsEnabled), mods.Count(m => !m.IsEnabled)));
                if (cfg.Ux50InputLocalCopyFeedback) InputExperienceService.ShowCopied(menu.PlacementTarget as FrameworkElement ?? InstalledListBox);
                else ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_a4010c4d8a223c4c", "环境摘要已复制，未包含账号或私人路径。"));
            }
            catch (Exception ex) { ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_ef7e3e2c9bddf9ce", "无法复制环境摘要。"), ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_27767b0e32d50a2c", "环境摘要")); }
        }));
        files.Items.Add(InstanceUxAction(XCL2.App.Services.Loc.T("Str_Legacy_2a857b02fae6d45d", "实例帮助"), () => OfflineHelpService.Show("instances")));
    }

    private readonly HashSet<DownloadQueueItem> _ownershipTasks = new();
    private bool _ownershipUpdatePending;
    private void SubscribeOwnershipTasks()
    {
        UnsubscribeOwnershipTasks();
        DownloadQueueService.Instance.Items.CollectionChanged += OwnershipTasksChanged;
        foreach (var task in DownloadQueueService.Instance.Items) { _ownershipTasks.Add(task); task.PropertyChanged += OwnershipTaskChanged; }
    }
    private void UnsubscribeOwnershipTasks()
    {
        DownloadQueueService.Instance.Items.CollectionChanged -= OwnershipTasksChanged;
        foreach (var task in _ownershipTasks) task.PropertyChanged -= OwnershipTaskChanged;
        _ownershipTasks.Clear();
    }
    private void OwnershipTasksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Move) return;
        if (e.Action == NotifyCollectionChangedAction.Reset) SubscribeOwnershipTasks();
        else
        {
            if (e.OldItems != null)
                foreach (DownloadQueueItem item in e.OldItems)
                    if (_ownershipTasks.Remove(item)) item.PropertyChanged -= OwnershipTaskChanged;
            if (e.NewItems != null)
                foreach (DownloadQueueItem item in e.NewItems)
                    if (_ownershipTasks.Add(item)) item.PropertyChanged += OwnershipTaskChanged;
        }
        QueueOwnershipUpdate();
    }
    private void OwnershipTaskChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName is nameof(DownloadQueueItem.Status) or nameof(DownloadQueueItem.IsRunning)) QueueOwnershipUpdate(); }

    private void QueueOwnershipUpdate()
    {
        if (_ownershipUpdatePending || !IsLoaded || !_owner.ConfigService.Config.Ux50ShowBackgroundTaskOwnership) return;
        _ownershipUpdatePending = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            _ownershipUpdatePending = false;
            RefreshBackgroundTaskOwnership();
        }, DispatcherPriority.Background);
    }

    private void RefreshBackgroundTaskOwnership()
    {
        if (!IsLoaded || BackgroundTaskOwnership == null) return;
        var selected = (InstalledListBox.SelectedItem as GameVersion)?.Id;
        var folder = GetSelectedFolderPath();
        if (!_owner.ConfigService.Config.Ux50ShowBackgroundTaskOwnership)
        {
            BackgroundTaskOwnership.Visibility = Visibility.Collapsed;
            return;
        }
        var samples = new List<DownloadQueueItem>(20);
        var total = 0;
        var root = folder?.TrimEnd('/', '\\');
        foreach (var task in DownloadQueueService.Instance.Items)
        {
            if (string.IsNullOrWhiteSpace(task.TargetVersionId) ||
                !(task.IsRunning || task.Status is DownloadQueueItemStatus.Paused or DownloadQueueItemStatus.Waiting)) continue;
            if (string.Equals(task.TargetVersionId, selected, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(task.TargetFolderPath?.TrimEnd('/', '\\'), root, StringComparison.OrdinalIgnoreCase)) continue;
            ++total;
            if (samples.Count < 20) samples.Add(task);
        }
        BackgroundTaskOwnership.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        BackgroundTaskOwnership.Text = Loc.F("Str_Legacy_e5c863c8b31c3651", "后台任务仍属于：{0}{1}",
            string.Join("、", samples.Take(3).Select(task => task.TargetVersionId)), total > 3 ? $" 等 {total} 项" : "");
        BackgroundTaskOwnership.ToolTip = string.Join("\n", samples.Select(task => task.Name + " → " + task.TargetVersionId));
    }

    private static void OpenExistingInstanceDirectory(string path)
    {
        if (!Directory.Exists(path)) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_5c2608f2e1b26acb", "该文件夹尚未创建。运行游戏或安装相应内容后才会出现。")); return; }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void ChooseInstanceIcon(string folder, string id)
    {
        var chooser = new OpenFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_5fd371de6ecc8690", "选择实例图标"), Filter = XCL2.App.Services.Loc.T("Str_Legacy_74b52c292f9945a5", "图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"), CheckFileExists = true };
        if (chooser.ShowDialog() != true) return;
        var crop = new InstanceIconCropDialog(chooser.FileName);
        if (crop.ShowDialog() != true || crop.Result == null) return;
        var cfg = _owner.ConfigService.Config;
        var oldFile = InstanceUxService.Get(cfg, folder, id)?.IconFileName;
        var oldPath = InstanceUxService.GetIconPath(cfg, folder, id);
        var target = InstanceUxService.CreateIconPath(folder, id);
        try
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(crop.Result));
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encoder.Save(output);
            InstanceUxService.SetIconFile(cfg, folder, id, Path.GetFileName(target));
            _owner.ConfigService.Save();
        }
        catch
        {
            InstanceUxService.SetIconFile(cfg, folder, id, oldFile);
            try { File.Delete(target); } catch { }
            throw;
        }
        RefreshInstancePresentation(folder, id);
        if (oldPath != null) { try { File.Delete(oldPath); } catch { } }
    }
}
