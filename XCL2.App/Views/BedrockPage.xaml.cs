using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 「基岩版启动」侧边栏独立页。整合了原来分散在两个地方的基岩版相关功能：
///   1) 「百宝箱」页原来的"基岩版"Tab —— 内容管理（世界/资源包/行为包/附加包导入）
///      和专用服务端下载/启动，这部分是正式功能，直接把 UI 和事件处理代码原样搬过来；
///   2) 「实验性功能」弹窗里原来的"启动基岩版"按钮 —— 检测本机是否装了 Microsoft Store
///      版 Minecraft for Windows，装了就唤起（BedrockLaunchService），这部分逻辑现在也
///      收进该页面的"基岩版客户端"区块（BedrockLaunchBtn/BedrockDetect_Click）。
///
/// 新增功能：
///   3) 基岩版客户端多版本下载 —— 通过 mc-w10-versiondb 获取版本列表，支持从 Microsoft Store
///      FE3 API 获取下载直链，下载解压完成后自动启动游戏（下载安装启动一条龙）。
/// </summary>
public partial class BedrockPage : UserControl
{
    private readonly MainWindow _owner;
    private readonly BedrockContentService _bedrockService = new();
    private readonly BedrockClientDownloadService _clientDownloadService = new();
    // 导航容器由后台持有，不依赖 WPF 临时项目生成新增的命名字段。
    private readonly ContentControl _marketplaceHost = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private FrameworkElement? _bedrockHomePanel;

    // 客户端版本列表（从 mc-w10-versiondb / 新版元数据库 / 本地兜底获取）
    private List<BedrockClientDownloadService.BedrockVersionInfo> _clientVersions = new();
    private CancellationTokenSource? _clientVersionsCts;
    private int _clientVersionsRevision;
    private bool _clientSectionReady;

    // 客户端启动全局 10 秒冷却：顶部“启动基岩版”和“启动已安装客户端”共用，
    // 防止用户连点导致同一个 UWP/GDK 包被重复注册/重复唤起。
    private DateTime _bedrockLaunchCooldownUntilUtc = DateTime.MinValue;
    private bool _bedrockStoreLaunchAvailable;
    private BedrockClientRecord[] _installedClients = Array.Empty<BedrockClientRecord>();
    private string? _launchableLocalClientDir;
    private CancellationTokenSource? _localProbeCancellation;
    private Task<string?> _localClientProbe = Task.FromResult<string?>(null);
    private int _bedrockDetectionRevision;
    private bool _refreshBedrockOnLoad;

    private sealed record RunningBedrockProcessChoice(
        int ProcessId, string Label, string? ExecutablePath);

    private void BedrockClientMarketplace_Click(object sender, RoutedEventArgs e)
        => OpenMarketplace("客户端", sender as Button);

    private void BedrockServerMarketplace_Click(object sender, RoutedEventArgs e)
        => OpenMarketplace("服务端", sender as Button);

    private void InitializeMarketplaceNavigation()
    {
        if (Content is not FrameworkElement homePanel)
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_1c0247819fff3ba1", "基岩版页面内容未初始化。"));
        _bedrockHomePanel = homePanel;
        // 先从 UserControl 移除原内容，再加入宿主，避免同一控件拥有两个父级。
        Content = null;
        var navigationHost = new Grid();
        navigationHost.Children.Add(homePanel);
        navigationHost.Children.Add(_marketplaceHost);
        Content = navigationHost;
    }

    private void OpenMarketplace(string entryContext, Button? returnFocus)
    {
        if (_bedrockHomePanel is not { } homePanel || _marketplaceHost.Content != null) return;
        _marketplaceHost.Content = new BedrockMarketplacePage(entryContext, () =>
        {
            _marketplaceHost.Visibility = Visibility.Collapsed;
            _marketplaceHost.Content = null;
            homePanel.Visibility = Visibility.Visible;
            returnFocus?.Focus();
        });
        homePanel.Visibility = Visibility.Collapsed;
        _marketplaceHost.Visibility = Visibility.Visible;
    }

    public BedrockPage(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        InitializeMarketplaceNavigation();
        InitializeDownloadNavigation();
        InitializePreviewBedrock();
        Unloaded += (_, _) =>
        {
            _refreshBedrockOnLoad = true;
            _bedrockDetectionRevision++;
            _localProbeCancellation?.Cancel();
            _clientVersionsRevision++;
            _clientVersionsCts?.Cancel();
            _clientVersionsCts?.Dispose();
            _clientVersionsCts = null;
        };
        Loaded += (_, _) =>
        {
            if (_refreshBedrockOnLoad && _clientSectionReady)
            {
                _refreshBedrockOnLoad = false;
                StartLocalClientProbe();
                RefreshBedrockStatusAsync();
            }
            if (_clientSectionReady && _clientVersionsCts == null) _ = LoadClientVersionsAsync();
        };

        // 系统版本检测放在最前面、其他任何初始化之前——基岩版官方就不支持 Win10 以下系统，
        // 不支持的话后面所有检测/网络请求（版本列表、UWP 依赖检测等）都是白做，
        // 而且会让用户以为"卡住了"而不是"这系统压根用不了该功能"。
        if (!BedrockLaunchService.IsOsSupported)
        {
            IsEnabled = false;
            BedrockStatusText.Text = BedrockLaunchService.UnsupportedOsMessage;
            BedrockClientStatusText.Text = BedrockLaunchService.UnsupportedOsMessage;
            MessageBoxDialog.ShowInfo(BedrockLaunchService.UnsupportedOsMessage,
                Loc.T("Str_Cs_Bedrock_Os_Unsupported", "系统不支持"));
            return;
        }

        // 基岩版检测是异步的（要跑一次 PowerShell），不阻塞页面构造。
        InitBedrockClientSection();
        RefreshBedrockStatusAsync();
        InitBedrockServerSection();
        CheckDeveloperModeAsync();
    }

