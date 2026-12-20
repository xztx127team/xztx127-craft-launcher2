using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Services.Plugins;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    /// <summary>
    /// 插件设置区同时承担“插件管理入口”和“插件贡献项宿主”。
    /// 这部分不能只显示插件自己注册的设置，否则 PluginManagerDialog 虽然存在，
    /// 用户却没有一个不受实验功能门控影响的稳定入口。
    /// </summary>
    private void InitializePluginSettings(Panel target)
    {
        var area = new StackPanel { Margin = new Thickness(0) };
        target.Children.Add(area);

        area.Children.Add(new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_6ab835c4bcc2adea", "管理与授权"),
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        area.Children.Add(new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_570d61dd67495680", "管理 DLL / EXE 插件、启动策略、回调超时和扩展设置。导入插件时确认来源，并按清单审核敏感 API 权限。"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            
            Margin = new Thickness(0, 0, 0, 10)
        });

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var openManager = new Button { Style = (Style)FindResource("CompactActionButton"), Content = XCL2.App.Services.Loc.T("Str_Legacy_d160ea7451be05c7", "插件管理…"), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 8) };
        var rescan = new Button { Style = (Style)FindResource("CompactActionButton"), Content = XCL2.App.Services.Loc.T("Str_Legacy_13b2f7b4440ad458", "重新扫描 / 重新加载"), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 8) };
        var openDirectory = new Button { Style = (Style)FindResource("CompactActionButton"), Content = XCL2.App.Services.Loc.T("Str_Legacy_53fe94baf757497c", "打开插件目录"), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 8) };
        var apiCenter = new Button { Style = (Style)FindResource("CompactActionButton"), Content = XCL2.App.Services.Loc.T("Str_Legacy_f6fe46e4a0755931", "API 开发中心 / 样例"), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 8) };
        apiCenter.Click += (_, _) => _owner.NavigateToApiDocumentation();
        toolbar.Children.Add(openManager);
        toolbar.Children.Add(rescan);
        toolbar.Children.Add(openDirectory);
        toolbar.Children.Add(apiCenter);
        area.Children.Add(toolbar);

        var status = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            
            Margin = new Thickness(0, 0, 0, 10)
        };
        area.Children.Add(status);

        var policyRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        policyRow.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_da8581c198d03410", "插件启动策略"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var policy = new ComboBox { Width = 250, HorizontalAlignment = HorizontalAlignment.Left };
        policy.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_0c90b407054764cf", "每次启动器启动都运行已启用插件"), Tag = PluginLaunchMode.EachLaunch });
        policy.Items.Add(new ComboBoxItem { Content = XCL2.App.Services.Loc.T("Str_Legacy_b45301a2d48f5608", "仅导入后成功启动一次"), Tag = PluginLaunchMode.OnceOnImport });
        policy.SelectedItem = policy.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is PluginLaunchMode mode && mode == _owner.ConfigService.Config.PluginLaunchMode) ?? policy.Items[0];
        policy.SelectionChanged += (_, _) =>
        {
            if ((policy.SelectedItem as ComboBoxItem)?.Tag is not PluginLaunchMode mode) return;
            _owner.ConfigService.Config.PluginLaunchMode = mode;
            _owner.Plugins.StartPolicy = mode;
            _owner.ConfigService.Save();
            UpdatePluginStatus();
        };
        policyRow.Children.Add(policy);
        area.Children.Add(policyRow);

        var timeoutRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        timeoutRow.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_6fa90393057fbaff", "插件回调超时（秒）"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var timeout = new TextBox
        {
            Width = 80,
            Padding = new Thickness(6),
            Text = _owner.ConfigService.Config.PluginCallbackTimeoutSeconds.ToString("0.###", CultureInfo.InvariantCulture)
        };
        var applyTimeout = new Button { Style = (Style)FindResource("CompactActionButton"), Content = XCL2.App.Services.Loc.T("Str_Legacy_e9a83cbf04d12623", "应用"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0) };
        var timeoutHint = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        applyTimeout.Click += (_, _) =>
        {
            if (!double.TryParse(timeout.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) || seconds < 0.1 || seconds > 3600)
            {
                timeoutHint.Text = XCL2.App.Services.Loc.T("Str_Legacy_9a4391f673a7e307", "请输入 0.1～3600 秒（最长 1 小时）。");
                return;
            }
            _owner.ConfigService.Config.PluginCallbackTimeoutSeconds = seconds;
            _owner.ConfigService.Save();
            timeout.Text = seconds.ToString("0.###", CultureInfo.InvariantCulture);
            timeoutHint.Text = XCL2.App.Services.Loc.T("Str_Legacy_a66ea81fff4e76f6", "已保存");
        };
        timeoutRow.Children.Add(timeout);
        timeoutRow.Children.Add(applyTimeout);
        timeoutRow.Children.Add(timeoutHint);
        area.Children.Add(timeoutRow);
        area.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_957e7da2444bf495", "可为耗时任务设置最长 1 小时的回调等待；默认 3 秒。停止插件或取消任务仍会取消等待。此设置不改变 EXE 握手与网络请求的超时。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });

        area.Children.Add(new TextBlock
        {
            Text = Loc.T("Str_Plugin_CustomSettings", "插件设置与背景"),
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 4, 0, 4)
        });
        var contributionArea = new StackPanel();
        area.Children.Add(contributionArea);
        bool contributionsQueued = false;
        bool contributionsDirty = true;

        void QueueContributions()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(new Action(QueueContributions)); return; }
            contributionsDirty = true;
            if (contributionsQueued || !area.IsVisible || !area.IsLoaded) return;
            contributionsQueued = true;
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                contributionsQueued = false;
                if (area.IsLoaded && area.IsVisible && contributionsDirty) RefreshContributions();
            }));
        }

        void UpdatePluginStatus()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(new Action(UpdatePluginStatus)); return; }
            if (!area.IsVisible) return;
            var all = _owner.Plugins.Plugins;
            var running = all.Count(p => p.Context != null || p.RunningProcess is { HasExited: false });
            var failed = all.Count(p => p.LoadError != null);
            var enabled = all.Count(p => p.Enabled);
            status.Text = XCL2.App.Services.Loc.F("Str_Legacy_9ce3ec11f34532fa", "已发现 {0} 个插件，{1} 个启用，{2} 个正在运行{3}。目录：{4}", (all.Count), (enabled), (running), ((failed > 0 ? $"，{failed} 个加载失败" : "")), (_owner.Plugins.InstalledDirectory));
        }

        void RefreshContributions()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(new Action(RefreshContributions)); return; }
            if (!area.IsVisible) { contributionsDirty = true; return; }
            contributionsDirty = false;
            contributionArea.Children.Clear();

            var backgrounds = new ComboBox { MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 12) };
            backgrounds.Items.Add(new ComboBoxItem { Content = Loc.T("Str_Plugin_BuiltInBackground", "使用启动器原背景"), Tag = "" });
            foreach (var entry in PluginUiContributionRegistry.Snapshot("background"))
                backgrounds.Items.Add(new ComboBoxItem { Content = entry.Context.Host.Safe(((PluginBackgroundDefinition)entry.Definition).Name), Tag = entry.Id });
            backgrounds.SelectedItem = backgrounds.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == _owner.ConfigService.Config.PluginBackgroundId) ?? backgrounds.Items[0];
            backgrounds.SelectionChanged += (_, _) =>
            {
                _owner.ConfigService.Config.PluginBackgroundId = (backgrounds.SelectedItem as ComboBoxItem)?.Tag as string;
                _owner.ConfigService.Save();
            };
            contributionArea.Children.Add(backgrounds);

            foreach (var entry in PluginUiContributionRegistry.Snapshot("setting").OrderBy(e => ((PluginOptionDefinition)e.Definition).Order).ThenBy(e => e.Id, StringComparer.Ordinal))
            {
                var option = (PluginOptionDefinition)entry.Definition;
                var ui = entry.Context.Ui;
                var row = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
                row.Children.Add(new TextBlock { Text = entry.Context.Host.Safe(entry.Context.Metadata.Name + " · " + option.Title), FontWeight = FontWeights.SemiBold });
                var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
                void Save(object? value) { error.Text = ui.SaveOption(option, value, PluginPermissionNames.UiSettings) ?? ""; }
                var current = ui.ReadOption(option);
                switch (option.Kind)
                {
                    case PluginOptionKind.Toggle:
                        var toggle = new CheckBox { IsChecked = (bool)current };
                        toggle.Click += (_, _) => Save(toggle.IsChecked == true);
                        row.Children.Add(toggle);
                        break;
                    case PluginOptionKind.Choice:
                        var combo = new ComboBox { ItemsSource = option.Choices, DisplayMemberPath = nameof(PluginChoice.Label), SelectedValuePath = nameof(PluginChoice.Value), SelectedValue = current, MinWidth = 250, HorizontalAlignment = HorizontalAlignment.Left };
                        combo.SelectionChanged += (_, _) => Save(combo.SelectedValue as string);
                        row.Children.Add(combo);
                        break;
                    default:
                        var text = new TextBox { Text = Convert.ToString(current, CultureInfo.InvariantCulture) ?? "", MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left };
                        text.LostFocus += (_, _) =>
                        {
                            if (option.Kind == PluginOptionKind.Number)
                            {
                                if (double.TryParse(text.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) Save(number);
                                else error.Text = Loc.T("Str_Plugin_InvalidNumber", "请输入有效数字。");
                            }
                            else Save(text.Text);
                        };
                        row.Children.Add(text);
                        break;
                }
                row.Children.Add(error);
                contributionArea.Children.Add(row);
            }
        }

        openManager.Click += (_, _) =>
        {
            _owner.OpenPluginManager();
            UpdatePluginStatus();
            RefreshContributions();
        };
        rescan.Click += (_, _) =>
        {
            try
            {
                _owner.Plugins.StartPolicy = _owner.ConfigService.Config.PluginLaunchMode;
                _owner.Plugins.ScanAndLoad();
                ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_3f7e1c65e67335ac", "插件已重新扫描并重新加载。"));
            }
            catch (Exception ex)
            {
                MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_c2819797171ca6d3", "重新扫描插件失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Nav_Plugins", "插件管理"));
            }
            UpdatePluginStatus();
            RefreshContributions();
        };
        openDirectory.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(_owner.Plugins.InstalledDirectory);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_owner.Plugins.InstalledDirectory) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_e02b0803a6b049d8", "打开插件目录失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Nav_Plugins", "插件管理")); }
        };

        area.Loaded += (_, _) =>
        {
            _owner.Plugins.Changed -= UpdatePluginStatus;
            _owner.Plugins.Changed += UpdatePluginStatus;
            PluginUiContributionRegistry.Changed -= QueueContributions;
            PluginUiContributionRegistry.Changed += QueueContributions;
            UpdatePluginStatus();
            QueueContributions();
        };
        area.Unloaded += (_, _) =>
        {
            _owner.Plugins.Changed -= UpdatePluginStatus;
            PluginUiContributionRegistry.Changed -= QueueContributions;
        };
        area.IsVisibleChanged += (_, _) =>
        {
            if (!area.IsVisible || !area.IsLoaded) return;
            UpdatePluginStatus();
            if (contributionsDirty) QueueContributions();
        };

    }
}
