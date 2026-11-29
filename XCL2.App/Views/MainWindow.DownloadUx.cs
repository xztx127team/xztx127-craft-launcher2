using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Path = System.IO.Path;
using System.Windows.Shapes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;
using XCL2.App.Models;

namespace XCL2.App.Views;

public partial class MainWindow
{
    private ICollectionView? _downloadFilteredView;
    private TextBox? _downloadSearch;
    private ComboBox? _downloadStatusFilter;
    private ComboBox? _downloadTypeFilter;
    private DispatcherTimer? _downloadActivityTimer;
    private StackPanel? _downloadSpeedHost;
    private Canvas? _downloadSpeedCanvas;
    private TextBlock? _downloadSpeedText;
    private readonly Queue<double> _downloadSpeedSamples = new();
    private long _downloadSpeedLastBytes;
    private long _downloadSpeedLastTick;
    private bool _downloadSpeedHasBytes;
    private DownloadGameActivityMonitor? _downloadGameMonitor;

    /// <summary>管理工具只放在用户主动打开的现有下载列表中。</summary>
    private void InitializeDownloadUx()
    {
        DownloadQueueService.Instance.RequiredTaskStarted += ShowRequiredDownloadProgress;
        Closed += (_, _) => DownloadQueueService.Instance.RequiredTaskStarted -= ShowRequiredDownloadProgress;
        DownloadTransferPolicy.CapacityFormatter = bytes => DownloadDisplayFormatting.FormatCapacity(bytes,
            ConfigService.Config.DownloadDisplayUnit, value => PresentationPreferencesService.FormatCapacity(value),
            ConfigService.Config.Ux50UniformNumberSpacing);
        if (DownloadQueuePopupBorder.Child is not Grid grid) return;
        DownloadQueuePopupBorder.Width = 380;
        DownloadQueuePopupBorder.MinWidth = 320;
        DownloadQueuePopupBorder.MinHeight = 240;
        var oldTitle = grid.Children.OfType<TextBlock>().FirstOrDefault(child => Grid.GetRow(child) == 0);
        if (oldTitle != null) grid.Children.Remove(oldTitle);
        var toolbar = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(toolbar, 0);
        var title = new DockPanel { LastChildFill = true };
        var manage = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_f978f9b126c756f3", "管理"), Padding = new Thickness(8, 3, 8, 3), MinWidth = 46, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(manage, Dock.Right);
        manage.SetResourceReference(StyleProperty, "SecondaryButton");
        manage.Click += (_, _) => ShowDownloadManagementMenu(manage);
        title.Children.Add(manage);
        var label = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_DownloadQueue_Title", "下载列表"), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush"); title.Children.Add(label);
        toolbar.Children.Add(title);
        var searchHost = new Grid { Margin = new Thickness(0, 6, 0, 5) };
        _downloadSearch = new TextBox { ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_600331c50bf9b56a", "搜索任务名称"), MinHeight = 28 };
        System.Windows.Automation.AutomationProperties.SetName(_downloadSearch, XCL2.App.Services.Loc.T("Str_Legacy_a8a3cdaae76bd399", "搜索下载任务"));
        var placeholder = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_600331c50bf9b56a", "搜索任务名称"), IsHitTestVisible = false, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _downloadSearch.TextChanged += (_, _) => { placeholder.Visibility = string.IsNullOrEmpty(_downloadSearch.Text) ? Visibility.Visible : Visibility.Collapsed; RefreshDownloadFilter(); };
        searchHost.Children.Add(_downloadSearch); searchHost.Children.Add(placeholder); toolbar.Children.Add(searchHost);
        var filters = new Grid();
        filters.ColumnDefinitions.Add(new ColumnDefinition()); filters.ColumnDefinitions.Add(new ColumnDefinition());
        _downloadStatusFilter = new ComboBox { ItemsSource = new[] { XCL2.App.Services.Loc.T("Str_Legacy_2d2b66851824ddd7", "全部状态"), XCL2.App.Services.Loc.T("Str_Legacy_30558c1a36633732", "等待执行"), XCL2.App.Services.Loc.T("Str_Legacy_77ec37bd25a51403", "正在进行"), XCL2.App.Services.Loc.T("Str_Legacy_1507f2dc61c1435d", "已暂停"), XCL2.App.Services.Loc.T("Str_Status_Failed", "失败"), XCL2.App.Services.Loc.T("Str_Legacy_aeeb902fd37a5a0c", "已完成"), XCL2.App.Services.Loc.T("Str_Legacy_839bf5f1d1e5e260", "已取消") }, SelectedIndex = 0, Margin = new Thickness(0, 0, 5, 0), MinHeight = 28 };
        _downloadTypeFilter = new ComboBox { ItemsSource = new[] { XCL2.App.Services.Loc.T("Str_Legacy_d3ba738263e22535", "全部类型"), XCL2.App.Services.Loc.T("Str_Legacy_24a4c052a05cbfe5", "游戏实例"), XCL2.App.Services.Loc.T("Str_Legacy_6c8b337f577dba73", "运行环境"), XCL2.App.Services.Loc.T("Str_Legacy_bc3a73ce3a410c33", "模组与资源"), XCL2.App.Services.Loc.T("Str_Legacy_316ce8c55d6a23ce", "其他") }, SelectedIndex = 0, MinHeight = 28 };
        Grid.SetColumn(_downloadTypeFilter, 1); filters.Children.Add(_downloadStatusFilter); filters.Children.Add(_downloadTypeFilter);
        _downloadStatusFilter.SelectionChanged += (_, _) => RefreshDownloadFilter();
        _downloadTypeFilter.SelectionChanged += (_, _) => RefreshDownloadFilter();
        toolbar.Children.Add(filters);
        _downloadSpeedHost = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        _downloadSpeedText = new TextBlock { FontSize = 10, Text = XCL2.App.Services.Loc.T("Str_Legacy_2982279fe737794e", "等待真实传输数据"), TextTrimming = TextTrimming.CharacterEllipsis };
        _downloadSpeedText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _downloadSpeedCanvas = new Canvas { Height = 36, ClipToBounds = true, IsHitTestVisible = false };
        _downloadSpeedHost.Children.Add(_downloadSpeedText); _downloadSpeedHost.Children.Add(_downloadSpeedCanvas);
        toolbar.Children.Add(_downloadSpeedHost); grid.Children.Add(toolbar);
        _downloadFilteredView = CollectionViewSource.GetDefaultView(DownloadQueueService.Instance.Items);
        _downloadFilteredView.Filter = MatchesDownloadFilter;
        DownloadQueueItemsControl.ItemsSource = _downloadFilteredView;
        DownloadQueueItemsControl.AddHandler(ContextMenuOpeningEvent, new ContextMenuEventHandler(DownloadTaskContextMenuOpening));
        foreach (var item in DownloadQueueService.Instance.Items) item.PropertyChanged += DownloadItemUxChanged;
        DownloadQueueService.Instance.Items.CollectionChanged += DownloadItemsUxChanged;
        _downloadActivityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _downloadActivityTimer.Tick += (_, _) =>
        {
            foreach (var item in DownloadQueueService.Instance.Items.Where(entry => entry.IsRunning)) item.RefreshTiming();
            SampleDownloadSpeed();
        };
        DownloadQueuePopup.Opened += (_, _) => { RefreshDownloadFilter(); ResetDownloadSpeed(); SampleDownloadSpeed(); _downloadActivityTimer.Start(); };
        DownloadQueuePopup.Closed += (_, _) => { _downloadActivityTimer.Stop(); ResetDownloadSpeed(); };
        ProcessManager.Changed += UpdateGameDownloadLimit;
        ConfigService.Saved += UpdateGameDownloadLimit;
        ConfigService.Saved += RefreshDownloadDisplayUnits;
        _downloadGameMonitor = new DownloadGameActivityMonitor(
            () => BedrockLaunchService.GetRunningClientProcesses().Any(), DownloadTransferPolicy.SetGameRunning);
        UpdateGameDownloadLimit();
        Closed += (_, _) =>
        {
            _downloadActivityTimer.Stop(); ProcessManager.Changed -= UpdateGameDownloadLimit;
            ConfigService.Saved -= UpdateGameDownloadLimit;
            ConfigService.Saved -= RefreshDownloadDisplayUnits;
            _downloadGameMonitor?.Dispose();
            DownloadQueueService.Instance.Items.CollectionChanged -= DownloadItemsUxChanged;
            foreach (var item in DownloadQueueService.Instance.Items) item.PropertyChanged -= DownloadItemUxChanged;
        };
    }