    /// <summary>
    /// 进页面时提前检测一次开发者模式：下载/注册基岩版客户端包（侧载，非 Microsoft Store
    /// 安装）需要先开启「开发人员模式」，否则 RegisterAndLaunchAsync 会在下载完之后才失败，
    /// 用户白等一次下载。这里提前检测、提前提示，开着的话就完全不用提示，不打扰用户。
    /// </summary>
    private async void CheckDeveloperModeAsync()
    {
        bool enabled;
        try
        {
            enabled = await Task.Run(BedrockPackageRegistrationHelper.IsDeveloperModeEnabled);
        }
        catch
        {
            // 检测本身失败（比如 PowerShell 被禁用）：不打扰用户，等真正注册时再报错。
            return;
        }

        if (enabled) return;

        var goSettings = MessageBoxDialog.ShowConfirm(
            XCL2.App.Services.Loc.T("Str_Legacy_46b7932d0e9f38f5", "下载/安装基岩版客户端属于侧载（不是通过 Microsoft Store 安装），需要系统开启「开发人员模式」才能注册成功，否则会在下载完成后才提示失败。\n\n是否现在打开「设置 - 开发者选项」开启它？"),
            XCL2.App.Services.Loc.T("Str_Legacy_31d2f9af34b458fc", "需要开启开发者模式"));

        if (goSettings)
        {
            try { BedrockPackageRegistrationHelper.OpenDeveloperModeSettings(); }
            catch (Exception ex)
            {
                ErrorPresenter.ShowFriendlyError(
                    XCL2.App.Services.Loc.T("Str_Legacy_151566cf6ba29268", "打开开发者选项设置页失败，可以手动在「设置 - 系统 - 开发者选项」里开启。"),
                    ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_3448b0bc310d53ef", "打开设置失败"));
            }
        }
    }

    // ============================================================
    // 基岩版客户端：检测 + 唤起 + 下载 + 启动
    // ============================================================

    /// <summary>
    /// 返回一个当前确实可启动的本地基岩版客户端目录。优先使用列表当前选中的实例，
    /// 否则按安装时间从新到旧找第一个仍然存在客户端 exe 的实例。
    /// </summary>
    private static string? FindLaunchableClient(BedrockClientRecord[] records, string? selected, CancellationToken ct)
    {
        bool CanLaunch(string? dir)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try { return BedrockClientDownloadService.IsClientInstallationComplete(dir, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return false; }
        }
        if (CanLaunch(selected)) return selected;
        foreach (var record in records)
        {
            if (!string.Equals(selected, record.Directory, StringComparison.OrdinalIgnoreCase) && CanLaunch(record.Directory))
                return record.Directory;
        }
        return null;
    }

    private void StartLocalClientProbe()
    {
        _localProbeCancellation?.Cancel();
        _launchableLocalClientDir = null;
        if (_refreshBedrockOnLoad) return;
        var source = new CancellationTokenSource();
        _localProbeCancellation = source;
        _localClientProbe = ProbeLocalClientsAsync(_installedClients, _selectedBedrockClientDir, source);
    }

    private async Task<string?> ProbeLocalClientsAsync(BedrockClientRecord[] records, string? selected, CancellationTokenSource source)
    {
        using (source)
        {
            try
            {
                var dir = await Task.Run(() => FindLaunchableClient(records, selected, source.Token), source.Token);
                if (source.IsCancellationRequested) return null;
                _launchableLocalClientDir = dir;
                RefreshBedrockLaunchButtonState();
                return dir;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { return null; }
            catch (Exception ex)
            {
                ErrorPresenter.LogFallback("检查本地基岩版客户端失败", ex);
                return null;
            }
            finally
            {
                if (ReferenceEquals(source, _localProbeCancellation)) _localProbeCancellation = null;
            }
        }
    }

    /// <summary>检测基岩版是否已安装并更新界面状态。构造时和用户点"重新检测"时都会调。</summary>
    private async void RefreshBedrockStatusAsync()
    {
        var revision = ++_bedrockDetectionRevision;
        string? localClientDir = null;
        try
        {
            BedrockStatusText.Text = Loc.T("Str_Cs_Detecting_Ellipsis", "正在检测...");
            var installed = await BedrockLaunchService.IsInstalledAsync();
            localClientDir = await _localClientProbe;
            if (revision != _bedrockDetectionRevision) return;
            _bedrockStoreLaunchAvailable = installed;
            RefreshBedrockLaunchButtonState();

            if (localClientDir != null)
            {
                BedrockStatusText.Text = installed
                    ? XCL2.App.Services.Loc.F("Str_Legacy_e9d82e4a1408dff9", "已检测到可启动的本地基岩版客户端，同时检测到 Microsoft Store 版。顶部按钮会优先启动本地实例：{0}", (localClientDir))
                    : XCL2.App.Services.Loc.F("Str_Legacy_f2791e710a57df2d", "已检测到可启动的本地基岩版客户端。顶部「启动基岩版」会直接启动它：{0}", (localClientDir));
            }
            else
            {
                BedrockStatusText.Text = installed
                    ? Loc.T("Str_Cs_Bedrock_Detected", "已检测到 Minecraft for Windows（基岩版）。")
                    : Loc.T("Str_Cs_Bedrock_Not_Detected_2",
                        "没有检测到基岩版。请从 Microsoft Store 安装并至少启动一次，之后再回来这里。");
            }
        }
        catch
        {
            localClientDir = await _localClientProbe;
            if (revision != _bedrockDetectionRevision) return;
            BedrockStatusText.Text = localClientDir != null
                ? XCL2.App.Services.Loc.F("Str_Legacy_ef6de77e4c645141", "Microsoft Store 版检测失败，但已找到可启动的本地客户端：{0}", (localClientDir))
                : Loc.T("Str_Cs_Bedrock_Detect_Failed",
                    "检测失败（可能是 PowerShell 被禁用）。可以直接点「启动基岩版」试试。");
            // 检测本身失败时仍允许用户直接尝试 Store 唤起；按钮是否处在 10 秒冷却中
            // 由统一状态方法决定，避免这里把冷却中的按钮误重新启用。
            _bedrockStoreLaunchAvailable = true;
            RefreshBedrockLaunchButtonState();
        }

        RefreshRunningBedrockProcesses();
    }

    private void BedrockDetect_Click(object sender, RoutedEventArgs e)
    {
        StartLocalClientProbe();
        RefreshBedrockStatusAsync();
    }

    // ============================================================
    // 基岩版客户端：启动冷却 / 启动确认 / 运行进程管理
    // ============================================================

    private bool IsBedrockLaunchCoolingDown => DateTime.UtcNow < _bedrockLaunchCooldownUntilUtc;

    /// <summary>统一刷新所有“启动基岩版客户端”按钮状态，确保任何异步检测/列表刷新都不会绕过 10 秒冷却。</summary>
    private void RefreshBedrockLaunchButtonState()
    {
        try
        {
            var cooling = IsBedrockLaunchCoolingDown;
            var hasLocal = _launchableLocalClientDir != null;

            // 顶部「启动基岩版」按钮：只有「已安装客户端实例」列表（cfg.BedrockClients，
            // 即用户手动导入或通过本页下载安装过的基岩版）里确实有至少一个时才允许点亮。
            // 没有任何记录时直接置灰，不管本机是否检测到了 Microsoft Store 版
            // Minecraft for Windows——避免用户明明什么都没往列表里加，却看到一个能点的
            // 按钮，点了之后又唤起一个他没有主动选过的系统级安装，行为上莫名其妙。
            var hasAnyInList = _owner.ConfigService.Config.BedrockClients.Count > 0;
            BedrockLaunchBtn.IsEnabled = hasAnyInList && !cooling && (_bedrockStoreLaunchAvailable || hasLocal);
            BedrockLaunchBtn.ToolTip = hasAnyInList
                ? null
                : XCL2.App.Services.Loc.T("Str_Legacy_5e84936293d4be6a", "还没有在下面的「已安装客户端实例」列表里添加任何基岩版。请先点「手动导入已有基岩版」，或在下方下载安装一个。");

            BedrockClientLaunchDownloadedBtn.IsEnabled = !cooling && !string.IsNullOrWhiteSpace(_selectedBedrockClientDir);
        }
        catch
        {
            // 页面正在卸载时命名控件可能已经不可用；不需要让后台冷却任务变成未观察异常。
        }
    }

    /// <summary>
    /// 启动动作一开始就进入 10 秒冷却，而不是等启动成功后才冷却。这样注册包、Shell 激活等
    /// 慢操作期间用户也不能连续点出第二个启动请求。冷却失败/启动失败也不提前解除，严格按
    /// “开始启动后的 10 秒内无法再次启动”执行。
    /// </summary>
    private bool TryBeginBedrockLaunchCooldown(string startingMessage)
    {
        if (IsBedrockLaunchCoolingDown)
        {
            var remaining = Math.Max(1, (int)Math.Ceiling((_bedrockLaunchCooldownUntilUtc - DateTime.UtcNow).TotalSeconds));
            BedrockClientStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_bc3499f743f51805", "基岩版正在启动/冷却中，请 {0} 秒后再试。", (remaining));
            return false;
        }

        if (AprilFoolsUi.NotifyLaunchRequested(_owner)) return false;

        _bedrockLaunchCooldownUntilUtc = DateTime.UtcNow.AddSeconds(10);
        BedrockStatusText.Text = startingMessage;
        BedrockClientStatusText.Text = startingMessage;
        RefreshBedrockLaunchButtonState();
        _ = ReleaseBedrockLaunchCooldownAsync(_bedrockLaunchCooldownUntilUtc);
        return true;
    }

    private async Task ReleaseBedrockLaunchCooldownAsync(DateTime expectedUntilUtc)
    {
        try
        {
            var delay = expectedUntilUtc - DateTime.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            if (_bedrockLaunchCooldownUntilUtc != expectedUntilUtc) return;
            await Dispatcher.InvokeAsync(RefreshBedrockLaunchButtonState);
        }
        catch
        {
            // 页面已经被切走/窗口关闭时无需处理。
        }
    }

    /// <summary>
    /// 在启动 API 返回后确认游戏进程实际存在。直接 exe 路径有 Process 句柄，先等 800ms 防止
    /// “Process.Start 成功但立刻闪退”被误报成功；UWP/Store/注册包路径拿不到句柄，则最多等待
    /// 5 秒枚举 Minecraft.Windows*。只有确认成功时才弹“启动成功”，否则只更新状态文字。
    /// </summary>
    private async Task<bool> ConfirmBedrockLaunchAsync(Process? directProcess, string description)
    {
        bool confirmed = false;
        int? pid = null;

        if (directProcess != null)
        {
            NativeCrashDiagnosticsService.Attach(directProcess, "Minecraft for Windows · " + description);
            await Task.Delay(800);
            try
            {
                confirmed = !directProcess.HasExited;
                if (confirmed) pid = directProcess.Id;
            }
            catch
            {
                confirmed = false;
            }
        }
        else
        {
            var running = await BedrockLaunchService.WaitForRunningClientAsync(TimeSpan.FromSeconds(5));
            if (running != null)
            {
                confirmed = true;
                pid = running.ProcessId;
                try { NativeCrashDiagnosticsService.Attach(Process.GetProcessById(running.ProcessId), "Minecraft for Windows · " + description, ownsHandle: true); }
                catch { /* Process may have exited between discovery and attachment. */ }
            }
        }

        RefreshRunningBedrockProcesses();
        if (confirmed)
        {
            MessageBoxDialog.ShowSuccess(
                pid.HasValue
                    ? XCL2.App.Services.Loc.F("Str_Legacy_103567f2bb2bf023", "Minecraft for Windows 已成功启动。\n\n{0}\nPID：{1}", (description), (pid.Value))
                    : XCL2.App.Services.Loc.F("Str_Legacy_251e99e0c129cc2e", "Minecraft for Windows 已成功启动。\n\n{0}", (description)),
                XCL2.App.Services.Loc.T("Str_Legacy_983fab6ba8866741", "基岩版启动成功"));
        }
        return confirmed;
    }

    private static bool IsPathInside(string filePath, string directory)
    {
        try
        {
            var fullFile = Path.GetFullPath(filePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>刷新“运行中的基岩版实例”下拉框，并尽量把进程路径匹配到启动器已记录的实例名称。</summary>
    private void RefreshRunningBedrockProcesses()
    {
        try
        {
            var processes = BedrockLaunchService.GetRunningClientProcesses();
            var cfg = _owner.ConfigService.Config;
            var choices = processes.Select(p =>
            {
                var matched = !string.IsNullOrWhiteSpace(p.ExecutablePath)
                    ? cfg.BedrockClients.FirstOrDefault(r => IsPathInside(p.ExecutablePath!, r.Directory))
                    : null;

                var ownerText = matched != null
                    ? matched.IsManuallyImported ? XCL2.App.Services.Loc.F("Str_Legacy_ed80c9ccad7ce489", "[手动导入] {0}", (matched.DisplayName)) : matched.DisplayName
                    : "Minecraft for Windows / Store";
                var pathText = string.IsNullOrWhiteSpace(p.ExecutablePath) ? XCL2.App.Services.Loc.T("Str_Legacy_2aa4c2420a4fb306", "路径不可读取") : p.ExecutablePath;
                return new RunningBedrockProcessChoice(
                    p.ProcessId,
                    $"{ownerText} — PID {p.ProcessId} — {pathText}",
                    p.ExecutablePath);
            }).ToList();

            var previousPid = (BedrockRunningProcessCombo.SelectedItem as RunningBedrockProcessChoice)?.ProcessId;
            BedrockRunningProcessCombo.ItemsSource = choices;
            BedrockRunningProcessCombo.DisplayMemberPath = nameof(RunningBedrockProcessChoice.Label);
            if (previousPid.HasValue)
                BedrockRunningProcessCombo.SelectedItem = choices.FirstOrDefault(x => x.ProcessId == previousPid.Value);
            if (BedrockRunningProcessCombo.SelectedItem == null && choices.Count > 0)
                BedrockRunningProcessCombo.SelectedIndex = 0;

            BedrockCloseAllBtn.IsEnabled = choices.Count > 0;
            BedrockCloseSelectedProcessBtn.IsEnabled = BedrockRunningProcessCombo.SelectedItem != null;
            BedrockProcessStatusText.Text = choices.Count == 0
                ? XCL2.App.Services.Loc.T("Str_Legacy_637eb4b60950dd9a", "没有检测到正在运行的基岩版进程。")
                : XCL2.App.Services.Loc.F("Str_Legacy_e2bb1a9688ad68f7", "检测到 {0} 个基岩版进程。可一键关闭全部，也可以从下拉框按 PID 关闭某个实例。", (choices.Count));
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback("刷新基岩版运行进程列表失败", ex);
            BedrockProcessStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_21b9907cb264e296", "读取基岩版运行进程失败：{0}", (ex.Message));
        }
    }

    private void BedrockRunningProcessCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BedrockCloseSelectedProcessBtn != null)
            BedrockCloseSelectedProcessBtn.IsEnabled = BedrockRunningProcessCombo.SelectedItem is RunningBedrockProcessChoice;
    }

    private void BedrockRefreshRunningProcesses_Click(object sender, RoutedEventArgs e)
        => RefreshRunningBedrockProcesses();

    private async void BedrockCloseSelectedProcess_Click(object sender, RoutedEventArgs e)
    {
        if (BedrockRunningProcessCombo.SelectedItem is not RunningBedrockProcessChoice selected) return;

        BedrockCloseSelectedProcessBtn.IsEnabled = false;
        BedrockProcessStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_973f154479a87a7e", "正在关闭 PID {0}...", (selected.ProcessId));
        try
        {
            await BedrockLaunchService.CloseClientProcessAsync(selected.ProcessId);
            BedrockProcessStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c4354ef47f73ac47", "已关闭基岩版进程 PID {0}。", (selected.ProcessId));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                XCL2.App.Services.Loc.F("Str_Legacy_7861694d58bc7ea0", "无法关闭基岩版进程 PID {0}。", (selected.ProcessId)),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_8e33490129ca57ab", "关闭基岩版失败"));
        }
        finally
        {
            RefreshRunningBedrockProcesses();
        }
    }

    private async void BedrockCloseAll_Click(object sender, RoutedEventArgs e)
    {
        BedrockCloseAllBtn.IsEnabled = false;
        BedrockCloseSelectedProcessBtn.IsEnabled = false;
        BedrockProcessStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_5b68c1f5361fc635", "正在关闭全部基岩版进程...");
        try
        {
            var result = await BedrockLaunchService.CloseAllClientProcessesAsync();
            if (result.Failures.Count == 0)
            {
                BedrockProcessStatusText.Text = result.ClosedCount == 0
                    ? XCL2.App.Services.Loc.T("Str_Legacy_48063b4306d04c59", "当前没有正在运行的基岩版进程。")
                    : XCL2.App.Services.Loc.F("Str_Legacy_eaeca24b841a69cd", "已关闭 {0} 个基岩版进程。", (result.ClosedCount));
            }
            else
            {
                BedrockProcessStatusText.Text =
                    XCL2.App.Services.Loc.F("Str_Legacy_496c44b23bc64e56", "已关闭 {0} 个进程，另有 {1} 个关闭失败。", (result.ClosedCount), (result.Failures.Count));
                ErrorPresenter.ShowFriendlyError(
                    XCL2.App.Services.Loc.T("Str_Legacy_3a764cd84d0178ff", "部分基岩版进程无法关闭。"),
                    string.Join(Environment.NewLine, result.Failures),
                    XCL2.App.Services.Loc.T("Str_Legacy_4f3b9abe5d84292a", "部分关闭失败"));
            }
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_cd530c7cec1fb92f", "一键关闭基岩版失败。"), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_8e33490129ca57ab", "关闭基岩版失败"));
        }
        finally
        {
            RefreshRunningBedrockProcesses();
        }
    }

    private async void BedrockLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginBedrockLaunchCooldown(XCL2.App.Services.Loc.T("Str_Legacy_53992989d08601b3", "正在启动基岩版..."))) return;

        // 顶部按钮与下方“启动已安装在本地的客户端”走同一套可靠启动路径：
        // 有可用本地实例时优先启动它，而不是无条件走 Microsoft Store 包唤起。
        Exception? localLaunchError = null;
        var records = _installedClients;
        var selected = _selectedBedrockClientDir;
        var localClientDir = await Task.Run(() => FindLaunchableClient(records, selected, CancellationToken.None));
        if (localClientDir != null)
        {
            try
            {
                BedrockStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_87a0c051fd1fc098", "正在启动本地基岩版客户端：{0}", (localClientDir));
                BedrockClientStatusText.Text = BedrockStatusText.Text;

                var proc = await BedrockClientDownloadService.LaunchClientAsync(localClientDir);
                var confirmed = await ConfirmBedrockLaunchAsync(proc, XCL2.App.Services.Loc.F("Str_Legacy_a70be49a181a93b2", "本地实例：{0}", (localClientDir)));
                BedrockClientDownloadService.MonitorLaunchedProcess(proc, msg =>
                    _owner.Dispatcher.InvokeAsync(() =>
                        ErrorPresenter.LogFallback("基岩版客户端可能闪退", new Exception(msg))));

                BedrockStatusText.Text = confirmed
                    ? XCL2.App.Services.Loc.F("Str_Legacy_6a932064301494c9", "基岩版已启动：{0}", (localClientDir))
                    : XCL2.App.Services.Loc.F("Str_Legacy_f2d537c859d5d392", "已发出启动指令，但暂未检测到基岩版进程：{0}", (localClientDir));
                BedrockClientStatusText.Text = BedrockStatusText.Text;
                return;
            }
            catch (Exception ex)
            {
                // 本地实例如果恰好损坏/注册失败，再尝试系统 Store 包，避免一个坏实例把
                // 仍然可用的正版 Store 安装也挡住。最终两边都失败时一起给出诊断信息。
                localLaunchError = ex;
                ErrorPresenter.LogFallback($"从顶部按钮启动本地基岩版客户端失败：{localClientDir}", ex);
            }
        }

        bool installed;
        try
        {
            installed = await BedrockLaunchService.IsInstalledAsync();
            _bedrockStoreLaunchAvailable = installed;
        }
        catch
        {
            // 检测失败时仍允许直接尝试唤起 Store 包，这跟原来的行为一致。
            installed = true;
            _bedrockStoreLaunchAvailable = true;
        }

        if (!installed)
        {
            if (localLaunchError != null)
            {
                ErrorPresenter.ShowFriendlyError(
                    XCL2.App.Services.Loc.T("Str_Legacy_e4248052f27095f4", "本地基岩版客户端启动失败，并且没有检测到可作为后备的 Microsoft Store 版。"),
                    localLaunchError.ToString(),
                    Loc.T("Str_Cs_Couldn_T_Start_Bedrock_Edition", "启动基岩版失败"));
                return;
            }

            await PromptGoToStoreAsync();
            return;
        }

        try
        {
            BedrockStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_9fd01c459cc2a6c0", "正在启动 Microsoft Store 版 Minecraft for Windows...");
            BedrockLaunchService.Launch();
            var confirmed = await ConfirmBedrockLaunchAsync(null, XCL2.App.Services.Loc.T("Str_Legacy_690a26f360d0537d", "Microsoft Store 版 Minecraft for Windows"));
            BedrockStatusText.Text = confirmed
                ? XCL2.App.Services.Loc.T("Str_Legacy_4f12584439426795", "Microsoft Store 版基岩版已启动。")
                : Loc.T("Str_Cs_Bedrock_Launched_No_Monitor",
                    "已发出启动指令，但 5 秒内暂未检测到游戏进程。如果窗口稍后出现则无需处理；" +
                    "如果一直没有出现，请检查 Microsoft Store 或任务管理器。");
        }
        catch (Exception ex)
        {
            var detail = localLaunchError == null
                ? ex.ToString()
                : XCL2.App.Services.Loc.F("Str_Legacy_8e0e5805e7b19bf5", "本地客户端启动失败：\n{0}\n\nMicrosoft Store 版唤起也失败：\n{1}", (localLaunchError), (ex));
            ErrorPresenter.ShowFriendlyError(
                Loc.T("Str_Cs_Couldn_T_Start_Bedrock_2", "唤起基岩版失败，可能它没有正确安装。"),
                detail, Loc.T("Str_Cs_Couldn_T_Start_Bedrock_Edition", "启动基岩版失败"));
        }
        finally
        {
            RefreshBedrockLaunchButtonState();
            RefreshRunningBedrockProcesses();
        }
    }

    /// <summary>未安装 / 无法确认已装时的引导：本启动器不判断、不伪造"有没有授权"，
    /// 只带用户去官方商品页——登录、领取 Trial、购买正版都在那边完成。</summary>
    private Task PromptGoToStoreAsync()
    {
        var goStore = MessageBoxDialog.ShowConfirm(
            XCL2.App.Services.Loc.T("Str_Legacy_2eb804cc858223bf", "没有检测到已安装的「Minecraft for Windows」（基岩版），或者暂时无法确认安装状态。\n\n这是完全独立于 Java 版的另一个游戏（不同引擎、不同 Mod 生态）。登录 Microsoft 账户、领取官方 Trial/Demo、购买正版这几件事都需要在 Microsoft Store 里完成——启动器不会也没办法替你伪造这些状态。\n\n是否现在打开 Microsoft Store 商品页？"),
            XCL2.App.Services.Loc.T("Str_Cs_Bedrock_Edition_Not_Detected", "未检测到基岩版"));

        if (goStore)
        {
            try { BedrockLaunchService.OpenStorePage(); }
            catch (Exception ex)
            {
                ErrorPresenter.ShowFriendlyError(
                    XCL2.App.Services.Loc.T("Str_Legacy_aef278c4ee98bc0f", "打开 Microsoft Store 失败，可以手动在 Store 里搜索「Minecraft」。"),
                    ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_9b0d8de413ac71d3", "打开商店失败"));
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>「登录 / 获取试用 / 购买正版」按钮：不判断当前是什么状态，直接带用户去
    /// 官方商品页——不管是要切换登录账户、领取官方 Trial，还是购买正版，都在那边完成。</summary>
    private void BedrockOpenStore_Click(object sender, RoutedEventArgs e)
    {
        try { BedrockLaunchService.OpenStorePage(); }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                XCL2.App.Services.Loc.T("Str_Legacy_aef278c4ee98bc0f", "打开 Microsoft Store 失败，可以手动在 Store 里搜索「Minecraft」。"),
                ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_9b0d8de413ac71d3", "打开商店失败"));
        }
    }

    private async void BedrockImportExisting_Click(object sender, RoutedEventArgs e)
    {
        var choice = MessageBoxDialog.ShowThreeChoice(
            XCL2.App.Services.Loc.T("Str_Legacy_f98d25852db953bc", "选择要导入的内容：\n\n• 「选择文件夹」：选中包含 Minecraft.Windows.exe 的整个安装文件夹（推荐，文件夹里通常还有 AppxManifest.xml 等应用包信息，正版登录更可能完整生效）。\n\n• 「选择 exe 文件」：直接选中 Minecraft.Windows.exe 本身。\n\n不管选哪种，如果目录里缺少完整的应用包信息，导入后正版登录都可能无法完整生效，只能进入离线/Demo（试用）模式——这取决于该安装本身是否完整，不是本启动器能决定的。"),
            XCL2.App.Services.Loc.T("Str_Legacy_eac9446f8b0fa14c", "手动导入已有基岩版"),
            XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"),
            XCL2.App.Services.Loc.T("Str_Legacy_95c781bf919820d4", "选择 exe 文件"),
            XCL2.App.Services.Loc.T("Str_Legacy_119c94f38e6909bc", "选择文件夹"));

        string? installDir;
        switch (choice)
        {
            case XclMessageResult.Cancel:
                return;

            case XclMessageResult.No: // 对应 option2「选择 exe 文件」
            {
                var filePicker = new OpenFileDialog
                {
                    Title = XCL2.App.Services.Loc.T("Str_Legacy_ae0e13b002392448", "选择 Minecraft.Windows.exe"),
                    Filter = XCL2.App.Services.Loc.T("Str_Legacy_7b7553ec51124b3b", "Minecraft.Windows.exe|Minecraft.Windows.exe|可执行文件 (*.exe)|*.exe"),
                    CheckFileExists = true,
                };
                if (filePicker.ShowDialog() != true) return;
                installDir = Path.GetDirectoryName(filePicker.FileName);
                if (string.IsNullOrEmpty(installDir))
                {
                    MessageBoxDialog.ShowError(XCL2.App.Services.Loc.T("Str_Legacy_98c7d2804a5e2c50", "无法确定所选文件所在的文件夹。"));
                    return;
                }
                break;
            }

            case XclMessageResult.Yes: // 对应 option3「选择文件夹」
            default:
            {
                var folderPicker = new XCL2.App.Services.CompatibleFolderDialog { Title = XCL2.App.Services.Loc.T("Str_Legacy_36e5662e63c19c59", "选择基岩版安装文件夹") };
                if (folderPicker.ShowDialog() != true) return;
                installDir = folderPicker.FolderName;
                break;
            }
        }

        string? exe;
        bool hasManifest;
        try
        {
            (exe, hasManifest) = await Task.Run(() =>
            {
                var clientExe = BedrockClientDownloadService.FindClientExe(installDir);
                return (clientExe, clientExe != null && BedrockPackageRegistrationHelper.FindAppxManifest(installDir) != null);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBoxDialog.ShowError(ex.Message);
            return;
        }
        if (!IsLoaded) return;
        if (exe == null)
        {
            MessageBoxDialog.ShowError(
                XCL2.App.Services.Loc.F("Str_Legacy_b309e9112be95c7d", "在「{0}」里没有找到 Minecraft.Windows.exe（含子文件夹），请确认选的是基岩版的安装文件夹，或者其中确实包含该可执行文件。", (installDir)));
            return;
        }

        var cfg = _owner.ConfigService.Config;

        // 已经导入过同一个目录就不用重复添加，只刷新一下时间/直接复用现有记录。
        var existing = cfg.BedrockClients.FirstOrDefault(r =>
            r != null && string.Equals(r.Directory, installDir, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            MessageBoxDialog.ShowInfo(
                XCL2.App.Services.Loc.F("Str_Legacy_c5a7a464fdbbcbbd", "该文件夹之前已经导入过了：{0}\n\n已经在下面的「已安装客户端实例」列表里，可以直接选中启动，不用重复导入。", (existing.DisplayName)),
                XCL2.App.Services.Loc.T("Str_Legacy_6044578778f511f1", "已经导入过"));
            RefreshBedrockClientInstanceList();
            return;
        }

        var record = new BedrockClientRecord
        {
            Directory = installDir,
            Version = "手动导入",
            DisplayName = XCL2.App.Services.Loc.F("Str_Legacy_53e8ae77303b7da0", "手动导入 - {0}", (Path.GetFileName(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))),
            OriginalFileName = Path.GetFileName(exe),
            IsManuallyImported = true,
        };
        cfg.BedrockClients.Add(record);
        _owner.ConfigService.Save();
        RefreshBedrockClientInstanceList();

        BedrockClientStatusText.Text = hasManifest
            ? XCL2.App.Services.Loc.F("Str_Legacy_4d3a5e33ae0b1fac", "已导入：{0}（检测到应用包信息，正版登录有机会完整生效，实际结果仍以启动后 Minecraft 自己的判断为准）", (installDir))
            : XCL2.App.Services.Loc.F("Str_Legacy_eaccfee7b041a449", "已导入：{0}（未检测到应用包信息 AppxManifest.xml，启动时会直接运行 exe，正版账号登录大概率无法完整生效，只能进入离线/Demo 试用模式）", (installDir));

        MessageBoxDialog.ShowInfo(
            hasManifest
                ? XCL2.App.Services.Loc.T("Str_Legacy_9275795bf1f44e33", "导入成功，已经加入下面的「已安装客户端实例」列表，可以直接选中启动。\n\n该文件夹里检测到了应用包信息（AppxManifest.xml），启动时会尝试注册为系统应用后启动，正版账号登录有机会正常生效。")
                : XCL2.App.Services.Loc.T("Str_Legacy_fb2cbb06882d03be", "导入成功，已经加入下面的「已安装客户端实例」列表，可以直接选中启动。\n\n但该文件夹里没有找到应用包信息（AppxManifest.xml），启动时只能直接运行 exe——这种方式下 Xbox/Microsoft 账号登录通常无法完整生效，游戏会停留在离线/Demo（试用）模式，这是 Minecraft for Windows 自己的行为，不是本启动器能绕开的。"),
            XCL2.App.Services.Loc.T("Str_Cs_Import_Complete_2", "导入完成"));
    }

    private void BedrockOpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = BedrockContentService.ComMojangDir;
        if (!Directory.Exists(dir))
        {
            MessageBoxDialog.ShowInfo(
                Loc.T("Str_Cs_No_Data_Folder_Yet_Body",
                    "基岩版的数据目录还不存在。基岩版**首次启动之后**才会创建该目录，" +
                    "请先启动一次基岩版再来。"),
                Loc.T("Str_Cs_No_Data_Folder_Yet", "还没有数据目录"));
            return;
        }
        try { ShellLocationService.OpenDirectory(dir); }
        catch (Exception ex) { MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_736cc61f4b2aafe7", "打开文件夹失败：{0}", (ex.Message))); }
    }

    // ============================================================
    // 基岩版客户端：下载 + 多版本管理
    // ============================================================

    /// <summary>当前在"已下载客户端"列表里选中的目录，Launch 按钮用该。</summary>
    private string? _selectedBedrockClientDir;

    private void InitBedrockClientSection()
    {
        var cfg = _owner.ConfigService.Config;
        BedrockClientDefaultDirBox.Text = string.IsNullOrWhiteSpace(cfg.BedrockClientDefaultDownloadDir)
            ? Loc.T("Str_Ui_Not_Set_Will_Ask_Every_Time", "未设置（每次下载都会询问）")
            : cfg.BedrockClientDefaultDownloadDir;

        RefreshBedrockClientInstanceList();
        RefreshRunningBedrockProcesses();

        _clientSectionReady = true;
        BedrockClientVersionCombo.SelectionChanged += (_, _) => UpdateClientVersionAvailability();
        // 先展示本地索引，随后把本次在线刷新结果真正写回下拉框。
        _ = LoadClientVersionsAsync();
    }

    private BedrockClientDownloadService.BedrockClientChannel GetSelectedClientChannel()
        => BedrockClientChannelCombo.SelectedIndex == 1
            ? BedrockClientDownloadService.BedrockClientChannel.Preview
            : BedrockClientDownloadService.BedrockClientChannel.Stable;

    private async Task LoadClientVersionsAsync(bool forceRefresh = false)
    {
        if (!_clientSectionReady) return;
        _clientVersionsCts?.Cancel();
        _clientVersionsCts?.Dispose();
        var request = new CancellationTokenSource();
        _clientVersionsCts = request;
        var revision = ++_clientVersionsRevision;
        // Read every WPF selection on the UI thread before awaiting network work.
        var channel = GetSelectedClientChannel();
        try
        {
            var local = _clientDownloadService.GetLocalFallbackVersionList(channel);
            ApplyClientVersionList(local, _clientDownloadService.VersionListSource);
            BedrockClientStatusText.Text += XCL2.App.Services.Loc.T("Str_Legacy_781cb7da7999a033", " · 正在刷新在线索引…");
            var versions = forceRefresh
                ? await _clientDownloadService.RefreshVersionListAsync(channel, request.Token)
                : await _clientDownloadService.GetVersionListAsync(channel, request.Token);
            if (request.IsCancellationRequested || revision != _clientVersionsRevision) return;
            ApplyClientVersionList(versions, _clientDownloadService.VersionListSource);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (IsBenignPageGoneException(ex)) { }
        catch (Exception ex)
        {
            if (revision != _clientVersionsRevision || request.IsCancellationRequested) return;
            ErrorPresenter.LogFallback("加载基岩版客户端版本索引失败", ex);
            ApplyClientVersionList(_clientDownloadService.GetLocalFallbackVersionList(channel),
                _clientDownloadService.VersionListSource);
        }
        finally
        {
            if (ReferenceEquals(_clientVersionsCts, request)) _clientVersionsCts = null;
            request.Dispose();
        }
    }

    private void ApplyClientVersionList(List<BedrockClientDownloadService.BedrockVersionInfo> versions, string source)
    {
        var previous = BedrockClientVersionCombo.SelectedItem as BedrockClientDownloadService.BedrockVersionInfo;
        _clientVersions = versions;
        BedrockClientVersionCombo.ItemsSource = versions;
        BedrockClientVersionCombo.DisplayMemberPath = nameof(BedrockClientDownloadService.BedrockVersionInfo.DisplayName);
        BedrockClientVersionCombo.SelectedItem = versions.FirstOrDefault(version => previous != null && version.Channel == previous.Channel &&
            string.Equals(version.Name, previous.Name, StringComparison.OrdinalIgnoreCase))
            ?? versions.FirstOrDefault(version => version.CanResolveDownload) ?? versions.FirstOrDefault();
        BedrockClientVersionCombo.IsEnabled = versions.Count > 0;
        ApplyRequestedClientFavorite();
        UpdateClientVersionAvailability();
        UpdateBedrockFavoriteButtons();
        BedrockClientStatusText.Text = versions.Count > 0
            ? XCL2.App.Services.Loc.F("Str_Legacy_dc394d5ae17daba0", "{0} · 已加载 {1} 个版本，{2} 个具有可解析下载索引。", (source), (versions.Count), (versions.Count(version => version.CanResolveDownload)))
            : XCL2.App.Services.Loc.T("Str_Legacy_f8ad1bc07227d5aa", "该渠道暂时没有可用版本索引，请检查网络后刷新。");
    }

    private void UpdateClientVersionAvailability()
    {
        if (!_clientSectionReady) return;
        var selected = BedrockClientVersionCombo.SelectedItem as BedrockClientDownloadService.BedrockVersionInfo;
        BedrockClientDownloadBtn.IsEnabled = selected?.CanResolveDownload == true;
        BedrockClientVersionCombo.ToolTip = selected?.CanResolveDownload == false
            ? XCL2.App.Services.Loc.T("Str_Legacy_24911766de1fbad2", "这是上游已收录的真实 UWP 版本，但目前未提供可用的 Store 下载 ID。可选择其他版本、稍后刷新，或从 Microsoft Store 安装。")
            : XCL2.App.Services.Loc.T("Str_Legacy_892e81067af05a8e", "选择要下载的具体版本；正式版与预览版分别显示。");
    }

    private static bool IsBenignPageGoneException(Exception ex) => ex is NullReferenceException;

    private void BedrockClientChannelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_clientSectionReady) _ = LoadClientVersionsAsync();
    }

    private void BedrockClientRefreshVersions_Click(object sender, RoutedEventArgs e)
        => _ = LoadClientVersionsAsync(forceRefresh: true);

    private void RefreshBedrockClientInstanceList()
    {
        var cfg = _owner.ConfigService.Config;
        _installedClients = cfg.BedrockClients.OfType<BedrockClientRecord>().OrderByDescending(r => r.InstalledAtUtc).ToArray();
        BedrockClientInstanceList.ItemsSource = _installedClients;

        if (_installedClients.Length > 0)
        {
            BedrockClientInstanceList.SelectedIndex = 0;
        }
        else
        {
            _selectedBedrockClientDir = null;
            BedrockClientLaunchDownloadedBtn.IsEnabled = false;
        }

        // 顶部“启动基岩版”也应认识通过本页下载/手动导入的客户端；
        // 同时统一遵守 10 秒启动冷却。
        StartLocalClientProbe();
        RefreshBedrockLaunchButtonState();
    }

    private void BedrockClientInstanceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedBedrockClientDir = BedrockClientInstanceList.SelectedValue as string;
        RefreshBedrockLaunchButtonState();
    }

    private void BedrockClientBrowseDefaultDir_Click(object sender, RoutedEventArgs e)
    {
        var picker = new XCL2.App.Services.CompatibleFolderDialog { Title = Loc.T("Str_Cs_Choose_Bedrock_Client_Default_Dir", "选择基岩版客户端的默认下载文件夹") };
        if (picker.ShowDialog() != true) return;

        var cfg = _owner.ConfigService.Config;
        cfg.BedrockClientDefaultDownloadDir = picker.FolderName;
        _owner.ConfigService.Save();
        BedrockClientDefaultDirBox.Text = picker.FolderName;
    }

    private void BedrockClientClearDefaultDir_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _owner.ConfigService.Config;
        cfg.BedrockClientDefaultDownloadDir = null;
        _owner.ConfigService.Save();
        BedrockClientDefaultDirBox.Text = Loc.T("Str_Ui_Not_Set_Will_Ask_Every_Time", "未设置（每次下载都会询问）");
    }


    private async void BedrockClientDownload_Click(object sender, RoutedEventArgs e)
    {
        // 多版本：使用下拉框里选中的版本；没选中（列表未加载）时回退到列表第一项（最新版）。
        var selectedVersion = BedrockClientVersionCombo.SelectedItem as BedrockClientDownloadService.BedrockVersionInfo
            ?? _clientVersions.FirstOrDefault();
        if (selectedVersion == null)
        {
            MessageBoxDialog.ShowInfo(
                Loc.T("Str_Cs_No_Version_Selected_Body", "版本列表还没有加载出来，请先点击「刷新列表」获取最新版本信息后再下载。"),
                Loc.T("Str_Cs_No_Version_Selected", "未获取到版本信息"));
            return;
        }

        if (!selectedVersion.CanResolveDownload)
        {
            MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_0aa88d3c56b514a4", "该版本的下载索引尚未同步，暂不能可靠解析 Store 下载链接。请选择其他版本、稍后刷新，或通过 Microsoft Store 安装。"), XCL2.App.Services.Loc.T("Str_Legacy_244630046b2af9f0", "下载索引待同步"));
            return;
        }

        var cfg = _owner.ConfigService.Config;

        // 在弹"选文件夹"之前先按版本号查已记录的实例：不管当年装在哪个目录，
        // 只要该版本已经装过且 exe 还在，就不应该再走一遍下载流程。
        // 以前的问题是：没设默认目录时每次点下载都要手选文件夹，两次选了不同文件夹
        // 就会被当成"全新安装"重新下载一遍——哪怕本机其实已经有该版本了。
        var existingRecord = cfg.BedrockClients.FirstOrDefault(r =>
            string.Equals(r.Version, selectedVersion.Name, StringComparison.OrdinalIgnoreCase)
            && BedrockClientDownloadService.IsClientInstallationComplete(r.Directory));

        if (existingRecord != null)
        {
            if (MessageBoxDialog.ShowConfirm(
                    XCL2.App.Services.Loc.F("Str_Legacy_a9ebd503e835422b", "基岩版客户端 {0} 已经安装过了：\n{1}\n\n无需重复下载，直接启动它吗？", (selectedVersion.Name), (existingRecord.Directory)),
                    Loc.T("Str_Cs_Download_Complete", "已安装")))
            {
                if (!TryBeginBedrockLaunchCooldown(XCL2.App.Services.Loc.F("Str_Legacy_f97c6407bbcca4a3", "正在启动基岩版客户端 {0}...", (selectedVersion.Name)))) return;
                try
                {
                    var proc = await BedrockClientDownloadService.LaunchClientAsync(existingRecord.Directory);
                    var confirmed = await ConfirmBedrockLaunchAsync(proc, $"{selectedVersion.Name}：{existingRecord.Directory}");
                    BedrockClientDownloadService.MonitorLaunchedProcess(proc, msg =>
                        _owner.Dispatcher.InvokeAsync(() =>
                            ErrorPresenter.LogFallback($"基岩版客户端 {selectedVersion.Name} 可能闪退", new Exception(msg))));
                    BedrockClientStatusText.Text = confirmed
                        ? XCL2.App.Services.Loc.F("Str_Legacy_c7ffa7c8f94c8fad", "已启动已安装的基岩版客户端 {0}：{1}", (selectedVersion.Name), (existingRecord.Directory))
                        : XCL2.App.Services.Loc.F("Str_Legacy_b28a37599435774f", "已发出启动指令，但暂未检测到进程：{0}", (existingRecord.Directory));
                }
                catch (Exception launchEx)
                {
                    ErrorPresenter.ShowFriendlyError(
                        XCL2.App.Services.Loc.T("Str_Legacy_f49b57bc06d3b78a", "启动已安装的基岩版客户端失败。"), launchEx.ToString(), XCL2.App.Services.Loc.T("Str_Cs_Couldn_T_Start_Bedrock_Edition", "启动基岩版失败"));
                }
                finally
                {
                    RefreshBedrockLaunchButtonState();
                    RefreshRunningBedrockProcesses();
                }
            }
            return;
        }

        // 确定下载目录
        string baseDir;
        if (!string.IsNullOrWhiteSpace(cfg.BedrockClientDefaultDownloadDir))
        {
            baseDir = cfg.BedrockClientDefaultDownloadDir!;
        }
        else
        {
            var picker = new XCL2.App.Services.CompatibleFolderDialog { Title = Loc.T("Str_Cs_Choose_Bedrock_Client_Install_Dir", "选择基岩版客户端的安装位置") };
            if (picker.ShowDialog() != true) return;
            baseDir = picker.FolderName;
        }

        DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Legacy_b9768940d50b6bb7", "基岩版客户端 {0}", (selectedVersion.Name)), async (item, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var progress = item.CreateProgress();

            // 先装运行库前置（VC++ / UWP 框架包，缺了客户端闪退）：一次性做完，
            // 这样游戏包下载完成之后直接解压启动，不会再有"下载完又下载一次"的错觉。
            await BedrockContentService.EnsureSupportLibrariesInstalledAsync(progress, ct);

            var finalDir = Path.Combine(baseDir, $"bedrock-client-{selectedVersion.Name}");

            // 已装过同版本（按目录判断，作为上面按版本号判断的兜底）：不再重复下载
            if (Directory.Exists(finalDir) && BedrockClientDownloadService.IsClientInstallationComplete(finalDir))
            {
                await _owner.Dispatcher.InvokeAsync(async () =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (MessageBoxDialog.ShowConfirm(
                            XCL2.App.Services.Loc.F("Str_Legacy_a9ebd503e835422b", "基岩版客户端 {0} 已经安装过了：\n{1}\n\n无需重复下载，直接启动它吗？", (selectedVersion.Name), (finalDir)),
                            Loc.T("Str_Cs_Download_Complete", "已安装")))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!TryBeginBedrockLaunchCooldown(XCL2.App.Services.Loc.F("Str_Legacy_f97c6407bbcca4a3", "正在启动基岩版客户端 {0}...", (selectedVersion.Name)))) return;
                        try
                        {
                            var proc = await BedrockClientDownloadService.LaunchClientAsync(finalDir, progress, ct);
                            var confirmed = await ConfirmBedrockLaunchAsync(proc, $"{selectedVersion.Name}：{finalDir}");
                            BedrockClientDownloadService.MonitorLaunchedProcess(proc, msg =>
                                _owner.Dispatcher.InvokeAsync(() =>
                                    ErrorPresenter.LogFallback($"基岩版客户端 {selectedVersion.Name} 可能闪退", new Exception(msg))));
                            BedrockClientStatusText.Text = confirmed
                                ? XCL2.App.Services.Loc.F("Str_Legacy_c7ffa7c8f94c8fad", "已启动已安装的基岩版客户端 {0}：{1}", (selectedVersion.Name), (finalDir))
                                : XCL2.App.Services.Loc.F("Str_Legacy_b28a37599435774f", "已发出启动指令，但暂未检测到进程：{0}", (finalDir));
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception launchEx)
                        {
                            ErrorPresenter.ShowFriendlyError(
                                XCL2.App.Services.Loc.T("Str_Legacy_f49b57bc06d3b78a", "启动已安装的基岩版客户端失败。"), launchEx.ToString(), XCL2.App.Services.Loc.T("Str_Cs_Couldn_T_Start_Bedrock_Edition", "启动基岩版失败"));
                        }
                        finally
                        {
                            RefreshBedrockLaunchButtonState();
                            RefreshRunningBedrockProcesses();
                        }
                    }
                }).Task.Unwrap();
                return;
            }

            var extractDir = await _clientDownloadService.DownloadClientAsync(
                selectedVersion, finalDir, progress, ct);
            ct.ThrowIfCancellationRequested();

            await _owner.Dispatcher.InvokeAsync(async () =>
            {
                ct.ThrowIfCancellationRequested();
                var record = cfg.BedrockClients.FirstOrDefault(r => r.Directory.Equals(finalDir, StringComparison.OrdinalIgnoreCase));
                if (record == null)
                {
                    record = new BedrockClientRecord
                    {
                        Directory = finalDir,
                        Version = selectedVersion.Name,
                        DisplayName = selectedVersion.Name,
                        OriginalFileName = $"Minecraft-{selectedVersion.Name}.appx",
                    };
                    cfg.BedrockClients.Add(record);
                }
                else
                {
                    record.Version = selectedVersion.Name;
                    record.InstalledAtUtc = DateTime.UtcNow;
                }
                _owner.ConfigService.Save();
                RefreshBedrockClientInstanceList();

                // 一条龙：下载+解压完成后直接自动启动游戏，不用再手动点「启动已安装在本地的客户端」，
                // 也不需要自己去安装/注册任何东西（官方包解压出来就是完整可运行的游戏）。
                // 启动失败不阻断流程：记录已保存，用户仍可点「启动已安装在本地的客户端」手动重试。
                ct.ThrowIfCancellationRequested();
                string launchNote;
                if (!TryBeginBedrockLaunchCooldown(XCL2.App.Services.Loc.F("Str_Legacy_f6d165425b34aa4c", "下载完成，正在自动启动基岩版客户端 {0}...", (selectedVersion.Name))))
                {
                    launchNote = "游戏没有自动重复启动：当前仍处于 10 秒启动冷却中，可稍后手动启动。";
                }
                else
                {
                    try
                    {
                        var proc = await BedrockClientDownloadService.LaunchClientAsync(finalDir, progress, ct);
                        var confirmed = await ConfirmBedrockLaunchAsync(proc, $"{selectedVersion.Name}：{finalDir}");
                        BedrockClientDownloadService.MonitorLaunchedProcess(proc, msg =>
                            ErrorPresenter.LogFallback($"基岩版客户端 {selectedVersion.Name} 可能闪退", new Exception(msg)));
                        launchNote = confirmed
                            ? Loc.T("Str_Cs_Bedrock_Client_Auto_Launched", "游戏已自动启动。")
                            : "已发出自动启动指令，但暂未检测到游戏进程。";
                        BedrockClientStatusText.Text = confirmed
                            ? XCL2.App.Services.Loc.F("Str_Legacy_d0eded4bd97cbb5a", "已下载并启动基岩版客户端 {0}：{1}", (selectedVersion.Name), (finalDir))
                            : XCL2.App.Services.Loc.F("Str_Legacy_595e790e130f8c97", "已下载基岩版客户端 {0}，启动指令已发出：{1}", (selectedVersion.Name), (finalDir));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception launchEx)
                    {
                        ErrorPresenter.LogFallback("自动启动已下载的基岩版客户端失败", launchEx);
                        launchNote = Loc.T("Str_Cs_Bedrock_Client_Auto_Launch_Failed", "游戏自动启动失败，可点上面的「启动已安装在本地的客户端」手动重试。");
                        BedrockClientStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_bf51c0bb446c6671", "已下载基岩版客户端 {0} 到：{1}（自动启动失败）", (selectedVersion.Name), (finalDir));
                    }
                    finally
                    {
                        RefreshBedrockLaunchButtonState();
                        RefreshRunningBedrockProcesses();
                    }
                }

                ct.ThrowIfCancellationRequested();
                MessageBoxDialog.ShowSuccess(
                    XCL2.App.Services.Loc.F("Str_Legacy_a614cb76bb547134", "基岩版客户端 {0} 已下载并解压到：\n{1}\n\n{2}", (selectedVersion.Name), (finalDir), (launchNote)),
                    Loc.T("Str_Cs_Download_Complete", "下载完成"));
            }).Task.Unwrap();
        });
    }

    private async void BedrockClientLaunchDownloaded_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedBedrockClientDir))
        {
            MessageBoxDialog.ShowInfo(
                Loc.T("Str_Cs_No_Client_Instance_Selected_Body", "请先在下面的列表里选中一个已下载的基岩版客户端实例。"),
                Loc.T("Str_Cs_No_Client_Instance_Selected", "还没有选中实例"));
            return;
        }

        if (!TryBeginBedrockLaunchCooldown(XCL2.App.Services.Loc.F("Str_Legacy_00118329e76dfb51", "正在启动基岩版：{0}", (_selectedBedrockClientDir)))) return;

        try
        {
            BedrockClientStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_456448edb78bb2e9", "正在启动：{0}", (_selectedBedrockClientDir));
            var proc = await BedrockClientDownloadService.LaunchClientAsync(_selectedBedrockClientDir);
            var confirmed = await ConfirmBedrockLaunchAsync(proc, XCL2.App.Services.Loc.F("Str_Legacy_a70be49a181a93b2", "本地实例：{0}", (_selectedBedrockClientDir)));
            BedrockClientDownloadService.MonitorLaunchedProcess(proc, msg =>
                Dispatcher.InvokeAsync(() =>
                    ErrorPresenter.LogFallback("基岩版客户端可能闪退", new Exception(msg))));
            BedrockClientStatusText.Text = confirmed
                ? XCL2.App.Services.Loc.F("Str_Legacy_17945773e599520f", "已启动：{0}", (_selectedBedrockClientDir))
                : XCL2.App.Services.Loc.F("Str_Legacy_b28a37599435774f", "已发出启动指令，但暂未检测到进程：{0}", (_selectedBedrockClientDir));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                ex is InvalidOperationException ? ex.Message : Loc.T("Str_Cs_Bedrock_Client_Launch_Failed", "启动基岩版客户端失败。"),
                ex.ToString(), Loc.T("Str_Cs_Couldn_T_Start_Bedrock_Edition", "启动失败"));
        }
        finally
        {
            RefreshBedrockLaunchButtonState();
            RefreshRunningBedrockProcesses();
        }
    }

    // ============================================================
    // 内容导入
    // ============================================================

    private async void BedrockImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("Str_Cs_Choose_Bedrock_Content_To_Import", "选择要导入的基岩版内容"),
            Filter = XCL2.App.Services.Loc.T("Str_Legacy_22ea8d2cab661669", "基岩版内容|*.mcworld;*.mcpack;*.mcaddon;*.mctemplate|所有文件|*.*"),
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true) return;

        if (!BedrockContentService.IsBedrockDataPresent)
        {
            MessageBoxDialog.ShowInfo(
                Loc.T("Str_Cs_Bedrock_Not_Installed_Import_Body",
                    "这台电脑上还没有安装基岩版，或者基岩版从未启动过（首次启动才会创建数据目录），无法导入。"),
                Loc.T("Str_Cs_Bedrock_Edition_Isn_T_Installed", "还没有安装基岩版"));
            return;
        }

        var pd = new ProgressDialog(Loc.T("Str_Cs_Importing_Bedrock_Content", "正在导入基岩版内容 ..."));
        pd.Show();
        try
        {
            var files = dlg.FileNames.ToList();
            var r = await Task.Run(() => _bedrockService.ImportMany(files,
                new Progress<string>(msg => pd.Progress.Report(new ProgressInfo(msg, 0, 1, "")))));

            var lines = new List<string>();
            if (r.Installed.Count > 0) lines.Add($"成功导入 {r.Installed.Count} 项：\n" + string.Join("\n", r.Installed));
            if (r.Failed.Count > 0) lines.Add($"\n未能导入 {r.Failed.Count} 项：\n" + string.Join("\n", r.Failed));
            MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_8ff5f0bfdcc716ed", "{0}\n\n重启基岩版后生效。", (string.Join("\n", lines))), Loc.T("Str_Cs_Import_Complete_2", "导入完成"));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                ex is InvalidOperationException ? ex.Message : Loc.T("Str_Cs_Couldn_T_Import_The_Bedrock_Content", "导入基岩版内容失败。"),
                ex.ToString(), Loc.T("Str_Cs_Import_Failed", "导入失败"));
        }
        finally { pd.Close(); }
    }

    // ============================================================
    // 基岩版专用服务端
    // ============================================================

    /// <summary>当前在"已安装实例"列表里选中的目录，Launch 按钮用该；
    /// 下载成功后自动选中新装的那个。</summary>
    private string? _selectedBedrockServerDir;

    private void InitBedrockServerSection()
    {
        var cfg = _owner.ConfigService.Config;
        BedrockServerDefaultDirBox.Text = string.IsNullOrWhiteSpace(cfg.BedrockServerDefaultDownloadDir)
            ? Loc.T("Str_Ui_Not_Set_Will_Ask_Every_Time", "未设置（每次下载都会询问）")
            : cfg.BedrockServerDefaultDownloadDir;

        RefreshBedrockServerInstanceList();

        // 页面加载时自动拉一次版本列表（拉不到也能用"最新版"逻辑下载，不阻塞）
        _ = LoadServerVersionsAsync();
    }

    private BdsChannel GetSelectedServerChannel()
        => BedrockServerChannelCombo.SelectedIndex == 1 ? BdsChannel.Preview : BdsChannel.Stable;

    private int _serverVersionsRevision;

    private async Task LoadServerVersionsAsync()
    {
        var revision = ++_serverVersionsRevision;
        var channel = GetSelectedServerChannel();
        BedrockServerVersionCombo.IsEnabled = false;
        BedrockServerRefreshVersionsBtn.IsEnabled = false;
        BedrockServerVersionCombo.ItemsSource = null;

        try
        {
            var versions = await _bedrockService.GetDedicatedServerVersionsAsync(channel);
            if (revision != _serverVersionsRevision) return;
            if (versions.Count > 0)
            {
                // 多版本：列表展示可选的正式版/预览版，用户可在下拉框里挑具体版本下载。
                BedrockServerVersionCombo.ItemsSource = versions;
                BedrockServerVersionCombo.SelectedIndex = 0;
                ApplyRequestedServerFavorite();
                BedrockServerStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1fd974992e4a1ae9", "该渠道已加载 {0} 个服务端版本，可直接在下拉框里选择要下载的版本。", (versions.Count));
            }
            else
            {
                BedrockServerStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_33eb7b02102b9ef8", "服务端版本列表获取失败，将下载该渠道的最新版。");
            }
        }
        catch (Exception ex)
        {
            if (revision != _serverVersionsRevision) return;
            ErrorPresenter.LogFallback("加载基岩版服务端版本列表失败", ex);
            BedrockServerStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_33eb7b02102b9ef8", "服务端版本列表获取失败，将下载该渠道的最新版。");
        }
        finally
        {
            if (revision == _serverVersionsRevision)
            {
                BedrockServerVersionCombo.IsEnabled = true;
                BedrockServerRefreshVersionsBtn.IsEnabled = true;
                UpdateBedrockFavoriteButtons();
            }
        }
    }

    private async void BedrockServerChannelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 渠道切换时重新拉版本列表
        if (BedrockServerVersionCombo != null)
            await LoadServerVersionsAsync();
    }

    private async void BedrockServerRefreshVersions_Click(object sender, RoutedEventArgs e)
    {
        await LoadServerVersionsAsync();
    }

    private void RefreshBedrockServerInstanceList()
    {
        var cfg = _owner.ConfigService.Config;
        var installed = cfg.BedrockServers.OfType<BedrockServerRecord>().OrderByDescending(r => r.InstalledAtUtc).ToArray();
        BedrockServerInstanceList.ItemsSource = installed;

        // 默认选中最近装的那个（列表已按时间倒序），方便刚下载完直接点启动。
        if (installed.Length > 0)
        {
            BedrockServerInstanceList.SelectedIndex = 0;
        }
        else
        {
            _selectedBedrockServerDir = null;
            BedrockServerLaunchBtn.IsEnabled = false;
        }
    }

    private void BedrockServerInstanceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedBedrockServerDir = BedrockServerInstanceList.SelectedValue as string;
        BedrockServerLaunchBtn.IsEnabled = !string.IsNullOrEmpty(_selectedBedrockServerDir);
    }

    private void BedrockServerBrowseDefaultDir_Click(object sender, RoutedEventArgs e)
    {
        var picker = new XCL2.App.Services.CompatibleFolderDialog { Title = Loc.T("Str_Cs_Choose_Bedrock_Server_Default_Dir", "选择基岩版服务端的默认下载文件夹") };
        if (picker.ShowDialog() != true) return;

        var cfg = _owner.ConfigService.Config;
        cfg.BedrockServerDefaultDownloadDir = picker.FolderName;
        _owner.ConfigService.Save();
        BedrockServerDefaultDirBox.Text = picker.FolderName;
    }

    private void BedrockServerClearDefaultDir_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _owner.ConfigService.Config;
        cfg.BedrockServerDefaultDownloadDir = null;
        _owner.ConfigService.Save();
        BedrockServerDefaultDirBox.Text = Loc.T("Str_Ui_Not_Set_Will_Ask_Every_Time", "未设置（每次下载都会询问）");
    }

    private async void BedrockServerDownload_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _owner.ConfigService.Config;

        // 设置了默认文件夹就直接用；没设置才弹选择框（跟旧行为一致，不强迫用户先去设置默认值）。
        // 注意：这里下载到的是"默认文件夹本身"，不同版本/渠道各自建子目录，避免互相覆盖文件。
        string baseDir;
        if (!string.IsNullOrWhiteSpace(cfg.BedrockServerDefaultDownloadDir))
        {
            baseDir = cfg.BedrockServerDefaultDownloadDir!;
        }
        else
        {
            var picker = new XCL2.App.Services.CompatibleFolderDialog { Title = Loc.T("Str_Cs_Choose_Bedrock_Server_Install_Dir", "选择基岩版服务端的安装位置") };
            if (picker.ShowDialog() != true) return;
            baseDir = picker.FolderName;
        }

        var channel = GetSelectedServerChannel();

        // 多版本：使用下拉框里选中的版本；版本列表没加载出来时 SelectedItem 为 null，回退到该渠道最新版。
        string? selectedVersion = BedrockServerVersionCombo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(selectedVersion)) selectedVersion = null;

        // 版本列表已加载时，能提前判断"该版本是否已经装过"——装过就不再重复下载。
        var channelTag = channel == BdsChannel.Preview ? "preview" : "stable";
        var knownVersion = selectedVersion;
        if (!string.IsNullOrWhiteSpace(knownVersion))
        {
            var existingDir = Path.Combine(baseDir, $"bedrock-server-{knownVersion}-{channelTag}");
            if (Directory.Exists(existingDir) && File.Exists(Path.Combine(existingDir, "bedrock_server.exe")))
            {
                if (MessageBoxDialog.ShowConfirm(
                        XCL2.App.Services.Loc.F("Str_Legacy_22bd9788a5a7cfc8", "基岩版服务端 {0} 已经安装过了：\n{1}\n\n无需重复下载，直接启动它吗？", (knownVersion), (existingDir)),
                        Loc.T("Str_Cs_Download_Complete", "已安装")))
                {
                    try
                    {
                        await BedrockContentService.LaunchDedicatedServerAsync(existingDir);
                        BedrockServerStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_a353e663c8ddf345", "已启动已安装的服务端 {0}：{1}", (knownVersion), (existingDir));
                    }
                    catch (Exception launchEx)
                    {
                        ErrorPresenter.LogFallback("启动已安装的基岩版服务端失败", launchEx);
                    }
                }
                return;
            }
        }

        // 同基岩版客户端：改走标题栏下载列表，不再用挡住整个界面的模态 ProgressDialog。
        DownloadQueueService.Instance.StartNew(
            XCL2.App.Services.Loc.F("Str_Legacy_ab215c7d590617c9", "基岩版服务端 {0}", (selectedVersion ?? channelTag)), async (item, ct) =>
        {
            // 子目录用"渠道-版本号"命名（下载前还不知道版本号，所以先下到 baseDir 下的临时
            // 渠道目录，拿到版本号后再改名成最终目录），保证同一个默认文件夹下装多个版本/
            // 反复重装不会互相覆盖 world/server.properties。
            var stagingDir = Path.Combine(baseDir, $"bedrock-server-{channelTag}-{Guid.NewGuid():N}".Substring(0, 40));

            var version = await _bedrockService.DownloadDedicatedServerAsync(stagingDir, channel, selectedVersion, item.CreateProgress());

            var finalDir = Path.Combine(baseDir, $"bedrock-server-{version}-{channelTag}");
            if (Directory.Exists(finalDir))
            {
                // 已经装过同一个版本/渠道：新下载的直接覆盖进旧目录（跟 DownloadDedicatedServerAsync
                // 内部本来就有的"保护 server.properties/allowlist 等配置文件"逻辑配合，相当于"更新"）。
                foreach (var f in Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(stagingDir, f);
                    var dest = Path.Combine(finalDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(f, dest, overwrite: true);
                }
                Directory.Delete(stagingDir, recursive: true);
            }
            else
            {
                Directory.Move(stagingDir, finalDir);
            }

            await _owner.Dispatcher.InvokeAsync(() =>
            {
                var record = cfg.BedrockServers.FirstOrDefault(r => r.Directory.Equals(finalDir, StringComparison.OrdinalIgnoreCase));
                if (record == null)
                {
                    record = new BedrockServerRecord
                    {
                        Directory = finalDir,
                        Version = version,
                        Channel = channel,
                        DisplayName = $"{version} ({(channel == BdsChannel.Preview ? "预览版" : "正式版")})",
                    };
                    cfg.BedrockServers.Add(record);
                }
                else
                {
                    record.Version = version;
                    record.InstalledAtUtc = DateTime.UtcNow;
                }
                _owner.ConfigService.Save();
                RefreshBedrockServerInstanceList();

                BedrockServerStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_c3f97c82e396eb5b", "已安装基岩版服务端 {0} 到：{1}", (version), (finalDir));
                MessageBoxDialog.ShowSuccess(
                    XCL2.App.Services.Loc.F("Str_Legacy_9e160be115753043", "基岩版服务端 {0} 已下载并解压到：\n{1}\n\n可以直接点上面的「启动服务端」，也可以自己运行里面的 bedrock_server.exe。首次运行会生成 server.properties，改完记得重启服务端。", (version), (finalDir)),
                    Loc.T("Str_Cs_Download_Complete", "下载完成"));
            });
        });
    }

    private async void BedrockServerLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedBedrockServerDir))
        {
            MessageBoxDialog.ShowInfo(
                Loc.T("Str_Cs_No_Instance_Selected_Body", "请先在下面的列表里选中一个已安装的基岩版服务端实例。"),
                Loc.T("Str_Cs_No_Instance_Selected", "还没有选中实例"));
            return;
        }

        try
        {
            await BedrockContentService.LaunchDedicatedServerAsync(_selectedBedrockServerDir);
            BedrockServerStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_210d24a8225c45fe", "已启动：{0}（控制台窗口已单独弹出）", (_selectedBedrockServerDir));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                ex is InvalidOperationException ? ex.Message : Loc.T("Str_Cs_Bedrock_Server_Launch_Failed", "启动基岩版服务端失败。"),
                ex.ToString(), Loc.T("Str_Cs_Couldn_T_Start_Bedrock_Edition", "启动失败"));
        }
    }
}
