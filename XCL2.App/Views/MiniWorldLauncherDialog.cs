using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed partial class MiniWorldLauncherDialog : OverlayDialogControl
{
    private readonly MainWindow _owner;
    private readonly ListBox _sources = new() { BorderThickness = new Thickness(0), Padding = new Thickness(0) };
    private readonly StackPanel _detail = new();
    private readonly Dictionary<string, IReadOnlyList<MiniWorldVersion>> _versions = new();
    private readonly Dictionary<string, string> _selectedVersions = new();
    private readonly HashSet<string> _loading = new();
    private readonly Dictionary<string, string> _errors = new();
    private readonly Dictionary<string, MiniWorldSourceProbe> _availability = new();
    private readonly HashSet<string> _probing = new();
    private readonly Dictionary<string, DownloadQueueItem> _downloads = new();
    private readonly Dictionary<string, string> _installers = new();
    private readonly CancellationTokenSource _catalogCancellation = new();
    private volatile bool _closed;
    private readonly MiniWorldReadConfirmation _readConfirmation;
    private ExperimentalAccessWatcher? _accessWatcher;

    public MiniWorldLauncherDialog(MainWindow owner)
    {
        _owner = owner;
        _readConfirmation = new MiniWorldReadConfirmation(TokenGateService.AuthorizationId("mini-world"));
        MaxWidth = 970; MaxHeight = 760;
        OverlayClosed += (_, _) => { _closed = true; _accessWatcher?.Dispose(); _catalogCancellation.Cancel(); _catalogCancellation.Dispose(); };
        owner.ConfigService.Config.MiniWorldClientPaths ??= new();
        owner.ConfigService.Config.MiniWorldCommunityClients ??= new();
        owner.ConfigService.Config.MiniWorldSavedVersions ??= new();
        InitializeLocalInstallations();
        foreach (var source in MiniWorldCatalog.Sources.Where(source => source.VersionIndexUrl == null))
            _versions[source.Id] = MiniWorldVersionService.LoadAsync(source).GetAwaiter().GetResult();
        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var mainContent = new StackPanel();
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        header.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_7d0481f0649853fd", "迷你世界 · 版本下载与启动"), FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        var badge = Text(XCL2.App.Services.Loc.F("Str_Legacy_e51db62bea91e590", "{0} · 旧版本和社区版本分别保存", (MiniWorldCatalog.ExperimentalNotice)), 12);
        badge.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush"); header.Children.Add(badge);
        var authorizationStatus = Text(XCL2.App.Services.Loc.T("Str_Legacy_4a03d0722158f7a1", "正在检查实验功能授权…"), 12);
        header.Children.Add(authorizationStatus);
        var accessActions = new WrapPanel();
        var unlock = Button(XCL2.App.Services.Loc.T("Str_Legacy_216dc778b075db66", "输入密码并完成阅读确认…"), () => { EnsureMiniWorldAccess(); _accessWatcher?.Refresh(); });
        accessActions.Children.Add(unlock);
        accessActions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_bf0cea9e99102afd", "申请 / 输入作者永久密钥…"), () =>
        {
            if (new ExperimentalAccessDialog("mini-world").ShowDialog() == true) EnsureMiniWorldAccess();
            _accessWatcher?.Refresh();
        }));
        header.Children.Add(accessActions);
        var localActions = new WrapPanel();
        localActions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_957511d3fed983d8", "本地客户端"), () => SelectLocalClients()));
        localActions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_110fa4dfd65983dc", "导入本地安装…"), () => ImportLocalClient()));
        localActions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_183bafed1d2f29f4", "检测已安装客户端"), () => _ = DetectCommonClientsAsync()));
        header.Children.Add(localActions);
        header.Children.Add(new Expander { Header = XCL2.App.Services.Loc.T("Str_Legacy_3a5f1bd0524a583c", "查看作者声明"), Margin = new Thickness(0, 8, 0, 0), Content = Text(MiniWorldCatalog.Disclosure, 12) });
        mainContent.Children.Add(header);
        var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        bool narrow = false;
        var selectedSource = Text(XCL2.App.Services.Loc.T("Str_Legacy_9479a0ed36ae2780", "选择下载来源"), 12);
        selectedSource.Margin = new Thickness(0);
        var sourceSelector = new Expander { Header = selectedSource, Content = _sources, IsExpanded = true };
        _sources.SelectionChanged += (_, _) =>
        {
            selectedSource.Text = (_sources.SelectedItem as ListBoxItem)?.Tag is MiniWorldSource source ? XCL2.App.Services.Loc.F("Str_Legacy_a1835a27b2b100a6", "来源：{0}", (source.Name)) : XCL2.App.Services.Loc.T("Str_Legacy_9479a0ed36ae2780", "选择下载来源");
            if (narrow) sourceSelector.IsExpanded = false;
            RefreshDetail();
        };
        body.Children.Add(sourceSelector);
        var detailScroll = new ScrollViewer { Content = _detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(detailScroll, 2); body.Children.Add(detailScroll); mainContent.Children.Add(body);
        // The whole page scrolls on short/zoomed viewports; the version pane retains
        // a finite usable height instead of being squeezed to zero by the header.
        root.Children.Add(new ScrollViewer { Content = mainContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var footer = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        var custom = Button(XCL2.App.Services.Loc.T("Str_Legacy_ebb9253975c50d12", "＋ 添加下载来源 / 社区端"), AddCommunityClient); footer.Children.Add(custom);
        var close = Button(XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"), () => CloseWith(false)); footer.Children.Add(close);
        Grid.SetRow(footer, 1); root.Children.Add(footer); Content = root; RefreshSources();
        _accessWatcher = new ExperimentalAccessWatcher(this, "mini-world", state =>
        {
            _readConfirmation.Observe(state.IsUnlocked, state.AuthorizationId);
            bool canUse = state.IsUnlocked && !_readConfirmation.Required;
            body.IsEnabled = canUse; localActions.IsEnabled = canUse; custom.IsEnabled = canUse;
            unlock.Visibility = canUse ? Visibility.Collapsed : Visibility.Visible;
            authorizationStatus.Text = ExperimentalAccessWatcher.Describe(state) +
                (_readConfirmation.Required ? XCL2.App.Services.Loc.T("Str_Legacy_55da199b0666f44d", "\n本次授权的阅读确认尚未完成；取消后仍需完成才能继续。") : "");
        }, ex =>
        {
            _readConfirmation.Observe(false, "");
            body.IsEnabled = false; localActions.IsEnabled = false; custom.IsEnabled = false; unlock.Visibility = Visibility.Visible;
            authorizationStatus.Text = XCL2.App.Services.Loc.F("Str_Legacy_7f462ae351c64a14", "授权状态不可用，功能已锁定：{0}", (ex.Message));
        });
        OverlayViewportSizing.Observe(this, owner, available =>
        {
            Width = Math.Min(970, available.Width); Height = Math.Min(760, available.Height);
            root.Margin = new Thickness(Width < 600 ? 12 : 24);
            body.Height = Math.Clamp(Height - 300, 180, 420);
            bool nextNarrow = Width < 650;
            if (nextNarrow != narrow) sourceSelector.IsExpanded = !nextNarrow;
            narrow = nextNarrow;
            body.ColumnDefinitions[0].Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(210);
            body.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 20);
            body.ColumnDefinitions[2].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            body.RowDefinitions[0].Height = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            body.RowDefinitions[1].Height = new GridLength(narrow ? 8 : 0);
            body.RowDefinitions[2].Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            _sources.MaxHeight = narrow ? Math.Min(130, body.Height * .4) : double.PositiveInfinity;
            Grid.SetColumn(detailScroll, narrow ? 0 : 2); Grid.SetRow(detailScroll, narrow ? 2 : 0);
        });
    }

    private static TextBlock Text(string text, double size = 13) => new()
    { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), LineHeight = size * 1.55 };

    private static Button Button(string label, Action action, bool primary = false)
    {
        var button = new Button { Content = label, Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 0, 8, 8) };
        button.SetResourceReference(FrameworkElement.StyleProperty, primary ? "PrimaryButton" : "SecondaryButton");
        button.Click += (_, _) => action(); return button;
    }

    private void RefreshSources(string? selectedId = null)
    {
        _sources.Items.Clear();
        AddSource(new MiniWorldSource("local-installed", "本地客户端", $"已保存 {_owner.ConfigService.Config.MiniWorldLocalInstallations.Count} 个安装", "无需联网即可管理和启动已安装的客户端。", ""));
        foreach (var source in MiniWorldCatalog.Sources) AddSource(source);
        foreach (var client in _owner.ConfigService.Config.MiniWorldCommunityClients.Where(c => c != null))
        {
            var id = "custom:" + client.Id;
            if (string.IsNullOrWhiteSpace(client.VersionIndexUrl)) _versions.TryAdd(id, Array.Empty<MiniWorldVersion>());
            AddSource(new MiniWorldSource(id, client.Name, "自定义 · " + client.Category, "由你添加的独立来源。可订阅版本目录、导入 JSON，或为每个版本添加多个镜像直链。", client.DownloadPageUrl,
                VersionIndexUrl: string.IsNullOrWhiteSpace(client.VersionIndexUrl) ? null : client.VersionIndexUrl));
        }
        _sources.SelectedItem = _sources.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is MiniWorldSource source && source.Id == selectedId)
            ?? _sources.Items.OfType<ListBoxItem>().FirstOrDefault();
    }

    private void AddSource(MiniWorldSource source)
    {
        var panel = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };
        panel.Children.Add(new TextBlock { Text = source.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var subtitle = Text(source.Kind, 11); subtitle.Margin = new Thickness(0, 4, 0, 0);
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); panel.Children.Add(subtitle);
        _sources.Items.Add(new ListBoxItem { Content = panel, Tag = source, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 5) });
    }

    private IReadOnlyList<MiniWorldVersion> VersionsFor(MiniWorldSource source)
    {
        var result = (_versions.GetValueOrDefault(source.Id) ?? Array.Empty<MiniWorldVersion>()).ToList();
        foreach (var saved in _owner.ConfigService.Config.MiniWorldSavedVersions.Where(item => item != null && item.SourceId == source.Id))
            if ((MiniWorldVersionService.IsWebAddress(saved.DownloadUrl) || MiniWorldVersionService.IsWebAddress(saved.CdkRedeemUrl)) && MiniWorldVersionService.IsSupportedFileName(saved.FileName))
                result.Add(new MiniWorldVersion("saved:" + saved.Id, source.Id, saved.Version, saved.Name, "用户添加（" + source.Name + "）", saved.SourcePageUrl,
                    saved.DownloadUrl, saved.FileName, "用户提供的版本下载，请对照来源页核实发布者与版本。", saved.PublishedDate, Array.Empty<MiniWorldShare>())
                    { Mirrors = (saved.Mirrors ?? new()).Where(MiniWorldVersionService.IsWebAddress).ToArray(), Sha256 = saved.Sha256 ?? "", CdkRedeemUrl = saved.CdkRedeemUrl ?? "" });
        return result;
    }

    private void RefreshDetail()
    {
        if (_closed) return;
        _detail.Children.Clear();
        if ((_sources.SelectedItem as ListBoxItem)?.Tag is not MiniWorldSource source) return;
        if (source.Id == "local-installed") { RenderLocalClients(); return; }
        _detail.Children.Add(new TextBlock { Text = source.Name, FontSize = 21, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        _detail.Children.Add(Text(source.Description));
        var toolbar = new WrapPanel();
        if (ExternalLinkService.TryGetWebUri(source.HomeUrl, out _)) toolbar.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_9ccfbef275cfde78", "发布者来源页"), () => ExternalLinkService.Open(source.HomeUrl)));
        toolbar.Children.Add(Button(source.VersionIndexUrl == null ? XCL2.App.Services.Loc.T("Str_Legacy_769309d9a68021a9", "刷新状态") : XCL2.App.Services.Loc.T("Str_Legacy_c4a51cd936813e80", "刷新版本目录"), () =>
        {
            if (source.VersionIndexUrl != null) _versions.Remove(source.Id);
            _errors.Remove(source.Id); _availability.Clear(); RefreshDetail();
        }));
        toolbar.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_6bfd8f78efe65500", "＋ 添加版本直链"), () => AddVersion(source)));
        toolbar.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_d3c2175e6488abe0", "导入版本目录 JSON…"), () => ImportVersionIndex(source))); _detail.Children.Add(toolbar);
        if (source.VersionIndexUrl != null && !_versions.ContainsKey(source.Id))
        {
            var message = _errors.TryGetValue(source.Id, out var error) ? error : XCL2.App.Services.Loc.T("Str_Legacy_d154669e736ffe6e", "正在读取发布者的公开版本目录…");
            var hint = Text(message, 12); hint.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush"); _detail.Children.Add(hint);
            if (!_loading.Contains(source.Id) && !_errors.ContainsKey(source.Id)) _ = LoadVersionsAsync(source);
        }
        var versions = VersionsFor(source);
        var version = versions.FirstOrDefault(item => item.Id == _selectedVersions.GetValueOrDefault(source.Id)) ?? versions.FirstOrDefault();
        RenderLocalClient(source, version);
        if (version != null)
        {
            _selectedVersions[source.Id] = version.Id;
            var selector = new ListBox { MaxHeight = 175, Margin = new Thickness(0, 4, 0, 14) };
            foreach (var item in versions)
            {
                var row = new StackPanel(); row.Children.Add(new TextBlock { Text = item.Name + " · " + item.Version, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                var date = Text(item.DateLabel + " · " + item.Publisher, 11); date.Margin = new Thickness(0, 3, 0, 0); row.Children.Add(date);
                var option = new ListBoxItem { Content = row, Tag = item, Padding = new Thickness(8) }; selector.Items.Add(option);
                if (item.Id == version.Id) selector.SelectedItem = option;
            }
            selector.SelectionChanged += (_, _) => { if ((selector.SelectedItem as ListBoxItem)?.Tag is MiniWorldVersion chosen) { _selectedVersions[source.Id] = chosen.Id; RefreshDetail(); } };
            _detail.Children.Add(selector); RenderVersion(version);
        }
        else if (!_loading.Contains(source.Id)) _detail.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_ba6bf77ee1ea2cca", "此来源没有公开可直接下载的版本目录。可前往发布者页面，或添加带版本号和来源页的下载直链。"), 12));
        if (source.Id.StartsWith("custom:", StringComparison.Ordinal))
            _detail.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_b27e561d67692a53", "移除此来源记录"), () =>
            {
                _owner.ConfigService.Config.MiniWorldCommunityClients.RemoveAll(c => "custom:" + c.Id == source.Id);
                _owner.ConfigService.Config.MiniWorldSavedVersions.RemoveAll(item => item.SourceId == source.Id);
                _owner.ConfigService.Save(); RefreshSources();
            }));
    }

    private async Task LoadVersionsAsync(MiniWorldSource source)
    {
        if (_closed || !_loading.Add(source.Id)) return;
        var ct = _catalogCancellation.Token;
        try { _versions[source.Id] = await MiniWorldVersionService.LoadAsync(source, ct); _errors.Remove(source.Id); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _errors[source.Id] = "读取版本目录失败：" + ex.Message + "。可点击刷新重试，或打开发布者来源页。"; }
        finally { _loading.Remove(source.Id); RequestDetailRefresh(); }
    }

    private void RenderVersion(MiniWorldVersion version)
    {
        _detail.Children.Add(Text(XCL2.App.Services.Loc.F("Str_Legacy_9ceaa96d96e54ceb", "{0} · {1}\n收录来源：{2}", (version.Version), (version.DateLabel), (version.Publisher)), 12));
        if (version.Mirrors.Count > 0)
            _detail.Children.Add(Text(XCL2.App.Services.Loc.F("Str_Legacy_9cc1be825c25d82f", "主来源与 {0} 个备用镜像自动回退{1}", (version.Mirrors.Count), ((version.Sha256.Length > 0 ? " · 校验发布者 SHA-256" : " · 校验文件格式与传输完整性"))), 12));
        if (version.Description.Length > 0) _detail.Children.Add(new Expander { Header = XCL2.App.Services.Loc.T("Str_Legacy_9fc6b17ab38ab2e2", "版本介绍（发布者提供）"), Content = Text(version.Description, 12), Margin = new Thickness(0, 0, 0, 10) });
        var state = Text(_availability.TryGetValue(version.ClientKey, out var probe) ? probe.Message : XCL2.App.Services.Loc.T("Str_Legacy_3dc4bd1563f68870", "正在检查主来源是否返回实际文件…"), 12);
        state.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush"); _detail.Children.Add(state);
        if (!_availability.ContainsKey(version.ClientKey) && _probing.Add(version.ClientKey)) _ = ProbeVersionAsync(version);
        var actions = new WrapPanel();
        if (MiniWorldVersionService.IsWebAddress(version.DownloadUrl)) actions.Children.Add(Button(version.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? XCL2.App.Services.Loc.T("Str_Legacy_f695f959edcbb450", "下载此版本安装包") : XCL2.App.Services.Loc.T("Str_Legacy_57e299a3ddf14eb0", "下载此版本压缩包"), () => Download(version), true));
        actions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_3ebace32ee00b7f8", "CDK / 直链下载…"), () =>
        {
            if (!EnsureMiniWorldAccess()) return;
            if (FindActiveDownload(version) != null) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_c241bc89a665b9c0", "该版本已有下载任务，请先在下载管理中查看，避免重复兑换 CDK。")); return; }
            var dialog = new MiniWorldDirectDownloadDialog(version);
            if (dialog.ShowDialog() == true && dialog.DownloadVersion is { } target) Download(target);
        }, version.CdkRedeemUrl.Length > 0));
        if (ExternalLinkService.TryGetWebUri(version.SourcePageUrl, out _)) actions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_d0e27483a25fdd9d", "版本来源页"), () => ExternalLinkService.Open(version.SourcePageUrl)));
        if (version.FileName.Length == 0 && ExternalLinkService.TryGetWebUri(version.DownloadUrl, out _)) actions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_18d898787952c568", "主分享页"), () => ExternalLinkService.Open(version.DownloadUrl)));
        _detail.Children.Add(actions);
        foreach (var share in version.PublicShares)
        {
            var shareRow = new WrapPanel(); shareRow.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_4d1f2b27d8b5987a", "备用分享页"), () => ExternalLinkService.Open(share.Url)));
            if (share.ExtractionCode.Length > 0)
            {
                shareRow.Children.Add(Text(XCL2.App.Services.Loc.F("Str_Legacy_b29c5d6a906aaf43", "提取码：{0}", (share.ExtractionCode)), 12));
                shareRow.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_9860c62509793540", "复制提取码"), () => { Clipboard.SetText(share.ExtractionCode); ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_301c3a5288ea80dd", "提取码已复制")); }));
            }
            _detail.Children.Add(shareRow);
        }
        if (version.SourceId == "cbl-community" && version.Name.Contains("星辉阁", StringComparison.Ordinal))
            _detail.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_46fd8dbe90ba4bd6", "星辉阁发布方备用页"), () => ExternalLinkService.Open("https://xinghuige.cn/1869.html")));
        else if (version.SourceId == "cbl-community" && version.Name.Contains("XHG", StringComparison.OrdinalIgnoreCase))
            _detail.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_063181e2f2810d2b", "XHG 发布方说明页（PC 信息见正文）"), () => ExternalLinkService.Open("https://xinghuige.cn/1465.html")));
        if (version.Id.StartsWith("saved:", StringComparison.Ordinal))
            _detail.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_ae9203b9d4d326e5", "移除此版本记录"), () =>
            {
                _owner.ConfigService.Config.MiniWorldSavedVersions.RemoveAll(item => "saved:" + item.Id == version.Id && item.SourceId == version.SourceId);
                _owner.ConfigService.Save(); RefreshDetail();
            }));
        _detail.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_3b41a668d9805bde", "压缩包需手动解压；分卷文件须全部下载并放在同一目录。安装或解压后为当前版本单独绑定 EXE。遇到网盘验证时，请在备用分享页完成下载。"), 12));
        var existing = DownloadQueueService.Instance.Items.FirstOrDefault(item => item.Name == version.QueueName);
        if (existing != null) _downloads[version.ClientKey] = existing;
        var directory = VersionDirectory(version);
        if (Directory.Exists(directory) && Directory.EnumerateFiles(directory).Any(path => MiniWorldVersionService.IsSupportedFileName(Path.GetFileName(path))))
            _detail.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_ba9ca8ffda0220cc", "打开此版本下载目录"), () => OpenDirectory(directory)));
        var savedInstaller = Path.Combine(directory, version.FileName);
        var installer = _installers.GetValueOrDefault(version.ClientKey) ?? savedInstaller;
        if (version.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(installer))
        {
            var installActions = new WrapPanel();
            installActions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_2702f65fc64008a6", "运行已下载安装包"), () => LaunchExecutable(installer)));
            installActions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_cb47a30bab0661cf", "安装完成，关联本地游戏…"), () => ImportLocalClient(MiniWorldCatalog.Sources.FirstOrDefault(item => item.Id == version.SourceId), version)));
            _detail.Children.Add(installActions);
        }
        if (_downloads.TryGetValue(version.ClientKey, out var task))
        {
            var status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 12), DataContext = task };
            status.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(DownloadQueueItem.StatusText))); _detail.Children.Add(status);
        }
    }

    private async Task ProbeVersionAsync(MiniWorldVersion version)
    {
        if (_closed) { _probing.Remove(version.ClientKey); return; }
        var ct = _catalogCancellation.Token;
        try { _availability[version.ClientKey] = await MiniWorldVersionService.ProbeAsync(version, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _availability[version.ClientKey] = new(false, "检查下载来源失败：" + ex.Message); }
        finally { _probing.Remove(version.ClientKey); RequestDetailRefresh(); }
    }

    private void RequestDetailRefresh()
    {
        if (_closed || Dispatcher.HasShutdownStarted || !OverlayDialogService.IsOpen(this)) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_closed && !Dispatcher.HasShutdownStarted && OverlayDialogService.IsOpen(this)) RefreshDetail();
        }));
    }

    private void RenderLocalClient(MiniWorldSource source, MiniWorldVersion? version)
    {
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(18), BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 16) };
        card.SetResourceReference(Border.BackgroundProperty, "GlowSoftBrush"); card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush2");
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = version == null ? XCL2.App.Services.Loc.T("Str_Legacy_400a38521e83e2f3", "启动本地客户端") : XCL2.App.Services.Loc.F("Str_Legacy_de32703dc3ea1dfe", "启动此版本 · {0}", (version.Version)), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        var installation = FindLocalInstallation(source, version);
        panel.Children.Add(Text(installation == null ? XCL2.App.Services.Loc.T("Str_Legacy_921561b9082a3411", "先导入已安装/已解压的游戏程序；下载包本身不能直接当作已安装客户端。") : installation.Name + "\n" + installation.ExecutablePath, 12));
        var actions = new WrapPanel();
        var launch = Button(XCL2.App.Services.Loc.T("Str_Legacy_1e80dd36772a5d5b", "▶ 启动"), () => { if (installation != null) _ = LaunchInstallationAsync(installation); }, true);
        launch.IsEnabled = installation != null && File.Exists(installation.ExecutablePath) && !_launching.Contains(installation.Id); actions.Children.Add(launch);
        actions.Children.Add(Button(installation == null ? XCL2.App.Services.Loc.T("Str_Legacy_dd7d62cf42a6f693", "选择游戏 EXE…") : XCL2.App.Services.Loc.T("Str_Legacy_3b988e082ba792c1", "编辑启动设置…"), () => { if (installation == null) ImportLocalClient(source, version); else EditLocalInstallation(installation); }));
        actions.Children.Add(Button(XCL2.App.Services.Loc.T("Str_Legacy_ee2e7020bcd90c14", "从安装/解压目录识别…"), () => _ = ScanLocalDirectoryAsync(source, version)));
        panel.Children.Add(actions);
        if (installation != null)
        {
            panel.Children.Add(Text(XCL2.App.Services.Loc.F("Str_Legacy_86a2d8e94fd389c1", "工作目录：{0}\n参数：{1}", (installation.WorkingDirectory), ((installation.Arguments?.Count > 0 ? string.Join(" · ", installation.Arguments) : "无"))), 11));
            if (!File.Exists(installation.ExecutablePath)) panel.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_ed8bea4b141720e0", "启动文件已移动或丢失，请编辑设置重新选择。"), 12));
        }
        else if (version == null && source.VersionIndexUrl != null)
            panel.Children.Add(Text(XCL2.App.Services.Loc.T("Str_Legacy_e79ac69d1b25dbab", "在线目录读取期间也可导入本地安装。导入结果保存在独立的本地客户端列表；绑定指定版本需先选中该版本。"), 11));
        card.Child = panel; _detail.Children.Add(card);
    }

    private static string VersionDirectory(MiniWorldVersion version) => Path.Combine(App.DataDir, "mini-world", "downloads", version.DownloadDirectoryKey);

    private static DownloadQueueItem? FindActiveDownload(MiniWorldVersion version)
        => DownloadQueueService.Instance.Items.FirstOrDefault(item => item.Name == version.QueueName &&
            item.Status is DownloadQueueItemStatus.Downloading or DownloadQueueItemStatus.Waiting or DownloadQueueItemStatus.Paused or DownloadQueueItemStatus.Pausing or DownloadQueueItemStatus.Canceling);

    private void Download(MiniWorldVersion version)
    {
        if (!EnsureMiniWorldAccess()) return;
        var running = FindActiveDownload(version);
        if (running != null) { _downloads[version.ClientKey] = running; ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_c58ad6c9b1f569e7", "该版本已有下载任务，请在下载管理中查看。")); return; }
        var authorizationId = TokenGateService.AuthorizationId("mini-world");
        _downloads[version.ClientKey] = DownloadQueueService.Instance.StartNew(version.QueueName, async (item, ct) =>
        {
            using var authorization = new ExperimentalActionAuthorization("mini-world", authorizationId, ct);
            ct = authorization.Token;
            var downloads = new List<(string Url, string FileName)>();
            var probe = version.SkipDownloadProbe
                ? new MiniWorldSourceProbe(true, XCL2.App.Services.Loc.T("Str_Legacy_b7f33398fd7dcb32", "使用提供的直链直接下载并校验文件。"))
                : await MiniWorldVersionService.ProbeAsync(version, ct);
            if (probe.Available || version.Mirrors.Count > 0) downloads.Add((version.DownloadUrl, version.FileName));
            else
            {
                if (version.PublicShares.Count == 0) throw new InvalidOperationException(XCL2.App.Services.Loc.F("Str_Legacy_87082c8fde6d3be1", "{0} 请打开此版本来源页下载。", (probe.Message)));
                item.StatusText = XCL2.App.Services.Loc.T("Str_Legacy_f96eac4206a149d6", "主链接暂不可用，正在读取发布者的公开备用下载…");
                foreach (var share in version.PublicShares)
                {
                    var resolved = await MiniWorldPublicShareResolver.ResolveAsync(share.Url, share.ExtractionCode, ct);
                    downloads.Add((resolved.Url, resolved.FileName));
                }
            }
            var directory = VersionDirectory(version);
            var staging = Path.Combine(directory, ".staging", item.Id.ToString("N"));
            using var downloader = new GenericFileDownloadService();
            try
            {
                foreach (var asset in downloads)
                {
                    authorization.ThrowIfRevoked();
                    if (!MiniWorldVersionService.IsSupportedFileName(asset.FileName)) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_0addbb673e6f8299", "来源返回的文件名或格式不受支持，请打开分享页下载。"));
                    item.StatusText = XCL2.App.Services.Loc.F("Str_Legacy_cf4a822b98a45dbe", "正在下载 {0}", (asset.FileName));
                    var urls = asset.Url == version.DownloadUrl ? new[] { asset.Url }.Concat(version.Mirrors).ToArray() : new[] { asset.Url };
                    var staged = await downloader.DownloadAsync(urls, staging, asset.FileName, MiniWorldPublicShareResolver.BrowserUserAgent, item.CreateProgress(), ct,
                        expectedSha256: asset.Url == version.DownloadUrl ? version.Sha256 : null,
                        validateFile: path => MiniWorldVersionService.ValidateDownloadedPackage(path, asset.FileName));
                    MiniWorldVersionService.ValidateDownloadedPackage(staged); authorization.ThrowIfRevoked();
                    var path = Path.Combine(directory, asset.FileName); File.Move(staged, path, overwrite: true);
                    if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !_closed && !_owner.Dispatcher.HasShutdownStarted)
                        await _owner.Dispatcher.InvokeAsync(() => { if (!_closed) _installers[version.ClientKey] = path; });
                }
            }
            finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            item.CompletionText = downloads.All(asset => asset.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ? XCL2.App.Services.Loc.T("Str_Legacy_2a409dc863eb3a19", "此版本安装包已下载；请手动安装，再为该版本绑定 EXE")
                : XCL2.App.Services.Loc.T("Str_Legacy_54790aa85c945098", "此版本压缩包已下载；请手动解压（分卷需放在一起），再为该版本绑定 EXE");
            if (!_closed && !_owner.Dispatcher.HasShutdownStarted) await _owner.Dispatcher.InvokeAsync(RequestDetailRefresh);
        }, originPage: XCL2.App.Services.Loc.F("Str_Legacy_ddc1eb06adc7b66c", "实验性功能 · 迷你世界 · {0}", (version.Version)));
        RefreshDetail();
    }

    private void LaunchExecutable(string? path)
    {
        if (!EnsureMiniWorldAccess()) return;
        try { var executable = MiniWorldCatalog.ValidateExecutable(path); Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(executable)! }); }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_16e10511b1640427", "无法启动：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_796453049a4d0a62", "迷你世界")); }
    }

    private bool EnsureMiniWorldAccess()
    {
        try
        {
            var state = TokenGateService.GetStatus("mini-world");
            _readConfirmation.Observe(state.IsUnlocked, state.AuthorizationId);
            if (!state.IsUnlocked)
            {
                if (!ExperimentalAccessDialog.EnsureAccess("mini-world")) return false;
                state = TokenGateService.GetStatus("mini-world");
                _readConfirmation.Observe(state.IsUnlocked, state.AuthorizationId);
                if (!state.IsUnlocked) return false;
            }
            if (_readConfirmation.Required || !MiniWorldGateDialog.HasRecentPass(_owner.ConfigService))
            {
                var authorizationId = state.AuthorizationId;
                if (!MiniWorldGateDialog.EnsurePassed(_owner.ConfigService)) return false;
                state = TokenGateService.GetStatus("mini-world");
                if (!_readConfirmation.TryConfirm(authorizationId, state.IsUnlocked, state.AuthorizationId))
                {
                    ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_1a2ed9d5d4741a54", "阅读期间授权已刷新或重新锁定，请重新确认。"));
                    return false;
                }
            }
            _accessWatcher?.Refresh();
            return true;
        }
        catch (Exception ex)
        {
            _readConfirmation.Observe(false, "");
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_3ba74b4c2f9f936f", "无法核实实验功能授权：{0}", (ex.Message)));
            return false;
        }
    }

    private static void OpenDirectory(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_10c87ed24446c7cf", "无法打开目录：{0}", (ex.Message))); }
    }

    private void AddCommunityClient()
    {
        var dialog = new MiniWorldCommunityDialog(); if (dialog.ShowDialog() != true || dialog.Client == null || !EnsureMiniWorldAccess()) return;
        _owner.ConfigService.Config.MiniWorldCommunityClients.Add(dialog.Client); _owner.ConfigService.Save(); InitializeLocalInstallations(); RefreshSources("custom:" + dialog.Client.Id);
    }

    private void AddVersion(MiniWorldSource source)
    {
        var dialog = new MiniWorldVersionDialog(source); if (dialog.ShowDialog() != true || dialog.Version == null || !EnsureMiniWorldAccess()) return;
        _owner.ConfigService.Config.MiniWorldSavedVersions.Add(dialog.Version); _owner.ConfigService.Save();
        _selectedVersions[source.Id] = "saved:" + dialog.Version.Id; RefreshDetail();
    }

    private void ImportVersionIndex(MiniWorldSource source)
    {
        var picker = new OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_ed3589def563425f", "版本目录 (*.json)|*.json"), CheckFileExists = true };
        if (picker.ShowDialog() != true || !EnsureMiniWorldAccess()) return;
        try
        {
            if (new FileInfo(picker.FileName).Length > 2 * 1024 * 1024) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_4a713ab686083e52", "版本目录不得超过 2 MB。"));
            var versions = MiniWorldVersionService.ParseIndex(File.ReadAllText(picker.FileName), source);
            var saved = _owner.ConfigService.Config.MiniWorldSavedVersions;
            foreach (var version in versions)
            {
                var id = "import-" + MiniWorldCatalog.ClientKey(source.Id, version.Id).Split(':')[1];
                saved.RemoveAll(item => item.SourceId == source.Id && item.Id == id);
                saved.Add(new MiniWorldSavedVersion { Id = id, SourceId = source.Id, Name = version.Name, Version = version.Version,
                    SourcePageUrl = version.SourcePageUrl, DownloadUrl = version.DownloadUrl, FileName = version.FileName,
                    PublishedDate = version.PublishedDate ?? "", Mirrors = version.Mirrors.ToList(), Sha256 = version.Sha256, CdkRedeemUrl = version.CdkRedeemUrl });
            }
            _owner.ConfigService.Save(); RefreshDetail(); ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_06f21a8b0c708d02", "已导入 {0} 个版本。", (versions.Count)));
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_d482bcd9fa580c66", "目录导入失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_796453049a4d0a62", "迷你世界")); }
    }
}

