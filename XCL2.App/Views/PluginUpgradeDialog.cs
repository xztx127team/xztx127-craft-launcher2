using System.IO;
using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XCL2.App.Services;
using XCL2.App.Models;
using XCL2.App.Services.Plugins;

namespace XCL2.App.Views;

internal sealed class PluginUpgradeDialog : OverlayDialogControl, IDisposable
{
    private readonly PluginManager _manager;
    private readonly LoadedPluginInfo _plugin;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _report = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 190 };
    private readonly CheckBox _consent = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_526b44c65e86f3ce", "我已知悉升级及备份风险；导入源码时同意在沙盒外进行本地编译"), Margin = new Thickness(0, 12, 0, 12) };
    private readonly Button _prepare = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_eba84a5a14f34447", "备份并生成升级包"), Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _install = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_7d6e490994b35ed0", "确认安装此升级包"), IsEnabled = false, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _sourceButton = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_5ec57759d5fdb8ea", "导入源码（.csproj / .zip，可选）"), Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button _register = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_b2c4358ad45d56f3", "权限与运行方式"), ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_4c3c9456fc3cc3c5", "核对升级后所需权限与沙盒运行方式"), Visibility = Visibility.Collapsed, Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _export = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_4a4280dfd92e26df", "导出插件"), Padding = new Thickness(12, 7, 12, 7), MinWidth = 112 };
    private readonly Button _exportSource = new() { Content = XCL2.App.Services.Loc.T("Str_Legacy_8ba35df0660d3037", "导出源码"), Padding = new Thickness(12, 7, 12, 7), MinWidth = 112 };
    private readonly ComboBox _exportFormat = new() { MinWidth = 170, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _sourceFormat = new() { MinWidth = 170, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly StackPanel _exports = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 8) };
    private readonly TextBlock _exportHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _sourceLabel = new() { Text = XCL2.App.Services.Loc.T("Str_Legacy_94b647d6e69a786f", "使用已安装插件二进制"), TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource _stop = new();
    private PluginUpgradeResult? _result;
    private string? _source;
    private string? _installedEntry;
    private bool _busy;
    private bool _closed;
    private bool _resourcesDisposed;
    internal PluginUpgradeDialog(PluginManager manager, LoadedPluginInfo plugin)
    {
        _manager = manager; _plugin = plugin; Width = 720; MaxHeight = 780;
        var panel = new StackPanel { Margin = new Thickness(22) };
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_1a25add3b76b51e0", "升级插件"), FontSize = 23, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_register, 1); header.Children.Add(_register); panel.Children.Add(header);
        var risk = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14), Child = new TextBlock
        {
            Text = XCL2.App.Services.Loc.T("Str_Legacy_06b6063bf9e7035a", "升级可能损坏插件、配置或其他文件。启动器会先暂停插件，自动备份并校验全部插件安装文件、配置、数据和启用状态。备份不涵盖游戏存档或任意外部文件。备份暂停的插件不会自动重启，请在插件管理中按需启动。\n\n旧二进制迁移只更新清单与签名，不保证接口自动兼容。新版包使用本机 ECDSA 自签名，仅用于完整性检查，不冒充原作者签名。\n\n导入源码后将在临时副本中以启动器当前身份运行 dotnet build，此编译步骤不在插件沙盒内。MSBuild 目标可以执行代码并访问当前用户可用的文件，依赖恢复可能联网；仅编译可信源码。编译后插件默认沙盒运行，并不表示编译过程也受沙盒保护。源码不会被上传给远程 AI。"), TextWrapping = TextWrapping.Wrap
        } };
        risk.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        risk.SetResourceReference(Border.BorderBrushProperty, "WarningTextBrush");
        panel.Children.Add(risk);
        _exportHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Str_Plugin_UpgradeSandboxOnly", "升级后仅允许沙盒运行。普通读取权限可预选保留，新增、写入和敏感权限必须重新审核；不能切换为普通进程或管理员运行。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4)
        });
        panel.Children.Add(_sourceButton); panel.Children.Add(_sourceLabel);
        _sourceButton.Click += (_, _) => { var picker = new Microsoft.Win32.OpenFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_7998b113e07355d0", "源码项目 / ZIP|*.csproj;*.zip"), Title = XCL2.App.Services.Loc.T("Str_Legacy_ddf09f7faf67193d", "选择插件源码（ZIP 中须只有一个入口 csproj）") }; if (picker.ShowDialog() == true) { _source = picker.FileName; _sourceLabel.Text = _source; ClearResult(); UpdateActions(); } };
        panel.Children.Add(_consent);
        var actions = new WrapPanel(); actions.Children.Add(_prepare); actions.Children.Add(_install);
        var close = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_19b9dc82e29266ab", "关闭 / 停止"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        close.Click += (_, _) => { if (_busy) { _stop.Cancel(); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_fc1afccc2fb33f96", "已请求停止，请等待当前操作结束。"); } else CloseWith(null); };
        actions.Children.Add(close); panel.Children.Add(actions);
        _exportFormat.ItemsSource = new[] { XCL2.App.Services.Loc.T("Str_Legacy_02888c5793ed50a8", "XCL 插件包（.xcl）"), XCL2.App.Services.Loc.T("Str_Legacy_f814fe9d94a24581", "DLL + 清单与依赖"), XCL2.App.Services.Loc.T("Str_Legacy_13a45ebcf9958712", "EXE + 清单与依赖") }; _exportFormat.SelectedIndex = 0;
        _sourceFormat.ItemsSource = new[] { XCL2.App.Services.Loc.T("Str_Legacy_589cc16e96519320", "源码文件夹"), XCL2.App.Services.Loc.T("Str_Legacy_855c67543f7400e8", "源码 ZIP") }; _sourceFormat.SelectedIndex = 0;
        _exports.Children.Add(ExportRow(XCL2.App.Services.Loc.T("Str_Legacy_a40455582ad0f54b", "插件格式"), _exportFormat, _export));
        _exports.Children.Add(ExportRow(XCL2.App.Services.Loc.T("Str_Legacy_00b01065b61955a8", "源码格式"), _sourceFormat, _exportSource));
        _exports.Children.Add(_exportHint); panel.Children.Add(_exports);
        _status.Margin = new Thickness(0, 10, 0, 10);
        panel.Children.Add(_status); panel.Children.Add(_report);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _prepare.Click += async (_, _) => await PrepareAsync(); _install.Click += (_, _) => Install();
        _register.Click += async (_, _) => await RegisterRequiredPermissionsAsync();
        _export.Click += async (_, _) => await ExportAsync(false);
        _exportSource.Click += async (_, _) => await ExportAsync(true);
        _exportFormat.SelectionChanged += (_, _) => UpdateExportHint();
        // A nested permissions/confirmation dialog temporarily unloads its parent. Only actual closure cancels work.
        UpdateActions();
    }

    private static Grid ExportRow(string title, ComboBox format, Button button)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        format.Margin = new Thickness(0, 0, 12, 0); Grid.SetColumn(format, 1); row.Children.Add(format);
        Grid.SetColumn(button, 2); row.Children.Add(button);
        return row;
    }

    private void ClearResult() { _result?.Dispose(); _result = null; _exports.Visibility = Visibility.Collapsed; }

    private void UpdateActions()
    {
        if (_closed) return;
        var ready = !_busy && !_stop.IsCancellationRequested;
        _prepare.IsEnabled = _sourceButton.IsEnabled = _consent.IsEnabled = ready && _installedEntry == null;
        _install.IsEnabled = ready && _result != null && _installedEntry == null;
        _register.IsEnabled = ready;
        _export.IsEnabled = _exportFormat.IsEnabled = ready && _result != null;
        _exportSource.IsEnabled = _sourceFormat.IsEnabled = ready && _result?.SourceDirectory != null;
        _exports.Visibility = _result == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateExportHint();
    }

    private void UpdateExportHint()
    {
        if (_result == null) return;
        _exportHint.Text = (_exportFormat.SelectedIndex == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_38e530f3fb91b462", "XCL 包包含入口、清单、依赖及签名；兼容原 .xclplugin 导入流程。") :
            XCL2.App.Services.Loc.F("Str_Legacy_e1a7c0c2d6993f5e", "当前入口：{0}。DLL / EXE 按实际入口类型导出到新文件夹，并保留清单、签名和依赖；两种运行契约不能通过改扩展名转换。", (_result.Entry))) +
            (_result.SourceDirectory == null ? XCL2.App.Services.Loc.T("Str_Legacy_d79db94e2d06c32b", "\n本次未导入源码，因此没有可导出的源码副本；可先导入 .csproj 或源码 ZIP 再生成。") :
            XCL2.App.Services.Loc.T("Str_Legacy_ba6b4d04cc991a62", "\n源码导出包含更新后的 plugin.json 和迁移报告，原始源码保持不变。"));
    }

    private void EndBusy()
    {
        _busy = false;
        if (_closed) ReleaseResources();
        else
        {
            // Cancellation belongs to one operation, not the lifetime of this dialog.
            // All awaited work has ended here, so a fresh token safely enables retry.
            if (_stop.IsCancellationRequested) { _stop.Dispose(); _stop = new CancellationTokenSource(); }
            UpdateActions();
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true; _stop.Cancel();
        if (!_busy) ReleaseResources();
    }

    private void ReleaseResources()
    {
        if (_resourcesDisposed) return;
        _resourcesDisposed = true; ClearResult(); _stop.Dispose();
    }
    private async Task PrepareAsync()
    {
        if (_closed || _busy || _stop.IsCancellationRequested) return;
        if (_consent.IsChecked != true) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_c22946ca8f394b1f", "请先阅读并勾选升级说明。"); return; }
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = XCL2.App.Services.Loc.T("Str_Legacy_d231324931a74934", "XCL 插件包|*.xcl|兼容插件包|*.xclplugin"), FileName = Path.GetFileNameWithoutExtension(_plugin.FilePath) + "-api2", DefaultExt = ".xcl", AddExtension = true, OverwritePrompt = true };
        if (picker.ShowDialog() != true) return;
        if (_closed) return;
        if (!PluginUpgradeExport.IsPackage(picker.FileName)) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_e53fc269c69abec7", "升级包请使用 .xcl 或 .xclplugin 扩展名。"); return; }
        if (File.Exists(picker.FileName)) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_e5b0453abcff97f5", "请选择尚不存在的新文件名，避免覆盖之前的升级包。"); return; }
        _busy = true; ClearResult(); UpdateActions();
        try
        {
            _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_09f097c1e9182c7c", "正在暂停插件并创建备份…");
            var backup = await _manager.BackupBeforeUpgradeAsync(_stop.Token);
            _report.Text = XCL2.App.Services.Loc.F("Str_Legacy_fccdafed7ca9f988", "备份已校验：{0}", (backup));
            _result = await Task.Run(() => PluginUpgradeService.PrepareAsync(_plugin, _source, picker.FileName,
                new Progress<string>(message => Dispatcher.BeginInvoke(new Action(() => _status.Text = message))), _stop.Token));
            _report.Text = XCL2.App.Services.Loc.F("Str_Legacy_c0d819b66b5fba93", "备份：{0}\n\n{1}\n签名公钥 SHA-256：{2}\n升级包：{3}", (backup), (_result.Report), (_result.Fingerprint), (_result.Package));
            _status.Text = string.IsNullOrEmpty(_result.PermissionWarning) ? XCL2.App.Services.Loc.T("Str_Legacy_3c3b46ab6c6fb738", "升级包已生成，可以安装或导出。") : _result.PermissionWarning;
        }
        catch (OperationCanceledException) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_7de0136590536c2a", "已停止。已完成的备份保留；没有安装新插件。"); }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_c4f8f659dbac9f0c", "升级准备失败，原插件未替换：{0}", (ex.Message)); }
        finally
        {
            try { _manager.RefreshCatalog(); } catch (Exception ex) { _status.Text += XCL2.App.Services.Loc.F("Str_Legacy_49c6eb4866ffedd2", "\n刷新插件列表失败：{0}", (ex.Message)); }
            _status.Text += XCL2.App.Services.Loc.T("Str_Legacy_c8969a012a35b1ff", "\n为备份而暂停的插件保持停止，可在插件管理中按需启动／重载。");
            EndBusy();
        }
    }
    private void Install()
    {
        if (_closed || _result == null || _busy) return;
        if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_d572b328302f0d97", "请核对上方迁移报告。\n\n{0}\n\n安装会替换当前选择的插件，并再次备份当前插件文件。新插件保持禁用并默认使用沙盒，之后点击右上角“权限与运行方式”核对本版本需要的权限。升级仍可能有兼容性问题。\n\n包：{1}", (_result.PermissionWarning), (_result.Package)), XCL2.App.Services.Loc.T("Str_Legacy_1a25add3b76b51e0", "升级插件"))) return;
        if (_closed) return;
        _busy = true; UpdateActions();
        try
        {
            _installedEntry = _manager.InstallUpgrade(_result.Package, _plugin.FilePath, _result.PackageSha256);
            _install.IsEnabled = false;
            _prepare.IsEnabled = _sourceButton.IsEnabled = _consent.IsEnabled = false;
            _register.Visibility = Visibility.Visible;
            _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_0e85e87e54d70be4", "升级已完成，当前保持禁用，运行方式重置为沙盒。点击右上角“权限与运行方式”查看保留／新增／移除的权限。备份：{0}", (_manager.LastBackupPath));
        }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_f13fd7c06fae131d", "安装失败：{0}", (ex.Message)); }
        finally { try { _manager.RefreshCatalog(); } catch (Exception ex) { _status.Text += XCL2.App.Services.Loc.F("Str_Legacy_49c6eb4866ffedd2", "\n刷新插件列表失败：{0}", (ex.Message)); } EndBusy(); }
    }

    private async Task RegisterRequiredPermissionsAsync()
    {
        if (_closed || _busy || _installedEntry == null) return;
        _busy = true; UpdateActions();
        try
        {
            // The same content identity is reviewed and committed. A changed package
            // invalidates this dialog instead of receiving grants for the previous bytes.
            var snapshot = await Task.Run(() => _manager.GetAuthorizationSnapshot(_installedEntry), _stop.Token);
            _stop.Token.ThrowIfCancellationRequested();
            var dialog = new PluginPermissionsDialog(snapshot.Metadata, snapshot.Review.Retained,
                snapshot.ExecutionMode, snapshot.Review, snapshot.Warnings, offerEnableAfterSave: true);
            if (await OverlayDialogService.ShowModalAsync(dialog) != true)
            { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_93f709416f4af19d", "尚未保存本版本的授权与运行方式，插件继续保持禁用。"); return; }
            _stop.Token.ThrowIfCancellationRequested();
            _manager.SetAuthorization(_installedEntry, dialog.Granted, dialog.SelectedExecutionMode, snapshot.Fingerprint, dialog.DeviceConfirmed);
            var missing = snapshot.Review.Required.Where(p => !dialog.Granted.Contains(p, StringComparer.Ordinal)).ToArray();
            var limited = missing.Length == 0 ? "" : XCL2.App.Services.Loc.F("Str_Legacy_43f9cb04373fa426", "以下申请未获授权或当前运行方式不支持，对应调用会被拒绝：{0}。", (string.Join("、", missing)));
            if (!dialog.EnableAfterSave)
            {
                _manager.SetEnabled(_installedEntry, false);
                _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_77748a20bef986ff", "已保存授权与运行方式，插件保持禁用。可在插件管理中按需启用。{0}", (limited));
                return;
            }
            _manager.SetEnabled(_installedEntry, true);
            _manager.QueueReload(_installedEntry);
            var loaded = _manager.Plugins.FirstOrDefault(p => p.FilePath.Equals(_installedEntry, StringComparison.OrdinalIgnoreCase));
            if (loaded == null) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_0c899c39d32e5f8f", "授权已保存，但没有找到升级后的插件。请检查安装目录。"); return; }
            if (loaded.LoadError is { } error)
            { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_bc6efb994b0b965c", "授权已保存，但所选模式启动失败，未自动改用其他模式：{0}", (error)); return; }
            if (!loaded.Enabled) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_3db0f98ded2d2709", "授权已保存，插件仍保持禁用。"); return; }
            _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_cdf4f623b3d10bdc", "授权与运行方式已保存。{0}{1}", ((string.IsNullOrWhiteSpace(loaded.RuntimeStatus) ? "插件进程状态请在管理页查看。" : loaded.RuntimeStatus)), (limited));
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_6a3d05c4adcb28a1", "已保存插件授权并提交所选模式的启动请求。"));
        }
        catch (OperationCanceledException) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_e7e7e300f9d7e4cd", "已停止权限检查。"); }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_3dc1f4b63e12c8fa", "检查并注册权限失败：{0}", (ex.Message)); }
        finally { EndBusy(); }
    }

    private async Task ExportAsync(bool source)
    {
        if (_closed || _busy || _result == null || source && _result.SourceDirectory == null) return;
        var result = _result;
        var format = (PluginExportFormat)_exportFormat.SelectedIndex;
        var zip = source ? _sourceFormat.SelectedIndex == 1 : format == PluginExportFormat.Xcl;
        string destination;
        try
        {
            if (!source) PluginUpgradeExport.RequireFormat(result.Entry, format);
            var name = Path.GetFileNameWithoutExtension(result.Entry) + (source ? "-updated-source" : "-upgraded");
            if (zip)
            {
                var picker = new Microsoft.Win32.SaveFileDialog { Title = source ? XCL2.App.Services.Loc.T("Str_Legacy_c8414a4aa0557dc7", "导出更新后的源码 ZIP") : XCL2.App.Services.Loc.T("Str_Legacy_de96b64097434c50", "导出升级后的 XCL 插件包"),
                    Filter = source ? XCL2.App.Services.Loc.T("Str_Legacy_b9c2d3dcec305296", "源码 ZIP|*.zip") : XCL2.App.Services.Loc.T("Str_Legacy_d231324931a74934", "XCL 插件包|*.xcl|兼容插件包|*.xclplugin"), DefaultExt = source ? ".zip" : ".xcl",
                    FileName = name, AddExtension = true, OverwritePrompt = true };
                if (picker.ShowDialog() != true) return;
                destination = picker.FileName;
                if (source ? !Path.GetExtension(destination).Equals(".zip", StringComparison.OrdinalIgnoreCase) : !PluginUpgradeExport.IsPackage(destination))
                    throw new IOException(source ? XCL2.App.Services.Loc.T("Str_Legacy_a69025f2e5e42f18", "源码压缩包请使用 .zip 扩展名。") : XCL2.App.Services.Loc.T("Str_Legacy_401c71033ec96d3d", "插件包请使用 .xcl 或 .xclplugin 扩展名。"));
            }
            else
            {
                var picker = new XCL2.App.Services.CompatibleFolderDialog { Title = XCL2.App.Services.Loc.F("Str_Legacy_e682810ebdc1c0cf", "选择导出位置（将在其中新建 {0} 文件夹）", (name)) };
                if (picker.ShowDialog() != true) return;
                destination = Path.Combine(picker.FolderName, name);
                for (var i = 2; File.Exists(destination) || Directory.Exists(destination); i++) destination = Path.Combine(picker.FolderName, name + "-" + i);
            }
            if (_closed) return;
            _busy = true; UpdateActions(); _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_a894ac52c2c086bd", "正在导出…");
            await Task.Run(() =>
            {
                var directory = source ? result.SourceDirectory! : result.PayloadDirectory;
                if (!source) _ = PluginManifestReader.ReadEntry(directory);
                if (zip) PluginUpgradeExport.ExportZip(directory, destination, _stop.Token, skipBuild: source);
                else PluginUpgradeExport.ExportDirectory(directory, destination, _stop.Token, skipBuild: source,
                    validate: source ? null : path => { _ = PluginManifestReader.ReadEntry(path); });
            }, _stop.Token);
            _status.Text = (source ? XCL2.App.Services.Loc.T("Str_Legacy_11923c513484c4ac", "源码已导出：") : XCL2.App.Services.Loc.T("Str_Legacy_512b9aefb0a6cf91", "插件已导出：")) + destination;
            if (!source && !zip) _status.Text += XCL2.App.Services.Loc.F("Str_Legacy_d0c65d0430dc4415", "\n导入时选择其中的 {0}，请保留同目录的清单、签名和依赖。", (result.Entry));
        }
        catch (OperationCanceledException) { _status.Text = XCL2.App.Services.Loc.T("Str_Legacy_c453673ce28d7972", "导出已停止，现有文件未覆盖。"); }
        catch (Exception ex) { _status.Text = XCL2.App.Services.Loc.F("Str_Legacy_58e224a7d6653f9d", "导出失败：{0}", (ex.Message)); }
        finally { if (_busy) EndBusy(); }
    }
}
