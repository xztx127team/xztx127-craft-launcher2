using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;
using XCL2.App.Models;
using XCL2.App.Services.Plugins;

namespace XCL2.App.Views;

internal sealed class PluginPermissionsDialog : OverlayDialogControl
{
    internal ImmutableArray<string> Granted { get; private set; } = ImmutableArray<string>.Empty;
    internal PluginExecutionMode SelectedExecutionMode { get; private set; } = PluginExecutionMode.Sandbox;
    internal bool DeviceConfirmed { get; private set; }
    internal bool EnableAfterSave { get; private set; }

    internal PluginPermissionsDialog(PluginMetadata metadata, IEnumerable<string> granted,
        PluginExecutionMode executionMode = PluginExecutionMode.Sandbox, PluginPermissionReview? review = null,
        IEnumerable<string>? warnings = null, bool offerEnableAfterSave = false)
    {
        Width = 740; MaxHeight = 800;
        var previous = granted.ToHashSet(StringComparer.Ordinal);
        review ??= PluginAuthorizationPolicy.Review(metadata.Permissions, Array.Empty<string>(), previous, previous);
        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel();
        var title = Text(Loc.F("Str_Plugin_Review_Title", "{0} · 插件权限", metadata.Name), 21); title.FontWeight = FontWeights.Bold; header.Children.Add(title);
        header.Children.Add(Text(Loc.T("Str_Plugin_Mode_Choice", "选择运行方式：沙盒为默认，直接运行不会自动启用。宿主接口权限仍按下方勾选授权。直接运行仍限制子进程，不授予管理员权限。")));
        var runMode = new ComboBox { Margin = new Thickness(0, 5, 0, 5) };
        runMode.Items.Add(Loc.T("Str_Plugin_Mode_Restricted", "受限权限运行（AppContainer 沙盒）"));
        runMode.Items.Add(Loc.T("Str_Plugin_Mode_Device", "直接在设备上运行（当前用户，无沙盒隔离）"));
        runMode.SelectedIndex = executionMode == PluginExecutionMode.DeviceUserProcess ? 1 : 0;
        PluginExecutionMode CurrentMode() => runMode.SelectedIndex == 1 ? PluginExecutionMode.DeviceUserProcess : PluginExecutionMode.Sandbox;
        header.Children.Add(runMode);
        header.Children.Add(Text(Loc.T("Str_Plugin_Review_DeviceUpgradePolicy", "升级后保留仍需要的普通读取授权；修改、文件、网络、账户等权限必须重新确认。宿主接口权限与运行方式独立，直接运行时不能限制插件的系统访问。"), 11, true));
        var summary = Text(""); summary.FontWeight = FontWeights.SemiBold; header.Children.Add(summary);
        root.Children.Add(header);
        var search = new TextBox { Margin = new Thickness(0, 10, 0, 10), Padding = new Thickness(10, 7, 10, 7),
            ToolTip = Loc.T("Str_Plugin_Review_Search", "搜索权限名称、分类或说明") };
        System.Windows.Automation.AutomationProperties.SetName(search, Loc.T("Str_Plugin_Review_Search", "搜索权限名称、分类或说明"));
        var tools = new DockPanel();
        var select = new Button { Content = "勾选可用项", Margin = new Thickness(8,10,0,10), ToolTip = "勾选当前筛选范围内可用的权限，保存前会提示高风险项" };
        DockPanel.SetDock(select, Dock.Right);
        tools.Children.Add(select); tools.Children.Add(search);
        Grid.SetRow(tools, 1); root.Children.Add(tools);
        var panel = new StackPanel();
        var choices = new List<(string Permission, CheckBox Box, TextBlock Label, string State, string Description)>();
        var groups = new List<(Expander View, List<(string Search, CheckBox Box)> Rows)>();
        foreach (var group in review.Required.Select(PluginPermissionCatalog.Get).GroupBy(d => d.Category))
        {
            var content = new StackPanel();
            var rows = new List<(string Search, CheckBox Box)>();
            foreach (var descriptor in group.OrderBy(d => d.Risk).ThenBy(d => d.Permission, StringComparer.Ordinal))
            {
                var permission = descriptor.Permission;
                var available = PluginExecutionPolicy.IsPermissionAvailable(permission, CurrentMode());
                var state = review.Reapproval.Contains(permission, StringComparer.Ordinal) ? Loc.T("Str_Plugin_Review_Reapproval", "升级后重新确认") :
                    review.Retained.Contains(permission, StringComparer.Ordinal) ? Loc.T("Str_Plugin_Review_Retained", "已保留") :
                    review.Added.Contains(permission, StringComparer.Ordinal) ? Loc.T("Str_Plugin_Review_Added", "新增申请") : Loc.T("Str_Plugin_Review_Pending", "尚未授权");
                var description = PluginPermissionText.Describe(permission);
                var label = Text("");
                var box = new CheckBox { Content = label, IsChecked = available && review.Retained.Contains(permission, StringComparer.Ordinal),
                    IsEnabled = available, Margin = new Thickness(6, 4, 6, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                choices.Add((permission, box, label, state, description)); rows.Add((permission + " " + group.First().CategoryLabel + " " + description + " " + state, box)); content.Children.Add(box);
            }
            var section = new Expander { Header = group.First().CategoryLabel + " · " + rows.Count, Content = content, IsExpanded = true, Margin = new Thickness(0, 4, 0, 6) };
            panel.Children.Add(section); groups.Add((section, rows));
        }
        select.IsEnabled = choices.Count != 0;
        select.Click += (_,_) =>
        {
            foreach (var choice in choices)
                if (choice.Box.Visibility == Visibility.Visible && choice.Box.IsEnabled) choice.Box.IsChecked = true;
        };
        if (choices.Count == 0) panel.Children.Add(Text(Loc.T("Str_Plugin_Review_NoRequests", "此插件未申请额外宿主权限。")));
        var noResults = Text(Loc.T("Str_Plugin_Review_NoResults", "没有匹配的权限。")); noResults.Visibility = Visibility.Collapsed; panel.Children.Add(noResults);
        if (review.Removed.Length > 0)
            panel.Children.Add(new Expander { Header = Loc.F("Str_Plugin_Review_Removed", "升级后已移除的权限 · {0}", review.Removed.Length),
                Content = Text(string.Join("\n", review.Removed.Select(p => p + " — " + PluginPermissionText.Describe(p)))), Margin = new Thickness(0, 8, 0, 8) });
        if (review.Undeclared.Length > 0) panel.Children.Add(Text(Loc.F("Str_Plugin_Review_Undeclared", "清单未声明、扫描发现的申请：{0}", string.Join("、", review.Undeclared)), 11, true));
        var notes = warnings?.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();
        if (notes.Length > 0) panel.Children.Add(new Expander { Header = Loc.T("Str_Plugin_Review_ScanDetails", "权限扫描详情"), Content = Text(string.Join("\n", notes)), Margin = new Thickness(0, 8, 0, 8) });
        panel.Children.Add(Text(Loc.T("Str_Plugin_Review_HostBoundary", "权限勾选控制启动器提供的接口。直接运行仍不开放已禁止的宿主代码执行能力；插件自身的系统访问不受这些勾选限制。"), 11, true));
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 490 };
        Grid.SetRow(scroll, 2); root.Children.Add(scroll);
        void RefreshSummary()
        {
            summary.Text = Loc.F("Str_Plugin_Review_Summary", "申请 {0} 项 · 已选 {1} 项 · 新增 {2} 项 · 升级重审 {3} 项 · 移除 {4} 项", review.Required.Length, choices.Count(c => c.Box.IsChecked == true && c.Box.IsEnabled), review.Added.Length, review.Reapproval.Length, review.Removed.Length);
        }
        void RefreshAvailability()
        {
            var mode = CurrentMode();
            foreach (var choice in choices)
            {
                var descriptor = PluginPermissionCatalog.Get(choice.Permission);
                var available = PluginExecutionPolicy.IsPermissionAvailable(choice.Permission, mode);
                choice.Box.IsEnabled = available;
                if (!available) choice.Box.IsChecked = false;
                var blocked = PluginExecutionPolicy.IsCodeAffectingCapability(choice.Permission) &&
                    !PluginExecutionPolicy.IsManagedDeviceCapability(choice.Permission);
                var risk = blocked ? Loc.T("Str_Plugin_Risk_CodeExecution", "代码执行（已阻止）") : descriptor.RiskLabel;
                var reason = available ? "" : " · " + (PluginExecutionPolicy.IsManagedDeviceCapability(choice.Permission)
                    ? Loc.T("Str_Plugin_Review_DeviceOnly", "仅在设备运行模式中可授权")
                    : blocked ? Loc.T("Str_Plugin_Review_HostCapabilityBlocked", "宿主接口已禁止此能力")
                    : Loc.T("Str_Plugin_Review_CurrentModeUnavailable", "所选运行方式中不可用"));
                choice.Label.Text = choice.Permission + " · " + risk + " · " + choice.State + reason + "\n" + choice.Description;
                choice.Label.SetResourceReference(TextBlock.ForegroundProperty,
                    !available || descriptor.Risk >= PluginPermissionRisk.Sensitive ? "WarningTextBrush" : "TextPrimaryBrush");
            }
            RefreshSummary();
        }
        runMode.SelectionChanged += (_, _) => RefreshAvailability();
        foreach (var choice in choices) { choice.Box.Checked += (_, _) => RefreshSummary(); choice.Box.Unchecked += (_, _) => RefreshSummary(); }
        search.TextChanged += (_, _) =>
        {
            var query = search.Text.Trim(); var visible = 0;
            foreach (var group in groups)
            {
                var any = false;
                foreach (var row in group.Rows)
                {
                    var match = query.Length == 0 || row.Search.Contains(query, StringComparison.CurrentCultureIgnoreCase);
                    row.Box.Visibility = match ? Visibility.Visible : Visibility.Collapsed; any |= match; if (match) visible++;
                }
                group.View.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                if (query.Length != 0 && any) group.View.IsExpanded = true;
            }
            noResults.Visibility = visible == 0 && choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var selection = new WrapPanel();
        var readOnly = Button(Loc.T("Str_Plugin_Review_ReadOnly", "仅选择普通读取权限"));
        readOnly.Click += (_, _) => { foreach (var choice in choices) choice.Box.IsChecked = choice.Box.IsEnabled && PluginPermissionCatalog.Get(choice.Permission).Risk == PluginPermissionRisk.Read; };
        var clear = Button(Loc.T("Str_Plugin_Review_Clear", "全部取消")); clear.Click += (_, _) => { foreach (var choice in choices) choice.Box.IsChecked = false; };
        selection.Children.Add(readOnly); selection.Children.Add(clear); footer.Children.Add(selection);
        var enable = new CheckBox { Content = Text(Loc.T("Str_Plugin_Mode_Enable", "保存后按所选方式启用插件")), IsChecked = offerEnableAfterSave,
            Visibility = offerEnableAfterSave ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(4, 4, 0, 4) };
        footer.Children.Add(enable);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Button(Loc.T("Str_Common_Cancel", "取消")); cancel.Click += (_, _) => CloseWith(false);
        var save = Button(Loc.T("Str_Plugin_Review_Save", "保存权限")); save.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        var saving = false;
        save.Click += async (_, _) =>
        {
            if (saving) return;
            saving = true; save.IsEnabled = false;
            try
            {
                var mode = CurrentMode();
                var grants = choices.Where(c => c.Box.IsChecked == true && PluginExecutionPolicy.IsPermissionAvailable(c.Permission, mode))
                    .Select(c => c.Permission).ToImmutableArray();
                var added = grants.Except(review.Retained, StringComparer.Ordinal)
                    .Where(p => PluginPermissionCatalog.Get(p).Risk >= PluginPermissionRisk.Sensitive || PluginExecutionPolicy.IsManagedDeviceCapability(p)).ToArray();
                if (added.Length > 0 && await MessageBoxDialog.ShowSafetyConfirmAsync(
                    $"「{metadata.Name}」将可以执行以下操作，后续使用会记录在日志中，无需重复授权。\n\n" +
                    string.Join("\n", added.Select(p => "• " + PluginPermissionCatalog.Get(p).CategoryLabel + " · " + p)) +
                    "\n\n仅在信任来源并理解权限范围时允许。", "确认新增敏感权限", "允许并保存") != true) return;
                if (mode == PluginExecutionMode.DeviceUserProcess && executionMode != mode &&
                    await MessageBoxDialog.ShowSafetyConfirmAsync(Loc.F("Str_Plugin_Mode_DeviceConfirm", "插件「{0}」将以当前 Windows 用户权限在设备上运行。它可以直接访问该用户可访问的文件、网络及其他资源；宿主权限勾选无法限制这些直接访问。仅在信任插件及其来源时继续。是否确认？", metadata.Name), Loc.T("Str_Plugin_Mode_DeviceConfirmTitle", "确认解除插件沙盒隔离"), Loc.T("Str_Common_Yes", "是")) != true)
                    return;
                Granted = grants; DeviceConfirmed = mode == PluginExecutionMode.DeviceUserProcess;
                SelectedExecutionMode = mode; EnableAfterSave = offerEnableAfterSave && enable.IsChecked == true; CloseWith(true);
            }
            finally { saving = false; save.IsEnabled = true; }
        };
        buttons.Children.Add(cancel); buttons.Children.Add(save); footer.Children.Add(buttons); Grid.SetRow(footer, 3); root.Children.Add(footer);
        RefreshAvailability(); Content = root;
    }
    private static TextBlock Text(string value, double size = 12, bool secondary = false)
    {
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = new Thickness(0, 3, 0, 3) };
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush"); return text;
    }
    private static Button Button(string title)
    {
        var button = new Button { Content = title, Margin = new Thickness(4), Padding = new Thickness(12, 7, 12, 7) };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButton"); return button;
    }
}

internal static class PluginPermissionText
{
    internal static string Describe(string permission) => Loc.T("Str_Plugin_Permission_" + permission.Replace('.', '_'), permission switch
    {
        "downloads.control" => "暂停、继续、取消和清理宿主通用下载队列中的任务",
        "instances.write" => "仅设备运行：隐藏、重命名已登记实例或切换其隔离设置；补全文件需要另行授予安装权限。",
        "mods.write" => "仅设备运行：启用或禁用已登记实例中已有的 JAR 模组；不能安装新文件。",
        "resources.read" => "通过宿主查询原版游戏版本、Modrinth、CurseForge 和插件资源来源",
        "resources.install" => "严格沙盒中禁用：不能把模组、资源或游戏版本安装到沙盒外",
        "java.read" => "读取已登记 Java 的路径、版本和优先级",
        "java.select" => "仅设备运行：选择已登记的 Java 或恢复自动选择；不能设置任意可执行文件。",
        "launcher.control" => "查看状态、选择账户与实例、取消正在准备的启动；插件不得发起沙盒外游戏启动",
        "settings.write" => "修改外观、透明度、内存、内置下载源及回调等待；不能修改隔离目录、Java 路径、JVM 参数或运行环境",
        "ui.window" => "定制窗口标题、尺寸、置顶、侧栏和窗口状态",
        "projects.read" => "读取用户选择的项目，搜索与分段读取文件",
        "projects.write" => "仅修改宿主受保护目录中的插件项目草稿；外部项目只读，不能覆盖启动配置或可执行文件",
        "tasks.manage" => "保存、更新及恢复本插件的任务步骤和断点",
        "ui.preview" => "修改界面预览的卡片、标题、颜色和密度",
        "worlds.read" => "读取已配置目录中的 Java 存档设置",
        "worlds.write" => "用户逐次确认并自动备份后修改存档",
        "accounts.read" => "读取账户名称与 UUID，不含凭据",
        "instances.read" => "读取实例、版本及目录信息",
        "mods.read" => "读取已装 Mod 的元数据",
        "downloads.read" => "读取下载状态和进度",
        "settings.read" => "读取设置白名单",
        "environment.read" => "读取启动器版本、语言和数据目录",
        "events.lifecycle" => "订阅启动和退出通知",
        "launch.modify" => "严格沙盒中禁用：不能修改启动参数、环境变量或注入游戏进程",
        "downloads.intercept" => "严格沙盒中禁用：下载地址改写不能保证后续请求的隔离验证",
        "instances.validate" => "校验或取消实例创建",
        "network" => "使用宿主的网络请求",
        "providers.download" => "严格沙盒中禁用：版本清单和下载镜像不能保证后续请求的隔离验证",
        "providers.mod" => "注册 Mod 来源",
        "providers.loader" => "严格沙盒中禁用：不能注册在沙盒外写入或执行代码的加载器",
        "auth.provider" => "注册登录方式，凭据由宿主管理",
        "files.instances.read" => "通过宿主读取实例文件",
        "files.instances.write" => "严格沙盒中禁用：不能写入实例文件、启动配置或可执行代码",
        "files.external.read" => "读取用户单独选择的背景文件",
        "files.external.write" => "严格沙盒中禁用：不能写入任意外部文件",
        "process.install" => "严格沙盒中禁用：不能运行外部安装程序",
        "ui.basic" => "注册弹窗、扩展区及插件配置面板",
        "ui.components" => "严格沙盒中禁用：不能向宿主注入任意控件或渲染代码",
        "ui.navigation" => "注册独立导航页并跳转启动器页面",
        "ui.instanceActions" => "添加实例操作",
        "ui.settings" => "注册插件设置项",
        "ui.background" => "提供启动器背景",
        "plugin.messaging" => "与清单声明的依赖插件通信",
        _ => permission
    });
}