internal sealed class MiniWorldCommunityDialog : OverlayDialogControl
{
    public MiniWorldCommunityClient? Client { get; private set; }
    public MiniWorldCommunityDialog()
    {
        Width = 540; MaxHeight = 620; var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_6d0907007946112f", "添加下载来源 / 社区端"), FontSize = 21, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_f5eadbc612df3bff", "分别保存社区名称、下载页和本地启动程序。已有社区端可直接选择 EXE；其他客户端安装后再选择。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_86659c6eb5cdf294", "来源名称") }); var name = new TextBox { MaxLength = 80, Margin = new Thickness(0, 6, 0, 12), Padding = new Thickness(8) }; panel.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_2ec9c153f0e4e451", "来源分类") });
        var category = new ComboBox { ItemsSource = new[] { XCL2.App.Services.Loc.T("Str_Legacy_8e195a376c41bef7", "社区版本"), XCL2.App.Services.Loc.T("Str_Legacy_c0c9fbc5a202f1c1", "镜像站"), XCL2.App.Services.Loc.T("Str_Legacy_53a38c606726f97e", "官方版本"), XCL2.App.Services.Loc.T("Str_Legacy_54783d6670d99745", "历史版本"), XCL2.App.Services.Loc.T("Str_Legacy_75feb6edc83b8183", "其他来源") }, SelectedIndex = 0, Margin = new Thickness(0, 6, 0, 12) }; panel.Children.Add(category);
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_7fd1e9d3a50fb6be", "下载页（选填，http / https）") }); var url = new TextBox { MaxLength = 2048, Margin = new Thickness(0, 6, 0, 12), Padding = new Thickness(8) }; panel.Children.Add(url);
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_36a3f2a700493ed9", "版本目录 JSON 地址（选填，https）") }); var index = new TextBox { MaxLength = 2048, Margin = new Thickness(0, 6, 0, 12), Padding = new Thickness(8) }; panel.Children.Add(index);
        var path = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_16d42b447fed999c", "尚未选择本地程序"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };
        string executable = "";
        var browse = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_247874962799bb45", "选择已安装的 EXE（选填）"), Padding = new Thickness(12, 8, 12, 8), HorizontalAlignment = HorizontalAlignment.Left };
        browse.Click += (_, _) => { var picker = new OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_94c594a83475831d", "Windows 程序 (*.exe)|*.exe"), CheckFileExists = true }; if (picker.ShowDialog() == true) { executable = picker.FileName; path.Text = executable; } };
        panel.Children.Add(browse); panel.Children.Add(path);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) }; error.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush"); panel.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) }; cancel.Click += (_, _) => CloseWith(false); actions.Children.Add(cancel);
        var save = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_4d19c4d0ec46dbd9", "添加"), Padding = new Thickness(16, 8, 16, 8) }; save.SetResourceReference(Button.StyleProperty, "PrimaryButton");
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_e8841c43a82790ed", "请输入社区名称。"); return; }
            if (!string.IsNullOrWhiteSpace(url.Text) && !ExternalLinkService.TryGetWebUri(url.Text, out _)) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_75e05c677591a961", "下载页必须是有效的 http / https 网页。"); return; }
            if (!string.IsNullOrWhiteSpace(index.Text) && !MiniWorldVersionService.IsWebAddress(index.Text.Trim())) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_c1a20bfa759032e4", "版本目录必须是有效的 https 地址。"); return; }
            if (string.IsNullOrWhiteSpace(url.Text) && string.IsNullOrWhiteSpace(executable) && string.IsNullOrWhiteSpace(index.Text)) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_8b534380b88c904a", "请填写下载页、版本目录或选择本地程序。"); return; }
            Client = new MiniWorldCommunityClient { Name = name.Text.Trim(), DownloadPageUrl = url.Text.Trim(), ExecutablePath = executable,
                Category = category.SelectedIndex switch
                { 1 => "镜像站", 2 => "官方版本", 3 => "历史版本", 4 => "其他来源", _ => "社区版本" }, VersionIndexUrl = index.Text.Trim() }; CloseWith(true);
        };
        actions.Children.Add(save); panel.Children.Add(actions); Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (Application.Current?.MainWindow is { } owner)
            OverlayViewportSizing.Observe(this, owner, available =>
            { Width = Math.Min(540, available.Width); MaxHeight = Math.Min(620, available.Height); });
    }
}

