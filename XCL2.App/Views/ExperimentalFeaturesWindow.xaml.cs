using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class ExperimentalFeaturesWindow : OverlayDialogControl
{
    private readonly MainWindow _owner;
    public ExperimentalFeaturesWindow(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        MiniWorldFeatureButton.Visibility = owner.ConfigService.Config.EnableMiniWorldExperimental ? Visibility.Visible : Visibility.Collapsed;
        AddGroup("developer-toolbox", XCL2.App.Services.Loc.T("Str_Legacy_280178a91748137c", "开发工具箱"), new[] { "crash", "worker-crash", "timeout", "json-damage", "integrity", "write-probe", "exception-chain", "architecture" });
        AddGroup("performance-lab", XCL2.App.Services.Loc.T("Str_Legacy_3da64226781f7ddc", "性能与环境实验室"), new[] { "memory", "memory-snapshot", "dispatcher", "parallel", "rendering", "clock-probe", "storage-preview" });
        AddGroup("experience-lab", XCL2.App.Services.Loc.T("Str_Legacy_0eb6837f291d68b3", "交互与视觉实验室"), new[] { "contrast", "clipboard", "animation", "font-sample" });
        OverlayViewportSizing.Observe(this, owner, available =>
        { Width = Math.Min(520, available.Width); Height = Math.Min(620, available.Height); });
    }
    private void AddGroup(string groupId, string title, string[] members)
    {
        var button = new Button { Content = title + "…", HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8) };
        button.Click += (_, _) =>
        {
            if (!ExperimentalAccessDialog.EnsureAccess(groupId)) return;
            var dialog = new OverlayDialogControl { MaxWidth = 580, MaxHeight = 650 };
            var panel = new StackPanel { Margin = new Thickness(22) };
            panel.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.Bold });
            var accessStatus = new TextBlock { Margin = new Thickness(0, 8, 0, 12), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(accessStatus);
            var unlock = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_c5848d26554079c3", "输入当前密码 / 永久密钥…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
            unlock.Click += (_, _) => { new ExperimentalAccessDialog(groupId).ShowDialog(); };
            panel.Children.Add(unlock);
            var featureActions = new StackPanel();
            if (!App.StartupArgs.DebugMode)
            {
                panel.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_11a05eb91067418e", "{0} 可私信作者，或发邮件至 {1}。", (ExperimentalKeyRequestPolicy.ReviewNotice), (ExperimentalKeyRequestPolicy.AuthorEmail)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
                var request = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_ccbe19a8bebd2114", "申请或输入永久密钥…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
                request.Click += (_, _) => new ExperimentalAccessDialog(groupId).ShowDialog();
                panel.Children.Add(request);
            }
            foreach (var id in members)
            {
                var feature = ExperimentalFeatureCatalog.All.Single(f => f.Id == id);
                var open = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Content = new TextBlock { Text = feature.Title + "\n" + feature.Description, TextWrapping = TextWrapping.Wrap } };
                open.Click += async (_, _) =>
                {
                    if (!ExperimentalAccessDialog.EnsureAccess(groupId)) return;
                    open.IsEnabled = false;
                    try { await ExperimentalFeatureRunner.RunAsync(id, _owner); }
                    finally { open.IsEnabled = true; }
                };
                featureActions.Children.Add(open);
            }
            panel.Children.Add(featureActions);
            var lockButton = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_f9a589df524b376b", "重新锁定此分类"), Margin = new Thickness(0, 8, 0, 0) };
            lockButton.Click += (_, _) =>
            {
                try { TokenGateService.Revoke(groupId); dialog.Close(); }
                catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_6714528be719e27c", "无法保存锁定状态，原授权保持不变：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Nav_Experimental", "实验性功能")); }
            };
            panel.Children.Add(lockButton);
            dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            OverlayViewportSizing.Observe(dialog, _owner, available =>
            { dialog.Width = Math.Min(580, available.Width); dialog.MaxHeight = Math.Min(650, available.Height); });
            using var watcher = new ExperimentalAccessWatcher(dialog, groupId, state =>
            {
                accessStatus.Text = ExperimentalAccessWatcher.Describe(state);
                featureActions.IsEnabled = state.IsUnlocked;
                unlock.Visibility = state.IsUnlocked ? Visibility.Collapsed : Visibility.Visible;
            }, ex => { accessStatus.Text = XCL2.App.Services.Loc.F("Str_Legacy_454af578b3686470", "授权状态不可用，已暂停功能：{0}", (ex.Message)); featureActions.IsEnabled = false; unlock.Visibility = Visibility.Visible; });
            dialog.ShowDialog();
        };
        AdditionalFeaturesPanel.Children.Add(button);
    }
    private void Close_Click(object sender, RoutedEventArgs e) => CloseWith(null);
    private void LockAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TokenGateService.LockAll();
            MessageBoxDialog.ShowInfo(App.StartupArgs.DebugMode ? XCL2.App.Services.Loc.T("Str_Legacy_550a8c0f35acfea5", "已清除保存的解锁。当前 --debug 会话仍允许直接使用；普通启动将重新要求密码。") : XCL2.App.Services.Loc.T("Str_Legacy_e2fe0b848c5af68e", "所有实验功能已重新锁定，包括保存的永久密钥。"), XCL2.App.Services.Loc.T("Str_Nav_Experimental", "实验性功能"));
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_6714528be719e27c", "无法保存锁定状态，原授权保持不变：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Nav_Experimental", "实验性功能")); }
    }
    private void MiniWorldFeature_Click(object sender, RoutedEventArgs e)
    {
        if (!_owner.ConfigService.Config.EnableMiniWorldExperimental || !ExperimentalAccessDialog.EnsureAccess("mini-world")) return;
        // Keep the reading confirmation bound to the grant present when it began.
        var authorizationId = TokenGateService.AuthorizationId("mini-world");
        if (!MiniWorldGateDialog.EnsurePassed(_owner.ConfigService)) return;
        if (!TokenGateService.IsUnlocked("mini-world") || TokenGateService.AuthorizationId("mini-world") != authorizationId)
        { ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_005bf9409ec6773f", "阅读期间临时授权已刷新，请重新打开并确认。")); return; }
        if (_owner.ConfigService.Config.EnableMiniWorldExperimental) new MiniWorldLauncherDialog(_owner).ShowDialog();
    }
    private void SharedEditions_Click(object sender, RoutedEventArgs e)
    {
        if (ExperimentalAccessDialog.EnsureAccess("shared-editions")) new SharedEditionsDialog(_owner).ShowDialog();
    }
    private void MultiLoaderFeature_Click(object sender, RoutedEventArgs e)
    {
        var window = new MultiLoaderInstallWindow(_owner);
        if (window.ShowDialog() == true && window.InstalledVersionIds.Count > 0) _owner.RefreshVersionsPageIfActive();
    }
}
