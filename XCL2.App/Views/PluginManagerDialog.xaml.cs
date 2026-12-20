using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XCL2.App.Services;
using XCL2.App.Models;
using XCL2.App.Services.Plugins;

namespace XCL2.App.Views;

/// <summary>
/// "插件管理"弹窗：列出 PluginManager 扫描到的所有插件（含加载失败的），支持
/// 启用/禁用、打开某个插件自己的配置面板，以及一组面向插件开发者的开发命令（重新扫描/重新加载、导入、打开插件目录、
/// 生成插件项目模板，以及打开 DLL/API/EXE 协议文档）。
///
/// 列表项没有用 XAML 数据模板 + 绑定，是有意简化：插件列表是"打开弹窗时扫一次、
/// 操作完立刻重新渲染整份列表"这种轻量交互，不需要为几条到几十条数据搭一整套
/// INotifyPropertyChanged/ObservableCollection，直接在代码里 Children.Clear()
/// 再重新 Add 一遍即可，跟该弹窗的量级更匹配。
/// </summary>
public partial class PluginManagerDialog : OverlayDialogControl
{
    private readonly MainWindow _owner;
    private readonly PluginManager _manager;

    private readonly Dictionary<string, bool> _pendingEnabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private bool _rendering;

    public PluginManagerDialog(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        _manager = _owner.Plugins;
        Loaded += (_, _) => { _manager.Changed -= Render; _manager.Changed += Render; Render(); };
        Unloaded += (_, _) => _manager.Changed -= Render;
        Render();
    }

    private void Render()
    {
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(new Action(Render)); return; }
        _rendering = true;
        var installed = _manager.Plugins.Select(p => p.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selected.IntersectWith(installed);
        foreach (var stale in _pendingEnabled.Keys.Where(k => !installed.Contains(k)).ToArray()) _pendingEnabled.Remove(stale);
        PluginListPanel.Children.Clear();

        if (_manager.Plugins.Count == 0)
        {
            PluginListPanel.Children.Add(new TextBlock
            {
                Text = XCL2.App.Services.Loc.T("Str_Legacy_e2bddbc87df724a3", "还没有发现插件。拖入 XCL / DLL / EXE / .xclplugin，或点击“导入插件”选择文件。"),
                
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 8)
            });
        }

        foreach (var info in _manager.Plugins)
            PluginListPanel.Children.Add(BuildRow(info));

        bool IsEffectivelyEnabled(LoadedPluginInfo p) =>
            _pendingEnabled.TryGetValue(p.FilePath, out var pending) ? pending : p.Enabled;