internal sealed class MiniWorldVersionDialog : OverlayDialogControl
{
    public MiniWorldSavedVersion? Version { get; private set; }
    public MiniWorldVersionDialog(MiniWorldSource source)
    {
        Width = 600; MaxHeight = 720; var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_8ceb6d2d3872e1f7", "添加有来源的版本下载"), FontSize = 21, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_8d474cd8a0c29847", "来源分类：{0}。请填写发布者公开的程序或压缩包直链，网页、网盘分享页不能填写为文件直链。", (source.Name)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        TextBox Field(string label, string value = "")
        {
            panel.Children.Add(new TextBlock { Text = label });
            var control = new TextBox { Text = value, MaxLength = 2048, Padding = new Thickness(8), Margin = new Thickness(0, 5, 0, 10) }; panel.Children.Add(control); return control;
        }
        var name = Field(XCL2.App.Services.Loc.T("Str_Legacy_c1fd16a8ba28253d", "版本名称"), source.Name); name.MaxLength = 100;
        var number = Field(XCL2.App.Services.Loc.T("Str_Legacy_aff2978a6e057ece", "版本号（例如 0.52.1 或 社区版 3.0）")); number.MaxLength = 100;
        var date = Field(XCL2.App.Services.Loc.T("Str_Legacy_89c10017ff9a3d09", "发布日期（选填，YYYY-MM-DD；留空显示来源未提供）")); date.MaxLength = 10;
        var page = Field(XCL2.App.Services.Loc.T("Str_Legacy_54bd2c1538e59d0d", "发布者来源页（https）"), source.HomeUrl);
        var url = Field(XCL2.App.Services.Loc.T("Str_Legacy_3ec93ee14b02e9af", "文件直链（https；仅 CDK 版本可留空）"));
        var cdk = Field(XCL2.App.Services.Loc.T("Str_Legacy_6f05a10922fe3913", "CDK 兑换接口（选填，发布者提供的 https JSON 接口）"));
        var fileName = Field(XCL2.App.Services.Loc.T("Str_Legacy_de2f65560ea4227d", "保存文件名（exe / zip / 7z；可从直链推导）")); fileName.MaxLength = 240;
        var mirrors = Field(XCL2.App.Services.Loc.T("Str_Legacy_cd1ebaa58645c47f", "备用镜像直链（选填，每行一个，同一版本同一文件）")); mirrors.AcceptsReturn = true; mirrors.Height = 75; mirrors.MaxLength = 32768; mirrors.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var sha256 = Field(XCL2.App.Services.Loc.T("Str_Legacy_d1bf23c0b63b9b50", "SHA-256（选填，由发布者提供）")); sha256.MaxLength = 64;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) }; error.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush"); panel.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) }; cancel.Click += (_, _) => CloseWith(false); actions.Children.Add(cancel);
        var save = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_cd4dadc8a35225b2", "添加版本"), Padding = new Thickness(16, 8, 16, 8) }; save.SetResourceReference(Button.StyleProperty, "PrimaryButton");
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(number.Text)) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_04c176f00bd8be88", "请填写版本名称和版本号。"); return; }
            if (!MiniWorldVersionService.IsWebAddress(page.Text.Trim())
                || (url.Text.Trim().Length > 0 && !MiniWorldVersionService.IsWebAddress(url.Text.Trim()))
                || (cdk.Text.Trim().Length > 0 && !MiniWorldVersionService.IsWebAddress(cdk.Text.Trim()))
                || (url.Text.Trim().Length == 0 && cdk.Text.Trim().Length == 0))
            { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_66b22eddff7aac8f", "请填写 HTTPS 来源页，并提供有效的文件直链或 CDK 兑换接口。"); return; }
            var target = fileName.Text.Trim(); if (target.Length == 0 && MiniWorldVersionService.IsWebAddress(url.Text.Trim())) target = Path.GetFileName(new Uri(url.Text.Trim()).LocalPath);
            if (!MiniWorldVersionService.IsSupportedFileName(target)) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_1eb5950179779ed5", "请填写不含路径的有效 exe / zip / 7z 文件名。"); return; }
            var backup = mirrors.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
            if (backup.Count > 16 || backup.Any(value => !MiniWorldVersionService.IsWebAddress(value))) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_3e76a2cbde7b4a69", "备用镜像必须是 https 地址，最多 16 个。"); return; }
            var hash = sha256.Text.Trim();
            if (hash.Length != 0 && (hash.Length != 64 || !hash.All(Uri.IsHexDigit))) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_338d6804992faf9e", "SHA-256 必须是 64 位十六进制值。"); return; }
            var published = date.Text.Trim();
            if (published.Length > 0 && !DateOnly.TryParseExact(published, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _)) { error.Text = XCL2.App.Services.Loc.T("Str_Legacy_014485dc8bb28af6", "发布日期应为 YYYY-MM-DD，或留空。"); return; }
            Version = new MiniWorldSavedVersion { SourceId = source.Id, Name = name.Text.Trim(), Version = number.Text.Trim(), SourcePageUrl = page.Text.Trim(), DownloadUrl = url.Text.Trim(), FileName = target, PublishedDate = published, Mirrors = backup, Sha256 = hash, CdkRedeemUrl = cdk.Text.Trim() }; CloseWith(true);
        };
        actions.Children.Add(save); panel.Children.Add(actions); Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (Application.Current?.MainWindow is { } owner)
            OverlayViewportSizing.Observe(this, owner, available =>
            { Width = Math.Min(600, available.Width); MaxHeight = Math.Min(720, available.Height); });
    }
}
