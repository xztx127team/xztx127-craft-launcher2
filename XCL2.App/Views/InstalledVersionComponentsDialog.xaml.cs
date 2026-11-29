using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class InstalledVersionComponentsDialog : OverlayDialogControl, IOverlayDialogDismissGuard, IOverlayHostCloseGuard
{
    private readonly MainWindow _owner;
    private readonly string _root;
    private readonly GameVersion _version;
    private readonly bool _deferModNavigation;
    private string? _buildSelectionMinecraft;
    private ServerCoreType _buildSelectionLoader;
    private ServerCoreBuild? _retainedBuildSelection;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _query;
    private VersionManifestRoot? _manifest;
    private DownloadQueueItem? _operation;
    private InstanceMigrationResult? _lastMigration;
    private bool _ready, _suppress, _busy, _loading, _refreshingContext, _inventoryReady;
    private bool _composite;
    private string? _componentBackup;
    private bool IsMigration => MigrateGameCheck.IsChecked == true;
    private IReadOnlyList<InstalledComponent> _components = Array.Empty<InstalledComponent>();
    private long _generation;
    public bool Changed { get; private set; }
    public bool NavigateToModsRequested { get; private set; }
    public bool IsHostCloseBlocked => _busy;

    public InstalledVersionComponentsDialog(MainWindow owner, string minecraftRoot, GameVersion version, bool deferModNavigation = false)
    {
        _owner = owner;
        _root = minecraftRoot;
        _version = version;
        _deferModNavigation = deferModNavigation;
        InitializeComponent();
        InstanceTitle.Text = version.Id;
        CurrentDescription.Text = Describe(version.McVersion, ParseLoader(version.ModLoader), version.ModLoaderVersion);
        var loader = ParseLoader(version.ModLoader).ToString();
        LoaderCombo.SelectedItem = LoaderCombo.Items.Cast<ComboBoxItem>().First(item => (string)item.Tag == loader);
        JavaPathBox.Text = owner.ConfigService.Config.JavaPath ?? "";
        MigrationBackupPath.Text=owner.ConfigService.Config.InstanceMigrationBackupDirectory ?? "";
        SkipBackupCheck.IsChecked=!owner.ConfigService.Config.InstanceMigrationRequireDurableBackup;
        CleanModsCheck.IsChecked=owner.ConfigService.Config.InstanceMigrationCleanModsBeforeTest;
        OverlayViewportSizing.Observe(this,owner,available=>
        {
            Width=Math.Min(680,available.Width);Height=Math.Min(780,available.Height);
            MigrationRoot.Margin=new Thickness(Height<320?10:20);
            MigrationHeading.Visibility=Height<250?Visibility.Collapsed:Visibility.Visible;
            MigrationFooter.MaxHeight=Math.Max(1,Height*.35);
        });
        _ready = true;
        Loaded += OnLoaded;
        OverlayClosed += (_, _) =>
        {
            _ready = false;
            ++_generation;
            BackgroundCatalogRequest.Cancel(_lifetime);
            BackgroundCatalogRequest.Cancel(_query);
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await RefreshContextAsync();
    }

    private async Task RefreshContextAsync()
    {
        if (!_ready || _busy || _refreshingContext) return;
        _refreshingContext = true;
        _inventoryReady = false;
        ++_generation;
        BackgroundCatalogRequest.Cancel(_query);
        _loading = false;
        SelectionPanel.IsEnabled = false;
        ComponentList.IsEnabled = false;
        ReplaceCompositeCheck.IsEnabled = false;
        ApplyButton.IsEnabled = false;
        StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_b7d2d1c6db57129d", "正在读取已安装版本与组件…");
        try
        {
            await InstanceMigrationService.RecoverAsync(_root, _version.Id, EnsureIdleAsync, _lifetime.Token);
            await InstalledVersionMaintenanceService.RecoverAsync(_root, _version.Id, EnsureIdleAsync, _lifetime.Token);
            await RefreshInventoryAsync();
            if (!_ready) return;
            _inventoryReady = true;
            await LoadManifestAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_ready) StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_a74b587f4ae527ec", "{0}\n处理后可点“刷新列表”重试。", (ex.Message)); }
        finally
        {
            _refreshingContext = false;
            if (_ready)
            {
                SelectionPanel.IsEnabled = true;
                ComponentList.IsEnabled = true;
                ReplaceCompositeCheck.IsEnabled = true;
                RefreshButton.IsEnabled = true;
                UpdateSummary();
            }
        }
    }

    private async Task RefreshInventoryAsync()
    {
        var config = _owner.ConfigService.Config;
        var gameDirectory = InstanceDirectoryLayout.Resolve(config,_root,_version.Id).DirectoryFor("mods");
        gameDirectory=Path.GetDirectoryName(gameDirectory)!;
        var inventory = await Task.Run(() =>
        {
            var profiles = InstalledComponentInventory.ReadProfiles(_root, _version.Id);
            var actual = VersionInfoResolver.Resolve(ComponentProfileTransaction.VersionDirectory(_root, _version.Id), _version.Id, null);
            var components = InstalledComponentInventory.FromProfiles(profiles)
                .Concat(InstalledComponentInventory.FromMods(gameDirectory, _lifetime.Token)).ToArray();
            return (actual, components);
        }, _lifetime.Token);
        _components = inventory.components;
        if (!_ready) return;
        _version.McVersion = inventory.actual.McVersion;
        _version.ModLoader = inventory.actual.ModLoader;
        _version.ModLoaderVersion = inventory.actual.ModLoaderVersion;
        CurrentDescription.Text = Describe(_version.McVersion, ParseLoader(_version.ModLoader), _version.ModLoaderVersion);
        ComponentList.ItemsSource = _components;
        _composite = InstalledComponentInventory.NeedsCompositeConfirmation(_components);
        ReplaceCompositeCheck.Visibility = _composite ? Visibility.Visible : Visibility.Collapsed;
        CompositeNotice.Visibility = ReplaceCompositeCheck.Visibility;
        ReplaceCompositeCheck.IsChecked = false;
        RemoveLoaderButton.Content = _composite ? XCL2.App.Services.Loc.T("Str_Legacy_33faf162f45871c3", "移除全部启动组件") : XCL2.App.Services.Loc.T("Str_Legacy_f0e090a3d22c734e", "移除加载器");
        BackupFolderButton.IsEnabled = (await Task.Run(() => InstanceBackupService.ListBackups(_root, _version.Id), _lifetime.Token)).Count > 0;
        RestoreMigrationContext();
    }

    private static ServerCoreType ParseLoader(string? loader) => loader switch
    {
        "Fabric" => ServerCoreType.Fabric, "Legacy Fabric" or "LegacyFabric" => ServerCoreType.LegacyFabric,
        "Forge" => ServerCoreType.Forge, "NeoForge" => ServerCoreType.NeoForge,
        "Quilt" => ServerCoreType.Quilt, "OptiFine" => ServerCoreType.OptiFine, _ => ServerCoreType.Vanilla
    };
    private ServerCoreType SelectedLoader => LoaderCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
        Enum.TryParse<ServerCoreType>(tag, out var loader) ? loader : ServerCoreType.Vanilla;
    private static string Describe(string minecraft, ServerCoreType loader, string? build) =>
        "Minecraft " + minecraft + " · " + (loader == ServerCoreType.Vanilla ? "原版" :
            (loader == ServerCoreType.LegacyFabric ? "Legacy Fabric" : loader.ToString()) + " " + build);

    private async Task LoadManifestAsync()
    {
        if (_busy || !_ready) return;
        _loading = true;
        ApplyButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_3fdb4c30dddf976c", "正在获取 Minecraft 版本列表…");
        try
        {
            var source = _owner.ConfigService.Config.Source;
            var manifest = await BackgroundCatalogRequest.RunAsync(async token =>
            {
                using var catalog = new DownloadService(source);
                return await catalog.GetVersionManifestAsync(token).ConfigureAwait(false);
            }, TimeSpan.FromSeconds(30), _lifetime.Token);
            if (!_ready) return;
            _manifest = manifest;
            PopulateMinecraftVersions();
            await LoadBuildsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_ready) StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_4f34259e1fbb7bba", "无法获取版本列表：{0}", (ex.Message)); }
        finally { if (_ready) { RefreshButton.IsEnabled = true; _loading = false; UpdateSummary(); } }
    }

    private void PopulateMinecraftVersions()
    {
        if (_manifest == null) return;
        var selected = IsMigration ? MinecraftCombo.SelectedItem as string ?? _version.McVersion : _version.McVersion;
        _suppress = true;
        try
        {
            MinecraftCombo.ItemsSource = _manifest.Versions.Where(item => IncludeSnapshots.IsChecked == true ||
                item.GetCategory() == VersionCategory.Release || item.Id == selected || item.Id == _version.McVersion)
                .SortNewestFirst().Select(item => item.Id).ToArray();
            MinecraftCombo.SelectedItem = selected;
            // Do not silently choose an unrelated latest game release when the current version is unknown.
        }
        finally { _suppress = false; }
    }

    private async Task LoadBuildsAsync()
    {
        if (!_ready || _busy) return;
        var generation = ++_generation;
        BackgroundCatalogRequest.Cancel(_query);
        using var query = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _query = query;
        _loading = true;
        var loader = SelectedLoader;
        var minecraft = MinecraftCombo.SelectedItem as string;
        var previousSelection = _buildSelectionMinecraft == minecraft && _buildSelectionLoader == loader
            ? BuildCombo.SelectedItem as ServerCoreBuild ?? _retainedBuildSelection : null;
        _buildSelectionMinecraft = minecraft;
        _buildSelectionLoader = loader;
        _retainedBuildSelection = previousSelection;
        BuildCombo.ItemsSource = null;
        BuildCombo.IsEnabled = false;
        LatestButton.IsEnabled = false;
        ApplyButton.IsEnabled = false;
        BuildPanel.Visibility = loader == ServerCoreType.Vanilla ? Visibility.Collapsed : Visibility.Visible;
        JavaPanel.Visibility = loader is ServerCoreType.Forge or ServerCoreType.NeoForge or ServerCoreType.OptiFine
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummary();
        try
        {
            if (minecraft == null) { StatusText.Text = XCL2.App.Services.Loc.T("Str_Cs_Please_Choose_A_Minecraft_Version", "请选择 Minecraft 版本。"); return; }
            if (loader == ServerCoreType.Vanilla) { StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_398a422691d0552b", "将使用纯净原版；已有模组文件保留。"); return; }
            StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_bf7269f8b5f2a92f", "正在查询该 Minecraft 版本可用的组件…");
            var source = _owner.ConfigService.Config.Source;
            var builds = await BackgroundCatalogRequest.RunAsync(async token =>
            {
                using var loaders = new ClientLoaderInstallService(source);
                return loader switch
                {
                    ServerCoreType.Fabric => await loaders.GetFabricLoaderVersionsAsync(minecraft, token),
                    ServerCoreType.LegacyFabric => await loaders.GetLegacyFabricLoaderVersionsAsync(minecraft, token),
                    ServerCoreType.Quilt => await loaders.GetQuiltLoaderVersionsAsync(minecraft, token),
                    ServerCoreType.Forge => await loaders.GetForgeInstallerVersionsAsync(minecraft, token),
                    ServerCoreType.NeoForge => (await loaders.GetNeoForgeVersionsAsync(token))
                        .Where(build => ComponentProfileComposer.MinecraftForNeoForge(build) == minecraft)
                        .Select(build => new ServerCoreBuild { DisplayVersion = build, IsRecommended = !build.Contains('-') }).ToList(),
                    ServerCoreType.OptiFine => await loaders.GetOptiFineVersionsAsync(minecraft, token),
                    _ => new List<ServerCoreBuild>()
                };
            }, TimeSpan.FromSeconds(30), query.Token);
            if (!_ready || generation != _generation || query.IsCancellationRequested) return;
            BuildCombo.ItemsSource = builds;
            var sameLoader = loader == ParseLoader(_version.ModLoader);
            BuildCombo.SelectedItem = ComponentBuildSelection.Select(builds, _version.McVersion,
                ParseLoader(_version.ModLoader).ToString(), _version.ModLoaderVersion,
                minecraft, loader.ToString(), previousSelection);
            _retainedBuildSelection = BuildCombo.SelectedItem as ServerCoreBuild ?? previousSelection;
            BuildCombo.IsEnabled = builds.Count > 0;
            LatestButton.IsEnabled = builds.Any(build => build.IsRecommended);
            StatusText.Text = builds.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_09c77bf082fcfbfe", "该 Minecraft 版本暂时没有可用构建，请选择其他版本或组件。") :
                BuildCombo.SelectedItem == null ? XCL2.App.Services.Loc.T("Str_Legacy_c03c74f8d23e2958", "原加载器版本或上次选择不在兼容列表中。请明确选择目标版本；不会自动更换为推荐版。") :
                sameLoader && minecraft != _version.McVersion ? XCL2.App.Services.Loc.F("Str_Legacy_31747ac3ddcf3b72", "找到 {0} 个兼容构建，已保留兼容的加载器版本。请核对上方修改摘要。", (builds.Count)) :
                XCL2.App.Services.Loc.F("Str_Legacy_c746d7a54b053dfb", "找到 {0} 个兼容构建。可选择升级、降级或重新安装当前版本。", (builds.Count));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_ready && generation == _generation) StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_3089c826e39eca4c", "无法获取组件版本：{0}", (ex.Message)); }
        finally
        {
            if (ReferenceEquals(_query, query)) _query = null;
            if (_ready && generation == _generation) { _loading = false; UpdateSummary(); }
        }
    }

    private void UpdateSummary()
    {
        if (!_ready) return;
        var minecraft = MinecraftCombo.SelectedItem as string;
        var build = BuildCombo.SelectedItem as ServerCoreBuild;
        ChangeSummary.Text = minecraft == null ? XCL2.App.Services.Loc.T("Str_Legacy_57303f5a47a66eb2", "选择目标版本后，这里会显示完整的修改内容。") :
            CurrentDescription.Text + (_composite ? XCL2.App.Services.Loc.F("Str_Legacy_aaecd786aba34ebf", "\n将替换：{0}", (string.Join("、", _components.Where(component => !component.IsMod).Select(component => component.Name + " " + component.Version)))) : "") +
            "\n→ " + Describe(minecraft, SelectedLoader, build?.DisplayVersion);
        ApplyButton.IsEnabled = _inventoryReady && !_refreshingContext && !_busy && !_loading && minecraft != null &&
            (SelectedLoader == ServerCoreType.Vanilla || build != null) && (!_composite || ReplaceCompositeCheck.IsChecked == true);
        var hasLoader = _components.Any(component => !component.IsMod);
        ApplyButton.Content = ComponentChangeDescription.Describe(_version.McVersion,
            ParseLoader(_version.ModLoader).ToString(), _version.ModLoaderVersion, minecraft ?? _version.McVersion,
            SelectedLoader.ToString(), build?.DisplayVersion, hasLoader, _composite);
        RemoveLoaderButton.IsEnabled = hasLoader && !_busy;

    }

    private async void Selection_Changed(object sender, SelectionChangedEventArgs e) { if (_ready && _inventoryReady && !_refreshingContext && !_suppress) await LoadBuildsAsync(); }
    private void Build_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Clearing the visual list during a request must not forget a deliberate
        // downgrade/update selection if that refresh times out or is canceled.
        if (_ready && !_loading)
        {
            _retainedBuildSelection = BuildCombo.SelectedItem as ServerCoreBuild;
            _buildSelectionMinecraft = MinecraftCombo.SelectedItem as string;
            _buildSelectionLoader = SelectedLoader;
        }
        UpdateSummary();
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshContextAsync();
    private async void IncludeSnapshots_Click(object sender, RoutedEventArgs e)
    {
        if (!_inventoryReady || _refreshingContext) return;
        PopulateMinecraftVersions();
        await LoadBuildsAsync();
    }
    private void Latest_Click(object sender, RoutedEventArgs e)
    {
        BuildCombo.SelectedItem = BuildCombo.Items.Cast<ServerCoreBuild>().FirstOrDefault(build => build.IsRecommended);
        UpdateSummary();
    }
    private void RemoveLoader_Click(object sender, RoutedEventArgs e) => LoaderCombo.SelectedIndex = 0;
    private async void MigrateGame_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _busy) return;
        MinecraftCombo.IsEnabled = IsMigration;
        IncludeSnapshots.Visibility = MigrationBackupPanel.Visibility = MigrationWarning.Visibility =
            IsMigration ? Visibility.Visible : Visibility.Collapsed;
        MaintenanceModeHint.Text = IsMigration
            ? XCL2.App.Services.Loc.T("Str_Legacy_01840ff0f63a93d5", "迁移会备份实际用户数据并转为完全独立实例。可选择干净的 mods 目录测试，原模组保留在恢复记录中。")
            : XCL2.App.Services.Loc.T("Str_Legacy_a8e99efbeccaa16b", "组件维护会自动备份，并保留当前模组、存档、配置和目录设置。降级或更换加载器后，原模组可能需要手动匹配。");
        PopulateMinecraftVersions();
        if (_inventoryReady && !_refreshingContext) await LoadBuildsAsync();
    }
    private void ReplaceComposite_Click(object sender, RoutedEventArgs e) => UpdateSummary();
    private void ManageComponent_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: InstalledComponent component }) return;
        if (component.IsMod) { ManageMods_Click(sender, e); return; }
        var selected = LoaderCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == component.Name);
        if (selected != null) LoaderCombo.SelectedItem = selected;
        if (_composite) ReplaceCompositeCheck.BringIntoView();
        else BuildCombo.Focus();
    }
    private void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_6b7239f41ac5174a", "选择 Java"), Filter = XCL2.App.Services.Loc.T("Str_Legacy_121c94f4f721e4be", "Java 程序|java.exe;javaw.exe|所有文件|*.*") };
        if (dialog.ShowDialog() == true) JavaPathBox.Text = dialog.FileName;
    }

    private async Task EnsureIdleAsync()
    {
        var active = DownloadQueueService.Instance.FindActiveForVersion(_root, _version.Id);
        if (active != null && active != _operation)
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_e20c4c27aae2e8c0", "该实例已有下载或补全任务，请等待任务结束后再修改组件。"));
        await _owner.ProcessManager.RefreshAsync();
        var rootDirectory=Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root));
        var versionsPrefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(_root,"versions")))+Path.DirectorySeparatorChar;
        foreach (var game in _owner.ProcessManager.Running)
        {
            if (string.IsNullOrWhiteSpace(game.GameDir))
                throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_c85a23ff8e137118", "检测到其他启动器打开的 Minecraft，无法确认它使用的游戏目录。请先关闭该游戏，再修改组件。"));
            string gameDirectory;
            try { if(!Path.IsPathFullyQualified(game.GameDir))throw new ArgumentException(XCL2.App.Services.Loc.T("Str_Legacy_1a1ab5a05b19f651", "游戏目录不是绝对路径。"));gameDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.GameDir)); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            { throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_2f11518c2a520aed", "无法确认正在运行的游戏使用哪个目录，请先关闭游戏再修改组件。"), error); }
            if (string.Equals(gameDirectory,rootDirectory,StringComparison.OrdinalIgnoreCase) ||
                gameDirectory.StartsWith(versionsPrefix,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_8788569aa968d457", "此游戏目录下仍有 Minecraft 在运行（包括其他实例或其他启动器打开的游戏）。它们可能共用存档与模组；请先关闭这些游戏，再迁移、回滚或迁移 Mod。"));
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ApplyButton.IsEnabled || MinecraftCombo.SelectedItem is not string minecraft) return;
        var build = BuildCombo.SelectedItem as ServerCoreBuild;
        var change = new InstalledVersionChange(minecraft, SelectedLoader, build?.DisplayVersion,
            JavaPathBox.Text.Trim(), build?.RawIdentifier, ReplaceCompositeCheck.IsChecked == true);
        if (!IsMigration) { await ApplyComponentMaintenanceAsync(change); return; }
        var backup=MigrationBackupPath.Text.Trim();
        var skip=SkipBackupCheck.IsChecked==true;
        if(!skip && backup.Length==0)
        {
            backup=GlobalInstanceDefaultsEditor.ChooseFolder("先选择实例和用户数据备份的父目录") ?? "";
            if(backup.Length==0)return;MigrationBackupPath.Text=backup;
        }
        if(skip && !ConfirmNoBackup())return;
        if(!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_47991e968b19cc60", "{0}\n\n本次迁移将目标转为完全独立实例，原共享目录不改动。{1}\n\n将在暂存副本下载、补齐并校验目标文件，再替换当前实例。确认执行？", (ChangeSummary.Text), ((skip?"\n未选择额外独立备份；仍保留事务救援副本。":"\n备份父目录："+backup))),XCL2.App.Services.Loc.T("Str_Legacy_55063d00e2474b10", "确认实例迁移")))return;
        var request=new InstanceMigrationRequest(change,skip?null:backup,skip,CleanModsCheck.IsChecked!=false);
        var autoValidate=AutoValidateMigrationCheck.IsChecked==true;
        var runValidation=false;
        _busy = true;
        SelectionPanel.IsEnabled = false;
        MigrationBackupPanel.IsEnabled=false;MigrationNextPanel.IsEnabled=false;
        ReplaceCompositeCheck.IsEnabled = false;
        ComponentList.IsEnabled = false;
        ModsButton.IsEnabled = false;
        ApplyButton.IsEnabled = false;
        CloseButton.Content = XCL2.App.Services.Loc.T("Str_Legacy_01c253bdbd81d54e", "取消操作");
        OperationProgress.Visibility = Visibility.Visible;
        OperationProgress.IsIndeterminate = true;
        try
        {
            await EnsureIdleAsync();
            Exception? deferredInstallerCleanup = null;
            _operation = DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Legacy_5e10264d2ea41bd0", "修改版本与组件 · {0}", (_version.Id)), async (item, ct) =>
            {
                _operation = item; // Queue execution can begin synchronously before StartNew returns.
                var queueProgress = item.CreateProgress();
                var progress = new Progress<ProgressInfo>(value =>
                {
                    queueProgress.Report(value);
                    if (!_ready) return;
                    StatusText.Text = value.Stage + (string.IsNullOrEmpty(value.CurrentFile) ? "" : "\n" + value.CurrentFile);
                    OperationProgress.IsIndeterminate = value.Total <= 0;
                    OperationProgress.Maximum = Math.Max(1, value.Total);
                    OperationProgress.Value = value.Done;
                });

                try
                {
                    _lastMigration = await new InstanceMigrationService(_owner.ConfigService.Config)
                        .ApplyAsync(_root, _version.Id, request, progress, ct, EnsureIdleAsync, () =>
                        {
                            item.SupportsCancel = false;
                            CloseButton.IsEnabled = false;
                        });
                }
                catch (Exception error) when (InstallerProcessLifetime.RequiresPreservedDirectory(error))
                {
                    // The download queue normalizes cancellation exceptions. Retain the directory/PID
                    // warning locally so cancelling does not hide a still-quarantined installer tree.
                    deferredInstallerCleanup = error;
                    throw;
                }
                item.CompletionText = XCL2.App.Services.Loc.T("Str_Legacy_bf03fc9c62b89206", "实例迁移已提交，文件已校验；尚未验证实际游玩");
                StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c7671c1b8ad80219", "迁移已提交。{0}\n恢复记录：{1}", ((_lastMigration.BackupDirectory==null?"未创建额外独立备份。":"实例和用户数据备份：\n"+_lastMigration.BackupDirectory)), (_lastMigration.JournalDirectory));
                BackupFolderButton.IsEnabled = true;
            }, _version.Id, _root, supportsPause: false, supportsRetry: false, supportsCancel: true, originPage: XCL2.App.Services.Loc.T("Str_Legacy_59c883e67cd85efc", "版本与组件"));
            var result = await _operation.Completion;
            if (result == DownloadQueueItemStatus.Completed)
            {
                Changed = true;
                _version.McVersion = minecraft;
                _version.ModLoader = change.Loader == ServerCoreType.Vanilla ? null : change.Loader == ServerCoreType.LegacyFabric ? "Legacy Fabric" : change.Loader.ToString();
                _version.ModLoaderVersion = change.LoaderVersion;
                CurrentDescription.Text = Describe(minecraft, change.Loader, change.LoaderVersion);
                _inventoryReady = false;
                try { await RefreshInventoryAsync(); _inventoryReady = true; }
                catch (Exception refreshError) { StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_efcec9896bfff2ef", "组件已更新，清单刷新失败：{0}", (refreshError.Message)); }
                MigrationNextPanel.Visibility=Visibility.Visible;MigrateModsButton.IsEnabled=false;
                runValidation=autoValidate;
                if(!autoValidate)MessageBoxDialog.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_5174655fc8cf37b0", "实例迁移已提交，目标文件已校验。尚未证明游戏能正常游玩。可点“启动验证”使用新的测试世界检查；原模组与恢复记录会继续保留。"), XCL2.App.Services.Loc.T("Str_Legacy_cc0b9e813402a880", "迁移已提交"));
            }
            else if (result == DownloadQueueItemStatus.Canceled)
                StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_d22bed60badec42a", "操作已取消，原实例的版本文件保持不变。{0}", ((deferredInstallerCleanup == null ? "" : "\n" + deferredInstallerCleanup.Message)));
            else StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_ac08ebd9f71fffb6", "修改未完成：{0}", ((_operation.LastError?.Message ?? _operation.StatusText)));
        }
        catch (Exception ex) { StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_ac08ebd9f71fffb6", "修改未完成：{0}", (ex.Message)); }
        finally
        {
            _operation = null;
            _busy = false;
            SelectionPanel.IsEnabled = true;
            MigrationBackupPanel.IsEnabled=true;MigrationNextPanel.IsEnabled=true;
            ReplaceCompositeCheck.IsEnabled = true;
            ComponentList.IsEnabled = true;
            ModsButton.IsEnabled = true;
            CloseButton.Content = XCL2.App.Services.Loc.T("Str_Common_Close", "关闭");
            CloseButton.IsEnabled = true;
            OperationProgress.Visibility = Visibility.Collapsed;
            UpdateSummary();
        }
        if(runValidation && _ready)await ValidateMigrationAsync(autoStart:true);
    }

    public void RequestDismiss()
    {
        if (!_busy) { CloseWith(Changed); return; }
        if (_operation is { CanCancel: true } operation)
        {
            DownloadQueueService.Instance.Cancel(operation);
            StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_011559f900f0597c", "正在取消并清理，请等待操作安全结束…");
            CloseButton.IsEnabled = false;
        }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => RequestDismiss();
    private void OpenBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = _componentBackup != null ? Path.GetDirectoryName(_componentBackup)! :
                _lastMigration?.BackupDirectory ?? _lastMigration?.JournalDirectory ?? Path.Combine(_root, "versions", ".instance_backups");
            ArchiveImportSafety.CheckLinks(directory);
            if (!Directory.Exists(directory)) { StatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_8d7b7ce190e205cf", "备份目录尚未创建。"); return; }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception error) { StatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1f91b1f3df9c2467", "无法打开备份目录：{0}", (error.Message)); }
    }
    private void ManageMods_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _owner.ConfigService.Config.SelectedFolderPath = _root;
        _owner.ConfigService.Config.SelectedVersionId = _version.Id;
        _owner.ConfigService.Save();
        NavigateToModsRequested = true;
        CloseWith(Changed);
        if (!_deferModNavigation) _owner.NavigateToModManager();
    }
}