        SelectAllBox.IsEnabled = installed.Count > 0;
        SelectAllBox.IsChecked = _selected.Count == 0 ? false : _selected.Count == installed.Count ? true : null;
        SelectionText.Text = XCL2.App.Services.Loc.F("Str_Legacy_5520923c70cfa233", "已选择 {0} / {1}", (_selected.Count), (installed.Count));
        DeleteSelectedButton.IsEnabled = EnableSelectedButton.IsEnabled = DisableSelectedButton.IsEnabled = _selected.Count > 0;
        _rendering = false;
        int ok = _manager.Plugins.Count(p => p.LoadError == null);
        int enabled = _manager.Plugins.Count(p => p.LoadError == null && IsEffectivelyEnabled(p));
        int failed = _manager.Plugins.Count(p => p.LoadError != null);
        SummaryText.Text = XCL2.App.Services.Loc.F("Str_Legacy_829a696635a732e8", "共发现 {0} 个插件：{1} 个已启用，{2} 个已禁用{3} 插件目录：{4}", (_manager.Plugins.Count), (enabled), (ok - enabled), ((failed > 0 ? $"，{failed} 个加载失败。" : "。")), (_manager.InstalledDirectory));
    }

    private Border BuildRow(LoadedPluginInfo info)
    {
        var root = new StackPanel();
        var titleLine = new WrapPanel();
        var selectBox = new CheckBox
        {
            Content = XCL2.App.Services.Loc.T("Str_Ui_Select", "选择"), IsChecked = _selected.Contains(info.FilePath),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 4),
            ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_7226147dc93bbc73", "选择此插件进行批量操作")
        };
        selectBox.Click += (_, _) => { if (selectBox.IsChecked == true) _selected.Add(info.FilePath); else _selected.Remove(info.FilePath); Render(); };
        titleLine.Children.Add(selectBox);

        var enabledBox = new CheckBox
        {
            IsChecked = _pendingEnabled.TryGetValue(info.FilePath, out var pending) ? pending : info.Enabled,
            Content = XCL2.App.Services.Loc.T("Str_Ui_Enable", "启用"),
            IsEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_2ecb3756249f20df", "启用 / 禁用（点“保存”后立即生效）")
        };
        enabledBox.Checked += (_, _) => { _pendingEnabled[info.FilePath] = true; Render(); };
        enabledBox.Unchecked += (_, _) => { _pendingEnabled[info.FilePath] = false; Render(); };
        titleLine.Children.Add(enabledBox);

        string name = info.Metadata?.Name ?? info.Plugin?.DisplayName ?? Path.GetFileName(info.FilePath);
        string version = (info.Metadata?.Version ?? info.Plugin?.Version) is { Length: > 0 } v ? $" v{v}" : "";
        string author = (info.Metadata?.Author ?? info.Plugin?.Author) is { Length: > 0 } a ? $"  ·  {a}" : "";
        titleLine.Children.Add(new TextBlock
        {
            Text = $"{name}{version}{author}",
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var configButton = new Button
        {
            Content = XCL2.App.Services.Loc.T("Str_Legacy_a2327aefaa6996c9", "配置"),
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(12, 0, 0, 0),
            IsEnabled = info.LoadError == null && info.Context?.Permissions.Has(PluginPermissionNames.UiBasic) == true,
            VerticalAlignment = VerticalAlignment.Center
        };
        configButton.Click += (_, _) => OpenSettings(info);
        if (info.Metadata != null)
        {
            var authorize = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_f8fd252d3e2c7bbd", "权限与运行方式…"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
            authorize.Click += async (_, _) =>
            {
                authorize.IsEnabled = false;
                try
                {
                    var snapshot = await Task.Run(() => _manager.GetAuthorizationSnapshot(info.FilePath));
                    var dialog = new PluginPermissionsDialog(snapshot.Metadata, snapshot.Review.Retained,
                        snapshot.ExecutionMode, snapshot.Review, snapshot.Warnings, offerEnableAfterSave: !info.Enabled);
                    if (await OverlayDialogService.ShowModalAsync(dialog) != true) return;
                    _manager.SetAuthorization(info.FilePath, dialog.Granted, dialog.SelectedExecutionMode, snapshot.Fingerprint, dialog.DeviceConfirmed);
                    var shouldRun = _pendingEnabled.Remove(info.FilePath, out var pendingChoice) ? pendingChoice : info.Enabled || dialog.EnableAfterSave;
                    if (shouldRun != info.Enabled) _manager.SetEnabled(info.FilePath, shouldRun);
                    var current = _manager.Plugins.FirstOrDefault(p => p.FilePath.Equals(info.FilePath, StringComparison.OrdinalIgnoreCase));
                    if (shouldRun && (current == null || current.Context == null && current.RunningProcess == null)) _manager.QueueReload(info.FilePath);
                }
                catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_a6c662f036488045", "插件授权与运行方式")); }
                finally { authorize.IsEnabled = true; Render(); }
            };
            titleLine.Children.Add(authorize);
        }
        titleLine.Children.Add(configButton);
        var reload = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_ee6e261b388838de", "启动 / 重载"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0),
            ToolTip = Loc.T("Str_Plugin_Mode_ReloadHint", "按已审核的运行方式启动或重载此插件；其他插件不会自动重启。") };
        reload.Click += async (_, _) =>
        {
            try
            {
                if (!await AuthorizeIfNeededAsync(info.FilePath)) return;
                _manager.SetEnabled(info.FilePath, true);
                _manager.QueueReload(info.FilePath);
                _pendingEnabled.Remove(info.FilePath);
            }
            catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_fd46fb17c375bdaf", "启动／重载插件")); }
            finally { Render(); }
        };
        titleLine.Children.Add(reload);
        var upgrade = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_1a25add3b76b51e0", "升级插件"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        upgrade.Click += (_, _) => OverlayDialogService.ShowModal(new PluginUpgradeDialog(_manager, info));
        titleLine.Children.Add(upgrade);
        var delete = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Delete", "删除"), Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_57cb69ccae7718c0", "立即停止并删除插件安装文件，保留配置和数据") };
        delete.Click += (_, _) => DeletePlugins(new[] { info.FilePath });
        titleLine.Children.Add(delete);

        root.Children.Add(titleLine);
        if (File.Exists(Path.Combine(Path.GetDirectoryName(info.FilePath)!, PluginPackageSignature.FileName)))
            root.Children.Add(new TextBlock { Text = info.LoadError == null ? XCL2.App.Services.Loc.T("Str_Legacy_3febbb3d00b089dd", "签名完整性校验已通过 · 未验证发布者身份（自签名不等于可信插件）") : XCL2.App.Services.Loc.T("Str_Legacy_aa939c1800009199", "含签名文件 · 请查看下方校验 / 加载诊断"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        root.Children.Add(new TextBlock { Text = Path.GetRelativePath(_manager.InstalledDirectory, info.FilePath),
            FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

        root.Children.Add(new TextBlock
        {
            Text = (info.IsExecutable ? "EXE" : "DLL") + " · " + ExecutionModeLabel(info.ExecutionMode) + " · " +
                (string.IsNullOrWhiteSpace(info.RuntimeStatus) ? RuntimeState(info) : info.RuntimeStatus),
            FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0),
            Foreground = (Brush)FindResource("TextSecondaryBrush")
        });
        if (info.Metadata != null)
            root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.F("Str_Legacy_95c6022ff8744c92", "宿主权限：申请 {0} 项，已授权 {1} 项。权限与运行方式会立即保存。", (info.Metadata.Permissions.Length), (info.GrantedPermissions.Length)),
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = (Brush)FindResource("TextSecondaryBrush") });
        if (info.Metadata == null || info.Metadata.IsLegacy)
            root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_430d2f86420f48e5", "此插件没有完整的权限清单。运行前仍须审核能够识别的权限；动态调用可能需要作者补充声明。沙盒失败不会自动改为普通进程。"), TextWrapping = TextWrapping.Wrap,
                FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });

        if ((info.Metadata?.Description ?? info.Plugin?.Description) is { Length: > 0 } desc)
        {
            root.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        if (info.LoadError != null)
        {
            root.Children.Add(new TextBlock
            {
                Text = XCL2.App.Services.Loc.F("Str_Legacy_04eece4374418317", "加载失败：{0}", (info.LoadError)),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("DangerBrush"),
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        if (info.Context?.BusinessDisabled == true)
            root.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_9d7dbc365590174d", "插件回调超时且未返回，业务能力已暂停。可重新加载此插件。"), TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5, Foreground = (Brush)FindResource("DangerBrush"), Margin = new Thickness(0, 4, 0, 0) });

        return new Border
        {
            Background = (Brush)FindResource("SideBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = root
        };
    }

    private static string ExecutionModeLabel(PluginExecutionMode mode) => mode switch
    {
        PluginExecutionMode.DeviceUserProcess => Loc.T("Str_Plugin_Mode_DeviceLabel", "设备运行 · 当前用户 · 无 AppContainer"),
        PluginExecutionMode.UserProcess => XCL2.App.Services.Loc.T("Str_Legacy_dc5f105b9ddfb735", "普通用户进程 · 无沙盒隔离"),
        PluginExecutionMode.Administrator => XCL2.App.Services.Loc.T("Str_Legacy_66fa5b513bd89912", "管理员进程 · 每次需要 UAC"),
        _ => XCL2.App.Services.Loc.T("Str_Legacy_ea621279f7dbe43b", "沙盒独立进程")
    };
    private static string RuntimeState(LoadedPluginInfo info)
    {
        if (info.LoadError != null) return XCL2.App.Services.Loc.T("Str_Legacy_684838c2e12697bf", "未正常运行，未降级为其他模式");
        try { if (info.RunningProcess is { HasExited: false }) return XCL2.App.Services.Loc.T("Str_Legacy_4dba5ab1ba9b5d0a", "进程已创建，初始化状态见运行诊断"); } catch { }
        if (!info.Enabled) return XCL2.App.Services.Loc.T("Str_Legacy_4a8d4eff0c218c66", "已禁用");
        return info.StartedOnce ? XCL2.App.Services.Loc.T("Str_Legacy_ac73270d92619282", "本次未运行（检查仅导入时启动设置）") : XCL2.App.Services.Loc.T("Str_Legacy_5fe5056f80c6018a", "当前未运行");
    }

    /// <summary>优先显示宿主已注册的声明式设置。跨进程插件不向宿主传入可执行的 WPF 控件对象。</summary>
    private void OpenSettings(LoadedPluginInfo info)
    {
        if (info.Context == null) return;
        try
        {
            info.Context.Permissions.Demand(PluginPermissionNames.UiBasic);
            var panel = BuildFallbackConfigPreview(info);
            using var combined = new PluginSettingsContent(panel, info.Context.Ui);
            new PluginSettingsHostDialog(XCL2.App.Services.Loc.F("Str_Legacy_902934bc4b6dfccf", "{0} · 配置", (info.Metadata?.Name ?? Path.GetFileName(info.FilePath))), combined).ShowDialog();
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_c81885aab93655d4", "插件配置")); }
    }

    private UserControl BuildFallbackConfigPreview(LoadedPluginInfo info)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") };
        if (info.Context == null)
        {
            text.Text = XCL2.App.Services.Loc.T("Str_Legacy_9b4cf39586f6f04e", "该插件当前已禁用，没有可展示的运行时配置；启用并重新加载后再打开配置。");
        }
        else
        {
            var snapshot = info.Context.Config.Snapshot();
            text.Text = snapshot.Count == 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_4978ce6391846edd", "该插件没有提供图形配置界面，目前也还没有保存过任何配置项。")
                : XCL2.App.Services.Loc.F("Str_Legacy_aebf6d98000fcf5f", "该插件没有提供图形配置界面，以下是当前已保存的原始配置（只读）：\n\n{0}", (JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true })));
        }
        return text.WrapAsUserControl();
    }

    // ===== 开发命令 =====

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        try { _manager.ScanAndLoad(); }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_4c90a91d4e991dde", "重新加载插件")); }
        Render();
    }

    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_manager.InstalledDirectory);
        Process.Start(new ProcessStartInfo(_manager.InstalledDirectory) { UseShellExecute = true });
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Legacy_45fc7bee9a66fe22", "选择第三方插件"),
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_1395bc37ad51d355", "插件 (*.xcl;*.dll;*.exe;*.xclplugin)|*.xcl;*.dll;*.exe;*.xclplugin"),
            Multiselect = true
        };
        if (picker.ShowDialog() != true) return;
        _owner.ImportPluginFiles(picker.FileNames);
        Render();
    }

    private async void GenerateTemplate_Click(object sender, RoutedEventArgs e)
    {
        var prompt = new PluginTemplatePromptDialog();
        var result = await OverlayDialogService.ShowModalAsync(prompt);
        if (result == true && prompt.GeneratedDirectory != null)
        {
            Process.Start(new ProcessStartInfo(prompt.GeneratedDirectory) { UseShellExecute = true });
        }
    }

    private void OpenGuide_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OverlayDialogService.ShowNonModal(new HelpDocumentDialog(EmbeddedDocumentationService.PluginGuideFileName));
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_25c5173190ed43c5", "打开插件开发指南失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_f3c63157890a8652", "插件开发指南"));
        }
    }

    private void OpenApiReference_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OverlayDialogService.ShowNonModal(new PluginApiDocumentationDialog());
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_c39c64d659690aea", "打开 API 接口说明失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_cc08c61d8c8bf746", "启动器 API 接入说明")); }
    }

    private void ApiSettings_Click(object sender, RoutedEventArgs e) => OverlayDialogService.ShowModal(new PluginApiSettingsDialog());
    private void OpenBackups_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(_manager.BackupDirectory); Process.Start(new ProcessStartInfo(_manager.BackupDirectory) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_15c3ee400eddc9fc", "插件备份")); }
    }
    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_b46fba5e28b7c1b0", "XCL2 插件备份|*.zip"), InitialDirectory = _manager.BackupDirectory };
        if (picker.ShowDialog() != true || !MessageBoxDialog.ShowConfirm(Loc.T("Str_Plugin_RestoreConfirm", "恢复此备份中的插件、配置、工作数据和启用状态前，会先备份当前状态。恢复后插件保持停止；仅允许沙盒运行，内容或权限变化时须重新审核。") + "\n\n" + picker.FileName, XCL2.App.Services.Loc.T("Str_Legacy_f456cc61aba5c684", "恢复插件备份"))) return;
        IsEnabled = false; SummaryText.Text = Loc.T("Str_Ui_LoadingTitle", "正在加载");
        try { await _manager.RestoreUpgradeBackupAsync(picker.FileName); MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_d17819f5baa2015c", "备份已恢复，插件保持停止。请按需点击各插件的“启动 / 重载”；当前内容需要重新审核时会提示。"), XCL2.App.Services.Loc.T("Str_Legacy_15c3ee400eddc9fc", "插件备份")); }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_f6d6f1fe310fc7a8", "恢复失败")); }
        finally
        {
            IsEnabled = true;
            _pendingEnabled.Clear();
            try { _manager.RefreshCatalog(); } catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_55fd1814f7fc20db", "刷新插件列表")); }
            Render();
        }
    }

    private void OpenExeProtocol_Click(object sender, RoutedEventArgs e)
    {
        try { OverlayDialogService.ShowNonModal(new HelpDocumentDialog(Services.EmbeddedDocumentationService.PluginExeProtocolFileName)); }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_51c7393807853447", "打开 EXE 插件协议失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_c3128dd46cc5533c", "EXE 插件协议")); }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_rendering) return;
        if (_selected.Count == _manager.Plugins.Count) _selected.Clear();
        else foreach (var plugin in _manager.Plugins) _selected.Add(plugin.FilePath);
        Render();
    }
    private void EnableSelected_Click(object sender, RoutedEventArgs e) => ChangeSelected(true);
    private void DisableSelected_Click(object sender, RoutedEventArgs e) => ChangeSelected(false);
    private void ChangeSelected(bool enabled)
    {
        foreach (var path in _selected) _pendingEnabled[path] = enabled;
        Render();
    }
    private void DeleteSelected_Click(object sender, RoutedEventArgs e) => DeletePlugins(_selected.ToArray());
    private void DeletePlugins(string[] paths)
    {
        if (paths.Length == 0) return;
        var names = string.Join("\n", paths.Select(p => Path.GetRelativePath(_manager.InstalledDirectory, p)));
        if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_3460fb61781bc4da", "立即停止并删除以下 {0} 个插件的安装文件（包括独立目录内的依赖）？\n\n{1}\n\n配置和数据会保留。此操作立即执行，不受底部“取消”影响。", (paths.Length), (names)), XCL2.App.Services.Loc.T("Str_Legacy_c1a8b4b8e3495e35", "删除插件"))) return;
        try
        {
            var results = _manager.Uninstall(paths);
            foreach (var result in results.Where(r => r.Success)) { _selected.Remove(result.FilePath); _pendingEnabled.Remove(result.FilePath); }
            var errors = results.Where(r => r.Error != null).Select(r => $"{Path.GetFileName(r.FilePath)}：{r.Error}").ToArray();
            if (errors.Length > 0) MessageBoxDialog.ShowWarning(string.Join("\n", errors), XCL2.App.Services.Loc.T("Str_Legacy_0074f4a03686940e", "插件删除结果"));
            if (results.Any(r => r.Success)) Services.ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_114634f93a03ba81", "已删除 {0} 个插件。", (results.Count(r => r.Success))));
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_c1a8b4b8e3495e35", "删除插件")); }
        Render();
    }
    private async Task<bool> AuthorizeIfNeededAsync(string path)
    {
        var snapshot = await Task.Run(() => _manager.GetAuthorizationSnapshot(path));
        if (!snapshot.NeedsReview) return true;
        var approval = new PluginPermissionsDialog(snapshot.Metadata, snapshot.Review.Retained,
            snapshot.ExecutionMode, snapshot.Review, snapshot.Warnings);
        if (await OverlayDialogService.ShowModalAsync(approval) != true) return false;
        _manager.SetAuthorization(path, approval.Granted, approval.SelectedExecutionMode,
            snapshot.Fingerprint, approval.DeviceConfirmed);
        return true;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var requested = _pendingEnabled.Where(pair => pair.Value).Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in requested.ToArray())
                if (!await AuthorizeIfNeededAsync(path)) { requested.Remove(path); _pendingEnabled.Remove(path); }
            // SetEnabled(false) stops the selected instance and its dependents; enabling
            // alone never starts a process or grants additional permissions.
            foreach (var group in _pendingEnabled.GroupBy(p => p.Value))
                _manager.SetEnabled(group.Select(p => p.Key), group.Key);
            _pendingEnabled.Clear();
            _manager.RefreshCatalog();
            var candidates = _manager.Plugins.Select(info => new PluginLoadCandidate
            {
                FilePath = info.FilePath, Metadata = info.Metadata,
                WillRun = requested.Contains(info.FilePath) || info.Enabled && info.LoadError == null && info.Context != null && info.RunningProcess != null
            }).ToArray();
            var failures = new List<string>();
            foreach (var candidate in PluginDependencyPlanner.Sort(candidates).Where(item => requested.Contains(item.FilePath)))
            {
                try
                {
                    if (candidate.Errors.Count > 0) throw new InvalidOperationException(string.Join("；", candidate.Errors.Select(error => error.SafeMessage)));
                    if (!_manager.Plugins.Any(p => p.FilePath == candidate.FilePath && p.Context != null && p.LoadError == null))
                        _manager.QueueReload(candidate.FilePath);
                }
                catch (Exception ex) { failures.Add(Path.GetFileName(candidate.FilePath) + "：" + ex.Message); }
            }
            if (failures.Count > 0)
            {
                MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_76ca82a0f1dc578f", "启用选择已保存，以下插件尚未成功启动；请按提示审核授权或先启动依赖。\n\n{0}", (string.Join("\n", failures))), XCL2.App.Services.Loc.T("Str_Legacy_a8b986582cce639f", "插件启用结果"));
                Render(); return;
            }
            CloseWith(null);
        }
        catch (Exception ex) { MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_62a61eb54aa99461", "保存插件设置")); Render(); }
    }

    /// <summary>丢弃所有未保存的勾选改动，直接关闭弹窗。</summary>
    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _pendingEnabled.Clear();
        CloseWith(null);
    }
}

/// <summary>把一个裸的 TextBlock 包一层 UserControl——PluginSettingsHostDialog /
/// IPlugin.CreateSettingsPanel 的约定返回类型是 UserControl，这里避免每处兜底展示
/// 都重复写这几行包装代码。</summary>
internal static class UiExtensions
{
    public static UserControl WrapAsUserControl(this UIElement element)
        => new() { Content = element, Margin = new Thickness(4) };
}