    private async void ShowRequiredDownloadProgress(DownloadQueueItem item)
    {
        if (_isWindowClosed || item.Completion.IsCompleted) return;
        var dialog = new RequiredDownloadProgressDialog(item);
        try
        {
            _ = OverlayDialogService.ShowModalAsync(dialog, forceVisible: true);
            await item.Completion;
        }
        catch (Exception ex) { ErrorPresenter.LogFallback("显示必要下载进度", ex); }
        finally
        {
            if (!item.KeepRequiredProgressOnCompletion && OverlayDialogService.IsOpen(dialog)) dialog.Close();
        }
    }
    private void UpdateGameDownloadLimit()
    {
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(UpdateGameDownloadLimit)); return; }
        _downloadGameMonitor?.Update(ConfigService.Config.ReduceDownloadSpeedWhileGaming,
            DownloadQueueService.Instance.Items.Any(item => item.IsRunning), ProcessManager.Running.Count > 0);
    }
    private void RefreshDownloadDisplayUnits()
    {
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshDownloadDisplayUnits)); return; }
        foreach (var item in DownloadQueueService.Instance.Items.Concat(DownloadQueueService.Instance.RecentCompleted).Distinct())
            item.RefreshDisplayUnits();
        if (_downloadSpeedText != null && _downloadSpeedSamples.Count > 0)
            _downloadSpeedText.Text = XCL2.App.Services.Loc.F("Str_Legacy_8fdc87484b01e7ad", "已观测传输 {0}/秒 · 最近 60 秒", (DownloadTransferPolicy.FormatCapacity((long)_downloadSpeedSamples.Last())));
    }
    private void DownloadItemsUxChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        if (args.OldItems != null) foreach (DownloadQueueItem item in args.OldItems) item.PropertyChanged -= DownloadItemUxChanged;
        if (args.NewItems != null) foreach (DownloadQueueItem item in args.NewItems) item.PropertyChanged += DownloadItemUxChanged;
        RefreshDownloadFilter(); UpdateGameDownloadLimit();
    }
    private void DownloadItemUxChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(DownloadQueueItem.Status) or nameof(DownloadQueueItem.IsRunning))) return;
        RefreshDownloadFilter(); UpdateGameDownloadLimit();
    }
    private bool MatchesDownloadFilter(object value)
    {
        if (value is not DownloadQueueItem item) return false;
        if (!string.IsNullOrWhiteSpace(_downloadSearch?.Text) && !item.Name.Contains(_downloadSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        var categoryKey = (_downloadTypeFilter?.SelectedIndex ?? 0) switch
        { 1 => "game", 2 => "runtime", 3 => "resource", 4 => "other", _ => null };
        if (categoryKey != null && item.CategoryKey != categoryKey) return false;
        return (_downloadStatusFilter?.SelectedIndex ?? 0) switch
        {
            1 => item.Status == DownloadQueueItemStatus.Waiting,
            2 => item.IsRunning,
            3 => item.Status is DownloadQueueItemStatus.Paused or DownloadQueueItemStatus.Pausing,
            4 => item.Status == DownloadQueueItemStatus.Failed,
            5 => item.Status == DownloadQueueItemStatus.Completed,
            6 => item.Status is DownloadQueueItemStatus.Canceled or DownloadQueueItemStatus.Canceling,
            _ => true
        };
    }
    private void RefreshDownloadFilter()
    {
        if (_downloadFilteredView == null) return;
        _downloadFilteredView.Refresh();
        var empty = _downloadFilteredView.IsEmpty;
        DownloadQueueEmptyHint.Text = DownloadQueueService.Instance.Items.Count == 0 ? XCL2.App.Services.Loc.T("Str_DownloadQueue_Empty", "暂无下载任务") : XCL2.App.Services.Loc.T("Str_DownloadQueue_NoMatch", "无匹配任务，请清除筛选");
        DownloadQueueEmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ShowDownloadManagementMenu(Button owner)
    {
        var menu = new ContextMenu();
        var retry = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_4b6575249bcdc349", "仅重试失败任务"), IsEnabled = DownloadQueueService.Instance.Items.Any(entry => entry.Status == DownloadQueueItemStatus.Failed && entry.CanResume) };
        retry.Click += (_, _) => { var count = DownloadQueueService.Instance.RetryFailed(); ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_586d5175fae46236", "已重新排队 {0} 个失败任务", (count))); };
        menu.Items.Add(retry);
        var pauseAll = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_d0511128ac46ccb2", "暂停全部可安全暂停的任务"), IsEnabled = DownloadQueueService.Instance.Items.Any(entry => entry.CanPause || (entry.CanMoveWaiting && entry.SupportsPause)) };
        pauseAll.Click += (_, _) => ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_58d40f6264d1f4eb", "已请求暂停 {0} 个任务；安全的等待项一并暂停，不可暂停的安装任务保持原状态。", (DownloadQueueService.Instance.PauseAllSafe())));
        menu.Items.Add(pauseAll);
        var cancelWaiting = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_4c4b399211ee7f9e", "选择并取消等待任务…"), IsEnabled = DownloadQueueService.Instance.Items.Any(entry => entry.CanMoveWaiting) };
        cancelWaiting.Click += (_, _) => OpenWaitingTaskSelection(); menu.Items.Add(cancelWaiting);
        var recent = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_d0155dfe78065ec6", "本次会话最近完成"), IsEnabled = DownloadQueueService.Instance.RecentCompleted.Count > 0 };
        foreach (var completed in DownloadQueueService.Instance.RecentCompleted)
        {
            var entry = completed;
            var task = new MenuItem { Header = completed.Name, ToolTip = completed.Name };
            var detail = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_a7ee48f3b62bb4dd", "查看详情与定位文件…") };
            detail.Click += (_, _) => OpenDownloadTaskDetails(entry); task.Items.Add(detail); recent.Items.Add(task);
        }
        menu.Items.Add(recent);
        var clearFilters = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_9dd50f2750e657e5", "清除搜索与筛选") };
        clearFilters.Click += (_, _) => { _downloadSearch!.Clear(); _downloadStatusFilter!.SelectedIndex = 0; _downloadTypeFilter!.SelectedIndex = 0; RefreshDownloadFilter(); };
        menu.Items.Add(clearFilters); menu.Items.Add(new Separator());
        var selectedDisplayUnit = Enum.IsDefined(ConfigService.Config.DownloadDisplayUnit)
            ? ConfigService.Config.DownloadDisplayUnit : DownloadDisplayUnit.Automatic;
        var displayUnit = new MenuItem { Header = XCL2.App.Services.Loc.F("Str_Legacy_fae4654dd583bf4c", "显示单位（{0}）", (DownloadUnitLabel(selectedDisplayUnit))),
            ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_83e9d328ccee27f8", "容量与速度使用相同单位；KB、MB、GB 按 1024 换算。自动沿用启动器的容量显示偏好。") };
        foreach (var unit in Enum.GetValues<DownloadDisplayUnit>())
        {
            var choice = new MenuItem { Header = DownloadUnitLabel(unit), IsCheckable = true,
                IsChecked = selectedDisplayUnit == unit };
            choice.Click += (_, _) =>
            {
                ConfigService.Config.DownloadDisplayUnit = unit;
                CheckDownloadMenuChoice(displayUnit, choice);
                displayUnit.Header = XCL2.App.Services.Loc.F("Str_Legacy_fae4654dd583bf4c", "显示单位（{0}）", (DownloadUnitLabel(unit)));
                ConfigService.Save();
            };
            displayUnit.Items.Add(choice);
        }
        menu.Items.Add(displayUnit);
        var concurrency = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_d5854abf9a988574", "同时执行的任务数") };
        foreach (var limit in new[] { 0, 1, 2, 3, 4, 8 })
        {
            var choice = new MenuItem { Header = limit == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_9dc01aff45f239b7", "不限制（原有行为）") : XCL2.App.Services.Loc.F("Str_Legacy_74696bdb85171040", "{0} 个", (limit)), IsCheckable = true, IsChecked = ConfigService.Config.DownloadTaskConcurrency == limit };
            choice.Click += (_, _) => { ConfigService.Config.DownloadTaskConcurrency = limit; CheckDownloadMenuChoice(concurrency, choice); ConfigService.Save(); DownloadQueueService.Instance.RefreshScheduling(); };
            concurrency.Items.Add(choice);
        }
        menu.Items.Add(concurrency);
        var speed = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_7e24f1835ab5c090", "总下载速度上限") };
        foreach (var limit in new[] { 0, 128, 512, 1024, 2048, 5120, 10240 })
        {
            var choice = new MenuItem { Header = limit == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_4a66af00cc95c159", "不限速") : DownloadSpeedLimitLabel(limit), IsCheckable = true, IsChecked = ConfigService.Config.DownloadSpeedLimitKBps == limit };
            choice.Click += (_, _) => { ConfigService.Config.DownloadSpeedLimitKBps = limit; CheckDownloadMenuChoice(speed, choice); ConfigService.Save(); };
            speed.Items.Add(choice);
        }
        menu.Items.Add(speed);
        var gaming = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_c8ffece8bca7052b", "游戏运行时降低下载速度"), IsCheckable = true, IsChecked = ConfigService.Config.ReduceDownloadSpeedWhileGaming };
        gaming.Click += (_, _) => { ConfigService.Config.ReduceDownloadSpeedWhileGaming = gaming.IsChecked; ConfigService.Save(); UpdateGameDownloadLimit(); };
        menu.Items.Add(gaming);
        var gamingSpeed = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_dfb0a73aeb7649fd", "游戏运行时的速度上限") };
        foreach (var limit in new[] { 128, 512, 1024, 2048, 5120 })
        {
            var choice = new MenuItem { Header = DownloadSpeedLimitLabel(limit), IsCheckable = true, IsChecked = ConfigService.Config.GamingDownloadSpeedLimitKBps == limit };
            choice.Click += (_, _) => { ConfigService.Config.GamingDownloadSpeedLimitKBps = limit; CheckDownloadMenuChoice(gamingSpeed, choice); ConfigService.Save(); };
            gamingSpeed.Items.Add(choice);
        }
        menu.Items.Add(gamingSpeed);
        menu.Items.Add(new Separator());
        var help = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_da67dc26733f5c20", "下载管理帮助") };
        help.Click += (_, _) => OfflineHelpService.Show("downloads"); menu.Items.Add(help);
        owner.ContextMenu = menu; menu.PlacementTarget = owner; menu.IsOpen = true;
    }
    private static string DownloadUnitLabel(DownloadDisplayUnit unit)
        => Enum.IsDefined(unit) && unit != DownloadDisplayUnit.Automatic ? unit.ToString() : XCL2.App.Services.Loc.T("Str_Legacy_083400b9d811e0dd", "自动");
    private string DownloadSpeedLimitLabel(int kibibytes)
        => ConfigService.Config.DownloadDisplayUnit == DownloadDisplayUnit.Automatic
            ? XCL2.App.Services.Loc.F("Str_Legacy_60ec6bf392cb2591", "{0} KiB/秒", (kibibytes)) : XCL2.App.Services.Loc.F("Str_Legacy_52a3561ecffc40d9", "{0}/秒", (DownloadTransferPolicy.FormatCapacity((long)kibibytes * 1024)));
    private static void CheckDownloadMenuChoice(MenuItem group, MenuItem selected)
    {
        foreach (var item in group.Items.OfType<MenuItem>()) item.IsChecked = ReferenceEquals(item, selected);
    }
    private void DownloadTaskContextMenuOpening(object sender, ContextMenuEventArgs args)
    {
        var current = args.OriginalSource as DependencyObject;
        DownloadQueueItem? item = null;
        while (current != null)
        {
            if (current is FrameworkElement element && element.DataContext is DownloadQueueItem entry) { item = entry; break; }
            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        if (item == null) return;
        var selected = item;
        var menu = new ContextMenu();
        var up = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_6cadf361c3e690f0", "上移等待任务"), IsEnabled = item.CanMoveWaiting };
        up.Click += (_, _) => DownloadQueueService.Instance.MoveWaiting(selected, -1); menu.Items.Add(up);
        var down = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_8d64f5b8831b8560", "下移等待任务"), IsEnabled = item.CanMoveWaiting };
        down.Click += (_, _) => DownloadQueueService.Instance.MoveWaiting(selected, 1); menu.Items.Add(down);
        var explanation = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_027e4bb22795cd5b", "任务详情、备注与文件…") };
        explanation.Click += (_, _) => OpenDownloadTaskDetails(selected);
        menu.Items.Add(explanation);
        var cleanup = new MenuItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_96aae44038c15f11", "清理本任务临时缓存…"), IsEnabled = !item.IsRunning && !item.IsCleaningUp };
        cleanup.Click += async (_, _) =>
        {
            if (selected.IsRunning || selected.IsCleaningUp) return;
            if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.T("Str_Legacy_4d44ae55f849acba", "清理本任务记录的下载临时缓存，下次继续时重新下载未完成部分。是否继续？"), XCL2.App.Services.Loc.T("Str_Legacy_c4298bfbd1d82de0", "清理任务缓存"))) return;
            if (selected.IsRunning || selected.IsCleaningUp) return;
            try { await DownloadQueueService.Instance.CleanupRecordedPartsAsync(selected); }
            catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_917d93b1827a9362", "未完成清理：{0}", (ex.Message))); }
        };
        menu.Items.Add(cleanup);
        args.Handled = true;
        menu.PlacementTarget = DownloadQueueItemsControl; menu.IsOpen = true;
    }
    private void ResetDownloadSpeed()
    {
        _downloadSpeedSamples.Clear(); _downloadSpeedLastBytes = 0; _downloadSpeedLastTick = 0; _downloadSpeedHasBytes = false;
        _downloadSpeedCanvas?.Children.Clear();
        if (_downloadSpeedText != null) _downloadSpeedText.Text = XCL2.App.Services.Loc.T("Str_Legacy_2982279fe737794e", "等待真实传输数据");
    }
    private void SampleDownloadSpeed()
    {
        if (_downloadSpeedHost == null || _downloadSpeedCanvas == null || _downloadSpeedText == null) return;
        var enabled = ConfigService.Config.Ux50DownloadSpeedGraph && DownloadQueuePopup.IsOpen;
        _downloadSpeedHost.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) { ResetDownloadSpeed(); return; }
        // 包括刚完成但尚未从列表收起的任务，避免终态转换导致总字节数突然回退。
        var bytes = DownloadQueueService.Instance.Items.Concat(DownloadQueueService.Instance.RecentCompleted)
            .Distinct().Sum(item => item.TransferObservation.ReceivedBytes);
        var now = Stopwatch.GetTimestamp();
        if (_downloadSpeedLastTick != 0 && bytes >= _downloadSpeedLastBytes)
        {
            var elapsed = Stopwatch.GetElapsedTime(_downloadSpeedLastTick, now).TotalSeconds;
            if (elapsed > 0 && (_downloadSpeedHasBytes || bytes > _downloadSpeedLastBytes))
            {
                _downloadSpeedHasBytes = true;
                var speed = (bytes - _downloadSpeedLastBytes) / elapsed;
                _downloadSpeedSamples.Enqueue(speed); while (_downloadSpeedSamples.Count > 60) _downloadSpeedSamples.Dequeue();
                _downloadSpeedText.Text = XCL2.App.Services.Loc.F("Str_Legacy_8fdc87484b01e7ad", "已观测传输 {0}/秒 · 最近 60 秒", (DownloadTransferPolicy.FormatCapacity((long)speed)));
                _downloadSpeedText.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_7d532e5fb03bf499", "仅统计接入统一下载器的真实网络字节；关闭面板即清除曲线，不累计后台历史。");
            }
        }
        _downloadSpeedLastBytes = bytes; _downloadSpeedLastTick = now;
        _downloadSpeedCanvas.Children.Clear();
        var values = _downloadSpeedSamples.ToArray(); if (values.Length < 2) return;
        var width = _downloadSpeedCanvas.ActualWidth; if (width <= 0) return;
        var maximum = Math.Max(1, values.Max());
        var line = new Polyline { StrokeThickness = 1.5 };
        line.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        for (var i = 0; i < values.Length; i++) line.Points.Add(new Point(i * width / (values.Length - 1), 34 - 32 * values[i] / maximum));
        _downloadSpeedCanvas.Children.Add(line);
    }
    private static TextBlock DownloadDetailText(string text) => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private static Button DownloadActionButton(string label)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 8, 4), Padding = new Thickness(10, 5, 10, 5), MinHeight = 30 };
        button.SetResourceReference(StyleProperty, "SecondaryButton"); return button;
    }
    private OverlayDialogControl DownloadDetailDialog(string title, StackPanel body)
    {
        DownloadQueuePopup.IsOpen = false;
        body.Margin = new Thickness(18); body.MaxWidth = 600;
        body.Children.Insert(0, new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var dialog = new OverlayDialogControl { Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, MaxHeight = Math.Max(240, ActualHeight - 80) };
        var close = DownloadActionButton(XCL2.App.Services.Loc.T("Str_Common_Close", "关闭")); close.Click += (_, _) => dialog.Close(); body.Children.Add(close);
        return dialog;
    }
    private void OpenWaitingTaskSelection()
    {
        var entries = DownloadQueueService.Instance.Items.Where(entry => entry.CanMoveWaiting).ToArray();
        if (entries.Length == 0) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_1724d2819ee7b3b5", "当前没有等待执行的任务。")); return; }
        var body = new StackPanel();
        body.Children.Add(DownloadDetailText(XCL2.App.Services.Loc.T("Str_Legacy_87b9515c5d295292", "仅取消你勾选且仍在等待的任务。已经开始的任务不会被本操作中断，已有文件会保留。")));
        var checks = entries.Select(entry => new CheckBox { Content = new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480 }, Tag = entry, Margin = new Thickness(0, 4, 0, 4), ToolTip = entry.Name }).ToArray();
        var list = new StackPanel(); foreach (var check in checks) list.Children.Add(check);
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = Math.Clamp(ActualHeight - 350, 100, 280), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var selectAll = DownloadActionButton(XCL2.App.Services.Loc.T("Str_Legacy_4784a2100b5aa936", "选择当前全部等待任务")); selectAll.Click += (_, _) => { foreach (var check in checks) check.IsChecked = true; }; body.Children.Add(selectAll);
        var cancel = DownloadActionButton(XCL2.App.Services.Loc.T("Str_Legacy_46594e64cec9c227", "取消勾选任务…"));
        var dialog = DownloadDetailDialog(XCL2.App.Services.Loc.T("Str_Legacy_41bfb52a2ab03754", "选择等待任务"), body);
        cancel.Click += (_, _) =>
        {
            var selected = checks.Where(check => check.IsChecked == true).Select(check => (DownloadQueueItem)check.Tag)
                .Where(entry => entry.CanMoveWaiting && DownloadQueueService.Instance.Items.Contains(entry)).ToArray();
            if (selected.Length == 0) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_ea551e1623032f71", "请勾选仍在等待的任务。")); return; }
            if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_65113ff1ed67f242", "确认取消 {0} 个仍在等待的任务？本次排队不再执行，已有文件不会被删除。", (selected.Length)), XCL2.App.Services.Loc.T("Str_Legacy_ed6058102a5ed1ec", "取消等待任务"))) return;
            var count = DownloadQueueService.Instance.CancelSelectedWaiting(selected);
            dialog.Close(); ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_3ecb45b9b6094310", "已取消 {0} 个等待任务；已经开始的任务保持原状态。", (count)));
        };
        body.Children.Insert(body.Children.Count - 1, cancel); dialog.Show();
    }
    private async void OpenDownloadTaskDetails(DownloadQueueItem item)
    {
        var body = new StackPanel();
        if (ConfigService.Config.Ux50DownloadShowOrigin) body.Children.Add(DownloadDetailText(XCL2.App.Services.Loc.F("Str_Legacy_61a6282e4ecfdf5f", "发起页面：{0}", (item.OriginPage))));
        var progress = DownloadDetailText(""); body.Children.Add(progress);
        void RefreshProgress()
        {
            var stage = item.TransferStageText;
            progress.Text = item.StatusText + "\n" + item.ActivityText + (stage.Length == 0 ? "" : "\n" + stage)
                + (string.IsNullOrWhiteSpace(item.StateReason) ? "" : "\n" + item.StateReason)
                + (string.IsNullOrWhiteSpace(item.DetailText) ? "" : "\n" + item.DetailText)
                + "\n" + (string.IsNullOrWhiteSpace(item.TaskExplanation) ? XCL2.App.Services.Loc.T("Str_Legacy_296a7230f9beefda", "完整文件会保留；临时文件能否续传由下载方式决定。") : item.TaskExplanation);
        }
        RefreshProgress();
        body.Children.Add(DownloadDetailText(XCL2.App.Services.Loc.T("Str_Legacy_b1ef413b529db299", "个人备注（最多 200 字，只随本会话任务保留，不修改真实文件名）：")));
        var note = new TextBox { Text = item.Remark, MaxLength = 200, MinHeight = 30, Margin = new Thickness(0, 0, 0, 5) };
        System.Windows.Automation.AutomationProperties.SetName(note, XCL2.App.Services.Loc.T("Str_Legacy_516962106e121719", "下载任务个人备注")); body.Children.Add(note);
        var saveNote = DownloadActionButton(XCL2.App.Services.Loc.T("Str_Legacy_66efa6643600fe78", "保存备注")); saveNote.Click += (_, _) => { item.Remark = note.Text; ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_aa0d18cb6164128b", "备注已保存到本次任务。")); }; body.Children.Add(saveNote);
        var disk = DownloadDetailText(XCL2.App.Services.Loc.T("Str_Legacy_3338827355c2f13e", "磁盘可用空间：点击刷新后读取；不是完整安装所需空间估算。")); body.Children.Add(disk);
        var refreshDisk = DownloadActionButton(XCL2.App.Services.Loc.T("Str_Legacy_0192164714fcd22e", "刷新目标磁盘空间"));
        refreshDisk.Click += async (_, _) =>
        {
            refreshDisk.IsEnabled = false;
            var target = item.TransferObservation.TargetPath ?? item.TargetFolderPath;
            try
            {
                var result = await Task.Run(() =>
                {
                    if (string.IsNullOrWhiteSpace(target)) return "此任务尚未提供实际目标路径，暂不可读取。";
                    var root = Path.GetPathRoot(Path.GetFullPath(target));
                    if (string.IsNullOrWhiteSpace(root)) return "无法确定目标磁盘。";
                    return root + " 可用 " + DownloadTransferPolicy.FormatCapacity(new DriveInfo(root).AvailableFreeSpace) + " · " + DateTime.Now.ToString("HH:mm:ss");
                });
                disk.Text = result;
            }
            catch (Exception ex) { disk.Text = XCL2.App.Services.Loc.F("Str_Legacy_279ff08fae703ba5", "读取失败：{0}", (ex.Message)); }
            finally { refreshDisk.IsEnabled = true; }
        }; body.Children.Add(refreshDisk);
        if (item.Status == DownloadQueueItemStatus.Completed)
        {
            body.Children.Add(DownloadDetailText(XCL2.App.Services.Loc.T("Str_Legacy_4d4190d67b113b7d", "已记录的完成文件（安装程序可能已经移动或删除原下载文件）：")));
            var files = item.TransferObservation.CompletedPaths().Where(File.Exists).ToArray();
            if (files.Length == 0) body.Children.Add(DownloadDetailText(XCL2.App.Services.Loc.T("Str_Legacy_85287bb4c012cd27", "没有仍可定位的已记录文件。")));
            foreach (var path in files)
            {
                var file = path;
                var fileRow = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                fileRow.ColumnDefinitions.Add(new ColumnDefinition()); fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                fileRow.Children.Add(new TextBlock { Text = Path.GetFileName(path), ToolTip = path, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                var locate = DownloadActionButton(XCL2.App.Services.Loc.T("Str_Legacy_359a515900979825", "定位文件")); locate.ToolTip = path;
                Grid.SetColumn(locate, 1); fileRow.Children.Add(locate);
                locate.Click += (_, _) =>
                {
                    if (!File.Exists(file)) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_25f5d1d1ca005027", "文件已移动或删除。")); return; }
                    try
                    {
                        ShellLocationService.SelectFile(file);
                    }
                    catch (Exception ex) { ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_34ef5684a7dba1d5", "无法定位文件：{0}", (ex.Message))); }
                }; body.Children.Add(fileRow);
            }
        }
        var dialog = DownloadDetailDialog(item.Name, body);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => RefreshProgress();
        timer.Start();
        try { await OverlayDialogService.ShowModalAsync(dialog); }
        finally { timer.Stop(); }
    }

}
