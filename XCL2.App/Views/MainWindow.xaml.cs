using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow : Window
{
    /// <summary>主窗口真正完成第一帧渲染时只触发一次。App 用它关闭启动提示窗，
    /// 避免为了“等首帧”在 OnStartup 里同步 UpdateLayout/Dispatcher.Invoke 卡住 UI 线程。</summary>
    public event EventHandler? FirstFrameRendered;

    public ConfigService ConfigService { get; } = new();

    
    public Services.Plugins.PluginManager Plugins { get; } =
        new(msg => LauncherLogService.AppendLine("[插件] " + msg));

    /// <summary>
    /// 导入后保持禁用，按当前文件快照审核权限与运行方式，包括旧版和零权限插件。
    /// 只启动本次被用户明确启用的插件；不重新扫描运行全部插件或触发无关管理员 UAC。
    /// 取消审核保留安装文件，运行前仍须完成当前内容的授权。
    /// </summary>
    public void ImportPluginFiles(IEnumerable<string> files)
    {
        var sources = files.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (sources.Length == 0) return;

        var preview = string.Join("\n", sources.Take(6).Select(path => "• " + Path.GetFileName(path)));
        if (sources.Length > 6) preview += $"\n…以及另外 {sources.Length - 6} 个文件";
        if (!MessageBoxDialog.ShowDangerConfirm(
                XCL2.App.Services.Loc.F("Str_Legacy_36ad33ca913bac57", "DLL 和 EXE 插件只能在 AppContainer 沙盒中运行。若沙盒不可用，启动器会停止启动。每项宿主权限都需要单独审核。\n\n导入后可查看插件申请的权限及匹配结果。审核并启用后插件才会启动，旧插件也需要审核。\n\n{0}", (preview)),
                XCL2.App.Services.Loc.T("Str_Legacy_ff134c232a2ea0ba", "导入第三方插件"), XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), XCL2.App.Services.Loc.T("Str_Legacy_09fd868c4754ec48", "我已了解风险，继续"))) return;

        var importedPaths = new List<string>();
        foreach (var file in sources)
        {
            try
            {
                var conflict = Plugins.FindInstallConflict(file);
                var action = Services.Plugins.PluginInstallConflictAction.Replace;
                if (conflict != null)
                    action = PluginConflictDialog.Choose(Path.GetFileNameWithoutExtension(file), conflict);
                if (conflict != null && action == Services.Plugins.PluginInstallConflictAction.Cancel) continue;
                var installed = Plugins.InstallFromFile(file, action);
                if (installed != null)
                {
                    importedPaths.Add(installed);
                    Plugins.SetEnabled(installed, false);
                }
            }
            catch (Exception ex)
            {
                LauncherLogService.AppendLine($"[插件] 导入 {file} 失败：{ex.Message}");
                ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_67a170e605dd231f", "导入插件失败：{0}（{1}）", (Path.GetFileName(file)), (ex.Message)));
            }
        }
        if (importedPaths.Count == 0) return;

        Plugins.StartPolicy = ConfigService.Config.PluginLaunchMode;
        try { Plugins.RefreshCatalog(); }
        catch (Exception ex)
        {
            LauncherLogService.AppendLine("[插件] 刷新导入列表失败：" + ex.Message);
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_7dfbc2fbfe88172b", "安装文件已保留，但刷新列表失败。仍可继续逐项审核本次安装的插件。\n\n{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_a6dd26ed98b58338", "插件列表"));
        }

        var installedPaths = importedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var approvedToStart = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reviewed = new Dictionary<string, Services.Plugins.PluginMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var installed in installedPaths)
        {
            try
            {
                var snapshot = Plugins.GetAuthorizationSnapshot(installed);
                var dialog = new PluginPermissionsDialog(snapshot.Metadata, snapshot.Review.Retained,
                    snapshot.ExecutionMode, snapshot.Review, snapshot.Warnings, offerEnableAfterSave: true);
                if (OverlayDialogService.ShowModal(dialog) != true) continue;
                Plugins.SetAuthorization(installed, dialog.Granted, dialog.SelectedExecutionMode, snapshot.Fingerprint, dialog.DeviceConfirmed);
                reviewed[installed] = snapshot.Metadata;
                if (dialog.EnableAfterSave)
                {
                    Plugins.SetEnabled(installed, true);
                    approvedToStart.Add(installed);
                }
            }
            catch (Exception ex)
            {
                LauncherLogService.AppendLine($"[插件] 保存 {Path.GetFileName(installed)} 授权失败：{ex.Message}");
                MessageBoxDialog.ShowWarning(ex.Message, Loc.T("Str_Plugin_Authorize", "插件授权"));
            }
        }

        // Review the entire batch first, then load requested dependencies before their dependents.
        // Existing sessions participate in dependency checks but are never restarted here.
        var candidates = Plugins.Plugins.Select(info => new Services.Plugins.PluginLoadCandidate
        {
            FilePath = info.FilePath,
            Metadata = reviewed.TryGetValue(info.FilePath, out var metadata) ? metadata : info.Metadata,
            WillRun = approvedToStart.Contains(info.FilePath) || info.Enabled && info.LoadError == null && info.Context != null && info.RunningProcess != null
        }).ToArray();
        var failures = new List<string>();
        foreach (var candidate in Services.Plugins.PluginDependencyPlanner.Sort(candidates).Where(item => approvedToStart.Contains(item.FilePath)))
        {
            try
            {
                if (candidate.Errors.Count > 0) throw new InvalidOperationException(string.Join("；", candidate.Errors.Select(error => error.SafeMessage)));
                Plugins.QueueReload(candidate.FilePath);
                var loaded = Plugins.Plugins.FirstOrDefault(info => info.FilePath.Equals(candidate.FilePath, StringComparison.OrdinalIgnoreCase));
                if (loaded?.LoadError is { } error) throw new InvalidOperationException(error);
            }
            catch (Exception ex)
            {
                failures.Add(Path.GetFileName(candidate.FilePath) + "：" + ex.Message);
                LauncherLogService.AppendLine($"[插件] 导入后启动 {candidate.FilePath} 失败：{ex.Message}");
            }
        }
        if (failures.Count > 0)
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_bcfe0b06d56b4d1e", "以下插件未成功启动，未自动改用其他运行方式。依赖插件需先成功运行，再从插件管理中重试。\n\n{0}", (string.Join("\n", failures))), XCL2.App.Services.Loc.T("Str_Legacy_3eb227e0206b810b", "插件导入结果"));
        var running = Plugins.Plugins.Count(info => installedPaths.Contains(info.FilePath, StringComparer.OrdinalIgnoreCase) && info.LoadError == null && info.RuntimeStatus == "运行中");
        ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_b887e08ee202874b", "已导入 {0} 个插件；已保存授权 {1} 个，已请求启动 {2} 个，当前运行中 {3} 个。等待依赖或初始化的状态可在插件管理查看。", (installedPaths.Length), (reviewed.Count), (approvedToStart.Count - failures.Count), (running)));
    }

    /// <summary>全局游戏进程注册表，供主页进程控制按钮组、日志面板、崩溃/注入分析共用。</summary>
    public GameProcessManager ProcessManager { get; } = new();
    public CaptureCoordinator CaptureCoordinator { get; private set; } = null!;

    /// <summary>已创建的服务器实例列表（服务端管理模块），AppData 为主存储、json/servers.json 为镜像。</summary>
    public ServerInstanceService ServerInstanceService { get; } = new();

    /// <summary>正在运行的服务器进程注册表，供服务端管理页的列表/控制台面板共用。</summary>
    public ServerProcessManager ServerProcessManager { get; } = new();

    /// <summary>AI 助手服务实例，持久化配置见 <see cref="Models.AiAssistantConfig"/>。</summary>
    public AiAssistantService AiAssistantService { get; private set; } = new(new AiAssistantConfig(), App.DataDir);

    /// <summary>AI 助手当前配置，供设置页/面板热更新用。</summary>
    public AiAssistantConfig AiAssistantConfig { get; set; } = new();

    /// <summary>
    /// AI 助手页面使用同一个面板实例。这样用户发送消息后即使切到别的页面，正在进行的
    /// 异步回复和当前会话 UI 仍由该实例持有；再次切回来不会因为重新 new 面板而丢失
    /// 正在生成的任务/显示状态。真正停止回复只由面板里的“停止”操作触发。
    /// </summary>
    private AiAssistantPanel? _aiAssistantPanel;

    private readonly DispatcherTimer _pruneTimer;
    private UiPerformancePolicy? _uiPerformancePolicy;
    private CancellationTokenSource? _pageNavigationCancellation;
    private int _pageNavigationGeneration;

    private readonly DispatcherTimer _autoThemeCycleTimer;

    /// <summary>访客模式服务：生成本次会话的临时账户 + 应用退出前清理本次会话产生的日志/临时下载。</summary>
    private readonly GuestModeService _guestModeService = new();
    private ScheduledInstanceBackupService? _scheduledInstanceBackupService;
    private bool _closeLifecycleBackupRunning;
    private bool _closeLifecycleBackupCompleted;
    private bool _stickyNoteCloseDecisionHandled;

    /// <summary>触屏模式关闭确认是否已经问过一遍，见 MainWindow_Closing 里的处理——
    /// 跟便签三选一同一个道理：Closing 事件可能因为备份/收尾动画被重新触发好几次，
    /// 不加该标记会导致同一次关闭动作被反复追问"触屏要不要一起关"。</summary>
    private bool _touchCloseDecisionHandled;

    private bool _touchCloseKeepGameRunning;
    /// <summary>所有确认和异步收尾完成后，进入真正关闭；此后不接受新的窗口操作。</summary>
    private bool _windowCloseCommitted;
    private int _trayTransitionGeneration;
    private bool _pendingTrayHide;
    private bool _closeRequestAccepted;
    private bool _handlingCloseRequest;
    private bool _shutdownAfterClose;
    private Action? _completeOverlayDismiss;
    private int _overlayRenderGeneration;
    private LauncherExitMode _requestedExitMode;
    private TaskCompletionSource<bool>? _updateExitCompletion;
    private Action? _authorizeUpdateOnClosed;
    private Windows11SnapLayoutService? _snapLayouts;
    /// <summary>MainWindow 是否已经被真正 Close() 掉（"仅关闭启动器"场景：进程可能还在
    /// 后台跑，但该窗口对象本身已经关闭，不能再对它调用 Show()/Activate()）。
    /// 供 <see cref="TryActivateFromAnotherInstance"/> 判断此刻是否还有窗口可以拉起。</summary>
    private bool _isWindowClosed;

    /// <summary>
    /// 系统内存监视：全程后台运行（不局限于"有游戏在跑"才监控），因为下载/安装模组、
    /// 解压大文件等操作同样可能把系统内存吃满；一旦检测到可用内存过低就弹出警告窗口，
    /// 提醒用户在系统卡死/蓝屏之前主动关闭游戏进程，而不是等真的撑爆了才发现。
    /// </summary>
    private readonly MemoryWatchdogService _memoryWatchdog = new();

    /// <summary>避免同一时刻已经有一个内存警告窗口在显示时又弹出第二个。</summary>
    private MemoryWarningWindow? _activeMemoryWarningWindow;
    private bool _memoryWarningPending;
    private bool _lastSavedTouchModeEnabled;
    private bool _closingGames;

    /// <summary>
    /// "启动游戏"按钮的防手滑冷却：记录上一次点击被接受处理的时间。
    /// 测试时发现连续手滑点击「启动游戏」会在很短时间内触发多次 Launch_Click，
    /// 每次都要走账户校验/Java 检测/下载/进程启动一整套逻辑，多个 MessageBox 弹窗、
    /// 甚至多个游戏进程同时起来，体验很糟。这里用时间戳做一个简单的冷却锁：
    /// 冷却期内的点击直接忽略，不进入下面任何逻辑，也不弹任何提示（静默吞掉），
    /// 避免手滑连点时反而又弹出一堆"操作太快"之类的提示框，制造更多噪音。
    /// </summary>
    private DateTime _lastLaunchClickAtUtc = DateTime.MinValue;

    /// <summary>启动按钮的冷却时长。1 秒足够挡住手滑连点，又不会让正常用户感觉卡顿。</summary>
    private static readonly TimeSpan LaunchClickCooldown = TimeSpan.FromSeconds(1);

    private CancellationTokenSource? _launchCts;

    private static readonly TimeSpan LaunchStateSwitchGuard = TimeSpan.FromSeconds(1.5);

    /// <summary>上一次"启动游戏"⇄"取消启动"两个状态之间切换的时间，配合 LaunchStateSwitchGuard 使用。</summary>
    private DateTime _lastLaunchStateSwitchAtUtc = DateTime.MinValue;

    /// <summary>当前是否处于"取消启动"可点击状态（即已经在启动流程中，按钮显示为取消）。</summary>
    private bool _isCancelLaunchState;

    /// <summary>记录窗口最近一次处于"非最小化"状态时的 WindowState(Normal 或 Maximized)。
    /// 修复"启动/下载成功弹窗出现时启动器窗口会自动最小化"：如果窗口在弹窗前已经被系统
    /// (或前台焦点被刚拉起的游戏进程抢走)意外最小化，简单粗暴地把 WindowState 设成
    /// Normal 会导致原本是最大化的窗口意外变回还原态；这里记住恢复前的真实状态，
    /// 保证"最小化前是最大化"的窗口在恢复时也还是最大化，而不是每次都被强制还原成小窗。</summary>
    private WindowState _lastNonMinimizedWindowState = WindowState.Normal;

    public void EnsureVisibleForDialog()
    {
        if (_isWindowClosed || _windowCloseCommitted) return;
        CancelPendingTrayHideForActivation();
        WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowRestore);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = _lastNonMinimizedWindowState;
        Activate();
        _trayIcon?.Hide();
    }

    public MainWindow()
    {
        // Layered-window mode is fixed when the HWND is created; load saved
        // appearance before XAML/interop services can initialize that handle.
        ConfigService.Load();
        InitializeComponent();
        InitializeLauncherHelp();
        InitializeTitleBarAppearance();
        RoundedWindowService.Attach(this, RootWindowGrid);
        DrawerMotionBehavior.Register();
        _ = new WindowPresentationMotion(this, RootWindowGrid, RootWindowScaleTransform,
            () => !_windowCloseCommitted && !_isWindowClosed);

        // 该处理器必须在后面的 Java/MC 自动扫描、首次协议/向导等 ContentRendered 处理器
        // 之前注册：第一帧一画出来先通知 App 关闭启动提示窗，然后再启动后台扫描/弹向导。
        // 否则启动提示窗可能一直盖到这些后续流程结束才消失。
        EventHandler? firstFrameOnce = null;
        firstFrameOnce = (_, _) =>
        {
            ContentRendered -= firstFrameOnce;
            FirstFrameRendered?.Invoke(this, EventArgs.Empty);
            ArmHelpIdleTimer();
            if (ConfigService.Config.BackupInstanceOnStartup)
            {
                _ = Dispatcher.BeginInvoke(new Action(() => _ = RunLifecycleBackupAsync(XCL2.App.Services.Loc.T("Str_Legacy_0dd2329e2ad2ce0a", "启动时备份"), showToast: false)),
                    DispatcherPriority.Background);
            }
        };
        ContentRendered += firstFrameOnce;

        // DWM 为标准窗口执行一次开窗动画，内容从首帧起保持清晰、完整。
        // 插件 UI 在首帧后延后初始化，避免其同步工作挤占原生开窗过渡。
        // Loaded 兜底保证启动时最小化（没有 ContentRendered）也能初始化插件。
        var pluginInitialization = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(320) };
        var openingRendered = false;
        var pluginInitializationCompleted = false;
        EventHandler? openingFrame = null;
        openingFrame = (_, _) =>
        {
            ContentRendered -= openingFrame;
            openingRendered = true;
            pluginInitialization.Stop();
            pluginInitialization.Start();
        };
        ContentRendered += openingFrame;
        Loaded += (_, _) => { if (!openingRendered && !pluginInitializationCompleted) pluginInitialization.Start(); };
        pluginInitialization.Tick += (_, _) =>
        {
            pluginInitialization.Stop();
            ContentRendered -= openingFrame;
            if (pluginInitializationCompleted) return;
            pluginInitializationCompleted = true;
            if (!_isWindowClosed && !_windowCloseCommitted) InitializePluginUi();
        };
        Closed += (_, _) => { pluginInitialization.Stop(); ContentRendered -= openingFrame; };

        SourceInitialized += (_, _) =>
        {
            WindowChromeService.EnableWorkAreaAwareMaximize(this);
            // 保留 DWM 原生过渡，不再叠加主内容淡出/缩放。
            WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowOpen);
        };

        // Win10 不创建计时器或弹层；Win11 首次悬停才构建布局界面。
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            _snapLayouts = new Windows11SnapLayoutService(this, MinimizeButton, MaximizeRestoreButton);
        Closed += (_, _) =>
        {
            _snapLayouts?.Dispose();
            var authorized = false;
            if (_updateExitCompletion != null && _requestedExitMode == LauncherExitMode.PreserveGamesForUpdate)
            {
                try { _authorizeUpdateOnClosed?.Invoke(); authorized = _authorizeUpdateOnClosed != null; }
                catch (Exception ex) { ErrorPresenter.LogFallback("更新关闭授权失败，未允许替换当前版本", ex); }
            }
            _authorizeUpdateOnClosed = null;
            _updateExitCompletion?.TrySetResult(authorized);
            _updateExitCompletion = null;
            if (_shutdownAfterClose) Application.Current.Shutdown();
        };

        AppIconService.ApplyToTitleBarImage(this, TitleBarIconImage);
        UpdateMaximizeRestoreIcon();
        Topmost = ConfigService.Config.AlwaysOnTop;

        UiZoomService.Initialize(UiZoomTransform, ConfigService);
        PreviewMouseWheel += (_, e) =>
        {
            if (!UiZoomService.ShouldHandleWheel(ConfigService.Config)) return;
            UiZoomService.StepZoom(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        };
        InitializeCloseShortcut();
        ForcedTopmostService.Attach(this, () => ConfigService.Config.LauncherForceTopmost, priority: 10);
        InitializeDebugControls();
        PreviewKeyDown += (_, e) =>
        {
            if (!UiZoomService.ShouldHandleKey(ConfigService.Config, e.Key)) return;
            UiZoomService.StepZoom(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        };

        // F10：临时显示被"隐藏设置项"藏起来的设置（大类或单项）。跟 F12 那套「功能隐藏」
        // 是两回事：F12 管的是导航按钮/功能入口，F10 管的是设置页自己身上的条目。
        //
        // 只有"当前正停在设置页"且"确实存在被隐藏的设置项"时才吃掉这次按键——别的页面上
        // 或者根本没用过该功能的用户按 F10，事件原样往下走，不会有任何副作用。
        // 注册位置放在下面 F11 全屏那个处理器之前是刻意的：WPF 里用 += 注册的处理器在
        // e.Handled 已经为 true 时不会被调用，所以"先注册的先有机会拦截"。
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key != Key.F10) return;
            if (MainContent.Content is not SettingsPage settingsPage) return;
            if (!SettingsVisibilityService.HasAnyHidden(ConfigService.Config)) return;

            SettingsVisibilityService.TemporaryRevealActive = !SettingsVisibilityService.TemporaryRevealActive;
            settingsPage.ApplySettingsItemVisibility();
            ToastService.ShowInfo(SettingsVisibilityService.TemporaryRevealActive
                ? XCL2.App.Services.Loc.T("Str_Legacy_a8b9cde3a96f5277", "已临时显示被隐藏的设置项，再按一次 F10 恢复隐藏")
                : XCL2.App.Services.Loc.T("Str_Legacy_ac6e9cda265f1ff2", "已恢复隐藏"));
            e.Handled = true;
        };

        // F11 全屏切换：只在主窗口生效，Key.System 分支处理是因为 F11 在部分系统/输入法
        // 状态下会被识别为"系统键"（Alt 组合键那一类路由），PreviewKeyDown 阶段
        // e.Key == Key.System 时真正的键值在 e.SystemKey 里，两个都要判断到才不会漏掉。
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key != Key.F11) return;
            if (_windowCloseCommitted) { e.Handled = true; return; }
            // 愚人节彩蛋 5 号手段生效期间："无法全屏，强制窗口模式"——直接吃掉这次 F11，
            // 不调用 ToggleFullScreen，也不改任何 Chrome/标题栏状态。
            if (AprilFoolsUi.IsWindowMotionEnabled) { e.Handled = true; return; }
            UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
            WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowFullscreen);
            WindowChromeService.ToggleFullScreen(this);
            var isFullScreen = WindowChromeService.IsFullScreen;
            double captionHeight = isFullScreen ? 0 : IsNativePreviewOpen ? 40 : 32;
            TitleBarRow.Height = new GridLength(captionHeight);
            CustomTitleBar.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (chrome != null) chrome.CaptionHeight = captionHeight;
            e.Handled = true;
        };

        // The picker and the launcher shortcut share the same release action for a managed foreground window.
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key != Key.F3) return;
            if (Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat && WindowPinService.TryUnpinForeground())
            {
                e.Handled = true;
                return;
            }
            if (App.StartupArgs.DebugMode || e.IsRepeat) return;
            Topmost = !Topmost;
            e.Handled = true;
            ToastService.ShowInfo(Topmost ? XCL2.App.Services.Loc.T("Str_Legacy_4b8a915bb52f2aba", "当前会话已置顶") : XCL2.App.Services.Loc.T("Str_Legacy_3f39eae93fbdbf89", "当前会话已取消置顶"));
        };

        // Esc 关闭当前最顶层的进程内弹窗（Overlay），跟 Windows 系统对话框的通行习惯
        // 一致。放在这里而不是每个弹窗 UserControl 自己接线，是因为 Esc 需要在整个
        // MainWindow 范围内都能生效（弹窗内部任意控件获得焦点时都要能按 Esc 关闭），
        // 而不是只在弹窗自己的可视化树内监听——同一个原因，F11 全屏判断也放在这一层。
        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape) return;
            // 启动取消先于输入框的 Esc 撤销，避免焦点在输入框时仍继续创建游戏进程。
            if (TryCancelLaunchByEscape(e)) return;
            // Settings with a close guard must see Esc before input-level revert can discard edits.
            if (OverlayDialogService.TopHandlesDismissal)
            {
                e.Handled = true;
                OverlayDialogService.RequestDismissTopByEscape();
                return;
            }
            if (InputExperienceService.TryHandleEscapeEdit(e)) return;
            if (!OverlayDialogService.HasActiveOverlay)
            {
                if (ReminderPanel.Visibility == Visibility.Visible)
                { ReminderPanel.Visibility = Visibility.Collapsed; e.Handled = true; }
                return;
            }
            OverlayDialogService.RequestDismissTopByEscape();
            e.Handled = true;
        };

        // F12：临时显示被"功能隐藏"设置隐藏起来的功能项，方便用户手滑隐藏了什么之后
        // 还能找回入口去设置页取消勾选。这是"按下就切换一次状态"，不是"按住才显示"——
        // 再按一次 F12 变回正常隐藏状态。只在这里改内存里的标记 + 立即重新应用一次
        // 导航栏可见性，不碰 HiddenFeatureKeys 配置本身，松开也不会自动还原。
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key != Key.F12) return;
            FeatureVisibilityService.TemporaryRevealActive = !FeatureVisibilityService.TemporaryRevealActive;
            ApplyFeatureVisibility();
            e.Handled = true;
        };

        OverlayDialogService.Register(this);
        
        ToastService.Register(this);

        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _lastNonMinimizedWindowState = WindowState;
        };

        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;

        Closing += MainWindow_Closing;

        // 侧边栏"收起/展开"初始状态：默认展开（跟原来的固定 180 宽行为一致），
        // 不做持久化——每次启动都是展开态，避免"上次不小心点收起了，下次开机
        // 一脸懵不知道导航栏去哪了"这种体验问题。
        ApplySidebarCollapsedState(collapsed: false);

        CaptureCoordinator = new CaptureCoordinator(this);
        Closed += (_, _) => CaptureCoordinator.Dispose();
        InitializeWindowTitlePreferences();
        _ = new GameWindowPinMonitor(this, ProcessManager, ConfigService);
        InitializeNetworkDebug();
        InputExperienceService.Initialize();
        SearchListExperienceService.Initialize(() => ConfigService.Config, () => ConfigService.Save());
        // 彩蛋在读取用户总开关后初始化，关闭偏好从首帧开始生效。
        if (App.StartupArgs.DebugAprilFools) AprilFoolsService.EnableDebugAprilFools();
        AprilFoolsService.EnsureTodaysStateLoaded();
        AprilFoolsUi.Attach(this);
        _ = new LaunchButtonDodge(this, RootWindowGrid, LaunchGameBtn, () => !_isCancelLaunchState);
        _ = new LaunchButtonDodge(this, RootWindowGrid, LaunchGameBtnCollapsed, () => !_isCancelLaunchState);
        InitializeReminderCenter();
        ApplyCommandLineWindowSize();
        InitializeUxPresentation();
        InitializeResponsiveLayout();
        InitializeSidebarPreferences();
        EventHandler? initializePerformanceOverlayOnce = null;
        initializePerformanceOverlayOnce = (_, _) =>
        {
            ContentRendered -= initializePerformanceOverlayOnce;
            PerformanceOverlayService.Initialize(this);
            _ = InitializeDownloadRecoveryAsync();
            InitializeSaveBackupSchedules();
        };
        ContentRendered += initializePerformanceOverlayOnce;
        Closed += (_, _) => PerformanceOverlayService.Shutdown();
        InitializeFeatureSearch();
        var pluginHost = new Services.Plugins.PluginHostBridge(this);
        Plugins.BindHost(pluginHost);
        EventHandler? pluginReady = null;
        pluginReady = async (_, _) => { ContentRendered -= pluginReady; await pluginHost.MarkReadyAsync(); };
        ContentRendered += pluginReady;

        // 配置读完之后再按用户的启动策略扫描/启动插件；插件失败只记日志，不能影响启动器本身。
        try
        {
            Plugins.StartPolicy = ConfigService.Config.PluginLaunchMode;
            Plugins.ScanAndLoad();
        }
        catch (Exception ex) { LauncherLogService.AppendLine($"[插件] 启动时扫描失败：{ex.Message}"); }
        Closed += (_, _) => { try { Plugins.ShutdownAll(); } catch { /* 退出时尽力而为 */ } finally { pluginHost.Dispose(); } };

        // 配置真正读进来之后，才第一次按它同步所有"由配置决定显隐"的界面元素：
        // 功能隐藏（F12 那套）、简洁模式侧边栏、实验性功能按钮的显隐。
        // 顺序上必须紧跟 Load()，且必须在 RefreshSidebar()/ShowHome() 之前——那两个
        // 会开始按当前显隐状态铺设界面。
        ApplyConfigDrivenVisibility();

        ServerInstanceService.Load();
        ServerProcessManager.InstanceProvider = () => ServerInstanceService.Instances;
        _scheduledInstanceBackupService = new ScheduledInstanceBackupService(ConfigService);
        Closed += (_, _) => _scheduledInstanceBackupService?.Dispose();
        Topmost = ConfigService.Config.AlwaysOnTop;

        // 用 MainWindow 自己刚 Load 完的配置，在窗口首帧出现之前一次性同步最终外观状态。
        // CustomAccentColor 即使当前 UiSkin 不是 Custom 也会被保留；旧代码只要看到它非空就
        // 无条件 ApplyCustomAccent，随后 ContentRendered 又切回真实 UiSkin，于是启动/切页时
        // 按钮会肉眼可见地闪成深蓝再恢复。这里只走完整主题入口，绝不单独套自定义强调色。
        var loadedCfg = ConfigService.Config;
        _lastSavedTouchModeEnabled = loadedCfg.TouchModeEnabled;
        ConfigService.Saved += OnConfigSaved;
        Closed += (_, _) => ConfigService.Saved -= OnConfigSaved;

        var rotationChanged = AppearanceRotationService.ResolveSkin(loadedCfg, out _);
        rotationChanged |= AppearanceRotationService.ResolveBackground(loadedCfg, out _);
        if (rotationChanged) ConfigService.Save();

        ThemeService.ApplyForCurrentState(
            loadedCfg.GuestModeEnabled, loadedCfg.UiSkin, loadedCfg.IsDarkMode, loadedCfg.CustomAccentColor);
        ThemeService.ApplyWindowTransparency(loadedCfg.EnableWindowTransparency, loadedCfg.WindowOpacityPercent);
        ThemeService.ApplyGlobalWindowTransparency(loadedCfg.EnableGlobalWindowTransparency, loadedCfg.GlobalWindowOpacityPercent);
        // 字体分层设置：以前只有打开过一次「设置」页才会应用界面字体/分区字体覆盖，
        // 直接启动到首页看不出效果。这里在窗口首帧出现前补一次，跟主题一样从启动就生效。
        ThemeService.ApplyFontFamily(loadedCfg.AppFontFamily, loadedCfg.EnableWinUi3Design);
        FontService.ApplyScopedFonts(this, loadedCfg);
        InitializePreviewVisualMode();
        var loadedMaterial = Enum.TryParse<Win11EffectsService.BackdropMaterial>(loadedCfg.Win11BackdropMaterial, out var lm)
            ? lm : Win11EffectsService.BackdropMaterial.Mica;
        Win11EffectsService.SetEnabled(loadedCfg.EnableWin11VisualEffects, loadedMaterial);
        FrameRateMonitorService.SetEnabled(loadedCfg.EnableHighPerformanceMode);
        _uiPerformancePolicy = new UiPerformancePolicy(this, CustomBackgroundImageLayer);
        AnimationSettingsService.Changed += OnPerformancePreferencesChanged;
        IsVisibleChanged += (_, _) => ApplyBackgroundPlaybackPolicy();
        StateChanged += (_, _) => ApplyBackgroundPlaybackPolicy();
        Closed += (_, _) =>
        {
            AnimationSettingsService.Changed -= OnPerformancePreferencesChanged;
            CancelPageNavigation();
            HidePageLoading();
            _uiPerformancePolicy?.Dispose();
            StopAnimatedBackground();
        };

        // 路径已经由上面的 ResolveBackground 选好（固定的那一张，或者今天轮到的那一张），
        // 这里只负责真正套上去。解码失败时不再简单地把路径清空——那样用户会丢掉这条候选，
        // 而是把这一张从候选池里剔掉再重新解析一次，让轮换自动退到下一张可用的图片上。
        if (!SetCustomBackgroundImage(ConfigService.Config.CustomBackgroundImagePath))
        {
            var broken = ConfigService.Config.CustomBackgroundImagePath;
            if (!string.IsNullOrWhiteSpace(broken))
            {
                ConfigService.Config.CustomBackgroundImageCandidates.RemoveAll(
                    p => string.Equals(p, broken, StringComparison.OrdinalIgnoreCase));
                ConfigService.Config.CustomBackgroundImagePath = null;
                AppearanceRotationService.ResolveBackground(ConfigService.Config, out var fallback);
                ConfigService.Save();
                if (fallback == null || !SetCustomBackgroundImage(fallback))
                    SetCustomBackgroundImage(null);
            }
            else
            {
                SetCustomBackgroundImage(null);
            }
        }

        ThemeService.CustomBackgroundRefreshRequested += RefreshCustomBackgroundVisualEffect;
        Closed += (_, _) => ThemeService.CustomBackgroundRefreshRequested -= RefreshCustomBackgroundVisualEffect;

        ThemeService.BrightnessChanged += ApplyBrightnessOverlay;
        Closed += (_, _) => ThemeService.BrightnessChanged -= ApplyBrightnessOverlay;
        ThemeService.ApplyBrightness(ConfigService.Config.BrightnessPercent);

        // 主题资源已经在 ConfigService.Load 后、首帧之前同步完毕。禁止在 ContentRendered 后
        // 再补刷主题；任何“可见以后再改 ButtonBackgroundBrush”的修复都会重新制造颜色闪烁。

        // AI 助手完整配置现在直接持久化在 AppConfig.AiAssistant；旧版悬浮球字段由 ConfigService 负责迁移。
        AiAssistantConfig = ConfigService.Config.AiAssistant ?? new AiAssistantConfig();
        ConfigService.Config.AiAssistant = AiAssistantConfig;
        AiAssistantService.UpdateConfig(AiAssistantConfig);
        // 同步悬浮球初始显示状态
        UpdateAiFloatingButtonVisibility();
        InitializeFloatingToolsContextMenu();

        InitializeTrayIcon();
        AutoStartService.Apply(ConfigService.Config.AutoStartOnBoot);

        // 标题栏下载列表：绑定 DownloadQueueService 的全局单例集合，任何地方（目前是
        // DownloadCenterPage 的"游戏版本"下载）调用 DownloadQueueService.Instance.StartNew(...)
        // 登记的条目都会自动出现在这里，不需要 MainWindow 手动感知每一次具体的下载调用。
        InitializeDownloadQueueUi();
        InitializeDownloadUx();
        InitializeLaunchSummary();
        _taskResultsSubscription = TaskResultHistoryService.Initialize(() => ConfigService.Config.RememberTaskResults && !ConfigService.Config.GuestModeEnabled);

        // 修复"检测不到以前创建的服务器"：ServerInstanceService.Load() 现在会在主文件损坏时
        // 尝试从 .bak 备份恢复，但恢复与否用户都应该知情——之前这里完全没有任何提示，
        // 配置读取失败和"真的没有服务器"在界面上是无法区分的两种状态。
        if (ServerInstanceService.LastLoadError != null)
        {
            var recovered = ServerInstanceService.Instances.Count > 0;
            MessageBoxDialog.ShowWarning(
                XCL2.App.Services.Loc.F("Str_Legacy_4e8660c1c1fee92b", "{0}\n错误详情：{1}", ((recovered
                    ? "服务器列表配置文件（servers.json）读取失败，已自动从备份文件恢复。\n"
                    : "服务器列表配置文件（servers.json）读取失败，且没有可用的备份，服务器列表已重置为空。\n" +
                      "原有服务器的文件本身没有丢失，可以在「服务端管理」页重新创建实例并指向原目录。\n")), (ServerInstanceService.LastLoadError.Message)),
                XCL2.App.Services.Loc.T("Str_Legacy_f661869105c6bd5c", "服务器列表读取异常"));
        }

        // 访客模式：如果配置里该开关已经打开(比如上次关闭启动器前就是开启状态)，
        // 一进程序就立即生成本次会话的临时账户，让 GetSelectedAccount 从第一次调用起
        // 就返回该临时账户，而不是等用户手动去设置页勾一下才生效。
        RefreshGuestModeState();

        RefreshSidebar();

        // 预览资源在首次显示前按保存的选择加载；首页和其它页面共享完整业务逻辑。
        // --preview-session 参数保留兼容，不再另开只有部分功能的预览进程。
        ShowHome();

        if (ConfigService.Config.FirstRunWizardCompleted)
        {
            EventHandler? scanFoldersOnce = null;
            scanFoldersOnce = (_, _) =>
            {
                ContentRendered -= scanFoldersOnce;
                _ = ScanMinecraftFoldersInBackgroundAsync();
            };
            ContentRendered += scanFoldersOnce;
        }

        EventHandler? scanJavaOnce = null;
        scanJavaOnce = (_, _) =>
        {
            ContentRendered -= scanJavaOnce;
            _ = ScanJavaInBackgroundAsync();
        };
        ContentRendered += scanJavaOnce;

        // 命令行参数（-r / -gui / --d）：同样挂在 ContentRendered 上、只执行一次，理由跟
        // 上面 MC 文件夹/Java 扫描完全一样——要等主窗口首帧真正画出来之后再动，不能在
        // 构造函数同步执行阶段就去弹窗口/切页面/发起启动。如果本次启动还需要走"协议同意/
        // 新手引导"流程，先跳过命令行参数——老用户升级后同意新协议、或全新安装还没走完
        // 引导之前，账户列表/实例列表这些命令行参数依赖的数据本来就可能还不完整，
        // 强行执行只会造出一堆"账户不存在"之类的误报；这种情况下用户本来就得先手动
        // 走完一次向导，届时再重新用命令行启动即可。
        if (App.StartupArgs.HasAnyAction &&
            (App.StartupArgs.EnterGuestMode ||
             (ConfigService.Config.FirstRunWizardCompleted &&
              ConfigService.Config.AcceptedAgreementVersion >= AgreementsText.AgreementsVersion)))
        {
            EventHandler? applyStartupArgsOnce = null;
            applyStartupArgsOnce = async (_, _) =>
            {
                ContentRendered -= applyStartupArgsOnce;
                await EnsureStartupUpdateGateAsync();
                if (!_isWindowClosed && !UpdateCheckService.IsRequiredUpdatePending) ApplyStartupArgs(App.StartupArgs);
            };
            ContentRendered += applyStartupArgsOnce;
        }

        // 定时清理已退出的进程记录，保持"进程管理"列表/按钮的可用性状态是最新的
        _pruneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pruneTimer.Tick += async (_, _) => await ProcessManager.RefreshAsync();
        _pruneTimer.Start();
        _ = ProcessManager.RefreshAsync();
        Closed += (_, _) => _pruneTimer.Stop();

        // 「自动循环」深浅色模式：之前是每分钟检查一次。反馈里出现过"到了设定的切换时间，
        // 界面没有自动变成深色，非要重启启动器一次才生效"的情况——ReevaluateAutoThemeCycle
        // 本身的判断逻辑没问题（按小时比较+去重的 slot 标识），但1分钟的间隔在一些机器上
        // （比如系统进入过短暂休眠/UI 线程短暂阻塞导致某次 Tick 被跳过、或者用户就是没那么
        // 巧等到下一次整分钟 Tick）会让人感觉"过了好一会儿还没切换"，容易被误判成"完全不生效"，
        // 直到重启走一遍构造函数里那次立即校验（见下面 ReevaluateAutoThemeCycle() 调用）才
        // 骤然发现变了，看起来就像"必须重启才生效"。
        // 改成每 1 秒检查一次：DispatcherTimer 本身开销很小（ReevaluateAutoThemeCycle 内部
        // 大部分时间是"当前 slot 没变，直接 return"的快速路径，真正切换配色的分支一小时最多
        // 触发一次），一秒级的粒度足够消除上述"感觉卡住不切换"的体验问题，用户不需要再重启。
        _autoThemeCycleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _autoThemeCycleTimer.Tick += (_, _) =>
        {
            ReevaluateAutoThemeCycle();
            // 背景/配色的"每天轮换"复用同一个定时器，不再单开一个：两者都是"按时间自动改变
            // 外观"，检查成本同样是常数级的快速返回，多一个 DispatcherTimer 只会多一份调度开销。
            ReevaluateAppearanceRotation();
        };
        _autoThemeCycleTimer.Start();
        ReevaluateAutoThemeCycle();

        // 「跟随系统深浅色」：靠 Microsoft.Win32.SystemEvents.UserPreferenceChanged 事件
        // 实时感知系统主题变化（用户在 Windows 设置里切换"应用模式"的瞬间就能收到通知），
        // 不用像自动循环那样每秒轮询——系统主题变化本来就不是高频事件，事件驱动更省资源、
        // 也更及时。事件是 Category=General 触发（AppsUseLightTheme 变化没有专门的分类），
        // 回调不保证在 UI 线程上，Dispatcher 切回来再处理。
        // Closed 时反订阅：SystemEvents 是进程级静态事件，不反订阅会导致 MainWindow 实例
        // 泄漏（永远有一个引用挂在 SystemEvents 上）。
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        ReevaluateFollowSystemTheme();

        // 内存溢出预警：每 5 秒检查一次系统可用物理内存，跌破阈值（默认低于 10% 或
        // 低于 1GB，两者任一满足）就弹出警告窗口，让用户能在系统真正卡死/蓝屏之前
        // 主动关闭游戏。事件回调可能不在 UI 线程上触发，用 Dispatcher 切回来再弹窗。
        _memoryWatchdog.LowMemoryDetected += args =>
        {
            Dispatcher.Invoke(() => ShowMemoryWarning(args));
        };
        _memoryWatchdog.Start();

        Closed += (_, _) => _memoryWatchdog.Dispose();

        Closed += (_, _) => _isWindowClosed = true;

        Closed += (_, _) => LauncherLogService.EndSessionAndFlush();

        // 应用关闭时，如果访客模式是开启状态，清理本次会话产生的日志/临时下载文件，
        // 不留下这次使用的痕迹。放在 Closed 而不是 Closing，避免清理耗时(理论上很快，
        // 但保险起见)阻塞窗口关闭动画/响应。
        Closed += (_, _) =>
        {
            if (ConfigService.Config.GuestModeEnabled)
            {
                try { _guestModeService.CleanupSessionArtifacts(); }
                catch { /* 清理失败不应该阻止应用退出 */ }
            }
        };

        var needsAgreements = ConfigService.Config.AcceptedAgreementVersion < AgreementsText.AgreementsVersion;
        if (needsAgreements || !ConfigService.Config.FirstRunWizardCompleted)
        {
            EventHandler? showFirstRunOnce = null;
            showFirstRunOnce = async (_, _) =>
            {
                ContentRendered -= showFirstRunOnce;

                // 第一次开启先选语言（协议之前）：「简体中文（Microsoft）」这类实验性翻译
                // 需要用户明确看过再继续，其它语言同理。只在真正的首次启动（还没完成新手引导）
                // 时弹这一次；老用户升级后只是"重新同意新版协议"（FirstRunWizardCompleted 已为
                // true）不再重复弹语言选择。选完立即生效并保存（LanguageSelectDialog 内部逻辑），
                // 后续协议页/新手引导都以所选语言显示。
                if (!ConfigService.Config.FirstRunWizardCompleted)
                {
                    var langDlg = new LanguageSelectDialog(ConfigService);
                    OverlayDialogService.ShowModal(langDlg, dismissOnBackgroundClick: false);
                }

                // 先协议后向导：协议未同意（或按 Esc 中途退出）就不往下走，本次启动到此为止，
                // 下次启动重新展示协议页。dismissOnEsc: false 锁死 Esc——协议是必须显式表态
                // 的法律流程，不允许"按一下 Esc 就跳过"（修复该 bug 的入口在
                // OverlayDialogService.RequestDismissTopByEscape）。
                if (ConfigService.Config.AcceptedAgreementVersion < AgreementsText.AgreementsVersion)
                {
                    var agreements = new AgreementsWindow(this);
                    if (OverlayDialogService.ShowModal(agreements, dismissOnBackgroundClick: false, dismissOnEsc: false) != true)
                    {
                        ApplyRestrictedModeGating();
                        if (ConfigService.Config.BasicAgreementAccepted) await OfferFirstSessionHelpAsync();
                        return;
                    }
                    await OfferFirstSessionHelpAsync();
                    if (_isWindowClosed) return;
                }

                if (!ConfigService.Config.FirstRunWizardCompleted)
                {
                    var wizard = new FirstRunWizardWindow(this);
                    OverlayDialogService.ShowModal(wizard, dismissOnBackgroundClick: false);
                }
                ApplyRestrictedModeGating();
                StartupDownloadNoticeService.ShowIfNeeded(ConfigService);
                if (_isWindowClosed) return;
                await EnsureStartupUpdateGateAsync();
                if (_isWindowClosed || UpdateCheckService.IsRequiredUpdatePending) return;
                ShowPendingAnnouncementsIfNeeded();
                await RunStartupEnvironmentChecksAsync();
                _ = ScanMinecraftFoldersInBackgroundAsync();
                ApplyLauncherOpenMemoryOptimizationIfNeeded();

                UpdateCheckService.CheckForUpdateInBackground(() => ConfigService.Config);
            };
            ContentRendered += showFirstRunOnce;
        }
        else
        {
            ApplyRestrictedModeGating();

            EventHandler? showAnnouncementsOnce = null;
            showAnnouncementsOnce = async (_, _) =>
            {
                ContentRendered -= showAnnouncementsOnce;
                StartupDownloadNoticeService.ShowIfNeeded(ConfigService);
                if (_isWindowClosed) return;
                await EnsureStartupUpdateGateAsync();
                if (_isWindowClosed || UpdateCheckService.IsRequiredUpdatePending) return;
                ShowPendingAnnouncementsIfNeeded();
                await RunStartupEnvironmentChecksAsync();
                ApplyLauncherOpenMemoryOptimizationIfNeeded();
            };
            ContentRendered += showAnnouncementsOnce;
        }
    }

    private void ApplyLauncherOpenMemoryOptimizationIfNeeded()
    {
        try
        {
            var cfg = ConfigService.Config;
            var folder = cfg.Folders.FirstOrDefault(f => f.Path == cfg.SelectedFolderPath);
            if (folder == null || string.IsNullOrWhiteSpace(cfg.SelectedVersionId)) return;

            var versionDir = Path.Combine(folder.Path, "versions", cfg.SelectedVersionId);
            var instanceSettings = InstanceConfigService.TryLoad(versionDir);

            var enabled = instanceSettings?.ResolveEnableMemoryOptimization(cfg) ?? cfg.EnableMemoryOptimization;
            var timing = instanceSettings?.ResolveMemoryOptimizationTiming(cfg) ?? cfg.MemoryOptimizationTiming;
            if (!enabled || timing != MemoryOptimizationTiming.OnLauncherOpen) return;

            var preview = MemoryOptimizerService.ResolveLaunchMemory(cfg, instanceSettings);
            if (preview.IsDynamic && !string.IsNullOrWhiteSpace(preview.Explanation))
                LauncherLogService.AppendLine("[动态内存预览] " + preview.Explanation);
        }
        catch (Exception ex)
        {
            // 这是一个"锦上添花"的自动优化，任何异常都不应该影响启动器正常打开，
            // 静默记日志即可。
            ErrorPresenter.LogFallback("启动器打开时的内存优化失败（已忽略）", ex);
        }
    }

    private void ShowPendingAnnouncementsIfNeeded()
    {
        var pending = AnnouncementService.GetPending(ConfigService.Config);
        if (pending.Count == 0) return;

        var dialog = new AnnouncementDialog(pending);

        dialog.ActionInvoked += key =>
        {
            if (key == AnnouncementService.ActionEnableSimplifiedMode)
            {
                if (!ConfigService.Config.SimplifiedModeEnabled)
                {
                    ConfigService.Config.SimplifiedModeEnabled = true;
                    ConfigService.Save();
                    ApplySimplifiedModeChanged();
                }
                ToastService.ShowSuccess(XCL2.App.Services.Loc.T("Str_Legacy_8f9fceaa55a53ee5", "简洁模式已开启，随时可以在首页胶囊按钮或「设置」页里关闭"));
            }
        };
        if (OverlayDialogService.ShowModal(dialog) == true)
        {
            AnnouncementService.MarkSeen(ConfigService.Config, pending);
            ConfigService.Save();
        }
    }

    public void ApplyRestrictedModeGating()
    {
        var restricted = ConfigService.Config.RestrictedMode;

        ReReadAgreementsButton.Visibility = restricted ? Visibility.Visible : Visibility.Collapsed;

        var gatedButtons = new[]
        {
            NavDownloadButton, NavMultiplayerButton, NavModManagerButton, NavServerManagerButton, NavWorldsButton,
            NavToolboxButton, NavBedrockButton, NavAboutHelpButton, NavAccountsButton,
            NavSettingsButton, NavLogsButton, NavExperimentalButton, NavMoreButton,
            NavPluginsButton,
        };
        foreach (var btn in gatedButtons)
        {
            btn.IsEnabled = !restricted;
        }

        // 基本模式下首页自己右上角那一排（语言/深浅色/自动循环/普通模式/访客模式）胶囊按钮
        // 也应该跟侧边栏导航按钮一样置灰——基本模式的设计目标是"只能启动游戏、选择游戏
        // 文件夹，其余功能置灰"，这几个按钮虽然不在侧边栏导航里，但同样属于"其余功能"，
        // 之前漏掉了。首页是独立 UserControl，只有当前正显示首页时才能拿到它的实例去改。
        if (MainContent?.Content is HomePage homePage)
        {
            homePage.ApplyRestrictedModeGating(restricted);
        }

        if (restricted && !ConfigService.Config.BasicAgreementAccepted)
        {
            var basicAgreement = AgreementsWindow.CreateBasicModeOnly(this);
            OverlayDialogService.ShowModal(basicAgreement, dismissOnBackgroundClick: false, dismissOnEsc: false);
        }
    }

    /// <summary>右上角「重新阅读协议并同意」：重新走一遍完整四步协议流程；用户同意后
    /// AgreementsWindow 会把 RestrictedMode 写回 false，这里据此刷新一次门控状态。</summary>
    private void ReReadAgreements_Click(object sender, RoutedEventArgs e)
    {
        var agreements = new AgreementsWindow(this);
        OverlayDialogService.ShowModal(agreements, dismissOnBackgroundClick: false, dismissOnEsc: false);
        ApplyRestrictedModeGating();
    }

    /// <summary>
    /// 把用户自定义背景图放到主窗口内容树的最底层。不要再给 Window.Background 塞 ImageBrush：
    /// Win11 的 Mica/Acrylic 是 DWM 在窗口背后合成的系统材质，Window.Background 自己又是一层
    /// WPF 背景，两者叠加时经常出现“开了毛玻璃以后图片反而不见”的效果。独立 Image 层则始终
    /// 位于标题栏/侧栏/页面卡片下面，配合 ThemeService 的半透明面板就能稳定看到图片。
    /// BitmapCacheOption.OnLoad 保证文件在读取完成后立即释放，继续避免导入同名图片时的文件锁。
    /// </summary>
    private DispatcherTimer? _animatedBackgroundTimer;
    private System.Collections.Generic.IReadOnlyList<System.Windows.Media.Imaging.BitmapFrame>? _backgroundGifFrames;
    private int _backgroundGifFrameIndex;
    private string? _backgroundMediaPath;
    private bool _backgroundPlaybackSuspended;
    private bool _backgroundGifFramesReleased;
    private bool _backgroundVideoReleased;

    private void StopAnimatedBackground()
    {
        _animatedBackgroundTimer?.Stop();
        _animatedBackgroundTimer = null;
        _backgroundGifFrames = null;
        _backgroundMediaPath = null;
        _backgroundPlaybackSuspended = false;
        _backgroundGifFramesReleased = false;
        _backgroundVideoReleased = false;
        CustomBackgroundVideoLayer.Stop();
        CustomBackgroundVideoLayer.Close();
        CustomBackgroundVideoLayer.Source = null;
        CustomBackgroundVideoLayer.Visibility = Visibility.Collapsed;
    }

    private void OnPerformancePreferencesChanged()
    {
        if (_isWindowClosed) return;
        void ApplyPreferences()
        {
            WindowChromeService.ApplyNativeTransitionPreference(this);
            ApplyBackgroundPlaybackPolicy();
        }
        if (Dispatcher.CheckAccess()) ApplyPreferences();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(ApplyPreferences));
    }

    private void ApplyBackgroundPlaybackPolicy()
    {
        if (_isWindowClosed || string.IsNullOrWhiteSpace(_backgroundMediaPath)) return;
        var extension = Path.GetExtension(_backgroundMediaPath).ToLowerInvariant();
        var isGif = extension == ".gif";
        var isVideo = extension is ".mp4" or ".wmv" or ".webm" or ".avi";
        if (!isGif && !isVideo) return;

        var noAnimationMode = AnimationSettingsService.NoAnimationModeEnabled;
        if (!noAnimationMode && IsVisible && WindowState != WindowState.Minimized)
        {
            if (!_backgroundPlaybackSuspended) return;
            var path = _backgroundMediaPath;
            _backgroundPlaybackSuspended = false;
            if (_backgroundGifFramesReleased || _backgroundVideoReleased)
            {
                // 内存模式释放了解码表面；退出后从原路径重载，不改用户保存的壁纸设置。
                if (!SetCustomBackgroundImage(path))
                    LauncherLogService.AppendLine("[背景] 退出无动画模式后重载背景失败：" + path);
            }
            else if (isGif) _animatedBackgroundTimer?.Start();
            else if (CustomBackgroundVideoLayer.Source != null)
            {
                ApplyCustomBackgroundVideoSound();
                CustomBackgroundVideoLayer.Play();
            }
            return;
        }

        _backgroundPlaybackSuspended = true;
        var memoryFirst = noAnimationMode &&
                          AnimationSettingsService.OptimizationPreference == NoAnimationOptimization.Memory;
        if (isGif)
        {
            _animatedBackgroundTimer?.Stop();
            if (memoryFirst && !_backgroundGifFramesReleased &&
                CustomBackgroundImageLayer.Source is System.Windows.Media.Imaging.BitmapSource frame)
            {
                // 复制为独立像素表面，当前帧不再通过 GifBitmapFrame 保留整个解码器和多帧列表。
                try
                {
                    var still = new System.Windows.Media.Imaging.WriteableBitmap(frame);
                    still.Freeze();
                    CustomBackgroundImageLayer.Source = still;
                    _backgroundGifFrames = null;
                    _animatedBackgroundTimer = null;
                    _backgroundGifFramesReleased = true;
                }
                catch (Exception ex)
                {
                    LauncherLogService.AppendLine("[背景] GIF 静态帧复制失败，已停止播放：" + ex.Message);
                }
            }
        }
        else
        {
            ApplyCustomBackgroundVideoSound();
            if (_backgroundVideoReleased)
            {
                if (memoryFirst) return;
                // 无动画模式内从“内存优先”切到 CPU / 全能时，重新打开暂停表面。
                // 不走 SetCustomBackgroundImage -> ApplyBackgroundPlaybackPolicy 的重入路径，
                // 也不调用 Play；模式退出后仍由上面的分支恢复正常播放。
                if (!File.Exists(_backgroundMediaPath))
                {
                    LauncherLogService.AppendLine("[背景] 恢复暂停视频失败，文件不存在：" + _backgroundMediaPath);
                    return;
                }
                try
                {
                    CustomBackgroundVideoLayer.Source = new Uri(_backgroundMediaPath, UriKind.Absolute);
                    _backgroundVideoReleased = false;
                    CustomBackgroundVideoLayer.Visibility = Visibility.Visible;
                    CustomBackgroundTintLayer.Visibility = Visibility.Visible;
                    ApplyCustomBackgroundVideoFitMode();
                    CustomBackgroundVideoLayer.Pause();
                    RefreshCustomBackgroundVisualEffect();
                }
                catch (Exception ex)
                {
                    CustomBackgroundVideoLayer.Close();
                    CustomBackgroundVideoLayer.Source = null;
                    CustomBackgroundVideoLayer.Visibility = Visibility.Collapsed;
                    CustomBackgroundTintLayer.Visibility = Visibility.Collapsed;
                    _backgroundVideoReleased = true;
                    ThemeService.SetCustomBackgroundActive(false);
                    LauncherLogService.AppendLine("[背景] 恢复暂停视频失败：" + ex.Message);
                }
                return;
            }
            CustomBackgroundVideoLayer.Pause();
            if (memoryFirst)
            {
                CustomBackgroundVideoLayer.Close();
                CustomBackgroundVideoLayer.Source = null;
                CustomBackgroundVideoLayer.Visibility = Visibility.Collapsed;
                CustomBackgroundTintLayer.Visibility = Visibility.Collapsed;
                _backgroundVideoReleased = true;
                ThemeService.SetCustomBackgroundActive(false);
            }
        }
    }

    private void CustomBackgroundVideoLayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (_isWindowClosed || AnimationSettingsService.NoAnimationModeEnabled || !IsVisible || WindowState == WindowState.Minimized)
        {
            ApplyBackgroundPlaybackPolicy();
            return;
        }
        CustomBackgroundVideoLayer.Position = TimeSpan.Zero;
        CustomBackgroundVideoLayer.Play();
    }
    private void CustomBackgroundVideoLayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        LauncherLogService.AppendLine("[视频背景] 播放失败：" + e.ErrorException?.Message);
        SetCustomBackgroundImage(null);
    }

    public bool SetCustomBackgroundImage(string? path)
    {
        if (CustomBackgroundImageLayer == null || CustomBackgroundTintLayer == null) return false;

        if (string.IsNullOrWhiteSpace(path))
        {
            StopAnimatedBackground();
            CustomBackgroundImageLayer.Source = null;
            CustomBackgroundImageLayer.Visibility = Visibility.Collapsed;
            CustomBackgroundImageLayer.Opacity = 0;
            CustomBackgroundTintLayer.Visibility = Visibility.Collapsed;
            _uiPerformancePolicy?.SetBackgroundIsStatic(false);
            ThemeService.SetCustomBackgroundActive(false);
            return true;
        }

        try
        {
            if (!File.Exists(path)) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".mp4" or ".wmv" or ".webm" or ".avi")
            {
                StopAnimatedBackground();
                _backgroundMediaPath = Path.GetFullPath(path);
                _uiPerformancePolicy?.SetBackgroundIsStatic(false);
                CustomBackgroundImageLayer.Source = null;
                CustomBackgroundImageLayer.Visibility = Visibility.Collapsed;
                CustomBackgroundVideoLayer.Source = new Uri(Path.GetFullPath(path));
                CustomBackgroundVideoLayer.Visibility = Visibility.Visible;
                CustomBackgroundTintLayer.Visibility = Visibility.Visible;
                ApplyCustomBackgroundVideoSound();
                ApplyCustomBackgroundVideoFitMode();
                RefreshCustomBackgroundVisualEffect();
                _backgroundPlaybackSuspended = true;
                ApplyBackgroundPlaybackPolicy();
                return true;
            }
            if (ext == ".gif")
            {
                // 限制 GIF 体积与帧数，避免导入动画时无限预解码耗尽内存。
                if (new FileInfo(path).Length > 30 * 1024 * 1024)
                    throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_413b92fb4d4d393b", "GIF 动图超过 30 MB，出于内存保护未启用。"));
                using var stream = File.OpenRead(path);
                var memoryStatic = AnimationSettingsService.NoAnimationModeEnabled &&
                                   AnimationSettingsService.OptimizationPreference == NoAnimationOptimization.Memory;
                var decoder = new System.Windows.Media.Imaging.GifBitmapDecoder(stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    memoryStatic ? System.Windows.Media.Imaging.BitmapCacheOption.OnDemand
                                 : System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0 || decoder.Frames.Count > 200)
                    throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_53b64e25ce1a0bd0", "GIF 动图帧数无效或超过 200 帧，请压缩后重试。"));
                if (memoryStatic)
                {
                    // 按需解码首帧并复制，避免内存优先模式启动时还预解码整套 GIF。
                    var still = new System.Windows.Media.Imaging.WriteableBitmap(decoder.Frames[0]);
                    still.Freeze();
                    StopAnimatedBackground();
                    _backgroundMediaPath = Path.GetFullPath(path);
                    _backgroundGifFramesReleased = true;
                    _backgroundPlaybackSuspended = true;
                    _uiPerformancePolicy?.SetBackgroundIsStatic(false);
                    CustomBackgroundImageLayer.Source = still;
                    CustomBackgroundImageLayer.Visibility = Visibility.Visible;
                    CustomBackgroundTintLayer.Visibility = Visibility.Visible;
                    RefreshCustomBackgroundVisualEffect();
                    return true;
                }
                var frames = decoder.Frames.ToArray();
                StopAnimatedBackground();
                _backgroundMediaPath = Path.GetFullPath(path);
                _uiPerformancePolicy?.SetBackgroundIsStatic(false);
                _backgroundGifFrames = frames;
                _backgroundGifFrameIndex = 0;
                CustomBackgroundImageLayer.Source = frames[0];
                CustomBackgroundImageLayer.Visibility = Visibility.Visible;
                CustomBackgroundTintLayer.Visibility = Visibility.Visible;
                _animatedBackgroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _animatedBackgroundTimer.Tick += (_, _) =>
                {
                    if (_isWindowClosed || AnimationSettingsService.NoAnimationModeEnabled || !IsVisible || WindowState == WindowState.Minimized)
                    {
                        ApplyBackgroundPlaybackPolicy();
                        return;
                    }
                    if (_backgroundGifFrames == null || _backgroundGifFrames.Count == 0) return;
                    _backgroundGifFrameIndex = (_backgroundGifFrameIndex + 1) % _backgroundGifFrames.Count;
                    CustomBackgroundImageLayer.Source = _backgroundGifFrames[_backgroundGifFrameIndex];
                };
                _backgroundPlaybackSuspended = true;
                ApplyBackgroundPlaybackPolicy();
                RefreshCustomBackgroundVisualEffect();
                return true;
            }
            // 这里故意回到旧版已经验证过的 UriSource 解码路径，但保留 OnLoad：
            // 上一版为了绕过 WPF 图片缓存，组合使用了 IgnoreImageCache + StreamSource。
            // BitmapImage 在这种组合下 UriSource 为 null，FinalizeCreation() 仍会尝试按 URI
            // 从 ImagingCache 移除条目，最终把 null 当 Hashtable key，抛出
            // ArgumentNullException("key")。日志里所谓“图片无法解码”其实就是该初始化
            // 参数组合触发的 WPF 内部异常，并不是 PNG/JPG/BMP 文件本身坏了。
            //
            // UriSource 是旧实现一直使用、已经验证能正常解码的路径；CacheOption=OnLoad
            // 则保证 EndInit 返回时像素已经完整读入，WPF 不会继续占用源文件。导入逻辑本身
            // 又使用唯一文件名，所以无需 IgnoreImageCache，也不存在同路径缓存旧图的问题。
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            image.EndInit();
            image.Freeze();

            StopAnimatedBackground();
            _backgroundMediaPath = Path.GetFullPath(path);
            _uiPerformancePolicy?.SetBackgroundIsStatic(true);
            CustomBackgroundImageLayer.Source = image;
            CustomBackgroundImageLayer.Visibility = Visibility.Visible;
            CustomBackgroundTintLayer.Visibility = Visibility.Visible;
            RefreshCustomBackgroundVisualEffect();
            return true;
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogTechnicalDetail($"应用自定义背景图片失败：{ex}");
            return false;
        }
    }

    private void ApplyBrightnessOverlay(Brush brush, double opacity)
    {
        BrightnessOverlay.Background = brush;
        BrightnessOverlay.Opacity = opacity;
    }

    public void RefreshCustomBackgroundVisualEffect()
        => ApplyCustomBackgroundFrost(ConfigService.Config.CustomBackgroundFrostPercent);

    /// <summary>
    /// 视频壁纸的静音/有声开关：跟磨砂度一样，「设置」页勾选后立即生效、不用重启，
    /// 也在每次重新设置视频壁纸(SetCustomBackgroundImage)时统一走这里，只有一处真相来源。
    /// 没有视频壁纸在播放时调用也是安全的，CustomBackgroundVideoLayer 一直存在只是没有 Source。
    /// </summary>
    public void ApplyCustomBackgroundVideoSound()
    {
        if (CustomBackgroundVideoLayer == null) return;
        var soundEnabled = ConfigService.Config.CustomBackgroundVideoSoundEnabled &&
                           !AnimationSettingsService.NoAnimationModeEnabled && IsVisible && WindowState != WindowState.Minimized;
        CustomBackgroundVideoLayer.IsMuted = !soundEnabled;
        CustomBackgroundVideoLayer.Volume = soundEnabled ? 1.0 : 0.0;
    }

    public void ApplyCustomBackgroundVideoFitMode()
    {
        if (CustomBackgroundVideoLayer == null) return;
        CustomBackgroundVideoLayer.Stretch = ConfigService.Config.CustomBackgroundVideoFitMode switch
        {
            VideoBackgroundFitMode.Fill => Stretch.Fill,
            VideoBackgroundFitMode.Fit => Stretch.Uniform,
            _ => Stretch.UniformToFill
        };
    }

    /// <summary>设置页拖动磨砂度时的实时预览入口；不写配置，保存逻辑仍由 SettingsPage 统一处理。</summary>
    public void PreviewCustomBackgroundFrost(int frostPercent)
        => ApplyCustomBackgroundFrost(frostPercent);

    private void ApplyCustomBackgroundFrost(int frostPercent)
    {
        if ((CustomBackgroundImageLayer?.Source == null && CustomBackgroundVideoLayer?.Source == null) || CustomBackgroundTintLayer == null) return;

        var lowPerformance = ConfigService.Config.LowPerformanceMode;
        var percent = Math.Clamp(frostPercent, 0, 100);
        var t = Math.Max(0, percent - 25) / 75.0; // 0 = 基本透明，1 = 全磨砂

        // 25%：几乎不糊、图片接近原始亮度、只保留很淡的主题色蒙层。
        // 100%：明显磨砂、背景被压低并增加主题色蒙层，文字/卡片可读性更稳定。
        if (CustomBackgroundImageLayer != null)
        {
            var radius = lowPerformance || percent == 0 ? 0 : percent <= 25 ? percent * .08 : Lerp(2, 34, t);
            if (radius == 0) CustomBackgroundImageLayer.Effect = null;
            else if (CustomBackgroundImageLayer.Effect is System.Windows.Media.Effects.BlurEffect blur) blur.Radius = radius;
            else CustomBackgroundImageLayer.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = radius };
        }
        if (CustomBackgroundImageLayer != null)
            CustomBackgroundImageLayer.Opacity = Lerp(0.98, 0.76, t);
        CustomBackgroundVideoLayer.Opacity = Lerp(0.98, 0.76, t);
        CustomBackgroundTintLayer.Opacity = Lerp(0.04, 0.30, t);

        // 自定义背景存在时始终让上层主题面板具备一定透感。磨砂度越高，面板越“实”，
        // 从 52% 逐步提高到 82%；25% 时接近通透玻璃，100% 时接近完整磨砂玻璃。
        var panelCap = (int)Math.Round(Lerp(52, 82, t));
        ThemeService.SetCustomBackgroundActive(true, panelCap);
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;

    /// <summary>
    /// 根据 cfg.GuestModeEnabled 的当前值，同步 ConfigService.GuestAccount：
    /// 开启时如果还没有本次会话的临时账户，就生成一个；关闭时清空(GetSelectedAccount 会
    /// 自动回退到真实保存的账户列表)。构造函数里调用一次处理"启动时就是开启状态"，
    /// SettingsPage 保存设置时状态变化了也会调用一次，两处共享这一份逻辑不重复实现。
    /// 调用后会自动刷新侧边栏显示，让账户变化立即反映在界面上。
    /// </summary>
    public void RefreshGuestModeState()
    {
        if (ConfigService.Config.GuestModeEnabled)
        {
            ConfigService.GuestAccount ??= _guestModeService.CreateGuestAccount();
        }
        else
        {
            ConfigService.GuestAccount = null;
        }

        // 访客模式开关变化本身不再影响配色：配色完全以用户当前的色系(cfg.UiSkin)+
        // 明暗(cfg.IsDarkMode)选择为准，访客模式只负责临时账户的创建/清空，两者完全解耦。
        // 这里仍然调一次 ApplyForCurrentState 是为了保证"设置项保存后一秒内必须刷新界面"
        // 该约定——访客模式开关本身也是一种设置项变化，调用方（SettingsPage/HomePage）
        // 保存完 GuestModeEnabled 后立刻调该方法，顺带把当前配色重新应用一次、
        // 触发全窗口刷新，不需要用户切页/重启才能看到访客模式开关本身的即时反馈。
        ThemeService.ApplyForCurrentState(ConfigService.Config.GuestModeEnabled, ConfigService.Config.UiSkin, ConfigService.Config.IsDarkMode, ConfigService.Config.CustomAccentColor);

        RefreshSidebar();
    }

    /// <summary>
    /// 内存不足先进入角标，只有用户主动查看时才打开原有的进程选择界面。
    /// 内存紧张也可能不是游戏导致（可能是下载/解压占用，或者纯粹是用户其它程序占用的），此时弹一个"没有
    /// 可关闭游戏进程"的提示意义不大，直接跳过，避免无谓打扰。
    /// </summary>
    private async void ShowMemoryWarning(MemoryWatchdogService.LowMemoryEventArgs args)
    {
        if (_activeMemoryWarningWindow != null || _memoryWarningPending || _isWindowClosed) return;
        _memoryWarningPending = true;
        try
        {
            // 必须先发现外部实例，再判断有无可关闭的游戏。
            await ProcessManager.RefreshAsync();
            if (_isWindowClosed || _activeMemoryWarningWindow != null || ProcessManager.Running.Count == 0) return;
            ReminderCenterService.Publish("low-memory", XCL2.App.Services.Loc.T("Str_Legacy_2733a7cd47580f66", "系统可用内存偏低"),
                XCL2.App.Services.Loc.F("Str_Legacy_e2022f34a9266a00", "检测时可用 {0:N0} MB / 总共 {1:N0} MB。可以查看游戏占用后自行决定是否关闭游戏。", (args.AvailPhysMb), (args.TotalPhysMb)),
                XCL2.App.Services.Loc.T("Str_Legacy_1f7163d5ba8275b2", "查看当前内存"), async () =>
                {
                    if (_isWindowClosed || _activeMemoryWarningWindow != null) return;
                    await ProcessManager.RefreshAsync();
                    var memory = MemoryOptimizerService.ReadPhysicalMemory();
                    if (_isWindowClosed || _activeMemoryWarningWindow != null || memory == null || memory.TotalMb == 0) return;
                    var load = (uint)Math.Clamp(100d * (1 - (double)memory.AvailableMb / memory.TotalMb), 0, 100);
                    if (load < 100 - _memoryWatchdog.LowMemoryThresholdPercent && memory.AvailableMb > (ulong)_memoryWatchdog.LowMemoryThresholdMb)
                    { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_f967378b2841f474", "当前可用内存已恢复，无需根据旧提醒关闭游戏。")); return; }
                    if (ProcessManager.Running.Count == 0) { ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_77a366992b748b2b", "目前没有可管理的游戏进程。")); return; }
                    _activeMemoryWarningWindow = new MemoryWarningWindow(ProcessManager, _memoryWatchdog,
                        new MemoryWatchdogService.LowMemoryEventArgs(memory.AvailableMb, memory.TotalMb, load));
                    _activeMemoryWarningWindow.OverlayClosed += (_, _) => _activeMemoryWarningWindow = null;
                    _activeMemoryWarningWindow.Show();
                }, kind: ToastService.ToastKind.Warning);
        }
        finally { _memoryWarningPending = false; }
    }

    private void OnConfigSaved()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(OnConfigSaved));
            return;
        }
        ApplyNetworkDebugPreference();
        RefreshTitleBarAppearance();
        ForcedTopmostService.Refresh();
        var enabled = ConfigService.Config.TouchModeEnabled;
        if (_lastSavedTouchModeEnabled && !enabled) TouchOverlayService.CloseAll();
        _lastSavedTouchModeEnabled = enabled;
    }

    public void RefreshSidebar()
    {
        try
        {
            var acc = ConfigService.GetSelectedAccount();
            CurrentAccountText.Text = acc == null ? Loc.T("Str_Launch_NoAccount", "未选择账户") : Loc.F("Str_Status_CurrentAccount", "当前账户：{0}", acc.DisplayLabel);
            CurrentVersionText.Text = string.IsNullOrEmpty(ConfigService.Config.SelectedVersionId)
                ? Loc.T("Str_Launch_NoVersion", "未选择版本")
                : Loc.F("Str_Status_CurrentVersion", "当前版本：{0}", ConfigService.Config.SelectedVersionId);
            CurrentAccountText.ToolTip = acc?.DisplayLabel ?? Loc.T("Str_Launch_NoAccount", "未选择账户");
            CurrentVersionText.ToolTip = ConfigService.Config.SelectedVersionId ?? Loc.T("Str_Launch_NoVersion", "未选择版本");
        }
        catch
        {
            // 配置异常不应阻塞主页显示，回退为默认文案
            CurrentAccountText.Text = Loc.T("Str_Launch_NoAccount", "未选择账户");
            CurrentVersionText.Text = Loc.T("Str_Launch_NoVersion", "未选择版本");
        }

        // 收起态下横向空间极窄，"当前账户: xxx"这种完整文案必然放不下，需要再跑一遍
        // 收起态专用的缩写逻辑。放在 try/catch 外面：上面已经把 CurrentAccountText/
        // CurrentVersionText.Text 兜底成了确定的字符串，这里只是在此基础上做展示层的截断，
        // 不会再抛异常。
        RefreshAccountVersionSidebarText();
    }

    private void RefreshAccountVersionSidebarText()
    {
        if (!_sidebarCollapsed)
        {
            // 展开态：RefreshSidebar 已经把完整文案写进去了，这里不用做任何事。
            return;
        }

        try
        {
            var acc = ConfigService.GetSelectedAccount();
            if (acc == null)
            {
                CurrentAccountText.Text = "-";
            }
            else
            {
                var name = acc.DisplayLabel ?? "";
                CurrentAccountText.Text = name.Length <= 2 ? name : name[..2].ToLowerInvariant() + "...";
            }

            var versionId = ConfigService.Config.SelectedVersionId;
            if (string.IsNullOrEmpty(versionId))
            {
                CurrentVersionText.Text = "-";
            }
            else
            {
                // 只保留能认出来的版本号部分（"26.2服务器" → "26.2"），认不出来就取前 4 个字符。
                var shortVer = VersionInfoResolver.ExtractAnyVersion(versionId)
                               ?? (versionId.Length <= 4 ? versionId : versionId[..4] + "…");
                CurrentVersionText.Text = shortVer;
            }
        }
        catch
        {
            CurrentAccountText.Text = "-";
            CurrentVersionText.Text = "-";
        }

        // 收起态下这两行也应该居中显示（跟图标居中的导航按钮保持一致的视觉重心），
        // 而不是继续贴在左边。
        CurrentAccountText.TextAlignment = TextAlignment.Center;
        CurrentVersionText.TextAlignment = TextAlignment.Center;

        // 关掉自动换行 + 打开省略号截断，双保险：即使上面的缩写逻辑漏了某种情况，
        // 也只会显示成"26.2…"，绝不会再出现逐字竖排。
        CurrentAccountText.TextWrapping = TextWrapping.NoWrap;
        CurrentVersionText.TextWrapping = TextWrapping.NoWrap;
        CurrentAccountText.TextTrimming = TextTrimming.CharacterEllipsis;
        CurrentVersionText.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    private async Task ScanMinecraftFoldersInBackgroundAsync()
    {
        try
        {
            var candidates = await Task.Run(MinecraftFolderScanService.ScanCandidates);
            if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
            var newlyAdded = MinecraftFolderScanService.RegisterCandidates(ConfigService.Config, candidates);
            if (newlyAdded.Count == 0) return;

            ConfigService.Save();
            RefreshSidebar();

            var names = string.Join("\n", newlyAdded.Select(f => $"• {f.Name}  ({f.Path})"));

            await MessageBoxDialog.ShowInfoAsync(
                XCL2.App.Services.Loc.F("Str_Legacy_f82823cafba240e2", "启动时自动发现了 {0} 个新的 .minecraft 文件夹，已加入「版本选择」页的文件夹列表：\n\n{1}", (newlyAdded.Count), (names)),
                XCL2.App.Services.Loc.T("Str_Legacy_6fb8c386fe38a102", "自动发现新文件夹"));
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(App.DataDir, "logs", "crash.log"),
                $"[{DateTime.Now}] [自动扫描.minecraft文件夹失败] {ex}\n\n"); }
            catch { /* 连日志都写不进去就彻底放弃，不影响启动器正常使用 */ }
        }
    }

    private Task<List<JavaCandidate>>? _startupJavaScan;

    private Task<List<JavaCandidate>> GetStartupJavaScan()
    {
        if (_startupJavaScan != null) return _startupJavaScan;
        var registered = ConfigService.Config.InstalledJavas.Select(entry => entry.JavawPath)
            .Append(ConfigService.Config.JavaPath ?? "").Append(JavaEnvironmentPaths.ResolveCommandLinePath(App.StartupArgs.JavaPathOverride) ?? "").ToArray();
        return _startupJavaScan = Task.Run(async () =>
        {
            var service = new JavaService();
            var quick = await service.QuickDetectJavaAsync(default, registered).ConfigureAwait(false);
            var seen = quick.Select(item => JavaEnvironmentPaths.RuntimeKey(item.JavawPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var common = await service.ScanCommonJavaLocationsAsync(alreadyScanned: seen).ConfigureAwait(false);
            quick.AddRange(common);
            return quick;
        });
    }

    private async Task ScanJavaInBackgroundAsync()
    {
        try
        {
            var merged = await GetStartupJavaScan();
            if (merged.Count == 0) return;

            var cfg = ConfigService.Config;
            var existingPaths = new HashSet<string>(
                cfg.InstalledJavas.Select(j => JavaEnvironmentPaths.RuntimeKey(j.JavawPath)), StringComparer.OrdinalIgnoreCase);

            var refreshed = JavaRegistrationRefreshPolicy.RefreshExisting(cfg.InstalledJavas,
                merged.Select(candidate => (candidate.JavawPath, candidate.Version)), File.Exists);
            var added = 0;
            foreach (var candidate in merged)
            {
                if (existingPaths.Contains(JavaEnvironmentPaths.RuntimeKey(candidate.JavawPath))) continue;

                int? major = candidate.Version != null
                    ? JavaVersionOutputPolicy.ParseMajorValue(candidate.Version)
                    : null;
                ConfigService.RegisterJava(candidate.JavawPath, major, "Detected");
                existingPaths.Add(JavaEnvironmentPaths.RuntimeKey(candidate.JavawPath));
                added++;
            }

            if (added == 0 && refreshed == 0) return;

            ConfigService.Save();

            if (MainContent.Content is SettingsPage settingsPage)
                settingsPage.RefreshJavaListPublic();
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(App.DataDir, "logs", "crash.log"),
                $"[{DateTime.Now}] [自动扫描Java失败] {ex}\n\n"); }
            catch { /* 连日志都写不进去就彻底放弃，不影响启动器正常使用 */ }
        }
    }

    /// <summary>
    /// 统一的右侧内容区切换入口：所有导航（左侧栏点击、其他页面/窗口调用的 NavigateToXxx）
    /// 都应该通过这里赋值，而不是直接写 MainContent.Content = ...，这样淡入过渡动画
    /// 才能对所有切页场景统一生效。cfg.EnablePageAnimations 关闭时直接退回原来的
    /// "瞬间替换"，不跑任何动画、不产生任何额外开销。
    /// </summary>
    private bool TryLeaveMainContent(object? page)
    {

        if (MainContent.Content is SettingsPage leavingSettingsPage
            && !ReferenceEquals(page, leavingSettingsPage))
        {
            // 用户可能刚改完抽屉/滑块就立刻点导航，此时 400ms dirty 防抖还没有 Tick。
            // 先同步结算一次，避免最后一次修改因为“来不及进入 HasUnsavedChanges”而静默丢失。
            // 自动保存模式仍保留“回退”操作卡，切到其它页面后也能撤销最近一次自动保存。
            leavingSettingsPage.FlushPendingEditsForLeave(preserveAutoSaveRollbackPrompt: true);
            if (leavingSettingsPage.HasUnsavedChanges)
            {
                var choice = MessageBoxDialog.ShowThreeChoice(
                    XCL2.App.Services.Loc.T("Str_Legacy_0180e1d80bef1c57", "设置页还有未保存的改动，离开前要怎么处理这些改动？"),
                    XCL2.App.Services.Loc.T("Str_Legacy_ebbd3305ceec311e", "有未保存的设置"),
                    XCL2.App.Services.Loc.T("Str_Legacy_478e3226abd8292e", "重新编辑"), XCL2.App.Services.Loc.T("Str_Legacy_fe17a5615a9c651a", "放弃改动"), XCL2.App.Services.Loc.T("Str_Ui_Save_Settings", "保存设置"));
                switch (choice)
                {
                    case XclMessageResult.Cancel: // 重新编辑：取消这次切页，留在设置页
                        leavingSettingsPage.ShowPendingEditPromptIfNeeded();
                        return false;
                    case XclMessageResult.No: // 放弃改动
                        leavingSettingsPage.DiscardUnsavedChangesWithoutNavigating();
                        break;
                    case XclMessageResult.Yes: // 保存设置
                        leavingSettingsPage.SaveNow();
                        if (leavingSettingsPage.HasUnsavedChanges)
                        {
                            leavingSettingsPage.ShowPendingEditPromptIfNeeded();
                            return false;
                        }
                        break;
                }
            }
        }

        return true;
    }

    private void CancelPageNavigation()
    {
        _pageNavigationGeneration++;
        _pageNavigationCancellation?.Cancel();
        _pageNavigationCancellation?.Dispose();
        _pageNavigationCancellation = null;
        UiAnimationHelper.Reset(MainContent, MainContentTransform, MainContentScaleTransform);
    }

    private void HidePageLoading()
    {
        PageLoadingOverlay.Visibility = Visibility.Collapsed;
        PageLoadingOverlay.Content = null;
        MainContent.IsHitTestVisible = true;
    }

    private void SetMainContent(object page)
    {
        if (ReferenceEquals(MainContent.Content, page) || !TryLeaveMainContent(page)) return;
        CancelPageNavigation();
        HidePageLoading();
        Views.ProgressDialog.CloseAll();
        _activePluginPage = null;
        UiAnimationHelper.PrepareEntrance(MainContent);
        MainContent.Content = page;
        UiAnimationHelper.StartPreparedEntrance(MainContent);
    }

    // Both visual modes use the complete, interactive launcher pages.
    private void ShowHome() => NavigateLazy(() => new HomePage(this));

    // Compatibility entrypoints: switch visuals without restarting running work.
    public bool RequestPreviewModeRestart() => OpenWinUiPreview();
    public bool RequestExitPreviewModeRestart() => SetPreviewVisualMode(false);

    /// <summary>
    /// 「自动循环」核心逻辑：如果 cfg.AutoThemeCycleEnabled 关闭，什么都不做——完全交给
    /// 用户手动控制。开启时，按当前系统时间判断现在应该是哪个模式(浅色区间 = 从
    /// AutoThemeLightStartHour 到 AutoThemeDarkStartHour 之前；深色区间 = 从
    /// AutoThemeDarkStartHour 到次日 AutoThemeLightStartHour 之前，正确处理"深色区间跨过
    /// 午夜"的情况)，只有该判断结果对应的"时间段标识"跟上次已经应用过的不一样时才真正
    /// 切换配置+重新应用配色——这保证了"手动优先"：用户在同一个时间段内手动点了「模式设置」
    /// 临时覆盖后，这里不会每分钟都把它纠正回去，只有真正跨入下一个新的时间段才会重新接管。
    ///
    /// 由三处触发：(1) MainWindow 构造函数里启动时立即校验一次；(2) _autoThemeCycleTimer
    /// 每分钟 Tick 一次；(3) 用户在首页刚打开「自动循环」开关，或在设置页刚改了两个切换
    /// 时间点之后，立即调用一次，保证"设置项保存后一秒内必须看到界面刷新"。
    /// </summary>
    public void ReevaluateAutoThemeCycle()
    {
        var cfg = ConfigService.Config;
        if (!cfg.AutoThemeCycleEnabled || cfg.FollowSystemTheme) return; // 「跟随系统」开启时由它独占接管，见 ReevaluateFollowSystemTheme

        var lightStart = Math.Clamp(cfg.AutoThemeLightStartHour, 0, 23);
        var darkStart = Math.Clamp(cfg.AutoThemeDarkStartHour, 0, 23);
        var nowHour = DateTime.Now.Hour;

        // 判断当前小时落在"浅色区间"还是"深色区间"，同时记录该区间的标识（用区间自己的
        // 起始小时当标识即可，浅色区间标识 = lightStart，深色区间标识 = darkStart）。
        // 区间可能跨越午夜（比如深色 19 点开始、浅色 8 点开始，19~23 和 0~7 都属于深色区间），
        // 所以不能简单判断 nowHour >= darkStart，要分 lightStart < darkStart（同一天内浅->深）
        // 和 lightStart >= darkStart（异常配置，两者相等或反过来）两种情况处理。
        bool isLightNow;
        if (lightStart == darkStart)
        {
            // 两个时间点设成一样：没有意义的配置，兜底为"始终浅色"，不让用户看到自动循环
            // 在这种边界情况下抛异常或者死循环判断。
            isLightNow = true;
        }
        else if (lightStart < darkStart)
        {
            // 正常情况：比如浅色 8 点、深色 19 点，[8,19) 是浅色，其余(含跨午夜)是深色。
            isLightNow = nowHour >= lightStart && nowHour < darkStart;
        }
        else
        {
            // 反过来的配置：比如浅色 22 点、深色 6 点，[22,24)+[0,6) 是浅色，[6,22) 是深色。
            isLightNow = nowHour >= lightStart || nowHour < darkStart;
        }

        var targetSlotId = isLightNow ? lightStart : -(darkStart + 1); // 用负数区分深色区间标识，避免跟浅色标识撞在同一个数值上（0 点开始的浅色 vs 0 点开始的深色）
        if (cfg.AutoThemeLastAppliedSlotStartHour == targetSlotId) return; // 同一个时间段内已经应用过，遵守"手动优先"，不重复纠正

        cfg.AutoThemeLastAppliedSlotStartHour = targetSlotId;
        cfg.IsDarkMode = !isLightNow;
        ConfigService.Save();

        ThemeService.ApplyForCurrentState(cfg.GuestModeEnabled, cfg.UiSkin, cfg.IsDarkMode, cfg.CustomAccentColor);

        if (MainContent?.Content is HomePage homePage)
        {
            homePage.RefreshThemeToggles();
        }
    }

    /// <summary>
    /// 「背景图片 / 配色色系」每日轮换的复查入口。跟 ReevaluateAutoThemeCycle 一样，
    /// 由三处触发：(1) 构造函数里启动时先解析一次（那次直接内联在首帧之前，不走这里）；
    /// (2) _autoThemeCycleTimer 每秒 Tick；(3) 设置页保存/改了候选池之后立即调用一次。
    ///
    /// 每秒跑一次的开销可以忽略：AppearanceRotationService 内部绝大多数时候走的是
    /// "候选池没变、日期没变，直接返回 false"这条快速路径，真正重新套主题/换背景的分支
    /// 一天最多命中一次。之所以要有定时器而不是只在启动时解析一次，是因为用户完全可能
    /// 把启动器挂着过夜——跨过零点之后界面应该自己换成新一天的那一套，而不是非得重启一次。
    /// </summary>
    public void ReevaluateAppearanceRotation()
    {
        var cfg = ConfigService.Config;

        var skinChanged = AppearanceRotationService.ResolveSkin(cfg, out var skin);
        var bgChanged = AppearanceRotationService.ResolveBackground(cfg, out var bgPath);
        if (!skinChanged && !bgChanged) return;

        ConfigService.Save();

        if (skinChanged)
        {
            ThemeService.ApplyForCurrentState(cfg.GuestModeEnabled, skin, cfg.IsDarkMode, cfg.CustomAccentColor);
            if (MainContent?.Content is HomePage homePage) homePage.RefreshThemeToggles();
        }

        if (bgChanged)
        {
            if (!SetCustomBackgroundImage(bgPath)) SetCustomBackgroundImage(null);
        }
    }

    /// <summary>Microsoft.Win32.SystemEvents.UserPreferenceChanged 的回调：事件本身不区分
    /// 具体是哪一类系统偏好变了（背景、强调色、主题模式……都会触发一次 Category=General），
    /// 直接复用 ReevaluateFollowSystemTheme 内部"跟上次应用的系统深浅色状态比对，没变就
    /// 快速返回"的判断即可，不需要在这里单独过滤事件类别。回调可能不在 UI 线程上，
    /// 切回 Dispatcher 再处理，避免跨线程操作 UI 抛异常。</summary>
    private void OnSystemUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        Dispatcher.Invoke(ReevaluateFollowSystemTheme);
    }

    public void ReevaluateFollowSystemTheme()
    {
        var cfg = ConfigService.Config;
        if (!cfg.FollowSystemTheme) return;

        // 不支持/注册表缺失/权限失败不代表浅色；保留用户当前主题。
        if (!ThemeService.TryGetSystemIsDarkMode(out var systemIsDark)) return;
        if (cfg.IsDarkMode == systemIsDark) return; // 已经跟系统一致，不重复应用

        cfg.IsDarkMode = systemIsDark;
        ConfigService.Save();

        ThemeService.ApplyForCurrentState(cfg.GuestModeEnabled, cfg.UiSkin, cfg.IsDarkMode, cfg.CustomAccentColor);

        if (MainContent?.Content is HomePage homePage)
        {
            homePage.RefreshThemeToggles();
        }
    }

    /// <summary>
    /// 主导航统一流程：短退场（空宿主用加载提示）→ 创建轻量 UI → 挂载并解锁 → 首布局与入场。
    /// 页面数据 IO 由各页面的异步加载处理；Dispatcher 优先级从不被当作工作线程。
    /// </summary>
    private void NavigateLazy(Func<UIElement> factory, Action<UIElement>? onLoaded = null, string? safeCacheKey = null)
    {
        if (_isWindowClosed || !TryLeaveMainContent(null)) return;
        CancelPageNavigation();
        Views.ProgressDialog.CloseAll();
        _activePluginPage = null;
        var cancellation = new CancellationTokenSource();
        _pageNavigationCancellation = cancellation;
        var generation = _pageNavigationGeneration;
        UIElement? cachedPage = null;
        _uiPerformancePolicy?.TryGetPage(safeCacheKey, out cachedPage);
        // Keep the outgoing page for a short exit instead of flashing a full-page
        // spinner on every navigation. The loading layer is only needed on a cold host.
        HidePageLoading();
        MainContent.IsHitTestVisible = false;
        if (MainContent.Content == null && cachedPage == null)
        {
            PageLoadingOverlay.Content = LoadingPlaceholderFactory.Create();
            PageLoadingOverlay.Visibility = Visibility.Visible;
        }
        _currentPageLoad = NavigatePageAsync(factory, onLoaded, safeCacheKey, cachedPage, generation, cancellation);
    }

    private async Task NavigatePageAsync(Func<UIElement> factory, Action<UIElement>? onLoaded,
        string? safeCacheKey, UIElement? cachedPage, int generation, CancellationTokenSource cancellation)
    {
        bool IsCurrent() => !_isWindowClosed && !cancellation.IsCancellationRequested
            && generation == _pageNavigationGeneration;
        try
        {
            if (MainContent.Content != null)
                await UiAnimationHelper.PageExitAsync(MainContent, cancellation.Token);
            else if (cachedPage == null)
                await UiRenderScheduler.AfterRenderAsync(PageLoadingOverlay, cancellation.Token);
            if (!IsCurrent()) return;
            // WPF 控件只能在 UI 线程构造。耗时磁盘/网络扫描已从页面构造移到异步数据流程。
            var page = cachedPage ?? factory();
            if (!IsCurrent()) return;
            UiAnimationHelper.PrepareEntrance(MainContent);
            MainContent.Content = page;
            // Interaction belongs to navigation, not to the animation's Completed event
            // (nor to Loaded handlers which may already be fetching network catalogs).
            HidePageLoading();
            if (!AnimationSettingsService.IsEnabled(AnimationKind.Page))
                await UiRenderScheduler.AfterRenderAsync(MainContent, cancellation.Token);
            if (!IsCurrent()) return;
            await UiAnimationHelper.StartPreparedEntranceAsync(MainContent,
                () => { if (IsCurrent()) HidePageLoading(); }, cancellation.Token);
            if (!IsCurrent() || !ReferenceEquals(MainContent.Content, page)) return;
            HidePageLoading();
            _uiPerformancePolicy?.RememberPage(safeCacheKey, page);
            // 真正完成 Loaded/首布局及入场之后再调用，避免搜索/参数绑定挤占动画首帧。
            onLoaded?.Invoke(page);
        }
        catch (OperationCanceledException) when (!IsCurrent()) { }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            UiAnimationHelper.Reset(MainContent);
            MainContent.Content = null;
            LauncherLogService.AppendLine("[页面加载] " + ex);
            var message = new TextBlock
            {
                Text = XCL2.App.Services.Loc.T("Str_Legacy_e617c2b0151756a3", "页面加载失败，请重试。"), FontSize = 14,
                TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center
            };
            message.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var retry = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_edf58c870950802a", "重新加载"), Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(18, 7, 18, 7) };
            retry.Click += (_, _) => NavigateLazy(factory, onLoaded, safeCacheKey);
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(message);
            content.Children.Add(retry);
            PageLoadingOverlay.Content = content;
            PageLoadingOverlay.Visibility = Visibility.Visible;
        }
        finally
        {
            if (ReferenceEquals(_pageNavigationCancellation, cancellation))
            {
                MainContent.IsHitTestVisible = true;
                _pageNavigationCancellation = null;
                cancellation.Dispose();
            }
        }
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => ShowHome();

    /// <summary>供其他页面/搜索框调用的公开导航方法，跳转到首页。</summary>
    public void NavigateToHome() => ShowHome();

    /// <summary>
    /// 首页顶部搜索框的索引来源：每一项对应左侧导航栏一个入口，Title 是搜索结果里显示的
    /// 名字，Keywords 是额外可以匹配到的关键词（不在结果里显示，只参与筛选，比如给
    /// "服务端管理"加上"开服"这种口语化说法），Navigate 复用各个页面早就有的公开
    /// NavigateToXxx() 方法——没有为了搜索另起一套跳转逻辑，跟侧边栏按钮点击走的是
    /// 完全同一条路径，不会出现"搜索跳过去的页面状态跟直接点导航栏不一样"的不一致。
    /// 「实验性功能」是弹窗不是页面，Navigate 直接弹窗；该搜索框本身只服务于
    /// "导航到应用内的所有页面"，弹窗类入口顺带收进来方便一起搜，不强制要求它是页面。
    /// </summary>
    public IReadOnlyList<(string Title, string Keywords)> GetHomeSearchEntries() => HomeSearchIndex.Select(e => (e.Title, e.Keywords)).ToList();

    public void NavigateByHomeSearchTitle(string title)
    {
        var entry = HomeSearchIndex.FirstOrDefault(e => e.Title == title);
        entry.Navigate?.Invoke();
    }

    public void ForceReshowAgreementsForGuestMode()
    {
        var agreements = new AgreementsWindow(this);
        OverlayDialogService.ShowModal(agreements, dismissOnBackgroundClick: false, dismissOnEsc: false);
    }

    public bool RequestGuestModeRestart()
    {
        try
        {
            // 磁盘上永远先明确保存为普通模式；新进程是否为访客只由一次性的隐藏参数决定。
            ConfigService.Config.GuestModeEnabled = false;
            ConfigService.Save();

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_e2ccb3af2a59a34a", "无法确定启动器程序路径，因此暂时不能重启进入访客模式。"), XCL2.App.Services.Loc.T("Str_Home_Toggle_GuestMode", "访客模式"));
                return false;
            }

            var psi = LauncherRestartCommand.Create(exe,
                System.Reflection.Assembly.GetEntryAssembly()?.Location, AppContext.BaseDirectory,
                guestSession: true, Environment.ProcessId);
            using var restarted = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("Str_Launch_GuestProcessFailed", "无法创建访客模式启动器进程。"));
            Application.Current.Shutdown();
            return true;
        }
        catch (Exception ex)
        {
            LauncherLogService.AppendLine($"[访客模式] 重启失败：{ex}");
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_f88f1f3da525cc9b", "访客模式需要重启启动器，但重启失败：{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Home_Toggle_GuestMode", "访客模式"));
            return false;
        }
    }

    public void EnterGuestModeFromCommandLine()
    {
        // 这里只消费隐藏的 --guest-session。ConfigService.Load 每次启动都先把访客状态清为 false，
        // 因此这次开启只存在于当前进程内；用户下次普通双击启动时没有该参数，就自动回普通模式。
        var cfg = ConfigService.Config;
        cfg.GuestModeEnabled = true;
        RefreshGuestModeState();
        ForceReshowAgreementsForGuestMode();
        RefreshSidebar();
    }

    /// <summary>
    /// 执行命令行参数（-r / -gui / --d / -l）对应的动作，见 CommandLineService 的参数说明。
    /// 只在首帧渲染完成、且不需要走协议/新手引导流程时才会被调用一次（见构造函数里的
    /// ContentRendered 订阅）。三类动作互斥（分别对应 -r / -gui / --d 三种命令行用法，
    /// 正常情况下用户一次只会传其中一种），这里按 LaunchGame → GuiPage → OpenDownload
    /// 的顺序判断，命中一个就返回，不叠加执行。
    /// </summary>
    public void ApplyStartupArgs(CommandLineService.ParsedArgs args)
    {
        if (UpdateCheckService.IsRequiredUpdatePending) return;
        try
        {
            if (args.ShowDebugPanel) SetDebugPanelVisible(true);
            if (args.ListInstances || args.ListAccounts) { _ = ExecuteStructuredStartupAsync(args); return; }
            // 更新完成自动重启回来的这一次：弹一次"这次更新了什么"，跟下面 EnterGuestMode/
            // LaunchGame 等命令行动作互不冲突，所以不 return，走完继续往下判断其它参数。
            if (args.JustUpdated && ConfigService.Config.ShowUpdateChangelogPopup)
            {
                new UpdateChangelogPopup(this).Show();
            }

            if (args.EnterGuestMode)
            {
                EnterGuestModeFromCommandLine();
                return;
            }

            if (args.LaunchGame)
            {
                _ = ExecuteStructuredStartupAsync(args);
                return;
            }

            if (!string.IsNullOrWhiteSpace(args.GuiPage))
            {
                if (args.GuiPage == "性能悬浮窗") OpenPerformanceOverlaySettings();
                else ApplyStartupGuiNavigation(args.GuiPage);
                return;
            }

            if (args.OpenDownload)
            {
                NavigateToDownloadCenterWithVersion(args.DownloadVersion, args.DownloadLoader);
                return;
            }

            if (args.StartedByAutoStart)
                ApplyAutoStartWindowBehavior();
        }
        catch (Exception ex)
        {
            // 命令行参数处理失败（账户/实例名写错了、页面名对不上之类）不应该让整个启动器
            // 崩溃退出——用户手边至少还有一个能正常操作的主界面，比直接闪退好得多。
            LauncherLogService.AppendLine($"[命令行参数] 处理失败: {ex}");
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_63a3647f9cf65364", "命令行参数处理失败：{0}", (ex.Message)));
        }
    }

    private void ApplyAutoStartWindowBehavior()
    {
        switch (ConfigService.Config.AutoStartBehavior)
        {
            case AutoStartLaunchBehavior.Minimize:
                MinimizeWithAnimation();
                break;
            case AutoStartLaunchBehavior.MinimizeToTray:
                MinimizeToTray();
                break;
            default:
                ++_trayTransitionGeneration;
                UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
                WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowRestore);
                Show();
                WindowState = WindowState.Normal;
                Activate();
                break;
        }
    }

    /// <summary>
    /// -r --账户名 X --实例名称 Y：按名字匹配已保存的账户和已安装的实例（版本），
    /// 匹配上就直接切换选中项并触发跟点"启动游戏"按钮完全相同的启动流程；
    /// 任意一个没找到都只弹提示、不启动，避免"名字打错了却启动了别的账户/版本"这种
    /// 更危险的静默兜底行为。
    /// </summary>
    private void ApplyStartupLaunch(string? accountName, string? instanceName,
        TaskCompletionSource<LauncherCommandResult>? result = null, bool useSelectedAccount = false)
    {
        if ((!useSelectedAccount && string.IsNullOrWhiteSpace(accountName)) || string.IsNullOrWhiteSpace(instanceName))
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_03400bdff0f80158", "命令行 -r 启动需要同时指定 --账户名 和 --实例名称，本次启动已跳过。"));
            result?.TrySetResult(new(1, "launch", "NotStarted", "MissingArguments"));
            return;
        }

        var account = useSelectedAccount && string.IsNullOrWhiteSpace(accountName)
            ? ConfigService.GetSelectedAccount()
            : ConfigService.Accounts.FirstOrDefault(a =>
                string.Equals(a.Username, accountName, StringComparison.OrdinalIgnoreCase));
        if (account == null)
        {
            ToastService.ShowWarning(string.IsNullOrWhiteSpace(accountName)
                ? XCL2.App.Services.Loc.T("Str_Legacy_72973182df1804e1", "尚未设置可用账户，请先添加并选择一个账户后再使用 --play。")
                : XCL2.App.Services.Loc.F("Str_Legacy_9e81fa97493671ab", "未找到账户「{0}」，命令行启动已取消。", (accountName)));
            result?.TrySetResult(new(1, "launch", "NotStarted", "AccountNotFound"));
            return;
        }

        var folder = ConfigService.Config.Folders.FirstOrDefault(f => f.Path == ConfigService.Config.SelectedFolderPath)
                     ?? ConfigService.Config.Folders.FirstOrDefault();
        var instanceExists = folder != null &&
            Directory.Exists(Path.Combine(folder.Path, "versions", instanceName));
        if (!instanceExists)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_d78b4d1aee04e528", "未找到实例「{0}」，命令行启动已取消。", (instanceName)));
            result?.TrySetResult(new(1, "launch", "NotStarted", "InstanceNotFound"));
            return;
        }

        ConfigService.SelectAccount(account.Id);
        ConfigService.Config.SelectedFolderPath = folder!.Path;
        ConfigService.Config.SelectedVersionId = instanceName;
        ConfigService.Save();
        RefreshSidebar();

        _startupLaunchResult = result;
        Launch_Click(this, new RoutedEventArgs());
        if (ReferenceEquals(_startupLaunchResult, result) && result != null)
        { _startupLaunchResult = null; result.TrySetResult(new(1, "launch", "NotStarted", "Busy")); }
    }

    /// <summary>
    /// -gui &lt;页面名&gt;：复用首页搜索框那套"标题/关键词"索引做匹配，先精确匹配标题，
    /// 找不到再退化成标题或关键词包含关系的模糊匹配——命令行场景下用户很可能只记得
    /// 大概的名字（比如输入"下载"而不是完整的"下载中心"），模糊匹配体验更好，
    /// 且这条索引本来就是给"搜索"场景设计的，模糊匹配符合它原本的用途。
    /// </summary>
    private void ApplyStartupGuiNavigation(string page)
    {
        var index = HomeSearchIndex;
        var entry = index.FirstOrDefault(e => string.Equals(e.Title, page, StringComparison.OrdinalIgnoreCase));
        if (entry.Navigate == null)
        {
            entry = index.FirstOrDefault(e =>
                e.Title.Contains(page, StringComparison.OrdinalIgnoreCase) ||
                e.Keywords.Contains(page, StringComparison.OrdinalIgnoreCase));
        }

        if (entry.Navigate == null)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_70ef6925eb9629ca", "未找到名为「{0}」的页面，命令行 -gui 已跳过。", (page)));
            return;
        }

        entry.Navigate();
    }

    public void NavigateToDownloadCenterWithVersion(string? mcVersion, string? loader)
    {
        NavigateLazy(() => new DownloadCenterPage(this), page =>
        {
            if (!string.IsNullOrWhiteSpace(mcVersion) && page is DownloadCenterPage downloadPage)
            {
                downloadPage.PrepareVersionSelection(mcVersion, loader);
            }
        });
    }

    private (string Title, string Keywords, Action Navigate)[] HomeSearchIndex => new (string, string, Action)[]
    {
        ("首页", "主页 磁贴 总控台", NavigateToHome),
        ("版本管理", "版本选择 加载器 Forge Fabric NeoForge Quilt", NavigateToVersions),
        ("下载中心", "下载 Mod 资源包 光影 整合包", NavigateToDownloadCenter),
        ("联机", "多人游戏 陶瓦联机 局域网", NavigateToMultiplayer),
        ("Mod 管理", "本地 Mod 管理", NavigateToModManager),
        ("存档", "世界 设置 投影 结构 litematic NBT", NavigateToWorlds),
        ("服务端管理", "开服 服务器", NavigateToServerManager),
        ("账户", "登录 正版 离线", NavigateToAccounts),
        ("设置", "配置 选项", NavigateToSettings),
        ("插件管理", "第三方插件 扩展 DLL EXE XCL 授权 导入 启动策略", OpenPluginManager),
        ("日志", "崩溃日志 报错", NavigateToLogs),
        ("AI 助手", "智能助手 聊天", NavigateToAiAssistant),
        ("百宝箱", "工具箱 计算器 数据包转换 结构查询 便签", NavigateToToolbox),
        ("基岩版启动", "Bedrock 基岩版", NavigateToBedrock),
        ("鸣谢与帮助", "关于 帮助 赞助 开源仓库", NavigateToAboutHelp),
        ("实验性功能", "实验室 测试功能", OpenExperimentalFeatures),
    };

    private void NavVersions_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new VersionSelectPage(this));
    }

    /// <summary>供其他页面/弹窗调用的公开导航方法，跳转到版本选择页——加载器安装/切换/互换的
    /// 入口都在该页面上（每个版本卡片的加载器安装按钮）。之前只有 NavHome_Click 该私有
    /// 事件处理方法能跳到该页面，别的窗口（比如实例设置弹窗的"加载器维护"按钮）没有对应
    /// 的公开方法可调用，只能退而求其次跳到不相关的设置页——现在补上，跟
    /// NavigateToDownloadCenter/NavigateToModManager 等方法保持同样的写法。</summary>
    public void NavigateToVersions() => NavigateLazy(() => new VersionSelectPage(this));

    /// <summary>
    /// 安装/导入完成后就地刷新版本列表，保留当前页面、选择及目录监视。
    /// </summary>
    public void RefreshVersionsPageIfActive()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(RefreshVersionsPageIfActive));
            return;
        }
        if (MainContent.Content is VersionSelectPage page) page.RefreshFromExternalChange();
    }

    /// <summary>统一处理实例导入后的目录登记、取消旧隐藏标记、选中及列表刷新。</summary>
    internal void NotifyInstanceImported(string minecraftDir, string instanceId)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => NotifyInstanceImported(minecraftDir, instanceId));
            return;
        }

        var cfg = ConfigService.Config;
        if (!cfg.Folders.Any(f => string.Equals(f.Path, minecraftDir, StringComparison.OrdinalIgnoreCase)))
            new FolderService().AddFolder(cfg, minecraftDir);
        InstanceDeletionService.UnhideFromList(cfg, minecraftDir, instanceId);
        cfg.SelectedFolderPath = minecraftDir;
        cfg.SelectedVersionId = instanceId;
        try { ConfigService.Save(); }
        finally
        {
            RefreshSidebar();
            RefreshVersionsPageIfActive();
            if (MainContent.Content is ModManagerPage modPage) modPage.RefreshVersionsFromExternalChange();
        }
    }

    private void NavDownload_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new DownloadCenterPage(this));
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到下载中心。</summary>
    public void NavigateToDownloadCenter() => NavigateLazy(() => new DownloadCenterPage(this));

    private void NavMultiplayer_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new MultiplayerPage(this));
    }

    /// <summary>供其他页面调用的公开导航方法，跳转到「联机」页（陶瓦联机入口）。</summary>
    public void NavigateToMultiplayer() => NavigateLazy(() => new MultiplayerPage(this));

    public void NavigateToWorlds() => NavigateLazy(() => new WorldArchivePage());
    private void NavWorlds_Click(object sender, RoutedEventArgs e) => NavigateToWorlds();

    private void NavModManager_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new ModManagerPage(this));
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到本地 Mod 管理页。</summary>
    public void NavigateToModManager() => NavigateLazy(() => new ModManagerPage(this));

    private void NavServerManager_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new ServerManagerPage(this));
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到服务端管理页。</summary>
    public void NavigateToServerManager() => NavigateLazy(() => new ServerManagerPage(this));

    private void NavAccounts_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new LoginPage(this));
    }

    /// <summary>供其他窗口（如首次启动向导）调用的公开导航方法，跳转到账户管理页。</summary>
    public void NavigateToAccounts() => NavigateLazy(() => new LoginPage(this));

    private void NavSettings_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new SettingsPage(this));
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到设置页。</summary>
    public void NavigateToSettings() => NavigateLazy(() => new SettingsPage(this));

    private void NavLogs_Click(object sender, RoutedEventArgs e)
    {
        NavigateLazy(() => new LogsPage(this));
    }

    /// <summary>供其他页面/弹窗调用的公开导航方法，跳转到日志页（比如崩溃提示弹窗的"查看日志"按钮）。</summary>
    public void NavigateToLogs() => NavigateLazy(() => new LogsPage(this));

    private void NavAiAssistant_Click(object sender, RoutedEventArgs e)
    {
        NavigateToAiAssistant();
    }

    /// <summary>创建并完成事件接线的 AI 助手面板。普通导航和日志页“提交给 AI”共用这一处，
    /// 避免两条入口后续出现设置保存逻辑不一致。</summary>
    private AiAssistantPanel CreateAiAssistantPanel()
    {
        if (_aiAssistantPanel != null)
        {
            // 配置可能在别处被修改过；复用面板时只刷新配置，不重新 Attach/切换 Session。
            _aiAssistantPanel.ApplyConfig(AiAssistantConfig);
            return _aiAssistantPanel;
        }

        var panel = new AiAssistantPanel();
        panel.Attach(AiAssistantService, AiAssistantConfig);
        panel.CloseRequested += (_, _) => ShowHome();
        panel.SettingsRequested += (_, entryPoint) =>
        {
            var settingsPanel = new AiAssistantSettingsPanel(AiAssistantConfig, entryPoint);
            settingsPanel.Saved += (_, config) => SaveAiAssistantConfig(config);
            OverlayDialogService.ShowModal(settingsPanel);
        };
        _aiAssistantPanel = panel;
        return panel;
    }

    /// <summary>Commit a settings draft before publishing it to live AI services.</summary>
    public void SaveAiAssistantConfig(AiAssistantConfig next)
    {
        ArgumentNullException.ThrowIfNull(next);
        var previous = AiAssistantConfig;
        var previousStored = ConfigService.Config.AiAssistant;
        var previousFloating = ConfigService.Config.AiAssistantFloatingButton;
        AiAssistantConfig = next;
        try { PersistAiAssistantConfig(); }
        catch
        {
            AiAssistantConfig = previous;
            ConfigService.Config.AiAssistant = previousStored;
            ConfigService.Config.AiAssistantFloatingButton = previousFloating;
            AiAssistantService.UpdateConfig(previous);
            throw;
        }
        AiAssistantService.UpdateConfig(next);
        // The durable save has succeeded. A view refresh failure is not a failed save;
        // never let the settings editor roll its checkbox back to a stale preference.
        void RefreshView(Action action)
        {
            try { action(); }
            catch (Exception ex) { ErrorPresenter.LogFallback("AI 配置已保存，界面刷新失败", ex); }
        }
        RefreshView(() =>
        {
            _aiAssistantPanel?.ApplyLocalAnswerPreferences(next.TokenSaverMode, next.PseudoAiMode);
            _aiAssistantPanel?.ApplyConfig(next);
        });
        foreach (var report in _crashAnalysisDrawers.ToArray()) RefreshView(() => report.RefreshLocalPreferences(next));
        RefreshView(RefreshFloatingAiPreferences);
        RefreshView(() => UpdateAiFloatingButtonVisibility());
    }

    /// <summary>把 AI 助手完整配置立即落盘。面板里的模式/模型快速切换也调用这里。</summary>
    public void PersistAiAssistantConfig()
    {
        AiAssistantConfig.AutoModelRouting = AiAssistantConfig.RoutingMode == AiRoutingMode.Auto;
        ConfigService.Config.AiAssistant = AiAssistantConfig;
        ConfigService.Config.AiAssistantFloatingButton = AiAssistantConfig.ShowFloatingButton;
        ConfigService.Save();
    }

    /// <summary>打开 AI 助手前确保用户已经同意过当前版本的使用条款；没同意过就先弹条款，
    /// 同意了才放行并把结果落盘，不同意就不进入 AI 助手页面（也不算已读过，下次还会再问）。
    /// 所有打开 AI 助手的入口（侧边栏导航、悬浮按钮、日志页"提交给 AI"）都要经过这里，
    /// 不能有绕过这道确认的路径。</summary>
    private bool EnsureAiTermsAccepted()
    {
        if (_revokingAiTerms) return false;
        if (AiAssistantConfig.AcceptedTermsVersion >= AiTermsDialog.CurrentVersion) return true;

        var dialog = new AiTermsDialog();
        var agreed = OverlayDialogService.ShowModal(dialog);
        if (agreed != true) return false;

        AiAssistantConfig.AcceptedTermsVersion = AiTermsDialog.CurrentVersion;
        PersistAiAssistantConfig();
        return true;
    }

    /// <summary>修复"未同意完整协议、停留在基本模式下时，点击 AI 助手相关按钮（侧边栏智能
    /// 助手导航、右下角悬浮球）没有任何提示就直接尝试打开"：这两个入口原本只经过
    /// EnsureAiTermsAccepted（只管 AI 专属条款版本），完全没有检查 RestrictedMode，
    /// 而 ApplyRestrictedModeGating 里"置灰其余功能"的 gatedButtons 名单也一直没把
    /// NavAiAssistantButton 算进去、悬浮球更是完全独立于 RestrictedMode 之外——AI 属于
    /// 「完整服务」的一部分，用户只同意基本模式协议时本就不该放行。
    ///
    /// 这里统一在真正打开 AI 助手之前拦一道：RestrictedMode 为 true 时弹出说明，告知用户
    /// 只同意了基本模式协议、无法提供完整服务，"确定"带用户去重新走一遍完整协议流程
    /// （复用 ReReadAgreements 同一套 AgreementsWindow，同意后 RestrictedMode 会被写回
    /// false，门控随之解除），"返回"则什么都不做、留在原地。</summary>
    private bool EnsureNotRestrictedModeForAi()
    {
        if (!ConfigService.Config.RestrictedMode) return true;

        var goRead = MessageBoxDialog.ShowCustomYesNo(
            XCL2.App.Services.Loc.T("Str_Legacy_591a31f10174f511", "你只同意了基本模式协议。根据协议要求与规定，将无法为你提供完整服务。如果想使用此服务，请点击确定键去阅读协议并同意；如果需要返回，选择返回按钮"),
            XCL2.App.Services.Loc.T("Str_Legacy_96b022d9c47ff107", "无法使用完整服务"),
            leftText: XCL2.App.Services.Loc.T("Str_Common_Back", "返回"),
            rightText: XCL2.App.Services.Loc.T("Str_Legacy_a5134905fed96604", "确定"),
            rightIsPrimary: true);
        if (!goRead) return false;

        var agreements = new AgreementsWindow(this);
        OverlayDialogService.ShowModal(agreements, dismissOnBackgroundClick: false, dismissOnEsc: false);
        ApplyRestrictedModeGating();

        return !ConfigService.Config.RestrictedMode;
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到 AI 助手面板。</summary>
    public void NavigateToAiAssistant()
    {
        if (!EnsureNotRestrictedModeForAi()) return;
        if (!EnsureAiTermsAccepted()) return;
        NavigateLazy(() => CreateAiAssistantPanel());
    }

    /// <summary>日志/诊断页面专用：打开 AI 助手后自动把分析任务作为一个全新的会话发送。
    /// NavigateLazy 的 onLoaded 保证控件真正挂到可视树之后才开始发送，不会抢占页面切换的首帧。</summary>
    public void NavigateToAiAssistantWithPrompt(string prompt, string sessionTitle = "日志分析", bool isCrashLogContext = false)
    {
        if (!EnsureNotRestrictedModeForAi()) return;
        if (!EnsureAiTermsAccepted()) return;
        NavigateLazy(
            () => CreateAiAssistantPanel(),
            page =>
            {
                if (page is AiAssistantPanel panel)
                    _ = panel.SubmitExternalPromptAsync(prompt, sessionTitle, isCrashLogContext);
            });
    }

    /// <summary>愚人节小白旗：具体的"恢复+弹说明+落盘"逻辑全部委托给 AprilFoolsUi，
    /// 这里只是把 Click 事件接进去，保持跟其它按钮一致的接线方式。</summary>
    private void AprilFoolsFlagButton_Click(object sender, RoutedEventArgs e) => AprilFoolsUi.OnWhiteFlagClicked(this);

    private void AiFloatingButton_Click(object sender, RoutedEventArgs e)
    {
        OpenAiFloatingEntry();
    }

    private void NavExperimental_Click(object sender, RoutedEventArgs e)
    {
        OpenExperimentalFeatures();
    }

    private void NavToolbox_Click(object sender, RoutedEventArgs e) => NavigateToToolbox();

    /// <summary>「更多」入口：简洁模式下才会显示（见 RefreshSimplifiedModeNavVisibility），
    /// 跳到 MorePage——一个磁贴页，把简洁模式从侧边栏收起来的那九个功能重新摆出来，
    /// 磁贴点击直接转发到各自原有的 NavigateToXxx()，不重复实现导航逻辑，见 MorePage.xaml.cs。</summary>
    private void NavMore_Click(object sender, RoutedEventArgs e) => NavigateToMore();

    public void NavigateToMore() => NavigateLazy(() => new MorePage(this), safeCacheKey: UiPerformancePolicy.MorePageKey);

    /// <summary>通过统一加载及单次入场流程打开百宝箱。</summary>
    public void NavigateToToolbox()
    {
        NavigateLazy(() => new ToolboxPage(this));
    }

    internal void NavigateToWindowPinTool() => NavigateToToolboxTab(ToolboxVisibilityPolicy.WindowPinTabIndex);
    internal void NavigateToNbtEditor() => NavigateToToolboxTab(ToolboxVisibilityPolicy.NbtTabIndex);

    private void NavigateToToolboxTab(int tab)
    {
        NavigateLazy(() =>
        {
            var toolbox = new ToolboxPage(this);
            toolbox.SelectToolboxFeature(tab);
            return toolbox;
        });
    }

    private void NavBedrock_Click(object sender, RoutedEventArgs e)
    {
        OpenBedrockWithAgreementGate();
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到「基岩版启动」页。</summary>
    public void NavigateToBedrock() => OpenBedrockWithAgreementGate();

    /// <summary>
    /// 「基岩版启动」统一入口。基岩版客户端/服务端由 Microsoft/Mojang 分发，进入页面
    /// 前必须先同意《基岩版分发协议》（微软的分发法律协议）：未同意时弹协议确认框，
    /// 不同意就直接返回当前页面（不进入），之后可以再点进入重新同意；同意后写入配置
    /// 持久化，然后才进入页面。
    /// </summary>
    private void OpenBedrockWithAgreementGate()
    {
        if (!ConfigService.Config.BedrockAgreementAccepted)
        {
            var agree = MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.T("Str_Legacy_723e209e6f9e3dcb", "基岩版（Minecraft for Windows 客户端及基岩版专用服务端）由 Microsoft/Mojang 分发，受相关法律协议约束：\n\n1. 基岩版客户端通过 Microsoft Store 分发，需用户本人持有有效的微软账号与 Minecraft 许可证。本启动器只负责检测、唤起、管理已安装的客户端，不参与任何绕过 Store 许可证获取客户端包的行为。\n2. 基岩版专用服务端（BDS）由 Mojang 在官网公开免费发布，按其服务端 EULA 使用。\n3. 使用基岩版相关功能，即表示你已阅读并同意 Microsoft Store 服务条款、Minecraft 最终用户许可协议（EULA）及 Mojang 服务条款（https://www.minecraft.net/terms）。\n\n是否同意以上协议并继续进入「基岩版启动」页面？"),
                XCL2.App.Services.Loc.T("Str_Legacy_5f2f5789f88816fd", "基岩版分发协议"));
            if (!agree) return;   // 不同意就返回，可再点进入重新同意

            ConfigService.Config.BedrockAgreementAccepted = true;
            ConfigService.Save();
        }
        NavigateLazy(() => new BedrockPage(this));
    }

    private void NavAboutHelp_Click(object sender, RoutedEventArgs e)
    {
        OpenAboutHelpWithMicrosoftChineseWarning();
    }

    /// <summary>供其他页面/窗口调用的公开导航方法，跳转到「鸣谢与帮助」页。</summary>
    public void NavigateToAboutHelp() => OpenAboutHelpWithMicrosoftChineseWarning();

    /// <summary>
    /// 「鸣谢与帮助」统一入口。微软中文（zh-microsoft）界面是实验性翻译，
    /// 现有及将来都不会提供完整维护，所以先用确认弹窗提醒用户、用户确认后才进入；
    /// 其它语言直接进入。
    /// </summary>
    private void OpenAboutHelpWithMicrosoftChineseWarning()
    {
        if (LocalizationService.CurrentLanguageCode == "zh-microsoft" &&
            !MessageBoxDialog.ShowConfirm(
                XCL2.App.Services.Loc.T("Str_Legacy_e22941e0c2f59942", "当前界面语言为「简体中文（Microsoft）」。该翻译现在及将来都不会得到完整支持，部分文案可能显示不全或翻译不准确。是否仍要继续打开「鸣谢与帮助」？"),
                XCL2.App.Services.Loc.T("Str_Legacy_2b39458fec83154f", "简体中文（Microsoft）提示")))
        {
            return;
        }
        NavigateLazy(() => new AboutHelpPage(this));
    }

    /// <summary>侧边栏当前是否处于"收起"状态。</summary>
    private bool _sidebarCollapsed;

    private const double SidebarCollapsedWidth = 56;

    /// <summary>
    /// 展开态优先使用设置页的自定义宽度；自动时保留原来的语言/界面尺寸。
    /// 语言或设置切换后重新应用，不重建当前页面。
    /// </summary>
    private double SidebarExpandedWidth => SidebarPreferences.ExpandedWidth(
        ConfigService.Config.SidebarExpandedWidth,
        LocalizationService.CurrentLanguageCode == "zh-microsoft", IsNativePreviewOpen);

    private void SidebarCollapseToggle_Click(object sender, RoutedEventArgs e)
    {
        ToggleSidebarWithMotion();
    }

    /// <summary>
    /// 把所有"显隐由 AppConfig 决定"的界面元素按当前配置同步一次。
    ///
    /// 该方法存在的唯一理由是时序：构造函数里这几项原本各自散着调用，而且都排在
    /// <c>ConfigService.Load()</c> 之前，读到的全是 <c>new AppConfig()</c> 的默认值，
    /// 导致"配置里开着、界面上没生效"。集中成一个方法、在 Load() 之后调用一次，
    /// 以后再往里加同类逻辑也不会再踩同一个坑。
    /// </summary>
    private void ApplyConfigDrivenVisibility()
    {
        ApplyFeatureVisibility();
        RefreshSimplifiedModeNavVisibility(); // 内部会顺带调 RefreshExperimentalNavVisibility()
    }

    /// <summary>
    /// 应用"功能隐藏"设置：目前只覆盖主导航栏的下载/设置/工具三个入口（跟设置页
    /// FeatureVisibilityService.Groups 里"主页面"这一组对应）——子页面/特定功能那些
    /// 更细粒度的隐藏项，各自的宿主页面（SettingsPage/ToolboxPage 等）在自己
    /// 加载时各自读取判断，不需要 MainWindow 统一处理。每次进入/离开设置页保存、
    /// 或按 F12 切换临时显示时都要重新调用一次该方法，确保导航栏立即反映最新状态。
    /// </summary>
    public void ApplyFeatureVisibility()
    {
        ApplyFeatureSearchVisibility();
        var cfg = ConfigService.Config;
        NavDownloadButton.Visibility = FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavDownload) ? Visibility.Visible : Visibility.Collapsed;
        NavSettingsButton.Visibility = FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavSettings) ? Visibility.Visible : Visibility.Collapsed;
        NavToolboxButton.Visibility = FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavToolbox) ? Visibility.Visible : Visibility.Collapsed;
        NavAiAssistantButton.Visibility = FeatureVisibilityService.IsVisible(cfg, FeatureVisibilityService.NavAiAssistant) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>同步普通入口和 Beta 桌面／启动器内悬浮球；聊天悬浮窗关闭不影响球。</summary>
    public void UpdateAiFloatingButtonVisibility(bool? forceShow = null)
    {
        SynchronizeAiFloatingBeta(forceShow);
    }

    private void ApplySidebarCollapsedState(bool collapsed)
    {
        SidebarColumn.BeginAnimation(ColumnDefinition.WidthProperty, null);
        _sidebarCollapsed = collapsed;
        if (_responsiveLayoutReady && !_compactWindowLayout) _wideSidebarCollapsed = collapsed;

        SidebarColumn.Width = new GridLength(collapsed ? SidebarCollapsedWidth : SidebarExpandedWidth);

        // ===== 修复「收起后图标只剩 1 像素」=====
        // 旧版只改了列宽，没有同步收掉内边距，于是留给图标的净宽被一路吃到只剩 10px：
        //     56(列宽) − 24(SidebarPanel.Margin=12 左右) − 20(SideNavButton.Padding=10,10)
        //     − 2(模板 BorderThickness="2,0,0,0") = 10px
        // 而图标至少需要 20px（NavIconBox 固定尺寸）。收起态必须把 Margin/Padding 一起收掉，
        // 否则不管图标换成 emoji 还是矢量，都一样会被裁掉。
        //     56 − 8(Margin 左右各 4) − 0(Padding 归零) − 2(左描边) = 46px ≥ 20px，宽裕。
        SidebarPanel.Margin = collapsed ? new Thickness(4, 12, 4, 12) : new Thickness(12);

        // 折叠切换按钮的图标：三横杠 ↔ 一个圆点。现在是 Path 不是 TextBlock，改的是 Data。
        SidebarToggleIcon.Data = (Geometry)FindResource(collapsed ? "IconDot" : "IconMenu");
        LogoText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;

        // 导航按钮：文字 TextBlock 隐藏/显示（{DynamicResource Str_Nav_Xxx} 绑定保持不变，
        // 收起态只是不显示，不是清空文案，展开时立即恢复，不需要手动缓存/还原字符串），
        // 按钮内容居中对齐（收起时）或靠左对齐（展开时），这样收起态下只剩 emoji 图标会
        // 自然居中，不会贴在按钮左边显得很怪。
        foreach (var (button, icon, label) in new (Button, FrameworkElement, TextBlock)[]
                 {
                     (NavHomeButton, NavHomeIcon, NavHomeLabel),
                     (NavVersionsButton, NavVersionsIcon, NavVersionsLabel),
                     (NavDownloadButton, NavDownloadIcon, NavDownloadLabel),
                     (NavMultiplayerButton, NavMultiplayerIcon, NavMultiplayerLabel),
                     (NavModManagerButton, NavModManagerIcon, NavModManagerLabel),
                     (NavWorldsButton, NavWorldsIcon, NavWorldsLabel),
                     (NavServerManagerButton, NavServerManagerIcon, NavServerManagerLabel),
                     (NavToolboxButton, NavToolboxIcon, NavToolboxLabel),
                     (NavBedrockButton, NavBedrockIcon, NavBedrockLabel),
                     (NavAboutHelpButton, NavAboutHelpIcon, NavAboutHelpLabel),
                     (NavAccountsButton, NavAccountsIcon, NavAccountsLabel),
                     (NavSettingsButton, NavSettingsIcon, NavSettingsLabel),
                     (NavMoreButton, NavMoreIcon, NavMoreLabel),
                     (NavLogsButton, NavLogsIcon, NavLogsLabel),
                     (NavAiAssistantButton, NavAiAssistantIcon, NavAiAssistantLabel),
                     (NavExperimentalButton, NavExperimentalIcon, NavExperimentalLabel),
                     (NavPluginsButton, NavPluginsIcon, NavPluginsLabel),
                 })
        {
            label.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            button.HorizontalContentAlignment = collapsed || _previewVisualMode ? HorizontalAlignment.Center : HorizontalAlignment.Left;

            // 图标本身是固定 20×20 的 NavIconBox，Margin 只影响它和文字之间的间距，
            // 不再影响图标自身尺寸（这正是换成矢量+固定盒子之后最大的好处：
            // 无论外面怎么调间距，图标都不会被压扁）。
            icon.Margin = new Thickness(0);

            // 关键：收起态把按钮左右内边距归零，把宽度全部让给图标；
            // 上下保留 10px 保证点击热区够大。展开态恢复原来的 10,10。
            button.Padding = collapsed ? new Thickness(0, 10, 0, 10) : new Thickness(10, 10, 10, 10);

            // 按钮之间的垂直间距：收起态只剩一排图标，加大到 10px 免得又挤又密。
            button.Margin = collapsed ? new Thickness(0, 10, 0, 0) : new Thickness(0, 4, 0, 0);
        }

        // 进程控制按钮组：收起态只留"关闭所选"缩写成"关"。
        ProcessControlExpanded.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CloseSelectedBtnCollapsed.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;

        // 启动游戏按钮：展开态长条 / 收起态圆形图标二选一。
        LaunchGameBtn.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        LaunchGameBtnCollapsed.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;

        // 账户/版本信息：收起态下横向空间只剩图标那么宽，长文字必然放不下，
        // 索性直接换成极简缩写（如图2示例：账户名只显示前几个字符+省略号，版本号只留数字），
        // 而不是让 WPF 自动换行把这一小块区域撑得很高、把下面的按钮全部往下挤。
        if (!collapsed)
        {
            // 展开态：换回左对齐 + 完整文案（RefreshSidebar 里已经算好的），
            // 不依赖 RefreshAccountVersionSidebarText 的 early-return（那里只在 _sidebarCollapsed
            // 为 true 时才会真正改写文案，为 false 时直接跳过——所以这里展开时要主动重新调用
            // 一次 RefreshSidebar 让完整文案生效，同时把对齐方式改回左边）。
            CurrentAccountText.TextAlignment = _previewVisualMode ? TextAlignment.Center : TextAlignment.Left;
            CurrentVersionText.TextAlignment = _previewVisualMode ? TextAlignment.Center : TextAlignment.Left;
            // 展开态恢复换行（收起时被关掉了，见 RefreshAccountVersionSidebarText），
            // 否则长账户名展开后也不换行、被直接截断。
            CurrentAccountText.TextWrapping = TextWrapping.Wrap;
            CurrentVersionText.TextWrapping = TextWrapping.Wrap;
            CurrentAccountText.TextTrimming = TextTrimming.None;
            CurrentVersionText.TextTrimming = TextTrimming.None;
            RefreshSidebar();
        }
        else
        {
            RefreshAccountVersionSidebarText();
        }
        ApplyResponsiveSidebarMetrics();
    }

    /// <summary>
    /// 语言切换完成后的统一刷新：实验性功能按钮显隐（原 RefreshExperimentalNavVisibility）
    /// + 侧边栏展开宽度（微软中文文案更长需要加宽，见 SidebarExpandedWidth）。
    /// 构造函数里订阅一次，运行时切换语言立即生效。
    /// </summary>
    private void OnLanguageChanged()
    {
        RefreshSidebar();
        RefreshExperimentalNavVisibility();
        ApplySidebarCollapsedState(_sidebarCollapsed);
        ApplySidebarPreferences();
    }

    private void RefreshExperimentalNavVisibility()
    {
        NavExperimentalButton.Visibility = ConfigService.Config.SimplifiedModeEnabled
            ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>简洁模式下，从侧边栏隐藏、改为收进「更多」磁贴页的九个导航按钮。
    /// 「实验性功能」不在该数组里——它由 RefreshExperimentalNavVisibility 单独处理，
    /// 两处判断分开写，避免互相踩踏。</summary>
    private Button[] SimplifiedModeHiddenNavButtons => new[]
    {
        NavMultiplayerButton, NavModManagerButton, NavServerManagerButton,
        NavToolboxButton, NavBedrockButton, NavAboutHelpButton,
        NavLogsButton, NavAiAssistantButton
    };

    /// <summary>根据 cfg.SimplifiedModeEnabled 控制侧边栏"精简版"九个按钮（含实验性功能）
    /// 的显隐，以及「更多」入口本身的显隐。构造函数里调用一次做初始同步；首页胶囊按钮、
    /// 「设置」页开关、公告里的"立即开启"按钮改动配置后都要调用公开的
    /// <see cref="ApplySimplifiedModeChanged"/>，不要绕过它直接改 cfg 却不刷新界面。</summary>
    private void RefreshSimplifiedModeNavVisibility()
    {
        var simplified = ConfigService.Config.SimplifiedModeEnabled;
        var visibility = simplified ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in SimplifiedModeHiddenNavButtons)
            button.Visibility = visibility;
        NavMoreButton.Visibility = simplified ? Visibility.Visible : Visibility.Collapsed;
        // 「实验性功能」按钮自己的方法里已经把简洁模式一起算进去了，这里顺带刷新一次，
        // 保证不管是从哪个入口触发的简洁模式切换，它的显隐都能跟着同步。
        RefreshExperimentalNavVisibility();
    }

    public void ApplySimplifiedModeChanged()
    {
        RefreshSimplifiedModeNavVisibility();
        if (ConfigService.Config.SimplifiedModeEnabled && CurrentPageIsSimplifiedModeHidden)
            NavigateToHome();
    }

    /// <summary>当前 MainContent 里显示的是不是一个"简洁模式下被隐藏"的页面。「实验性功能」
    /// 没列在里面——它是独立弹窗（OpenExperimentalFeatures），不会占据 MainContent，不需要
    /// 在这里处理"跳回首页"。</summary>
    private bool CurrentPageIsSimplifiedModeHidden =>
        MainContent.Content is MultiplayerPage or ModManagerPage or ServerManagerPage or
        ToolboxPage or BedrockPage or AboutHelpPage or LogsPage or AiAssistantPanel;

    /// <summary>
    /// "实验性功能"统一入口：第一次打开（cfg.ExperimentalFeaturesUnlocked 还是 false）先弹
    /// ExperimentalGateWindow 强制等待 5 秒确认，确认过一次之后该标记会持久化保存，
    /// 后续再打开直接展示面板，不需要重复罚站。
    /// 侧边栏"实验性功能"按钮和「设置」页里原来的入口都调这一个方法，避免同一段
    /// "先查/写 ExperimentalFeaturesUnlocked，再决定要不要弹网关窗口"的逻辑在两个地方各写一遍、
    /// 以后改一处忘了改另一处。
    /// </summary>
    public void OpenExperimentalFeatures()
    {
        var cfg = ConfigService.Config;

        if (!cfg.ExperimentalFeaturesUnlocked)
        {
            var gate = new ExperimentalGateWindow();
            if (gate.ShowDialog() != true || !gate.Confirmed) return;

            cfg.ExperimentalFeaturesUnlocked = true;
            ConfigService.Save();
        }

        var window = new ExperimentalFeaturesWindow(this);
        ShowHelpAwareDialog(window);

        // 修复"关闭实验性功能窗口时启动器主窗口会自动最小化"：ExperimentalFeaturesWindow
        // 内部还会再弹出 MultiLoaderInstallWindow 等子窗口，多层 ShowDialog() 关闭之后，
        // Windows 有时不会把前台焦点正确交还给 Owner（尤其是子窗口本身也丢了焦点、或者
        // 用户在等待期间切到了其它程序），观感上就是"关掉该窗口，主窗口自己缩没了"。
        // 复用 EnsureVisibleForDialog()：如果这期间被最小化了就恢复到之前的真实状态
        // (Normal/Maximized) 并 Activate() 抢回前台，不最小化则什么都不做。
        EnsureVisibleForDialog();
    }

    /// <summary>
    /// 启动游戏的入口，原来只被主窗口左下角的"启动游戏"按钮调用，现在首页磁贴的
    /// "启动游戏"按钮也会调用该方法（见 HomePage.xaml.cs），改成 public 供跨页面复用，
    /// 两处共享同一套防手滑冷却状态（_lastLaunchClickAtUtc/LaunchGameBtn），不会出现
    /// "首页点了启动、左下角按钮的冷却状态却没跟着更新"这种不一致。
    /// </summary>
    public void Launch_Click(object sender, RoutedEventArgs e) => Launch_Click(sender, e, skipAccountConfirm: false);

    /// <summary>
    /// 修复"傻瓜式启动/一键开始游戏完成后，还会再弹一次「选择要用来启动游戏的账户」"：
    /// QuickStartWizardWindow 步骤 1 已经让用户显式选过/登录过账户（不确认好账户不能进下一步），
    /// 走到最后一步调用这里启动游戏时，账户早就是用户当场确认过的，没有必要在同一次操作里
    /// 再弹一遍一模一样的选择框——对用户来说这不是"多一次确认机会"，而是"同一件事问了两遍"，
    /// 显得启动器没记住自己刚刚做过的选择。skipAccountConfirm=true 时跳过下面的账户确认弹窗，
    /// 直接使用 ConfigService.GetSelectedAccount()（此时必定是向导里选定的那个账户）。
    /// 普通入口（左下角"启动游戏"按钮/首页磁贴）不知道用户是否刚确认过账户，继续走原来的
    /// public 无参重载，默认不跳过。
    /// </summary>
    public async void Launch_Click(object sender, RoutedEventArgs e, bool skipAccountConfirm)
    {

        if (_isCancelLaunchState)
        {
            HandleCancelLaunchClick();
            return;
        }

        // 实际启动意图优先结束移动彩蛋；取消动作绝不参与挑战。
        if (AprilFoolsUi.NotifyLaunchRequested(this))
        {
            _startupLaunchResult?.TrySetResult(new(1, "launch", "Canceled", "EasterEggIntercepted"));
            _startupLaunchResult = null;
            return;
        }

        // 防手滑冷却：必须放在方法最开头、任何 await 之前的同步代码里判断，
        // 否则连续点击会在第一次点击的 await 还没跑完时就又进来一次，冷却形同虚设。
        // DateTime.UtcNow 的读取+比较+写回虽然不是原子操作，但 WPF 的事件处理器
        // 本身就是在 UI 线程单线程排队执行的，同一时刻不可能有两个 Launch_Click
        // 真正并发运行，不需要额外加锁。
        var now = DateTime.UtcNow;
        if (now - _lastLaunchClickAtUtc < LaunchClickCooldown || !LaunchGameBtn.IsEnabled)
        {
            // 冷却期内 / 按钮当前就是禁用状态（说明上一次点击触发的流程还没走完，
            // 比如正在等 Java 下载、正在等账户校验的网络请求）时都直接忽略，
            // 不弹提示、不做任何事——手滑连点时不应该再多弹出"点太快了"之类的
            // 提示框，那只会制造更多需要用户点掉的窗口，适得其反。
            return;
        }
        // 状态切换保护：即使冷却已过，也要求距离上一次"启动⇄取消"状态切换至少
        // LaunchStateSwitchGuard（1.5 秒）才允许再次切换。冷却挡的是"同一个状态下的
        // 连续误触"，这里挡的是"启动→取消→启动→取消"这种在两个状态之间来回跳的死循环——
        // 二者场景不同，缺一都可能被绕过（比如冷却时间一到，用户立刻点取消再点启动，
        // 没有这层保护冷却形同虚设）。
        if (now - _lastLaunchStateSwitchAtUtc < LaunchStateSwitchGuard)
            return;
        _lastLaunchClickAtUtc = now;
        _lastLaunchStateSwitchAtUtc = now;

        LaunchGameBtn.IsEnabled = false;
        LaunchGameBtnCollapsed.IsEnabled = false;

        _isCancelLaunchState = true;
        SetLaunchButtonContent(cancel: true);
        using var launchCancellation = new CancellationTokenSource();
        _launchCts = launchCancellation;
        LaunchGameBtn.IsEnabled = true;
        LaunchGameBtnCollapsed.IsEnabled = true;


        try
        {
            await LaunchInternalAsync(sender, e, skipAccountConfirm, launchCancellation.Token);
        }
        finally
        {
            // 观察流程已经结束：冷却期间的 Esc/点击不能再作用于已成功运行的游戏。
            _launchCts = null;
            LaunchGameBtn.IsEnabled = false;
            LaunchGameBtnCollapsed.IsEnabled = false;
            HideLaunchStatus();
            // 流程结束（成功/失败/被取消）：切回"启动游戏"状态。跟进入取消态时一样，
            // 状态切换本身也要受 LaunchStateSwitchGuard 保护——如果流程几乎瞬间结束
            // （比如账户校验直接失败 return），"取消启动"文字一闪而过又变回"启动游戏"，
            // 用户这时候如果正好又点了一下，很容易触发"上一次启动的收尾"和"这一次新的
            // 启动"前后脚发生的时序问题。用剩余的保护时长兜底，保证"取消启动"该状态
            // 至少完整展示 LaunchStateSwitchGuard 那么久，再恢复成可点的"启动游戏"。
            var elapsed = DateTime.UtcNow - _lastLaunchStateSwitchAtUtc;
            var remaining = LaunchStateSwitchGuard - elapsed;
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining);

            _isCancelLaunchState = false;
            _launchCts = null;
            SetLaunchButtonContent(cancel: false);
            _lastLaunchStateSwitchAtUtc = DateTime.UtcNow;

            LaunchGameBtn.IsEnabled = true;
            LaunchGameBtnCollapsed.IsEnabled = true;
        }
    }

    private void HandleCancelLaunchClick()
    {
        var cancellation = _launchCts;
        if (cancellation == null || cancellation.IsCancellationRequested) return;
        LaunchGameBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_70d344ac666f26ec", "正在取消启动…");
        LaunchGameBtn.ToolTip = XCL2.App.Services.Loc.T("Str_Legacy_62e24e9361dcbcfe", "正在等待本次启动流程安全结束");
        LaunchGameBtnCollapsed.ToolTip = LaunchGameBtn.ToolTip;
        ShowLaunchStatus(XCL2.App.Services.Loc.T("Str_Legacy_70d344ac666f26ec", "正在取消启动…"));
        try { cancellation.Cancel(); }
        catch (AggregateException ex) { ErrorPresenter.LogFallback("启动取消回调失败，取消请求仍已发出", ex); }
    }

    /// <summary>统一设置展开态/收起态两个启动按钮的文字和 ToolTip，在"启动游戏"和"取消启动"之间切换。</summary>
    private void SetLaunchButtonContent(bool cancel)
    {
        var resourceKey = cancel ? "Str_Launch_Cancel" : "Str_Launch_Button";
        var text = Loc.T(resourceKey, cancel ? "取消启动" : "启动游戏");
        LaunchGameBtn.Content = text;
        LaunchGameBtn.ToolTip = cancel ? text + "（Esc）" : text;
        LaunchGameBtnCollapsed.ToolTip = LaunchGameBtn.ToolTip;
    }

    private async Task RepairMissingLibrariesAsync(string minecraftDir, string versionId, AppConfig cfg, IProgress<ProgressInfo> progress,
        CancellationToken ct = default, string? architecture = null)
    {
        var inheritance = VersionInheritanceResolver.Load(minecraftDir, versionId, FolderService.ResolveVersionJson, architecture);
        var item = DownloadQueueService.Instance.FindActiveForVersion(minecraftDir, versionId);
        foreach (var layer in inheritance.Layers) item?.RegisterInstallationTarget(layer.VersionId);
        item?.RegisterInstallationTarget(inheritance.ClientLayer.VersionId);
        var plan = VersionRepairPlan.Create(inheritance);
        using var repairDownloader = DownloadService.CreateForRepair(cfg);
        await repairDownloader.DownloadLibrariesOnlyAsync(minecraftDir, plan.Libraries, progress, ct, architecture);
    }

    /// <summary>
    /// "继续启动并补全文件"：在 RepairMissingLibrariesAsync（只管 libraries）的基础上，
    /// 再补上 client jar（缺失/0 字节时重新下载）和 assets（缺失的资源对象重新下载）。
    /// 这两块原来完全没有补全入口——用户以前遇到这种问题只能去「版本选择」页整个重装。
    /// </summary>
    private async Task RepairInstanceIntegrityAsync(string minecraftDir, string versionId,
        InstanceIntegrityService.IntegrityCheckResult check, AppConfig cfg, IProgress<ProgressInfo> progress,
        CancellationToken ct = default, string? architecture = null)
    {
        if (check.VersionJsonMissing || check.EffectiveDetail == null || check.ClientDetail == null || string.IsNullOrWhiteSpace(check.ClientVersionId))
            throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_0318f31f32df3b2b", "版本描述或继承链尚未完整，无法安全确定修复目标。请先补全父版本信息。"));
        var plan = VersionRepairPlan.Create(check.EffectiveDetail, check.ClientDetail, check.ClientVersionId);
        DownloadQueueService.Instance.FindActiveForVersion(minecraftDir, versionId)?.RegisterInstallationTarget(plan.ClientVersionId);
        using var repairDownloader = DownloadService.CreateForRepair(cfg);
        if (check.ClientJarMissing)
        {
            if (plan.Client.Downloads == null || !plan.Client.Downloads.TryGetValue("client", out var client) || string.IsNullOrWhiteSpace(client.Url))
                throw new InvalidDataException(XCL2.App.Services.Loc.F("Str_Legacy_0dffb4b69b938646", "实际客户端「{0}」缺少主程序下载地址，无法自动补全；请重新安装对应的原版或客户端。", (plan.ClientVersionId)));
            await repairDownloader.DownloadClientJarOnlyAsync(minecraftDir, plan.Client, progress, ct,
                targetVersionId: plan.ClientVersionId, targetJarBaseName: plan.ClientJarBaseName);
        }
        if (check.MissingLibraries.Count > 0)
            await RepairMissingLibrariesAsync(minecraftDir, versionId, cfg, progress, ct, architecture);
        if (check.MissingAssets.Count > 0)
            await repairDownloader.DownloadAssetsOnlyAsync(minecraftDir, plan.Assets, progress, ct);
    }

    /// <summary>
    /// "未完成的安装"弹窗里的"安装"按钮：只补全文件，不启动游戏。
    /// 返回 null 表示补全成功；否则返回给用户看的失败原因。
    /// 流程：严格检查 → 缺 json 且文件夹名是官方版本号时重新下载原版 → 继承类实例先补父版本
    /// （父版本缺失则按清单重装）→ 补本实例的库/jar/资源 → 再检查一次确认。
    /// </summary>
    public Task<string?> RepairInstanceWithoutLaunchAsync(GameFolder folder, string versionId,
        IProgress<ProgressInfo> progress, CancellationToken ct = default)
        => RepairInstanceWithoutLaunchAsync(folder, versionId, progress, ct, null);

    public async Task<string?> RepairInstanceWithoutLaunchAsync(GameFolder folder, string versionId,
        IProgress<ProgressInfo> progress, CancellationToken ct, string? architecture)
    {
        try
        {
            var cfg = ConfigService.Config;
            if (!LaunchMetadataReferenceService.CanConsult(cfg.LaunchCheckNetworkMode))
            {
                var local = await Task.Run(() => new InstanceIntegrityService(new LauncherService())
                    .Check(folder.Path, versionId, IntegrityCheckMode.Strict, ct, architecture), ct);
                return local.HasProblems ? XCL2.App.Services.Loc.T("Str_Legacy_dc6e7129e74af956", "当前为离线检查，未发起下载。可在启动时选择跳过补全，或在设置中切换为自动 / 在线后重试。") : null;
            }
            var integrity = new InstanceIntegrityService(new LauncherService());
            using var metadataDownloader = DownloadService.CreateForRepair(cfg);
            VersionManifestRoot? manifest = null;
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var completed = new Dictionary<string, VersionDetail>(StringComparer.OrdinalIgnoreCase);
            var item = DownloadQueueService.Instance.FindActiveForVersion(folder.Path, versionId);

            async Task<VersionDetail> EnsureMetadataAsync(string id, int depth)
            {
                ct.ThrowIfCancellationRequested();
                VersionInheritanceResolver.ValidateId(id);
                if (completed.TryGetValue(id, out var previous)) return previous;
                if (depth >= 64 || !active.Add(id)) throw new InvalidDataException(XCL2.App.Services.Loc.T("Str_Legacy_57f16321560e085c", "版本继承超过 64 层或出现循环，无法自动修复。"));
                try
                {
                    item?.RegisterInstallationTarget(id);
                    var directory = Path.Combine(folder.Path, "versions", id);
                    var jsonPath = FolderService.ResolveVersionJson(directory, id);
                    VersionDetail? own = null;
                    if (jsonPath != null)
                    {
                        try { own = System.Text.Json.JsonSerializer.Deserialize<VersionDetail>(await File.ReadAllTextAsync(jsonPath, ct)); }
                        catch (Exception error) when (error is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { }
                    }
                    if (own == null || (string.IsNullOrWhiteSpace(own.MainClass) && string.IsNullOrWhiteSpace(own.InheritsFrom)))
                    {
                        manifest ??= await metadataDownloader.GetVersionManifestAsync(ct);
                        var entry = manifest.Versions.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
                        if (entry == null) throw new InvalidDataException(XCL2.App.Services.Loc.F("Str_Legacy_1aff9412cf80c5b6", "版本「{0}」的描述文件缺失或损坏，且它不是可从官方清单恢复的原版；请先重新安装该版本。", (id)));
                        await metadataDownloader.InstallVersionAsync(folder.Path, entry, progress, ct);
                        jsonPath = FolderService.ResolveVersionJson(directory, id);
                        if (jsonPath == null) throw new InvalidDataException(XCL2.App.Services.Loc.F("Str_Legacy_059e1d3f5767c807", "补全后仍找不到版本「{0}」的描述文件。", (id)));
                        own = System.Text.Json.JsonSerializer.Deserialize<VersionDetail>(await File.ReadAllTextAsync(jsonPath, ct))
                            ?? throw new InvalidDataException(XCL2.App.Services.Loc.F("Str_Legacy_c7e9be706a429bbc", "版本「{0}」返回了空的描述文件。", (id)));
                    }
                    if (!string.IsNullOrWhiteSpace(own.InheritsFrom)) await EnsureMetadataAsync(own.InheritsFrom, depth + 1);
                    // jar=self names the already-read client, rather than another metadata dependency.
                    if (!string.IsNullOrWhiteSpace(own.Jar) && !string.Equals(own.Jar, id, StringComparison.OrdinalIgnoreCase))
                        await EnsureMetadataAsync(own.Jar, depth + 1);
                    completed[id] = own;
                    return own;
                }
                finally { active.Remove(id); }
            }

            await EnsureMetadataAsync(versionId, 0);
            foreach (var metadataId in completed.Keys)
            {
                ct.ThrowIfCancellationRequested();
                if (!ClientLoaderInstallService.NeedsStandaloneProfileRepair(folder.Path, metadataId)) continue;
                using var loaderRepair = new ClientLoaderInstallService(cfg);
                loaderRepair.InstallationTargetResolved += id => item?.RegisterInstallationTarget(id);
                await loaderRepair.RepairIncompleteStandaloneProfileAsync(folder.Path, metadataId, progress, ct, architecture);
            }
            var generatedRepair = await Task.Run(() => ForgeInstallerPreparation.FindRecoveryTarget(folder.Path, versionId, architecture), ct);
            if (generatedRepair != null)
            {
                var javaId = cfg.VersionJavaIdOverrides.TryGetValue(versionId, out var selectedJava) ? selectedJava : cfg.SelectedJavaId;
                var java = JavaEnvironmentPaths.ResolveExecutable(App.StartupArgs.JavaPathOverride ?? ConfigService.ResolveJavaPath(javaId) ?? cfg.JavaPath, preferConsole: true);
                if (java == null)
                    return XCL2.App.Services.Loc.T("Str_Legacy_09437471bf998bd9", "缺少需要由 Forge/NeoForge 安装器生成的文件，请先为该实例选择可用的 Java，再重试补全。仍可在启动时选择跳过。");
                progress.Report(new ProgressInfo("重新生成加载器必要文件", 0, 1, generatedRepair.Version));
                using var loader = new ClientLoaderInstallService(cfg);
                loader.InstallationTargetResolved += id => item?.RegisterInstallationTarget(id);
                await loader.InstallForgeOrNeoForgeClientAsync(folder.Path,
                    generatedRepair.NeoForge ? ServerCoreType.NeoForge : ServerCoreType.Forge,
                    generatedRepair.Version, java, progress, ct, repairFilesOnly: true);
            }
            var check = await Task.Run(() => integrity.Check(folder.Path, versionId, IntegrityCheckMode.Strict, ct, architecture), ct);
            if (check.VersionJsonMissing)
                return XCL2.App.Services.Loc.T("Str_Legacy_9e0eda9164edac65", "版本描述文件或继承关系仍然无效，请检查循环继承、缺少主类等问题，或重新安装该版本。");
            if (check.HasProblems) await RepairInstanceIntegrityAsync(folder.Path, versionId, check, cfg, progress, ct, architecture);
            var after = await Task.Run(() => integrity.Check(folder.Path, versionId, IntegrityCheckMode.Strict, ct, architecture), ct);
            return after.HasProblems ? XCL2.App.Services.Loc.T("Str_Legacy_bef6b06250b0ddcf", "补全后仍有文件缺失，请检查网络后重试，或重新安装该版本。") : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorPresenter.LogTechnicalDetail($"[未完成的安装·补全失败] {versionId}\n{ex}");
            return XCL2.App.Services.Loc.F("Str_Legacy_e18c4b699c2a8409", "补全失败：{0}", (ex.Message));
        }
    }

    /// <summary>
    /// 把"补全文件"作为一个任务登记进统一下载队列（标题栏右上角的下载抽屉）：
    /// 与安装版本/下载资源走同一条通道，因此可以暂停/继续/取消、有统一的进度与开始/完成提示，
    /// 并且补全期间会按 <see cref="DownloadQueueService.FindActiveForVersion"/> 拦住对该实例的启动。
    /// 补全失败（返回了失败原因）会抛出异常，让队列条目显示为"失败"并可点击重试。
    /// </summary>
    public void EnqueueInstanceRepair(GameFolder folder, string versionId, Action? onSuccess = null)
    {
        if (DownloadQueueService.Instance.FindActiveForVersion(folder.Path, versionId) != null)
        {
            ToastService.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_503a7eb1ed121a9f", "「{0}」已经在下载列表中，请稍候。", (versionId)));
            return;
        }

        var cfg = ConfigService.Config;
        var javaId = cfg.VersionJavaIdOverrides.TryGetValue(versionId, out var configuredJavaId) ? configuredJavaId : cfg.SelectedJavaId;
        var javaPath = JavaEnvironmentPaths.ResolveExecutable(App.StartupArgs.JavaPathOverride ?? ConfigService.ResolveJavaPath(javaId) ?? cfg.JavaPath);
        var architecture = JavaExecutableArchitecture.TryReadArchitecture(javaPath);
        var queuedRepair = DownloadQueueService.Instance.StartNew(XCL2.App.Services.Loc.F("Str_Legacy_86fad134a1a518b1", "补全文件 {0}", (versionId)), async (item, ct) =>
        {
            using var repairLease = ComponentsOperationLock.AcquireForLaunch(folder.Path, versionId);
            var error = await RepairInstanceWithoutLaunchAsync(folder, versionId, item.CreateProgress(), ct, architecture);
            if (error != null) throw new InvalidOperationException(error);
            await Dispatcher.InvokeAsync(() => onSuccess?.Invoke());
        }, targetVersionId: versionId, targetFolderPath: folder.Path);
        queuedRepair.KeepRequiredProgressOnCompletion = true;
        DownloadQueueService.Instance.NotifyRequiredTask(queuedRepair);
    }

    /// <summary>
    /// 启动前完整性检查使用已保存的模式；未选择时默认轻量检查。
    /// </summary>
    private IntegrityCheckMode GetOrPromptIntegrityCheckMode(AppConfig cfg)
    {
        // 保留用户原有的严格/简单模式。旧配置未选择时默认轻量检查，不阻塞启动询问。
        return cfg.IntegrityCheckMode ?? IntegrityCheckMode.Simple;
    }

    /// <summary>
    /// 启动前完整性检查：下载补全、继续现有文件或取消；只有确定的文件问题才要求选择。
    /// 未能完成的检查仅提示，不把未知状态误判为缺失。继续选择不依赖诊断记录是否写入。
    /// </summary>
    private async Task<bool> RunInstanceIntegrityCheckAsync(GameFolder folder, string versionId, AppConfig cfg,
        CancellationToken cancelToken, string? architecture = null, LauncherService.LaunchOptions? options = null,
        bool forceInspection = false, IReadOnlyList<string>? launchProblems = null)
    {
        if (string.IsNullOrEmpty(versionId)) return true;
        if (!await PrepareLaunchInspectionAsync(folder, versionId, cfg, options, forceInspection, architecture, cancelToken)) return false;
        if (!cfg.EnableLaunchHealthCheck && !forceInspection && options?.UseExpandedFileCheck != true) return true;
        var mode = options?.UseExpandedFileCheck == true ? IntegrityCheckMode.Strict : GetOrPromptIntegrityCheckMode(cfg);
        var integrityService = new InstanceIntegrityService(new LauncherService());
        string? repairFailure = null;
        while (true)
        {
            cancelToken.ThrowIfCancellationRequested();
            InstanceIntegrityService.IntegrityCheckResult check;
            try { check = await Task.Run(() => integrityService.Check(folder.Path, versionId, mode, cancelToken, architecture), cancelToken); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                check = new InstanceIntegrityService.IntegrityCheckResult();
                if (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    check.BlockingErrors.Add("启动路径不可用：" + ex.Message);
                else check.InspectionWarnings.Add("完整性检查未完成：" + ex.Message);
            }
            var missingFiles = new List<string>();
            var blockingErrors = new List<string>(check.BlockingErrors);
            var warnings = new List<string>(check.InspectionWarnings);
            warnings.AddRange(check.InspectionErrors);
            if (check.VersionJsonMissing && blockingErrors.Count == 0)
                blockingErrors.Add("版本描述文件或继承父版本未找到，无法构造 Minecraft 启动命令。" +
                    (check.CheckedPaths.Count > 0 ? "\n" + check.CheckedPaths[0] : ""));
            if (check.ClientJarMissing) missingFiles.Add("客户端主程序 jar 缺失或为空");
            missingFiles.AddRange(check.MissingLibraries); missingFiles.AddRange(check.MissingAssets);
            var legacyIssue = await GetLegacyLoaderIntegrityIssueAsync(folder, versionId, cancelToken, architecture);
            if (legacyIssue != null) warnings.Add(legacyIssue);
            if (launchProblems != null) missingFiles.AddRange(launchProblems);
            if (repairFailure != null) warnings.Add(repairFailure);
            cancelToken.ThrowIfCancellationRequested();
            if (options != null) options.ResolvedAssetsRoot = check.ResolvedAssetsRoot;
            var notice = LaunchIntegrityPromptPolicy.Create(missingFiles, blockingErrors, warnings);
            if (!notice.ShouldPrompt)
            {
                if (notice.Warnings.Count > 0)
                {
                    try { LauncherLogService.AppendLine("[启动检查提示] 未确认有缺失文件，继续启动：\n" + string.Join("\n", notice.Warnings)); } catch { }
                    ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_a9c6c532f2aebc0d", "部分文件检查未能确认，已保留检查信息；未发现确定缺失，继续启动。"));
                }
                return true;
            }
            var dlg = new IncompleteVersionDialog(versionId, notice.Details, notice.CanContinue,
                notice.Summary, notice.Title, canRepairOnline: LaunchMetadataReferenceService.CanConsult(cfg.LaunchCheckNetworkMode));
            if (dlg.ShowDialog() != true || dlg.Result == null) return false;
            switch (dlg.Result)
            {
                case IncompleteVersionDialog.ResultChoice.ChangeSearchPaths:
                    try
                    {
                        var edit = new DependencySearchPathsDialog(ResourceDownloadPath.ResolveChild(Path.Combine(folder.Path, "versions"), versionId));
                        if (edit.ShowDialog() == true) { launchProblems = null; repairFailure = null; }
                    }
                    catch (Exception ex) { MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_724b5e79f4f393ca", "无法打开依赖目录设置：{0}", (ex.Message))); }
                    continue;
                case IncompleteVersionDialog.ResultChoice.RemoveFromList:
                    InstanceDeletionService.HideFromList(cfg, folder.Path, versionId);
                    if (InstanceDeletionService.BuildKey(cfg.SelectedFolderPath ?? "", cfg.SelectedVersionId ?? "") == InstanceDeletionService.BuildKey(folder.Path, versionId))
                        cfg.SelectedVersionId = null;
                    ConfigService.Save(); RefreshSidebar(); return false;
                case IncompleteVersionDialog.ResultChoice.DeleteFromDisk:
                    try
                    {
                        if (dlg.DeleteMode == DeleteInstanceChoiceDialog.DeleteChoice.DeleteToRecycleBin)
                            InstanceDeletionService.DeleteToRecycleBin(cfg, folder.Path, versionId);
                        else InstanceDeletionService.DeletePermanently(cfg, folder.Path, versionId);
                        ConfigService.Save(); RefreshSidebar();
                    }
                    catch (Exception ex) { MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_8ef6d099e713004a", "删除失败：\n{0}", (ex.Message))); }
                    return false;
                case IncompleteVersionDialog.ResultChoice.ContinueWithExistingFiles:
                    if (options == null) return false;
                    if (!notice.CanContinue)
                    {
                        MessageBoxDialog.ShowWarning(string.Join("\n", notice.BlockingErrors), XCL2.App.Services.Loc.T("Str_Legacy_6e7029cc3779df87", "无法构造启动命令"));
                        continue;
                    }
                    return ContinueUsingCurrentFiles(folder, versionId, architecture, notice.Details, check.CheckedPaths, options, cancelToken);
                case IncompleteVersionDialog.ResultChoice.ContinueAndRepair:
                    try
                    {
                        await DownloadQueueService.Instance.RunAndWaitAsync(XCL2.App.Services.Loc.F("Str_Legacy_08f5e0a09f42f1be", "启动前补全文件 {0}", (versionId)), async (item, ct) =>
                        {
                            var error = await RepairInstanceWithoutLaunchAsync(folder, versionId, item.CreateProgress(), ct, architecture);
                            if (error != null) throw new InvalidOperationException(error);
                            return true;
                        }, cancelToken, targetVersionId: versionId, targetFolderPath: folder.Path);
                        launchProblems = null; repairFailure = null;
                    }
                    catch (OperationCanceledException) when (cancelToken.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException) { repairFailure = XCL2.App.Services.Loc.T("Str_Legacy_90c774c7fd642083", "补全任务已取消。仍可选择继续使用现有文件启动。"); }
                    catch (Exception ex) { repairFailure = XCL2.App.Services.Loc.F("Str_Legacy_d08b47ce6e3a51dd", "补全未完成：{0}", (ex.Message)); }
                    continue; // Recheck both successful and failed repairs; never turn refusal/cancellation into a download requirement.
                default: return false;
            }
        }
    }

    private bool ContinueUsingCurrentFiles(GameFolder folder, string versionId, string? architecture,
        IReadOnlyList<string> problems, IReadOnlyList<string> checkedPaths, LauncherService.LaunchOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options.AllowCurrentFilesForThisLaunch();
        options.ForceLaunchReportPath = ForcedLaunchRecord.TryWrite(Path.Combine(App.DataDir, "logs", "integrity"), folder.Path,
            versionId, architecture, problems, checkedPaths, "ContinueWithExistingFiles",
            error => ErrorPresenter.LogFallback("继续使用现有文件：本地检查记录未能写入，但不阻止启动", error));
        try
        {
            LauncherLogService.AppendLine("[继续启动] 用户选择不补全，仅本次使用现有文件。" +
                (options.ForceLaunchReportPath is { } report ? " 检查记录：" + report : " 检查记录未能写入。"));
        }
        catch { }
        return true;
    }

    /// <summary>
    /// 启动游戏的实际逻辑，从 Launch_Click 拆出来，专门用于被防手滑冷却的
    /// try/finally 包裹，避免把冷却相关代码和原有的一大段启动流程混在一起、
    /// 显得臃肿难读。
    /// </summary>
    private async Task LaunchInternalAsync(object sender, RoutedEventArgs e, bool skipAccountConfirm = false, CancellationToken cancelToken = default,
        MigrationValidationLaunchRequest? validationRequest = null, Action<GameProcessInfo>? sessionStarted = null,
        LauncherService.LaunchOptions? retry = null)
    {
        using var requiredLaunchDialogs = OverlayDialogService.RequireVisibleDialogs();
        // 取消本次等待不会取消整个启动器的更新检查，也不会绕过必要更新。
        try { await EnsureStartupUpdateGateAsync().WaitAsync(cancelToken); }
        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested)
        {
            if (validationRequest == null && retry == null)
            {
                _startupLaunchResult?.TrySetResult(new(1, "launch", "Canceled", "LaunchCanceled"));
                _startupLaunchResult = null;
            }
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
            return;
        }
        if (_isWindowClosed || UpdateCheckService.IsRequiredUpdatePending || _closeRequestAccepted) return;
        var commandResult = validationRequest == null && retry == null ? _startupLaunchResult : null;
        var embeddedAtLaunchStart = InProcessJvmService.ActiveSession;
        if (validationRequest == null && retry == null) _startupLaunchResult = null;
        try
        {
        if (cancelToken.IsCancellationRequested) return;
        var cfg = ConfigService.Config;
        var account = ConfigService.GetSelectedAccount();
        if (retry != null)
        {
            account = cfg.GuestModeEnabled ? ConfigService.GuestAccount :
                ConfigService.Accounts.FirstOrDefault(candidate => candidate.Id == retry.Account.Id);
            if (account == null || account.Id != retry.Account.Id || account.IsGuest != retry.Account.IsGuest)
            {
                MessageBoxDialog.ShowInfo(Loc.T("Str_GlRetry_Account", "上次启动使用的账户已不可用。"));
                return;
            }
        }
        var targetRoot = retry?.MinecraftDir ?? validationRequest?.Target.MinecraftDirectory;
        var folder = targetRoot == null
            ? cfg.Folders.FirstOrDefault(f => f.Path == cfg.SelectedFolderPath)
            : cfg.Folders.FirstOrDefault(f => InstanceDirectoryPathSafety.Same(f.Path, targetRoot));
        // Keep the clicked instance stable while account/Java dialogs and asynchronous repair are running.
        var launchVersionId = retry?.VersionId ?? validationRequest?.Target.VersionId ?? cfg.SelectedVersionId;

        var needsAccountConfirm = !skipAccountConfirm &&
            (ConfigService.Accounts.Count > 1
            || (ConfigService.Accounts.Count == 1 && string.IsNullOrEmpty(cfg.LastSelectedAccountId)));
        if (!cfg.GuestModeEnabled && needsAccountConfirm)
        {
            var picker = new AccountPickerDialog(this, ConfigService.Accounts, cfg.LastSelectedAccountId);
            if (OverlayDialogService.ShowModal(picker) != true)
            {
                // Round16 反馈：之前这里直接静默 return，用户点"取消"后界面毫无反应，
                // 体验上跟"点了没反应/软件卡死"没区别。这里跟同一方法里其它分支
                // （没账户/没选文件夹）一样用 MessageBox 给一句明确提示。
                ToastService.ShowInfo(Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
                return;
            }
            account = picker.SelectedAccount;
            if (account != null)
            {
                if (picker.RememberChoice)
                {
                    // "记住这次选择"：跟账户管理页的切换账户是同一份逻辑(SelectAccount)，
                    // 之后不勾选记住的启动也会默认选中这一个，直到用户下次又手动切换。
                    ConfigService.SelectAccount(account.Id);
                }
                RefreshSidebar();
            }
        }

        if (cancelToken.IsCancellationRequested)
            return;

        if (account == null)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Sign_In_Or_Create_An_Offline_Account_On_", "请先在“账户管理”中登录或创建一个离线账户。"), Loc.T("Str_Status_Tip", "提示"));
            NavAccounts_Click(sender, e);
            return;
        }
        if (folder == null || string.IsNullOrEmpty(launchVersionId))
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_Choose_A_Minecraft_Folder_And_A_Game_Ver", "请先在“版本选择”中选择 .minecraft 文件夹和游戏版本。"));
            NavVersions_Click(sender, e);
            return;
        }

        var installingItem = DownloadQueueService.Instance.FindActiveForVersion(folder.Path, launchVersionId);
        if (installingItem != null)
        {
            var paused = installingItem.Status == DownloadQueueItemStatus.Paused;
            MessageBoxDialog.ShowInfo(
                XCL2.App.Services.Loc.F("Str_Legacy_07826d33413de896", "版本「{0}」{1}\n\n该版本目录里的文件还不完整，现在启动大概率会直接崩溃。\n{2}\n\n如果只是想先玩别的，可以在「版本选择」里换一个已经装好的版本，那不受影响。", (launchVersionId), ((paused ? "的安装还没有完成（当前已暂停）。" : "正在下载安装中。")), ((paused
                    ? "请在标题栏的下载列表里点「继续」把它装完，再启动。"
                    : "请等它装完（进度可以在标题栏的下载列表里看）再启动。"))),
                XCL2.App.Services.Loc.T("Str_Legacy_17775dec38aed5ba", "版本还在安装中"));
            return;
        }

        try
        {
            // Cover preparation/repair as well as process creation. LauncherService transfers a second
            // shared lease to the game process, so this one can end when launch observation completes.
            using var preparationLease = ComponentsOperationLock.AcquireForLaunch(folder.Path, launchVersionId);

            if (account.Type == AccountType.AuthServer && string.IsNullOrWhiteSpace(account.MinecraftAccessToken))
            {
                MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_d7ce885b75dbc48a", "账户令牌仅保留在本次运行中，请先重新登录认证服务器账户后再启动。"), XCL2.App.Services.Loc.T("Str_Cs_Sign_In_Required", "需要重新登录"));
                NavAccounts_Click(sender, e);
                return;
            }

            // 微软账户：若 access token 即将过期，先静默刷新。
            // 根因修复（"账户管理显示已登录微软账户，进游戏却变成 Demo 试玩"）：
            // 之前无论刷新成功与否，只要没抛异常就会往下走去启动游戏——刷新失败
            // （RefreshAsync 返回 null，比如 refresh token 已过期/被吊销/网络问题）
            // 或者压根没有 MsRefreshToken 时，会原样带着已经过期的旧 access token
            // 拼进启动参数。Minecraft 收到无效/过期的 accessToken 不会报错，而是
            // 静默降级成离线试玩(Demo)模式——这正是现象的根源。
            // 现在改成：刷新失败/无 refresh token 可用时，只要 access token 确实已过期，
            // 就直接终止启动流程并提示用户重新登录，不再拿失效凭证去启动游戏。
            if (account.Type == AccountType.Microsoft &&
                (string.IsNullOrWhiteSpace(account.MinecraftAccessToken) || account.AccessTokenExpiresAtUtc == null || account.AccessTokenExpiresAtUtc < DateTime.UtcNow.AddMinutes(5)))
            {
                Account? refreshed = null;
                var refreshFailureReason = RefreshFailureReason.None;
                if (!string.IsNullOrEmpty(account.MsRefreshToken))
                {
                    var msAuth = new MicrosoftAuthService();
                    refreshed = await msAuth.RefreshAsync(account.MsRefreshToken, cancelToken);
                    refreshFailureReason = msAuth.LastRefreshFailureReason;
                }

                if (refreshed != null)
                {
                    refreshed.Id = account.Id;
                    ConfigService.AddOrUpdateAccount(refreshed);
                    account = refreshed;
                }
                else if (string.IsNullOrWhiteSpace(account.MinecraftAccessToken) || account.AccessTokenExpiresAtUtc == null || account.AccessTokenExpiresAtUtc < DateTime.UtcNow)
                {
                    // access token 已经确实过期、且刷新拿不到新的。
                    //
                    // 「令牌保留时效」降级：只有在刷新失败原因明确是"服务不可用"（断网/微软服务
                    // 本身故障/超时，见 RefreshFailureReason.ServiceUnavailable）——而不是
                    // "refresh token 已被明确拒绝"（TokenInvalid，真正的授权失效）——且账户
                    // 最近一次成功在线校验距今没有超过 cfg.AccountTokenGracePeriodDays 天时，
                    // 才允许直接用本地缓存的正版 Uuid/Username 离线启动，不阻塞玩家。
                    // AccountTokenGracePeriodDays=0 表示用户主动关闭了该降级，一律直接拦截。
                    var withinGracePeriod =
                        !string.IsNullOrWhiteSpace(account.MinecraftAccessToken) &&
                        refreshFailureReason == RefreshFailureReason.ServiceUnavailable &&
                        cfg.AccountTokenGracePeriodDays > 0 &&
                        account.LastVerifiedAtUtc != null &&
                        account.LastVerifiedAtUtc.Value.AddDays(cfg.AccountTokenGracePeriodDays) >= DateTime.UtcNow;

                    if (!withinGracePeriod)
                    {
                        var reasonHint = refreshFailureReason == RefreshFailureReason.TokenInvalid
                            ? XCL2.App.Services.Loc.T("Str_Legacy_523397dd883ce085", "（登录状态已被微软服务器明确拒绝，需要重新登录，无法离线继续使用。）")
                            : XCL2.App.Services.Loc.T("Str_Legacy_4d952be797f0ada9", "（如果直接用过期状态启动，Minecraft 会静默进入离线试玩(Demo)模式而不会报错，为避免这种情况这里主动拦截。）");
                        MessageBoxDialog.ShowWarning(
                            XCL2.App.Services.Loc.F("Str_Legacy_77ec20a51ffdd7c8", "账户「{0}」的登录状态已过期，且自动刷新失败，请重新登录微软账户后再启动游戏。\n{1}", (account.Username), (reasonHint)),
                            Loc.T("Str_Cs_Sign_In_Required", "需要重新登录"));
                        NavAccounts_Click(sender, e);
                        return;
                    }

                    // 走令牌保留时效降级：Mojang/微软服务暂时联系不上，但账户最近验证过、
                    // 且本地缓存了该账户的正版 Uuid，直接沿用现有 account（其 Uuid/Username
                    // 就是最后一次成功登录时拿到的正版信息）离线启动，不再纠结 access token
                    // 本身——LauncherService 拼参数只要求 Uuid+Username+一个非空 accessToken
                    // 字符串占位，不会二次向 Mojang 校验该 token，所以过期的旧 token 在这条
                    // 路径下可以继续沿用，不影响正常进入游戏。
                }
                // else: token 还没到硬过期时间（只是进入 5 分钟提前刷新窗口)，刷新虽失败但
                // 旧 token 短期内应该仍然有效，容许继续启动，避免因为一次偶发的网络抖动
                // 就完全无法进游戏。
            }

            if (cancelToken.IsCancellationRequested)
                return;

            // 只统计实际使用离线账户的启动。正版和认证服务器账户均不会触发提示。
            if (account.Type == AccountType.Offline && !account.IsGuest)
            {
                OfflineLaunchReminderService.OnOfflineLaunch(cfg);
                ConfigService.Save();
            }

            var javaService = new JavaService();

            // 版本隔离设置要提前算出来，因为下面判断"该版本需要 Java 几"时要扫描正确的
            // mods 目录(隔离开启时是 versions/<id>/mods，关闭时是 .minecraft 根目录下的 mods)，
            // 用错目录会导致扫描不到已安装的 mod，从而漏判 Java 版本要求。
            var directoryLayout = retry?.DirectoryLayout ?? InstanceDirectoryLayout.Resolve(cfg, folder.Path, launchVersionId);
            var isolateVersion = directoryLayout.BulkIsolation;
            if (validationRequest != null &&
                (!InstanceDirectoryPathSafety.Same(directoryLayout.GameDirectory, validationRequest.Target.GameDirectory)
                 || !InstanceDirectoryPathSafety.Same(directoryLayout.DirectoryFor("saves"), validationRequest.Target.SavesDirectory)))
                throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_dff460fb2c1dfb33", "迁移测试的目录配置已改变，请重新打开测试窗口后再启动。"));

            // 自动匹配 Java，按优先级从高到低：
            //   1) 用户为该具体版本单独指定的 Java 版本(VersionJavaOverrides)——最高优先级，
            //      用于兜底极端情况(比如某个 mod 没有按标准字段声明 Java 要求导致自动探测漏判)，
            //      用户可以针对单个版本手动指定，不需要牵动全局高级模式设置。
            //   2) 自动探测：version json 的 javaVersion.majorVersion + mods 目录下所有
            //      fabric.mod.json 里 depends.java 声明的最低版本，取两者较大值。
            //      之前的实现只看 version json，装了要求更高 Java 版本的 mod(如本例的
            //      Fabric API/Voice Chat 要求 25+)时完全探测不到，导致下载/选用了版本本体
            //      要求的 21，一进游戏 Fabric Loader 直接报 "Incompatible mods found"。
            //   3) 高级模式下用户设置的全局默认版本(cfg.PreferredJavaMajorVersion)。
            var requiredJavaMajor = LauncherService.GetRequiredJavaMajorVersion(
                folder.Path, launchVersionId, isolateVersion, directoryLayout.DirectoryFor("mods"));

            int? preferMajor;
            if (cfg.VersionJavaOverrides.TryGetValue(launchVersionId, out var versionOverride) && versionOverride > 0)
                preferMajor = versionOverride;
            else if (requiredJavaMajor is > 0)
                preferMajor = requiredJavaMajor;
            else
                preferMajor = cfg.AdvancedMode ? cfg.PreferredJavaMajorVersion : null;

            // Java 列表优先级最高：如果用户为该版本明确选了列表里的某一条(VersionJavaIdOverrides)，
            // 或者虽然没为该版本单独选、但设了全局默认 Java(SelectedJavaId)，直接用它的路径，
            // 不再走下面的"按主版本号搜索"逻辑——这是用户明确的选择，不需要再猜。
            // 记录的文件如果已经被移动/删除(ResolveJavaPath 返回 null)，则安全回退到旧的搜索逻辑。
            var javaIdOverride = cfg.VersionJavaIdOverrides.TryGetValue(launchVersionId, out var vjid) ? vjid : cfg.SelectedJavaId;
            // Snapshot UI-owned configuration before probing executables on a worker.
            var registeredJavaPaths = ConfigService.GetJavaListInPriorityOrder().Select(entry => entry.JavawPath).ToArray();
            var javaPath = ConfigService.ResolveJavaPath(javaIdOverride);
            var explicitCliJava = retry != null || !string.IsNullOrWhiteSpace(App.StartupArgs.JavaPathOverride);
            if (explicitCliJava)
            {
                var requested = retry?.JavaPath ?? App.StartupArgs.JavaPathOverride!;
                javaPath = JavaEnvironmentPaths.ResolveCommandLinePath(requested)
                    ?? throw new FileNotFoundException(Loc.F("Str_Java_InvalidOverride", "指定的路径中未找到 Java 程序：{0}", requested), requested);
            }
            else if (javaPath == null)
                javaPath = await Task.Run(() => javaService.FindJava(cfg.JavaPath, preferMajor,
                    configService: null, cancellationToken: cancelToken, registeredJavaPaths: registeredJavaPaths, verifyUnspecifiedVersion: true), cancelToken);
            var justDownloaded = false;

            var skipMismatchPrompt = cfg.VersionSkipJavaMismatchPrompt.Contains(launchVersionId);
            // --java is an explicit session override; automatic matching must not replace that file.
            if (!explicitCliJava && javaIdOverride != null && javaPath != null && preferMajor is > 0 && !skipMismatchPrompt)
            {
                // 探测与管道排空均有截止；在后台等待并传递取消，避免阻塞窗口。
                var actualMajor = await Task.Run(() => JavaService.TryGetJavaMajorVersionSync(javaPath, cancelToken), cancelToken);

                if (actualMajor is > 0 && preferMajor is > 0 && !JavaService.IsJavaMajorCompatible(actualMajor.Value, preferMajor.Value))
                {
                    var suggestion = $"选择切换后会重新探测列表中的 Java {preferMajor}；没有实际匹配项时会下载便携版。";

                    bool shouldSwitch;
                    if (cfg.EnforceJavaVersionMatch)
                    {
                        // 强制模式：不给"仍然使用"的选项，弹窗只是告知，点确定就直接切换。
                        MessageBoxDialog.ShowWarning(
                            XCL2.App.Services.Loc.F("Str_Legacy_c01fe864f82d3180", "你为该版本手动指定的 Java 是 {0}，但该版本自动匹配的应该是 Java {1}（如果不手动指定，启动器本来会自动帮你选到该版本）。\n\n已开启「强制使用匹配 Java」，将自动切换到 Java {2} 后再启动。\n{3}", (actualMajor), (preferMajor), (preferMajor), (suggestion)),
                            XCL2.App.Services.Loc.T("Str_Legacy_606998915b67b509", "Java 版本不匹配，已自动切换"));
                        shouldSwitch = true;
                    }
                    else
                    {
                        var switchResult = MessageBoxDialog.ShowConfirm(
                            XCL2.App.Services.Loc.F("Str_Legacy_c3b5383a8cd95a7e", "你为该版本手动指定的 Java 是 {0}，但该版本自动匹配的应该是 Java {1}（如果不手动指定，启动器本来会自动帮你选到该版本）。用不匹配的版本启动很可能会崩溃（常见报错如 UnsupportedClassVersionError）。\n\n{2}\n\n点「是」改用匹配的 Java {3}；点「否」仍然使用当前该 Java {4}（不建议，除非你清楚自己在做什么）。\n\n提示：可以在「设置」页开启「强制使用匹配 Java」，开启后遇到这种情况会直接自动切换，不再询问。", (actualMajor), (preferMajor), (suggestion), (preferMajor), (actualMajor)),
                            XCL2.App.Services.Loc.T("Str_Legacy_aade945737fee4fe", "Java 版本可能不匹配"));
                        shouldSwitch = switchResult;
                    }

                    if (shouldSwitch)
                    {
                        // 改用匹配版本：优先用列表里已登记的匹配项，没有就清空覆盖走回下面的
                        // 自动探测/下载逻辑（preferMajor 已经算好了，FindJava/下载都会用它）。
                        javaPath = await Task.Run(() => javaService.FindJava(null, preferMajor,
                            configService: null, cancellationToken: cancelToken, registeredJavaPaths: registeredJavaPaths, verifyUnspecifiedVersion: true), cancelToken);
                    }
                    // 非强制模式选"否"：保留原 javaPath 不变，尊重用户的明确选择。
                }
            }
            if (javaPath == null)
            {
                var versionHint = preferMajor is > 0
                    ? XCL2.App.Services.Loc.F("Str_Legacy_da94f1f4eca5932d", "该游戏需要 Java {0}，但启动器没有找到合适的 Java（可能没安装，或现有版本不匹配）。", (preferMajor))
                    : XCL2.App.Services.Loc.T("Str_Legacy_87ac8db3cf9b21fd", "启动器没有找到该游戏可用的 Java。");
                var friendlyHint = cfg.AdvancedMode ? ""
                    : XCL2.App.Services.Loc.T("Str_Legacy_71f378df09906251", "\n\nJava 是该游戏的心脏。你可以理解为：没有 Java，游戏就只是一层空壳，操作系统不认识它，因此无法运行。");
                var result = MessageBoxDialog.ShowConfirm(
                    XCL2.App.Services.Loc.F("Str_Legacy_ce338c4f1c6e906d", "{0}{1}\n\n是否让 XCL2 按该 Minecraft 版本的需求自动匹配并下载合适的便携版 Java？", (versionHint), (friendlyHint)),
                    XCL2.App.Services.Loc.T("Str_Legacy_528c8f077e65dba2", "游戏缺少 Java"));
                if (!result) return;

                // 启动等待统一下载列表的真实结果；取消或失败不会继续启动。
                var arch = cfg.AdvancedMode ? cfg.PreferredJavaArch
                    : (Environment.Is64BitOperatingSystem ? "x64" : "x86");
                var installMode = cfg.AdvancedMode && cfg.PreferredJavaInstallMode == "System"
                    ? JavaInstallMode.System : JavaInstallMode.Portable;
                var packageKind = string.Equals(cfg.PreferredJavaPackageKind, "Jre", StringComparison.OrdinalIgnoreCase)
                    ? JavaPackageKind.Jre : JavaPackageKind.Jdk;
                var request = new JavaDownloadRequest(
                    JavaService.GetDownloadTargetMajorVersion(preferMajor is > 0 ? preferMajor.Value : 21),
                    arch, installMode, packageKind);
                javaPath = await JavaDownloadQueueService.DownloadAsync(javaService, request, ct: cancelToken);
                justDownloaded = true;
            }

            // 只有"手动指定路径为空、这次是靠自动探测/下载补上的"才写回配置里的"便携版已下载"记录；
            // 绝不覆盖用户在设置里手动填写的 JavaPath——那是明确的手动覆盖，写死一条路径反而会让
            // 以后启动其他要求不同 Java 版本的版本时，永远被这一条手动路径卡住，起不到自动匹配的作用。
            if (justDownloaded && string.IsNullOrEmpty(cfg.JavaPath))
            {
                cfg.JavaPath = javaPath;
                ConfigService.Save();
            }

            // 用户主动选择的离线自定义皮肤、认证服务器账户继续使用原有皮肤补丁流程。
            // 未配置皮肤的离线账户保持 None 标记，启动器使用内嵌默认 Steve 外观；
            // 不按用户名抓取同名正版皮肤，也不自动写成 Custom 或强制下载补丁。
            List<string>? skinJvmArgs = null;
            var needsAuthlibInjector =
                (account.Type == AccountType.Offline && account.SkinType == OfflineSkinType.Custom) ||
                (account.Type == AccountType.AuthServer && !string.IsNullOrWhiteSpace(account.AuthServerApiRoot));

            if (needsAuthlibInjector)
            {
                var skinService = new SkinService();
                if (!File.Exists(skinService.AuthlibInjectorPath))
                {

                    var shouldDownload = true;
                    if (account.Type == AccountType.Offline)
                    {
                        shouldDownload = await MessageBoxDialog.ShowConfirmWithTimeoutAsync(
                            XCL2.App.Services.Loc.F("Str_Legacy_80c5b6d75843a349", "离线账户「{0}」需要下载「万能皮肤补丁」(authlib-injector) 才能显示自定义/正版同名皮肤，并修复部分版本下多人游戏按钮被禁用的问题。\n\n是否现在下载？不下载也可以正常启动游戏，只是会显示默认的史蒂夫/艾利克斯外观。", (account.Username)),
                            XCL2.App.Services.Loc.T("Str_Legacy_1d490e883597c1aa", "是否下载万能皮肤补丁"),
                            10, false);
                    }

                    if (shouldDownload)
                    {
                        try
                        {
                            await DownloadQueueService.Instance.RunAndWaitAsync(XCL2.App.Services.Loc.T("Str_Cs_Downloading_Customskinloader", "下载万能皮肤补丁"),
                                (item, ct) => skinService.EnsureAuthlibInjectorAsync(item.CreateProgress(), ct), cancelToken);
                        }
                        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception skinEx)
                        {
                            var hint = account.Type == AccountType.AuthServer
                                ? XCL2.App.Services.Loc.T("Str_Legacy_8d9f594aa4b80976", "下载万能皮肤补丁失败，本次将无法通过认证服务器的皮肤/会话校验：\n")
                                : XCL2.App.Services.Loc.T("Str_Legacy_3fab5e70a6bd267e", "下载万能皮肤补丁失败，本次可能无法正常使用多人游戏（部分版本会因此禁用多人游戏按钮）、自定义皮肤也不会生效：\n");
                            MessageBoxDialog.ShowWarning(hint + skinEx.Message, Loc.T("Str_Cs_Failed_To_Download_The_Skin_Patch", "皮肤补丁下载失败"));
                        }
                    }
                }
                skinJvmArgs = skinService.BuildSkinJvmArgs(account, cfg.SkinApiRoot);
            }

            // "开启后进入某某某服务器"：按当前选中版本 id 查一次是否配置了自动进服务器地址，
            // 没配置/配置为空白都传 null，LauncherService 内部会原样跳过 quickPlayMultiplayer
            // 该参数，行为等同于该功能上线前——纯增量开关，不影响没设置过的实例。
            string? autoJoinServer = null;
            if (cfg.VersionAutoJoinServer.TryGetValue(launchVersionId, out var configuredServer)
                && !string.IsNullOrWhiteSpace(configuredServer))
            {
                autoJoinServer = configuredServer.Trim();
            }
            if (!string.IsNullOrWhiteSpace(App.StartupArgs.AutoJoinServer)) autoJoinServer = App.StartupArgs.AutoJoinServer.Trim();
            if (validationRequest != null) autoJoinServer = null;

            // 每次实际启动重新计算动态内存；实例手动覆盖和全局手动值由同一服务解析。
            // 显示总量/剩余量的选择不改变百分比计算的总物理内存基准。
            var instanceSettings = InstanceConfigService.TryLoad(Path.Combine(folder.Path, "versions", launchVersionId));
            var javaBitness = JavaService.TryGetJavaBitness(javaPath);
            var launchArchitecture = JavaExecutableArchitecture.TryReadArchitecture(javaPath);
            var launchMemory = MemoryOptimizerService.ConstrainForJava(cfg,
                MemoryOptimizerService.ResolveLaunchMemory(cfg, instanceSettings), javaBitness);
            if (App.StartupArgs.MinMemoryMb.HasValue || App.StartupArgs.MaxMemoryMb.HasValue)
            {
                var memory = CommandLineSessionPolicy.ResolveMemory(launchMemory.MinMemoryMb,
                    launchMemory.MaxMemoryMb, App.StartupArgs.MinMemoryMb, App.StartupArgs.MaxMemoryMb);
                launchMemory = new MemoryOptimizerService.LaunchMemory(memory.MinMb, memory.MaxMb,
                    false, $"本次命令行内存：最小 {memory.MinMb}MB，最大 {memory.MaxMb}MB。");
            }
            if (!string.IsNullOrWhiteSpace(launchMemory.Explanation))
                LauncherLogService.AppendLine("[动态内存] " + launchMemory.Explanation);

            var launcher = new LauncherService();
            var options = retry ?? new LauncherService.LaunchOptions
            {
                MinecraftDir = folder.Path,
                VersionId = launchVersionId,
                JavaPath = javaPath,
                Account = account,
                MinMemoryMb = launchMemory.MinMemoryMb,
                MaxMemoryMb = launchMemory.MaxMemoryMb,
                WindowWidth = cfg.WindowWidth,
                WindowHeight = cfg.WindowHeight,
                ShowConsoleWindow = cfg.EnableGameConsoleWindow,
                IsolateVersion = isolateVersion,
                DirectoryLayout = directoryLayout,
                ProcessMode = validationRequest == null ? cfg.GameProcessMode : GameProcessMode.Detached,
                AutoJoinWorldName = validationRequest != null ? validationRequest.AutoJoinWorldName ?? string.Empty
                    : instanceSettings?.AutoJoinWorldName ?? cfg.DefaultAutoJoinWorldName,
                QuickPlayLogPath = validationRequest?.QuickPlayLogPath,
                GameLanguage = cfg.GameLanguage,
                GraphicsApiPreference = instanceSettings?.GraphicsApiPreference,
                UseHighPerformanceGpu = instanceSettings?.ResolveUseHighPerformanceGpuForGame(cfg) ?? cfg.UseHighPerformanceGpuForGame,
                VersionTypeLabel = cfg.GameVersionTypeLabel,
                SkinJvmArgs = skinJvmArgs,
                // 自定义 JVM 参数仅在高手模式下生效：普通模式下即使配置里残留了历史值，
                // 也不应该被悄悄应用，避免用户切回普通模式后出现"不知道为什么还生效"的困惑。
                CustomJvmArgs = CommandLineSessionPolicy.CombineJvmArguments(cfg.AdvancedMode,
                    instanceSettings?.CustomJvmArgs, cfg.CustomJvmArgs, App.StartupArgs.ExtraJvmArgs),
                PreLaunchCommand = cfg.PreLaunchCommand,
                AutoJoinServerAddress = autoJoinServer,
                RequireAutoJoinServerSupport = validationRequest == null && !string.IsNullOrWhiteSpace(App.StartupArgs.AutoJoinServer),
                ExtraGameArgs = validationRequest == null ? App.StartupArgs.ExtraGameArgs : null,
                LaunchFullscreen = App.StartupArgs.LaunchFullscreen
            };

            if (retry != null)
            {
                options.Account = account;
                options.SkinJvmArgs = skinJvmArgs;
                options.ProcessMode = GameProcessMode.Detached;
                ShowLaunchStatus(Loc.T("Str_GlRetry_Preparing", "正在准备软件渲染器…"));
                options.SoftwareRenderer = await SoftwareOpenGlRuntime.PrepareAsync(javaPath, cancelToken);
            }

            // JVM 参数预检：设置里的内存 + 自定义 JVM 参数。必然会让 JVM 起不来的写法
            // （缺 -、Xms>Xmx、-Xmx4096 没单位、写了 -version、GC 冲突……）在拉起进程之前就拦下，
            // 让用户立刻知道改哪里，而不是等进程闪退后再看一堆控制台输出。
            // 预检本身出错不影响启动；非致命的提示只写启动器日志，不打扰用户。
            try
            {
                int? jvmLintMajor = null;
                if (!string.IsNullOrWhiteSpace(options.CustomJvmArgs))
                    jvmLintMajor = await Task.Run(() => JavaService.TryGetJavaMajorVersionSync(javaPath, cancelToken), cancelToken);
                var jvmLintIssues = JvmArgumentDiagnostics.Lint(options.CustomJvmArgs,
                    options.MinMemoryMb, options.MaxMemoryMb, jvmLintMajor, javaBitness);
                foreach (var issue in jvmLintIssues)
                    LauncherLogService.AppendLine(
                        $"[JVM参数检查] {(issue.Severity == JvmIssueSeverity.Fatal ? "错误" : "提示")}：{issue.Text}");
                var fatalJvmIssues = jvmLintIssues.Where(jx => jx.Severity == JvmIssueSeverity.Fatal).ToList();
                if (fatalJvmIssues.Count > 0 &&
                    !MessageBoxDialog.ShowConfirm(
                        XCL2.App.Services.Loc.F("Str_Legacy_827eff14d6264c27", "检测到 JVM 启动参数有问题，按现在的设置游戏很可能无法启动：\n\n{0}\n\n是否仍要尝试启动？（选“取消”可先去修改设置）", (JvmArgumentDiagnostics.FormatForDialog(fatalJvmIssues))),
                        XCL2.App.Services.Loc.T("Str_Legacy_db4f9f756ced7614", "JVM 参数有误")))
                    return;
            }
            catch (OperationCanceledException) when (cancelToken.IsCancellationRequested) { throw; }
            catch (Exception jvmLintEx)
            {
                ErrorPresenter.LogFallback("JVM 参数预检失败(不影响启动)", jvmLintEx);
            }

            // Integrity issues are choices, including customized loader metadata; no automatic repair precedes the choice.
            try
            {
                if (!await RunInstanceIntegrityCheckAsync(folder, launchVersionId, cfg, cancelToken, launchArchitecture, options)) return;
            }
            catch (OperationCanceledException) { return; }

            // 自动脚本由启动内核在创建会话后记录实际参数，不参与启动前检查。

            if (cancelToken.IsCancellationRequested)
            {
                ToastService.ShowSuccess(Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
                return;
            }

            // ===================== 操作模式：键鼠 / 触屏 =====================
            // 本次明确选择优先于全局默认。关闭选择框/倒计时按键鼠模式处理；
            // 选择键鼠时不加载触屏会话，也不恢复或写入触屏鼠标配置。
            var useTouchMode = retry?.UseTouchMode ?? cfg.TouchModeEnabled;
            var rememberInputMode = false;
            if (retry == null && cfg.AskInputModeBeforeLaunch)
            {
                // 保留原内嵌选择框与倒计时；本提示等待时若主窗口在后台/最小化/托盘，
                // 额外提供通知中心的本次选择按钮，关闭或取消时同步撤销通知。
                var modeWindow = InputModePromptService.Show(this, cfg.TouchModeEnabled,
                    cfg.InputModeAskCountdownSeconds, RestoreFromTray, cancelToken);
                cancelToken.ThrowIfCancellationRequested();
                // 直接关掉窗口(UseTouchMode 为 null)按"键鼠"处理——不确定的时候选不会改变
                // 原有体验的那一边，而不是给用户扣上一层他没要的悬浮层。
                useTouchMode = modeWindow.UseTouchMode == true;

                // 只有用户真的动手选了才可能写配置。倒计时超时属于"没表态"，这时候即便
                // 复选框是勾上的也绝不能把它当成长期选择存下去，否则会出现"人走开一次，
                // 以后就再也不问了"这种用户完全没同意过的结果。
                rememberInputMode = !modeWindow.TimedOut && modeWindow.RememberChoice;

                LauncherLogService.AppendLine(
                    $"[操作模式] 本次启动使用 {(useTouchMode ? "触屏模式" : "键鼠模式")}" +
                    (modeWindow.TimedOut ? "（倒计时超时自动选择）" : ""));
            }

            if (useTouchMode && !TouchUseTerms.Ensure(ConfigService, cancelToken))
            {
                ToastService.ShowInfo(Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
                return;
            }
            cancelToken.ThrowIfCancellationRequested();
            if (rememberInputMode)
            {
                cfg.TouchModeEnabled = useTouchMode;
                cfg.AskInputModeBeforeLaunch = false;
                ConfigService.Save();
            }

            // 触屏模式 + 26.3 正式版以下的版本：弹二次确认框，选"否"则取消本次启动。
            if (retry == null && useTouchMode && !string.IsNullOrEmpty(launchVersionId) &&
                TouchModeVersionPolicy.IsBelowSupported(
                    Path.Combine(folder.Path, "versions", launchVersionId), launchVersionId))
            {
                LauncherLogService.AppendLine($"[触屏模式] 版本 {launchVersionId} 低于 26.3，已弹出二次确认。");
                if (!MessageBoxDialog.ShowConfirm(TouchModeVersionPolicy.WarningMessage, XCL2.App.Services.Loc.T("Str_Legacy_0a51fe4e752a70fc", "触屏模式提示")))
                {
                    ToastService.ShowSuccess(Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
                    return;
                }
            }

            LauncherLogService.AppendLine($"[启动游戏] 账户={account.DisplayLabel} 版本={launchVersionId}");

            options.UseTouchMode = useTouchMode;

            GameProcessInfo processInfo;
            try
            {
                processInfo = await launcher.LaunchAsync(options, cancelToken);

                // Launch() 本身是同步阻塞调用（拼参数+起进程），中间没有 await 让出线程，
                // 理论上不会跟"点取消"该 UI 事件真正并发；但保留这一步兜底检查——万一
                // 用户点击恰好落在 Launch() 刚返回、还没执行到下面这行代码的极短窗口内，
                // 也要把已经拉起来的进程立刻结束掉，而不是任由它继续运行、弹出窗口。
                if (cancelToken.IsCancellationRequested)
                {
                    sessionStarted?.Invoke(processInfo);
                    CancelCreatedGameLaunch(processInfo);
                    return;
                }
            }
            catch (MissingLibrariesException mle)
            {
                // This fallback also runs when the optional early health check is disabled.
                if (!await RunInstanceIntegrityCheckAsync(folder, launchVersionId, cfg, cancelToken,
                    launchArchitecture, options, forceInspection: true, launchProblems: mle.MissingLibraryNames)) return;
                cancelToken.ThrowIfCancellationRequested();
                options.PreparedPluginLaunch = null;
                processInfo = await launcher.LaunchAsync(options, cancelToken);
                if (cancelToken.IsCancellationRequested)
                {
                    sessionStarted?.Invoke(processInfo);
                    CancelCreatedGameLaunch(processInfo);
                    return;
                }
            }
            if (retry == null && validationRequest == null)
                _softwareRetryTargets.Add(processInfo, options.SnapshotForGraphicsRetry());
            LaunchIdentities.Add(processInfo, new LaunchIdentity(folder.Path, launchVersionId));
            ProcessManager.Register(processInfo);
            StartLiveGameDiagnostics(processInfo);
            sessionStarted?.Invoke(processInfo);
            try
            {
                if (!cfg.GuestModeEnabled && InstanceUxService.RecordSuccessfulLaunch(cfg, options.MinecraftDir, options.VersionId))
                    ConfigService.Save();
            }
            catch (Exception recentEx) { ErrorPresenter.LogFallback("记录最近使用实例失败", recentEx); }
            commandResult?.TrySetResult(new(1, "launch", "Started", "ProcessCreated", processInfo.Pid,
                Services.Plugins.PluginHostBridge.InstanceId(options.MinecraftDir, options.VersionId), account.Id));

            // 触屏模式：等游戏窗口出现后贴上虚拟按键悬浮层（内部异步等待，不阻塞这里）。
            // 纯附加功能，失败只写日志，绝不影响游戏本身运行。见 Services/TouchOverlayService.cs。
            if (useTouchMode)
            {
                try { TouchOverlayService.Attach(processInfo, cfg); }
                catch (Exception touchEx)
                {
                    ErrorPresenter.LogTechnicalDetail($"[触屏悬浮层启动失败，游戏不受影响]\n{touchEx}");
                }
            }

            RefreshSidebar();

            // 退出/崩溃提示不在这里直接挂 Process.Exited：启动阶段本身也会观察“提前退出”，
            // 两套入口同时存在会让同一次 OpenGL/Java 启动失败弹两次。启动阶段先独占处理提前退出；
            // 只有确认进程已经进入正常运行分支后，下面才挂长期退出监视。GameProcessInfo 里还有
            // 原子的一次性标记兜底，覆盖“刚挂事件就正好退出”的竞态。

            // 独立 CMD 日志窗口：可选功能，弹出后实时镜像游戏控制台输出，方便命令行党直接查看。
            if (options.ShowConsoleWindow)
            {
                try { new GameConsoleWindowService().Attach(processInfo); }
                catch { /* 弹窗失败不影响游戏本身启动 */ }
            }

            // 注入检测：游戏启动几秒后（等待游戏进程把自身/mod 的原生库加载完毕），扫描一次模块列表。
            if (cfg.EnableInjectionScan && processInfo.DetachedProcess is { } detachedProcess)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(8));
                    if (processInfo.HasExited) return;
                    try
                    {
                        var scan = new InjectionScanService().Scan(detachedProcess);
                        if (scan.HasSuspiciousModule)
                        {
                            var names = string.Join("\n", scan.Modules
                                .Where(m => m.Risk == ModuleRisk.Suspicious)
                                .Select(m => $"· {m.FileName}  [{m.MatchedRule}]\n  路径: {m.FullPath}"));
                            Dispatcher.Invoke(() => MessageBoxDialog.ShowWarning(
                                XCL2.App.Services.Loc.F("Str_Legacy_12dcdd3acb635c5e", "注入检测发现可疑模块，游戏进程中可能存在外挂或密码窃取风险：\n\n{0}\n\n建议：立即考虑关闭游戏并修改微软账户密码，同时检查这些文件的来源。", (names)),
                                Loc.T("Str_Cs_Injection_Scan_Warning", "⚠ 注入检测警告")));
                        }
                    }
                    catch { /* 扫描失败不影响正常游戏 */ }
                });
            }

            ShowLaunchStatus(XCL2.App.Services.Loc.T("Str_Legacy_ac20dfd53f8fd5ab", "正在启动游戏进程…"));
            var exitedEarly = false;
            var windowAppeared = false;
            var waitCancelled = false;
            await Task.Run(async () =>
            {
                for (var i = 0; i < 1200; i++) // 1200 * 100ms = 2 分钟
                {

                    if (cancelToken.IsCancellationRequested)
                    {
                        processInfo.ForceKill();
                        waitCancelled = true;
                        return;
                    }
                    if (processInfo.HasExited) { exitedEarly = true; return; }
                    try
                    {
                        if (processInfo.MainWindowHandle != IntPtr.Zero)
                        {
                            windowAppeared = true;
                            return;
                        }
                    }
                    catch { /* 进程可能正好在这一瞬间退出，下一轮循环会被上面的 HasExited 捕获到 */ }

                    if (i == 5) // 前 0.5 秒过后再切文案，避免"秒切"看起来像没变化
                        Dispatcher.Invoke(() => ShowLaunchStatus(XCL2.App.Services.Loc.T("Str_Legacy_8770ba9e2e245bee", "等待游戏窗口出现…")));
                    await Task.Delay(100);
                }
            });
            // 轮询 2 分钟仍未见到窗口、进程也没退出：不判定为失败（有些环境窗口创建确实很慢，
            // 强行判失败反而会打断真正还在正常加载的游戏），但也不该继续用"等待"文案卡住不动，
            // 交还给下面 windowAppeared==false 且 exitedEarly==false 的分支处理。

            if (waitCancelled)
            {

                if (!processInfo.HasExited)
                    ShowIncompleteLaunchCancellation(processInfo);
                else ToastService.ShowSuccess(Loc.T("Str_Cs_Launch_Cancelled", "已取消启动。"));
                AttachGameExitMonitor(processInfo);
                return;
            }

            // 异常退出先进入角标，不为后台诊断抢回焦点或恢复主窗口。
            if (exitedEarly)
            {
                // 统一走同一套退出分类：正常退出/用户主动关闭绝不能写成崩溃；
                // 日志明显被强行截成半行且没有明确崩溃证据时，只显示“可能是用户手动关闭了游戏”。
                await HandleGameProcessExitAsync(processInfo, exitedDuringStartup: true);
            }
            else
            {
                // 「百宝箱」-「查看启动计数」：只在真正判定为启动成功（窗口出现，或至少没有
                // 提前退出）时计数，累计值持久化进 config.json，跟版本/账户切换无关。
                cfg.GameLaunchSuccessCount++;
                ConfigService.Save();
                if (validationRequest == null) ApplyPostGameLaunchAction(cfg.PostGameLaunchAction);

                if (windowAppeared)
                {

                    ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_180dd44aab3b982a", "游戏已启动：{0} - {1}", (account.DisplayLabel), (launchVersionId)));
                }
                else
                {
                    ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_9704148f4b0f4211", "游戏进程仍在运行（尚未检测到窗口）：{0} - {1}", (account.DisplayLabel), (launchVersionId)));
                }

                // 已经越过“刚启动就退出”的观察阶段，现在才挂长期退出监视，避免与 exitedEarly
                // 对同一次退出重复报错。若恰好在挂事件前一瞬间退出，AttachGameExitMonitor 会立即补查。
                AttachGameExitMonitor(processInfo);
            }
        }
        catch (Services.Plugins.PluginFlowCanceledException canceled)
        {
            commandResult?.TrySetResult(new(1, "launch", "Canceled", canceled.Code));
            MessageBoxDialog.ShowInfo(canceled.SafeMessage, Loc.T("Str_Plugin_Canceled", "插件取消了操作"));
        }
        catch (OperationCanceledException)
        {
            commandResult?.TrySetResult(new(1, "launch", "Canceled", "DownloadOrLaunchCanceled"));
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_c398325d76f09b1d", "已取消下载或启动，本次不启动游戏。"));
        }
        catch (Exception ex)
        {
            if (validationRequest != null || retry != null) throw;
            commandResult?.TrySetResult(new(1, "launch", "Failed", ex is Services.Plugins.PluginOperationException operation ? operation.Code : "LaunchFailed"));
            ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Launch_Failed_Check_That_Java_And_The_Ga", "启动失败，请检查 Java、游戏文件是否完整，或查看「日志」页面获取更多信息。"), XCL2.App.Services.Loc.F("Str_Legacy_e5ce653ae64ed1c6", "[启动失败] {0}", (ex)), XCL2.App.Services.Loc.T("Str_Cs_Launch_Failed", "启动失败"));
        }
        finally
        {
            // 不管走成功/崩溃/异常哪条分支，等待过程结束后都要把状态提示收起来，
            // 不能让"等待游戏窗口出现…"这行字永久挂在侧边栏上。
            RegisterUntrackedEmbeddedSession(embeddedAtLaunchStart, sessionStarted);
            HideLaunchStatus();
        }
        }
        finally { commandResult?.TrySetResult(new(1, "launch", "NotStarted", "CanceledOrDeclined")); }
    }

    /// <summary>游戏已经进入运行阶段后，安装唯一的长期退出监视。
    /// 事件订阅与 HasExited 补查之间存在一个极短竞态，GameProcessInfo.TryClaimExitNotification
    /// 会保证无论两边谁先看到退出，最终最多只处理一次。</summary>
    private void AttachGameExitMonitor(GameProcessInfo processInfo)
    {
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (handler != null) processInfo.Exited -= handler;
            _ = HandleGameProcessExitAsync(processInfo, exitedDuringStartup: false);
        };
        processInfo.Exited += handler;

        if (processInfo.HasExited)
        {
            processInfo.Exited -= handler;
            _ = HandleGameProcessExitAsync(processInfo, exitedDuringStartup: false);
        }
    }

    /// <summary>统一处理游戏进程退出。正常退出与用户主动关闭只记普通退出日志，不显示崩溃弹窗。
    /// 对疑似“外部强制关闭导致 latest.log 停在半行”的情况，不误报崩溃。
    /// 异常退出在启动器覆盖层展示诊断，同时保留右下角通知供之后查看。</summary>
    private async Task HandleGameProcessExitAsync(GameProcessInfo processInfo, bool exitedDuringStartup)
    {
        if (!processInfo.TryClaimExitNotification()) return;

        // Exited 会比重定向 stdout/stderr 的最后几个 DataReceived 回调更早到达。先给管道一点时间收尾，
        // 再做证据判断，否则真正的异常最后几行可能还没进缓冲区，就会被误判成“日志被截断”。
        await processInfo.WaitForOutputDrainAsync(TimeSpan.FromMilliseconds(900));

        var exitCode = -1;
        var exitCodeKnown = false;
        if (processInfo.ExitCode is int sessionExitCode) { exitCode = sessionExitCode; exitCodeKnown = true; }

        var assessment = await Task.Run(() => GameExitClassifier.Assess(processInfo, exitCode, exitCodeKnown));
        RememberLaunchResult(processInfo, assessment);
        switch (assessment.Kind)
        {
            case GameExitKind.UserRequested:
                LauncherLogService.AppendLine($"[游戏退出] {processInfo.AccountLabel} - {processInfo.VersionId}，用户主动关闭");
                return;

            case GameExitKind.Normal:
                LauncherLogService.AppendLine($"[游戏退出] {processInfo.AccountLabel} - {processInfo.VersionId}，正常退出，退出码 {exitCode}");
                return;

            case GameExitKind.PossiblyManualClose:
                LauncherLogService.AppendLine($"[游戏退出] {processInfo.AccountLabel} - {processInfo.VersionId}，退出码 {exitCode}；日志疑似被强行截断，可能是用户手动关闭");
                await Dispatcher.InvokeAsync(() =>
                {
                    PublishGameDiagnostic(processInfo, XCL2.App.Services.Loc.T("Str_Legacy_a609ce6bdf009586", "游戏已退出"), XCL2.App.Services.Loc.T("Str_Legacy_d7e03610c28df383", "可能是用户手动关闭了游戏。"),
                        () => CrashReportDialog.ShowPossibleManualClose(this, processInfo));
                });
                return;

            case GameExitKind.Crash:
            default:
                LauncherLogService.AppendLine($"[游戏崩溃] {processInfo.AccountLabel} - {processInfo.VersionId}，退出码 {exitCode}");

                await Task.Run(() => GameCrashLogService.Capture(processInfo, assessment));

                // JVM 启动参数错误：给出针对性的结论，而不是笼统的“游戏崩溃了”。
                if (assessment.JvmIssues is { Count: > 0 } jvmIssues)
                {
                    LauncherLogService.AppendLine("[JVM参数错误] " + string.Join(" | ", jvmIssues.Select(jx => jx.Title)));
                    await Dispatcher.InvokeAsync(() =>
                    {
                        ShowExitDiagnostic(processInfo, XCL2.App.Services.Loc.T("Str_Legacy_b3ebcda07aabf6e4", "游戏未能启动：JVM 参数有误"),
                            string.Join("；", jvmIssues.Select(issue => issue.Title)),
                            () => CrashReportDialog.ShowJvmArgumentError(this, processInfo, exitCode, jvmIssues));
                    });
                    return;
                }

                var output = assessment.Evidence;
                var tail = output.Length > 3000 ? output[^3000..] : output;
                var message = assessment.SuspectedLogFailure
                    ? XCL2.App.Services.Loc.F("Str_Legacy_6e3939c5455e3f3c", "游戏「{0}」已退出，日志末尾出现了一连串 ERROR，可能报错（退出码 {1}）。请查看具体记录与修复建议；日志等级本身不能确定根因。", (processInfo.VersionId), (exitCode))
                    : exitedDuringStartup
                    ? XCL2.App.Services.Loc.F("Str_Legacy_38a0ccd668db10f3", "游戏进程刚启动就退出了（退出码 {0}），大概率没有正常运行起来。\n\n{1}{2}", (exitCode), (Loc.T("Str_Cs_Recent_Console_Output_N", "最近的控制台输出：\n")), ((string.IsNullOrWhiteSpace(tail) ? "(没有捕获到任何输出，可能是 Java 本身启动失败)" : tail)))
                    : XCL2.App.Services.Loc.F("Str_Legacy_8f815ea39eeb1391", "游戏「{0}」意外退出了（退出码 {1}），可能是崩溃了。", (processInfo.VersionId), (exitCode));

                await Dispatcher.InvokeAsync(() =>
                {
                    ShowExitDiagnostic(processInfo, assessment.SuspectedLogFailure ? XCL2.App.Services.Loc.T("Str_Legacy_490ed3fdff69ad21", "日志提示可能报错") : exitedDuringStartup ? XCL2.App.Services.Loc.T("Str_Legacy_40e2b531c4da09a8", "游戏未能启动") : XCL2.App.Services.Loc.T("Str_Legacy_5073e659ced13e0e", "游戏异常退出"),
                        XCL2.App.Services.Loc.F("Str_Legacy_f9c1cac899fd59c8", "实例：{0}，退出码 {1}。可以查看本次日志与诊断建议。", (processInfo.VersionId), (exitCode)),
                        () => CrashReportDialog.Show(this, message, processInfo));
                });
                return;
        }
    }

    /// <summary>在侧边栏"启动游戏"按钮上方显示一行启动状态提示文字。</summary>
    private void ShowLaunchStatus(string text)
    {
        LaunchStatusText.Text = text;
        LaunchStatusText.Visibility = Visibility.Visible;
    }

    /// <summary>收起侧边栏的启动状态提示。</summary>
    private void HideLaunchStatus()
    {
        LaunchStatusText.Visibility = Visibility.Collapsed;
    }

    /// <summary>刷新并关闭全部游戏，包括其他启动器启动的游戏。</summary>
    private async void CloseAllGames_Click(object sender, RoutedEventArgs e)
    {
        if (_closingGames) return;
        _closingGames = true;
        try
        {
            await ProcessManager.RefreshAsync();
            if (_isWindowClosed) return;
            var games = ProcessManager.Running;
            if (games.Count == 0)
            {
                MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_No_Game_Is_Currently_Running", "当前没有正在运行的游戏。"));
                return;
            }
            var externalCount = games.Count(p => p.IsExternal);
            var detail = externalCount > 0 ? XCL2.App.Services.Loc.F("Str_Legacy_540e81f3fc40e867", "（包含 {0} 个其他启动器启动的游戏）", (externalCount)) : "";
            if (!MessageBoxDialog.ShowConfirm(XCL2.App.Services.Loc.F("Str_Legacy_69f626726706c552", "确定要关闭全部 {0} 个正在运行的游戏{1}吗？", (games.Count), (detail)), XCL2.App.Services.Loc.T("Str_Legacy_23c2ddff8edb0dbc", "一键关闭游戏"))) return;
            var failures = await ProcessManager.CloseSelectedAsync(games);
            if (failures.Count > 0)
                MessageBoxDialog.ShowWarning(GameProcessManager.DescribeCloseFailures(failures), XCL2.App.Services.Loc.T("Str_Legacy_b9ff9803575c64f0", "关闭失败"));
            RefreshSidebar();
        }
        finally { _closingGames = false; }
    }

    private async void CloseSelectedGame_Click(object sender, RoutedEventArgs e)
    {
        await ProcessManager.RefreshAsync();
        if (_isWindowClosed) return;
        if (ProcessManager.Running.Count == 0)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_No_Game_Is_Currently_Running", "当前没有正在运行的游戏。"));
            return;
        }
        new ProcessManagerWindow(ProcessManager, ProcessManagerWindow.Mode.SelectToClose).ShowDialog();
        RefreshSidebar();
    }

    /// <summary>展示全部游戏，用户勾选确认无响应后才强制结束，不自动结束任何实例。</summary>
    private async void CloseUnresponsiveGame_Click(object sender, RoutedEventArgs e)
    {
        await ProcessManager.RefreshAsync();
        if (_isWindowClosed) return;
        if (ProcessManager.Running.Count == 0)
        {
            MessageBoxDialog.ShowInfo(Loc.T("Str_Cs_No_Game_Is_Currently_Running", "当前没有正在运行的游戏。"));
            return;
        }
        new ProcessManagerWindow(ProcessManager, ProcessManagerWindow.Mode.MarkUnresponsive).ShowDialog();
        RefreshSidebar();
    }

    // ===================================================================
    // ===== Overlay 弹窗宿主实现（配合 OverlayDialogService 使用） =====
    // 这几个方法是 internal，只给同程序集内的 OverlayDialogService 调用，不对外暴露——
    // "怎么把一个弹窗塞进/摘出可视化树、怎么播放进出场动画"是纯粹的宿主实现细节，
    // OverlayDialogService 只需要知道"渲染该内容"和"收起整个遮罩层"这两个操作，
    // 不需要关心 MainWindow.xaml 里具体是哪几个命名元素在起作用。
    // ===================================================================

    /// <summary>把某个弹窗内容渲染到 Overlay 层并显示，播放进场动画。
    /// animateIn=false 用于子弹窗关闭后恢复上一层：卡片仍播放可调入场，遮罩保持稳定。</summary>
    internal void OverlayRenderEntry(object content, bool animateIn, Action? onShown = null)
    {
        if (Guide.IsVisible && (_guideDialog == null || !ReferenceEquals(_guideDialog, OverlayDialogService.TopContent)))
            CloseLauncherHelp();
        // 新层覆盖关闭中的旧层时，先完成旧层结果，避免丢失模态等待者。
        var generation = ++_overlayRenderGeneration;
        var completePrevious = _completeOverlayDismiss;
        _completeOverlayDismiss = null;
        completePrevious?.Invoke();
        if (generation != _overlayRenderGeneration || _isWindowClosed) return;
        UiAnimationHelper.Reset(OverlayScrim);
        UiAnimationHelper.Reset(OverlayCard, scale: OverlayCardScale);
        OverlayRoot.Visibility = Visibility.Visible;
        OverlayContentHost.Content = content;
        // 子弹窗关闭后重新呈现父层也有卡片入场；遮罩保持稳定，避免整页闪烁。
        if (animateIn) UiAnimationHelper.PopupFadeIn(OverlayScrim);
        onShown?.Invoke();
    }

    /// <summary>退场回调只执行一次；取消动画、关闭设置和新层覆盖也能完成模态等待。</summary>
    internal void OverlayDismissEntry(object content, Action onComplete)
    {
        var generation = ++_overlayRenderGeneration;
        var completed = false;
        Action? completion = null;
        void Complete()
        {
            if (completed) return;
            completed = true;
            if (ReferenceEquals(_completeOverlayDismiss, completion)) _completeOverlayDismiss = null;
            if (ReferenceEquals(OverlayContentHost.Content, content)) OverlayContentHost.Content = null;
            onComplete();
        }
        completion = Complete;
        var previous = _completeOverlayDismiss;
        _completeOverlayDismiss = null;
        previous?.Invoke();
        // 旧回调可打开另一层；它拥有新的代次，旧退场只能结算自己的结果。
        if (generation != _overlayRenderGeneration || _isWindowClosed) { Complete(); return; }
        _completeOverlayDismiss = completion;
        // The content is detached synchronously. Stop the scrim animation with it.
        UiAnimationHelper.Reset(OverlayScrim);
        Complete();
    }

    internal void OverlayHideRoot()
    {
        // 加一层判断：只有当前确实没有内容挂在 OverlayContentHost 上时才收起 OverlayRoot。
        // 上面 OverlayDismissEntry 的兜底延时回调有极小概率跟"栈里又压入了新弹窗"的时序
        // 撞在一起，这里避免误把刚显示出来的新弹窗所在的 OverlayRoot 又给 Collapsed 掉。
        if (OverlayContentHost.Content != null) return;
        OverlayRoot.Visibility = Visibility.Collapsed;
    }

    /// <summary>点击遮罩（弹窗卡片以外的半透明黑色区域）。只有事件源就是 OverlayScrim
    /// 本身时才处理——弹窗卡片内部控件的点击事件会先被卡片内部消费，理论上不会冒泡到
    /// 这里，该判断是双重保险，避免未来某个弹窗内容意外把事件冒泡上来时被误判成
    /// "点了背景"而错误关闭。</summary>
    private void OverlayScrim_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, OverlayScrim)) return;
        OverlayDialogService.RequestDismissTopByBackgroundClick();
    }

    private readonly DragDropInstallService _dragDropService = new();

    // 修复"拖动文件时，只要鼠标晃动，屏幕就会闪烁"：拖拽悬停在窗口上时，DragOver 事件会
    // 随鼠标每一次移动反复触发（一秒钟能有几十次），而该事件里原来对拖进来的每个文件都
    // 调一次 _dragDropService.Classify——该方法要打开文件（压缩包类型的甚至要读 zip 目录）
    // 才能判断出"这是 mod / 材质包 / 整合包 / 存档..."，全部同步跑在 UI 线程上。鼠标晃一下
    // 就触发几十次同步文件 IO，每次都卡住 UI 线程一小段时间，视觉上就是"抖一下、画面闪一下"。
    // 记录路径快照及后台分类结果；首次悬停也不在UI线程读取压缩包。
    // 同批文件识别期间不重复排队，离开/Drop后的晚结果由generation丢弃。
    private string[]? _lastDragOverPaths;
    private List<DragDropInstallService.DropKind>? _lastDragOverKinds;
    private int _dragPreviewGeneration;

    /// <summary>拖拽的目标实例目录：当前选中的版本 + 当前的版本隔离设置。
    /// 跟 LauncherService 启动时算出来的游戏目录口径完全一致——隔离开启时是
    /// versions/&lt;id&gt;，关闭时是 .minecraft 根目录。口径不一致的话会出现
    /// "提示装好了但游戏里看不到"这种最难排查的问题。</summary>
    private string? ResolveDropTargetInstanceDir()
    {
        try
        {
            var cfg = ConfigService.Config;
            var versionId = cfg.SelectedVersionId;
            if (string.IsNullOrEmpty(versionId)) return null;

            // 跟 LaunchInternalAsync 里取当前文件夹的写法保持一致，别自造第二套口径。
            var folder = cfg.Folders.FirstOrDefault(f => f.Path == cfg.SelectedFolderPath)
                         ?? cfg.Folders.FirstOrDefault();
            if (folder == null) return null;

            var isolate = InstanceIsolationPolicy.Resolve(folder.Path, versionId,
                cfg.IsolateVersionsByDefault, cfg.VersionIsolationOverrides);

            return isolate ? Path.Combine(folder.Path, "versions", versionId) : folder.Path;
        }
        catch
        {
            return null;
        }
    }

    private TrayIconService? _trayIcon;

    /// <summary>创建并接线系统托盘图标。图标本身构造好之后先不 Show()——只在真正需要
    /// "最小化到托盘"时才显示，平时启动器正常显示主窗口时没必要让托盘区多一个图标。</summary>
    private void InitializeTrayIcon()
    {
        _trayIcon = new TrayIconService();
        _trayIcon.ShowMainRequested += () => Dispatcher.Invoke(RestoreFromTray);
        _trayIcon.IconActivated += () => Dispatcher.Invoke(RestoreFromTray);
        _trayIcon.LaunchSelectedRequested += () => Dispatcher.Invoke(() =>
        {
            RestoreFromTray();
            Launch_Click(this, new RoutedEventArgs());
        });
        _trayIcon.OpenSettingsRequested += () => Dispatcher.Invoke(() => { RestoreFromTray(); NavigateToSettings(); });
        _trayIcon.OpenDownloadsRequested += () => Dispatcher.Invoke(() => { RestoreFromTray(); NavigateToDownloadCenter(); });
        _trayIcon.OpenToolboxRequested += () => Dispatcher.Invoke(() => { RestoreFromTray(); NavigateToToolbox(); });
        _trayIcon.OpenProcessManagerRequested += () => Dispatcher.Invoke(() =>
        {
            RestoreFromTray();
            CloseSelectedGame_Click(this, new RoutedEventArgs());
        });
        _trayIcon.CloseAllGamesRequested += () => Dispatcher.Invoke(() =>
        {
            RestoreFromTray();
            CloseAllGames_Click(this, new RoutedEventArgs());
        });
        _trayIcon.ExitRequested += () => Dispatcher.Invoke(() =>
        {

            PerformFullExit();
        });
        Closed += (_, _) => _trayIcon?.Dispose();
    }

    public bool TryActivateFromAnotherInstance()
    {
        if (_isWindowClosed || _windowCloseCommitted) return false;

        try
        {
            // 先取消旧的收到托盘/退场，再恢复窗口；重复激活不能抹掉已经开始的还原动画。
            CancelPendingTrayHideForActivation();
            WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowRestore);
            if (WindowState == WindowState.Minimized)
                WindowState = _lastNonMinimizedWindowState;

            // 窗口可能处于 MinimizeToTray() 之后的 Hide() 状态（还没被 Close()，只是不可见），
            // 这种情况下 Show() 能正常把它拿回来，跟"仅关闭启动器"那种已 Close() 的情况不同。
            Show();
            Activate();
            // Windows 的"前台窗口锁定"机制下，后台进程调用 Activate() 不一定总能真的把窗口
            // 切到最前——假开关一下 Topmost 是社区常见的绕过写法，能覆盖绝大多数场景。
            var wasTopmost = Topmost;
            Topmost = true;
            Topmost = wasTopmost;
            ForcedTopmostService.Refresh();

            _trayIcon?.Hide();
            return true;
        }
        catch
        {
            // Show()/Activate() 在窗口已关闭等极端情况下可能抛异常：稳妥起见按"拉不起来"
            // 处理，交给 SingleInstanceService 退回到询问用户，而不是让异常泄漏到后台线程。
            return false;
        }
    }

    /// <summary>正常退出若被第三方前台线程阻塞，只结束当前启动器，不结束子进程。</summary>
    private static void ScheduleSelfKillFailSafe()
    {
        // A background fallback can only terminate this launcher; no delayed PID-based taskkill.
        _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(8)); Environment.Exit(0); });
    }

    /// <summary>Tray and single-instance exit use the same cancellable process confirmation as the close button.</summary>
    public void PerformFullExit()
    {
        if (_isWindowClosed || _processExitPreparing || _pluginExitPreparing) return;
        if (!IsVisible || WindowState == WindowState.Minimized) RestoreFromTray();
        _explicitExitRequested = true;
        Close();
        if (!_closeRequestAccepted) _explicitExitRequested = false;
    }

    private void CancelPendingTrayHideForActivation()
    {
        var resetContent = _pendingTrayHide || !IsVisible || WindowState == WindowState.Minimized;
        ++_trayTransitionGeneration;
        _pendingTrayHide = false;
        // 弹窗/管道可能连续请求激活已还原的窗口；只取消真正的退场，不吃掉还原首帧。
        if (resetContent)
            UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
    }

    /// <summary>隐藏主窗口、显示托盘图标——"关闭按钮默认最小化到托盘"和四选一提示里的
    /// "返回任务栏托盘"选项共用这一个方法。</summary>
    private void MinimizeToTray()
    {
        if (_isWindowClosed || _windowCloseCommitted) return;
        var generation = ++_trayTransitionGeneration;
        _pendingTrayHide = true;
        _trayIcon?.Show();
        // 从前台切到后台：先把窗口内容淡出，动画播完（视觉上已经看不见了）再真正 Hide()，
        // 收到托盘没有任务栏上的目标位置，保留一次轻量内容过渡。
        // Hide 始终排队离开 Closing 栈：关闭按钮可能配置为“收到托盘”，无动画时
        // 也不能在 WPF 的 Closing 回调内同步改 Visibility。还原会使旧请求失效。
        _snapLayouts?.Close();
        UiAnimationHelper.FadeOutMove(RootWindowGrid, RootWindowMoveTransform,
            onCompleted: () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (generation == _trayTransitionGeneration && !_isWindowClosed && !_windowCloseCommitted)
                {
                    _pendingTrayHide = false;
                    Hide();
                }
            })), kind: AnimationKind.WindowMinimize);
    }

    /// <summary>更新器专用：保留游戏并走完整关闭流程；用户取消时返回false，真正Closed才返回true。</summary>
    public Task<bool> RequestExitForUpdateAsync(Action authorizeOnClosed)
    {
        Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(authorizeOnClosed);
        if (_updateExitCompletion is { } existing) return existing.Task;
        // The updater's own queue item has completed before this callback. Any remaining
        // running/paused/waiting/cleanup item belongs to work that a restart would interrupt.
        if (DownloadQueueService.Instance.HasActive)
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_89e8831f9030704a", "仍有下载、暂停、排队或清理任务。请先完成或取消这些任务，再更新启动器；当前任务不会被中断。"));
            return Task.FromResult(false);
        }
        if (_isWindowClosed || _closeRequestAccepted || _pluginExitPreparing || _closeLifecycleBackupRunning)
            return Task.FromResult(false);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _updateExitCompletion = completion;
        _authorizeUpdateOnClosed = authorizeOnClosed;
        _requestedExitMode = LauncherExitMode.PreserveGamesForUpdate;
        _closeRequestAccepted = true;
        _touchCloseDecisionHandled = true;
        try { Close(); }
        catch (Exception ex)
        {
            _closeRequestAccepted = false;
            CancelAutomaticExitRequest();
            ErrorPresenter.LogFallback("更新前关闭启动器失败", ex);
        }
        return completion.Task;
    }

    private void CancelAutomaticExitRequest()
    {
        _stickyNoteCloseDecisionHandled = false;
        ResetProcessExitChoice();
        if (_requestedExitMode != LauncherExitMode.Normal) _touchCloseDecisionHandled = false;
        _requestedExitMode = LauncherExitMode.Normal;
        _updateExitCompletion?.TrySetResult(false);
        _updateExitCompletion = null;
        _authorizeUpdateOnClosed = null;
    }

    private void ApplyPostGameLaunchAction(Models.PostGameLaunchAction action)
    {
        switch (action)
        {
            case Models.PostGameLaunchAction.Minimize:
                if (WindowState != WindowState.Minimized) MinimizeWithAnimation();
                break;
            case Models.PostGameLaunchAction.MinimizeToTray:
                MinimizeToTray();
                break;
            case Models.PostGameLaunchAction.Close:
                if (CaptureCoordinator.Service.IsBusy)
                {
                    ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_e20823db8ba2d7d3", "截屏录屏正在运行，本次改为收起到托盘；停止后可正常退出。"));
                    MinimizeToTray();
                    break;
                }
                if (ProcessManager.OwnedRunning.Any(game => game.IsInProcessJvm))
                {
                    ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_9875309c1417a026", "内嵌 JVM 随启动器退出而结束，本次已改为收起到托盘，以保留游戏。"));
                    MinimizeToTray();
                    break;
                }
                // 明确保留游戏，并用 Close 走完备份、插件和关闭动画，不能让 Shutdown 跳过取消关闭。
                _requestedExitMode = LauncherExitMode.PreserveGamesAfterLaunch;
                _closeRequestAccepted = true;
                _touchCloseDecisionHandled = true;
                Close();
                break;
            case Models.PostGameLaunchAction.KeepAsIs:
            default:
                break;
        }
    }

    private void RestoreFromTray()
    {
        if (_isWindowClosed || _windowCloseCommitted) return;
        CancelPendingTrayHideForActivation();
        WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowRestore);
        Show();
        WindowState = _lastNonMinimizedWindowState;
        Activate();
        _trayIcon?.Hide();
    }

    /// <summary>绑定标题栏下载列表的数据源，并在集合变化时刷新角标数字/显示状态。</summary>
    private void InitializeDownloadQueueUi()
    {
        // 把当前 AppConfig 引用交给 DownloadQueueService 单例，供详情行(剩余时间/速度/大小)
        // 读取 DownloadPopupSizeDisplayMode；同一个 AppConfig 实例会被设置页原地修改，
        // 不需要每次保存设置后重新赋值。
        DownloadQueueService.Instance.Config = ConfigService.Config;
        ApplyDownloadPopupDetailMode();
        var items = DownloadQueueService.Instance.Items;
        DownloadQueueItemsControl.ItemsSource = items;
        items.CollectionChanged += (_, _) => Dispatcher.Invoke(RefreshDownloadQueueBadge);
        RefreshDownloadQueueBadge();
    }

    public void ApplyDownloadPopupDetailMode()
    {
        var show = ConfigService.Config.DownloadPopupShowDetailStats;
        // 气泡整体高度放大 60%（360 -> 576）留出详情行的空间。
        if (DownloadQueuePopupBorder != null) DownloadQueuePopupBorder.MaxHeight = show ? 576 : 360;
        // DataTemplate 里的详情 TextBlock 是每个条目模板内的元素，拿不到具体实例，
        // 改用一个共享的 Visibility 资源，配合 XAML 里的
        // Visibility="{DynamicResource DownloadQueueDetailVisibility}" 统一控制，
        // 这里一改所有条目的详情行立即跟着变，不需要重建 ItemsControl。
        DownloadQueuePopup.Resources["DownloadQueueDetailVisibility"] = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshDownloadQueueBadge()
    {
        var count = DownloadQueueService.Instance.Items.Count;
        DownloadQueueBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadQueueBadgeText.Text = count > 9 ? "9+" : count.ToString();
        DownloadQueueEmptyHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CaptionPins_Click(object sender, RoutedEventArgs e)
        => await OverlayDialogService.ShowModalAsync(new PinSettingsDialog(this));

    private void TouchpadManagerButton_Click(object sender, RoutedEventArgs e)
    {
        DownloadQueuePopup.IsOpen = false;
        if (!TouchUseTerms.Ensure(ConfigService)) return;
        // Reuse the existing modal backdrop; never render an entire active page through a live blur.
        new TouchpadManagerWindow(ProcessManager, ConfigService).ShowDialog();
    }

    private void DownloadQueueButton_Click(object sender, RoutedEventArgs e)
    {
        DownloadQueuePopup.IsOpen = !DownloadQueuePopup.IsOpen;
    }

    private void DownloadQueueResizeRightThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double newWidth = DownloadQueuePopupBorder.ActualWidth + e.HorizontalChange;
        DownloadQueuePopupBorder.Width = Math.Clamp(newWidth,
            DownloadQueuePopupBorder.MinWidth, DownloadQueuePopupBorder.MaxWidth);
    }

    private void DownloadQueueResizeBottomThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        double newHeight = DownloadQueuePopupBorder.ActualHeight + e.VerticalChange;
        DownloadQueuePopupBorder.Height = Math.Clamp(newHeight,
            DownloadQueuePopupBorder.MinHeight, DownloadQueuePopupBorder.MaxHeight);
    }

    private void DownloadQueueResizeCornerThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        DownloadQueueResizeRightThumb_DragDelta(sender, e);
        DownloadQueueResizeBottomThumb_DragDelta(sender, e);
    }

    private void DownloadItemPauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadQueueItem item }) return;
        if (item.CanPause) DownloadQueueService.Instance.Pause(item);
        else if (item.CanResume) DownloadQueueService.Instance.Resume(item);
    }

    private void DownloadItemCancel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadQueueItem item }) return;
        DownloadQueueService.Instance.Cancel(item);
    }

    private static bool IsDownloadOrLaunchBusy(MainWindow window) =>
        window._isCancelLaunchState || DownloadQueueService.Instance.HasActive;

    /// <summary>修复"下载游戏的时候，最大化/还原、最小化/还原被下载状态干扰"：
    /// 下载/启动是纯后台任务，跟窗口是最大化、最小化还是还原没有任何关系，不会因为
    /// 用户调整窗口状态就中断或受影响——之前这里对最小化/最大化按钮也套用了「关闭」
    /// 按钮那一套"检测到忙碌就弹确认框拦一下"的逻辑，等于是把跟关闭窗口相关的安全提示
    /// 错误地也搬到了这两个完全无害的操作上，导致下载进行中每点一次最小化/最大化都要
    /// 先手动确认一次，体验上像是"卡住了"。这里去掉忙碌检测，最小化/最大化永远只是
    /// 单纯地切换窗口状态，不再关心下载/启动是否正在进行——只有真正会中断下载/启动的
    /// 「关闭」按钮才需要保留确认提示（见 CloseButton_Click）。</summary>
    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        MinimizeWithAnimation();
    }

    /// <summary>立即发送系统命令，由 DWM 合成整个窗口，不等待内容动画回调。</summary>
    private void MinimizeWithAnimation()
    {
        if (WindowState == WindowState.Minimized || _isWindowClosed || _windowCloseCommitted) return;
        _snapLayouts?.Close();
        ++_trayTransitionGeneration;
        _pendingTrayHide = false;
        UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
        WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowMinimize);
        SystemCommands.MinimizeWindow(this);
    }

    private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_windowCloseCommitted || _isWindowClosed) return;
        _snapLayouts?.Close();
        ++_trayTransitionGeneration;
        _pendingTrayHide = false;
        UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
        WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowFullscreen);
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    /// <summary>关闭按钮：
    /// 1) 下载/启动进行中时，不管设置页配的是什么默认行为，一律弹出专门的四选一提示
    ///    （取消 / 关闭 / 最小化 / 返回任务栏托盘），明确告知关闭会导致下载/启动失败，
    ///    需要用户在知情的情况下手动选，不能被默认行为悄悄决定——AskEachTime 的弹窗
    ///    内容跟该几乎一样，忙碌状态下这一个提示已经涵盖了"让用户自己选"的诉求，
    ///    不需要再叠加弹第二个窗。
    /// 2) 不在忙碌状态时，按设置页「点击叉号时的默认操作」执行：直接关闭 / 最小化到托盘 /
    ///    单纯最小化 / 每次都弹窗询问（AskEachTime，弹出跟上面同一个四选一窗口，只是措辞
    ///    换成不带"下载/启动会失败"这句警告，因为这时候并不一定真的在忙）。</summary>
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>所有关闭入口只在 Closing 中询问一次：叉号、Alt+F4、系统/任务栏右键菜单。</summary>
    private bool TryAcceptCloseRequest()
    {
        XclFourChoiceResult? choice = null;
        if (IsDownloadOrLaunchBusy(this))
            choice = MessageBoxDialog.ShowFourChoice(
                XCL2.App.Services.Loc.T("Str_Legacy_aee6e68c5075df1e", "当前正在运行下载/启动工作，是否关闭启动器？关闭后会造成下载失败、启动失败。"),
                XCL2.App.Services.Loc.T("Str_Legacy_d132aa3cdf945f11", "确认关闭"), cancelText: XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), closeText: XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"),
                minimizeText: XCL2.App.Services.Loc.T("Str_Ui_Minimize", "最小化"), trayText: XCL2.App.Services.Loc.T("Str_Legacy_50a4d9f6c94b3267", "返回任务栏托盘"));
        else
        {
            if (_explicitExitRequested) return true;
            switch (ConfigService.Config.DefaultCloseAction)
            {
                case CloseButtonAction.MinimizeToTray: MinimizeToTray(); return false;
                case CloseButtonAction.Minimize: MinimizeWithAnimation(); return false;
                case CloseButtonAction.AskEachTime:
                    choice = MessageBoxDialog.ShowFourChoice(
                        XCL2.App.Services.Loc.T("Str_Legacy_e8764b3b4b4bcadf", "确定要关闭启动器吗？也可以选择最小化或返回任务栏托盘继续在后台运行。"),
                        XCL2.App.Services.Loc.T("Str_Legacy_0f95cd185e74ba58", "关闭启动器"), cancelText: XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"), closeText: XCL2.App.Services.Loc.T("Str_Common_Close", "关闭"),
                        minimizeText: XCL2.App.Services.Loc.T("Str_Ui_Minimize", "最小化"), trayText: XCL2.App.Services.Loc.T("Str_Legacy_50a4d9f6c94b3267", "返回任务栏托盘"));
                    break;
                default: return true;
            }
        }
        switch (choice)
        {
            case XclFourChoiceResult.Close: return true;
            case XclFourChoiceResult.Minimize: MinimizeWithAnimation(); break;
            case XclFourChoiceResult.Tray: MinimizeToTray(); break;
        }
        return false;
    }

    /// <summary>ShowFourChoice 弹窗结果的统一处理，供"忙碌时强制弹窗"和"AskEachTime 每次
    /// 弹窗"两处复用，避免同一套 switch 抄两遍。</summary>
    private void ApplyFourChoiceResult(XclFourChoiceResult choice)
    {
        switch (choice)
        {
            case XclFourChoiceResult.Close:
                SystemCommands.CloseWindow(this);
                break;
            case XclFourChoiceResult.Minimize:
                MinimizeWithAnimation();
                break;
            case XclFourChoiceResult.Tray:
                MinimizeToTray();
                break;
            // Cancel：什么都不做。
        }
    }

    /// <summary>主窗口关闭前的检查：还有便签钉在桌面上的话，弹三选一询问用户——
    /// "一起关闭"直接把所有便签窗口也 Close() 掉（便签内容已经是自动保存的，不会丢）；
    /// "仅关闭启动器"保持现状，便签继续留在桌面，XCL2 进程也会因此继续在后台运行
    /// （这是"贴在桌面"该功能本身的代价，明确告知用户，不是意外行为）；
    /// "取消"则拦下这次关闭，两边都不动。没有任何便签在开时直接放行，不打扰。</summary>
    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Overlay confirmation dialogs pump dispatcher messages, so close can reenter
        // before the current confirmation returns or an asynchronous cleanup completes.
        if (_handlingCloseRequest) { e.Cancel = true; return; }
        _handlingCloseRequest = true;
        try { await HandleClosingAsync(e); }
        finally { _handlingCloseRequest = false; }
    }

    private async Task HandleClosingAsync(System.ComponentModel.CancelEventArgs e)
    {
        if (_processExitPreparing) { e.Cancel = true; return; }
        if (_pluginExitPreparing) { e.Cancel = true; return; }
        if (_closeLifecycleBackupRunning) { e.Cancel = true; return; }
        if (CancelRestartForActiveDownloads(e)) return;
        if (OverlayDialogService.BlocksHostClose)
        {
            e.Cancel = true;
            _closeRequestAccepted = false;
            CancelAutomaticExitRequest();
            ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_e79ac8c7d53bedba", "当前操作仍在进行。请等待完成后再退出；若窗口提供取消按钮，也可以先取消并等待清理结束。"));
            return;
        }
        if (!_closeRequestAccepted)
        {
            if (!TryAcceptCloseRequest()) { e.Cancel = true; return; }
            _closeRequestAccepted = true;
        }
        if (_isCancelLaunchState && _requestedExitMode != LauncherExitMode.PreserveGamesAfterLaunch)
        {
            // PreserveGamesAfterLaunch is set only after the newly launched detached session is registered.
            // A JNI creation may already be running but not yet registered with ProcessManager.
            // Keep the host alive until the launch pipeline observes cancellation and publishes its session.
            e.Cancel = true;
            _launchCts?.Cancel();
            _closeRequestAccepted = false;
            CancelAutomaticExitRequest();
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_5c44476cfe7a34a0", "已请求取消启动。请等待启动流程收尾后再次退出；若 JVM 已创建，会先登记游戏会话并显示保存提示，不会直接结束宿主。"));
            return;
        }
        _snapLayouts?.Close();

        // 真正关闭窗口前，优先处理设置页未保存修改。注意必须先 Flush：用户刚松开滑块/
        // 关闭下拉框就点叉号时，400ms 防抖可能还没执行，不能因此误判成“没有修改”。
        if (MainContent.Content is SettingsPage closingSettingsPage)
        {
            closingSettingsPage.FlushPendingEditsForLeave(preserveAutoSaveRollbackPrompt: false);
            if (closingSettingsPage.HasUnsavedChanges)
            {
                var settingsChoice = MessageBoxDialog.ShowThreeChoice(
                    XCL2.App.Services.Loc.T("Str_Legacy_2b5b604bca387fe4", "关闭了窗口，但是设置还没有保存，请选择保存、放弃或者取消关闭。"),
                    XCL2.App.Services.Loc.T("Str_Legacy_7ecde55cdd920f08", "设置还没有保存"),
                    XCL2.App.Services.Loc.T("Str_Legacy_741e8473e5cc15e8", "取消关闭"), XCL2.App.Services.Loc.T("Str_Legacy_bead7fee737716bf", "放弃"), XCL2.App.Services.Loc.T("Str_Common_Save", "保存"));

                if (settingsChoice == XclMessageResult.Cancel)
                {
                    e.Cancel = true;
                    _closeRequestAccepted = false;
                    CancelAutomaticExitRequest();
                    closingSettingsPage.ShowPendingEditPromptIfNeeded();
                    return;
                }

                if (settingsChoice == XclMessageResult.No)
                    closingSettingsPage.DiscardUnsavedChangesWithoutNavigating();
                else if (settingsChoice == XclMessageResult.Yes)
                {
                    closingSettingsPage.SaveNow();
                    if (closingSettingsPage.HasUnsavedChanges)
                    {
                        e.Cancel = true;
                        _closeRequestAccepted = false;
                        CancelAutomaticExitRequest();
                        closingSettingsPage.ShowPendingEditPromptIfNeeded();
                        return;
                    }
                }
            }
        }

        // 触屏模式下关闭启动器：悬浮层是贴在 MainWindow 生命周期上的附属层，启动器一关，
        // 玩家手上还戳着的虚拟按键会直接消失——这跟"点叉号无非是关不关游戏"的心理预期
        // 差得比较远，必须单独截住问清楚，不能被"点击叉号时的默认操作"悄悄决定。
        // 同样加一次性标记，避免备份/收尾动画导致 Closing 被重新触发时反复追问。
        if (!_touchCloseDecisionHandled && TouchOverlayService.HasActive)
        {
            var touchChoice = MessageBoxDialog.ShowTouchModeCloseChoice(
                XCL2.App.Services.Loc.T("Str_Legacy_f8c6e1112f1a5559", "当前有触摸板或触屏虚拟按键正在运行。默认仅关闭启动器与按键，独立游戏继续运行；选择一起关闭只会关闭由 XCL2 启动的触屏游戏，请先保存世界。键鼠游戏、服务器和外部应用继续运行。内嵌 JVM 无法脱离宿主，会另行确认。"),
                XCL2.App.Services.Loc.T("Str_Legacy_0f95cd185e74ba58", "关闭启动器"),
                cancelText: XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"),
                closeAllText: XCL2.App.Services.Loc.T("Str_Legacy_3e6eab6efdcf9af6", "关闭启动器和触屏游戏"),
                trayText: XCL2.App.Services.Loc.T("Str_Legacy_eb6eb436802db5a1", "返回托盘"),
                closeLauncherOnlyText: XCL2.App.Services.Loc.T("Str_Legacy_9334024ce14bf34c", "关闭XCL和虚拟按键"));

            if (touchChoice == XclTouchCloseChoiceResult.Cancel)
            {
                e.Cancel = true;
                _closeRequestAccepted = false;
                CancelAutomaticExitRequest();
                return;
            }

            _touchCloseDecisionHandled = true;

            if (touchChoice == XclTouchCloseChoiceResult.Tray)
            {
                e.Cancel = true;
                _closeRequestAccepted = false;
                _touchCloseDecisionHandled = false;
                CancelAutomaticExitRequest();
                MinimizeToTray();
                return;
            }

            if (touchChoice == XclTouchCloseChoiceResult.CloseLauncherAndOverlayOnly)
            {
                // 悬浮层立刻摘掉（幂等，TouchOverlayService.CloseAll 后面还会再调一次），
                // 游戏进程完全不动，后续统一退出检查会保留游戏。
                TouchOverlayService.CloseAll();
                _touchCloseKeepGameRunning = true;
            }
            else if (touchChoice == XclTouchCloseChoiceResult.CloseAllIncludingGame)
            {
                // Only owned touch-mode games in this confirmation snapshot are authorized to close.
                ConfirmTouchGamesForExit();
            }
        }

        // 便签与性能监视器共用关闭提示；备份触发的第二次 Close() 不重复询问。
        if (!_stickyNoteCloseDecisionHandled && (Views.StickyNoteWindow.OpenWindows.Count > 0 || PerformanceOverlayService.HasActive))
        {
            var count = Views.StickyNoteWindow.OpenWindows.Count;
            var activeTools = new List<string>();
            if (count > 0) activeTools.Add($"{count} 个桌面便签");
            if (PerformanceOverlayService.HasActive) activeTools.Add("性能监视器悬浮窗（仍在采样）");
            var choice = MessageBoxDialog.ShowThreeChoice(
                XCL2.App.Services.Loc.F("Str_Legacy_6c43d5feb9ee7a0e", "当前仍在运行：{0}。\n\n选择保留时，启动器收起到托盘，便签和性能监视器继续运行；选择一起关闭时，将保存便签并停止性能采样后继续退出。", (string.Join("、", activeTools))),
                XCL2.App.Services.Loc.T("Str_Legacy_0f95cd185e74ba58", "关闭启动器"),
                XCL2.App.Services.Loc.T("Str_Legacy_d1a0fa0d9708fa2b", "取消"),
                XCL2.App.Services.Loc.T("Str_Legacy_0c989a3f8a4034dd", "收起到托盘（保留上述工具）"),
                XCL2.App.Services.Loc.T("Str_Legacy_c2207fd0bf476b65", "一起关闭"));

            if (choice == XclMessageResult.Cancel)
            {
                e.Cancel = true;
                _closeRequestAccepted = false;
                CancelAutomaticExitRequest();
                return;
            }

            _stickyNoteCloseDecisionHandled = true;
            if (choice == XclMessageResult.Yes)
            {
                foreach (var note in Views.StickyNoteWindow.OpenWindows.ToArray())
                    note.Close();
                if (Views.StickyNoteWindow.OpenWindows.Count > 0)
                {
                    // 便签保存失败会取消自身关闭；不能再退出进程丢掉仍在编辑的正文。
                    e.Cancel = true;
                    _closeRequestAccepted = false;
                    _stickyNoteCloseDecisionHandled = false;
                    CancelAutomaticExitRequest();
                    return;
                }
            }
            else if (choice == XclMessageResult.No)
            {
                e.Cancel = true;
                _closeRequestAccepted = false;
                _stickyNoteCloseDecisionHandled = false;
                _touchCloseDecisionHandled = false;
                CancelAutomaticExitRequest();
                MinimizeToTray();
                return;
            }
        }


        if (!ConfirmProcessExit())
        {
            e.Cancel = true;
            _closeRequestAccepted = false;
            CancelAutomaticExitRequest();
            return;
        }

        if (ConfigService.Config.BackupInstanceOnClose && !_closeLifecycleBackupCompleted)
        {
            // 真正退出前必须等备份结束；第一次 Closing 先取消，后台 zip 完成后再主动 Close 一次
            // （会重新进入该方法，这次 _closeLifecycleBackupCompleted 已经是 true，往下走到
            // 关闭动画那一段）。
            e.Cancel = true;
            if (_closeLifecycleBackupRunning) return;
            _closeLifecycleBackupRunning = true;
            try
            {
                await RunLifecycleBackupAsync(XCL2.App.Services.Loc.T("Str_Legacy_3ccf3201bd62da9b", "关闭时备份"), showToast: true);
            }
            finally
            {
                _closeLifecycleBackupRunning = false;
                _closeLifecycleBackupCompleted = true;
                _ = Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.Background);
            }
            return;
        }

        // 所有用户确认通过后，先完成已授权的进程/插件收尾，再交给原生关闭。
        // 不在 Closing 内播放内容动画后递归 Close：禁用动画时同步回调会重入 Closing。
        if (HasConfirmedProcessesToClose)
        {
            e.Cancel = true;
            _processExitPreparing = true;
            var wasEnabled = RootWindowGrid.IsEnabled;
            RootWindowGrid.IsEnabled = false;
            bool completed = false;
            try { await CloseConfirmedProcessesAsync(); completed = true; }
            catch (Exception ex)
            {
                _closeRequestAccepted = false;
                CancelAutomaticExitRequest();
                RootWindowGrid.IsEnabled = wasEnabled;
                MessageBoxDialog.ShowWarning(ex.Message, XCL2.App.Services.Loc.T("Str_Legacy_2dda2d8c29351fcd", "未能关闭全部游戏"));
            }
            finally { _processExitPreparing = false; RootWindowGrid.IsEnabled = wasEnabled; }
            if (completed) _ = Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.Background);
            return;
        }
        if (!_pluginExitPrepared && Services.Plugins.PluginHostBridge.Current is { } closingPluginHost)
        {
            e.Cancel = true;
            _pluginExitPreparing = true;
            var wasEnabled = RootWindowGrid.IsEnabled;
            RootWindowGrid.IsEnabled = false;
            try { await closingPluginHost.PrepareExitAsync(); }
            finally
            {
                _pluginExitPreparing = false;
                _pluginExitPrepared = true;
                RootWindowGrid.IsEnabled = wasEnabled;
                _ = Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.Background);
            }
            return;
        }
        if (CaptureCoordinator.Service.IsBusy || CaptureCoordinator.IsPresenting)
        {
            // Keep the dispatcher alive while Media Foundation finalizes the container and the
            // embedded save result is acknowledged. A second Close is scheduled only afterwards.
            e.Cancel = true;
            if (CaptureCoordinator.Service.IsBusy) await CaptureCoordinator.Service.StopAsync();
            await CaptureCoordinator.WaitForResultsAsync();
            _ = Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.Background);
            return;
        }
        // Modal confirmations can pump queued download actions; check again at the commit boundary.
        if (CancelRestartForActiveDownloads(e)) return;
        UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
        WindowChromeService.ApplyNativeTransitionPreference(this, AnimationKind.WindowClose);
        _windowCloseCommitted = true;
        _shutdownAfterClose = true;
        _trayIcon?.Hide();
        TouchOverlayService.CloseAll();
        // Only explicitly confirmed process snapshots were closed above. Never kill a new child at shutdown.
        ScheduleSelfKillFailSafe();
    }

    private bool CancelRestartForActiveDownloads(System.ComponentModel.CancelEventArgs e)
    {
        if (_requestedExitMode != LauncherExitMode.PreserveGamesForUpdate || !DownloadQueueService.Instance.HasActive) return false;
        e.Cancel = true;
        _closeRequestAccepted = false;
        CancelAutomaticExitRequest();
        ToastService.ShowWarning(Loc.T("Str_Lang_RestartBusy", "请先完成或取消下载任务，再重启启动器。"));
        return true;
    }

    private async Task RunLifecycleBackupAsync(string reason, bool showToast)
    {
        try
        {
            if (showToast) ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_f7ae41f5028dea93", "正在备份实例，完成后自动关闭…"));
            var count = await LifecycleInstanceBackupService.CreateBackupsAsync(ConfigService.Config, reason);
            LauncherLogService.AppendLine($"[{reason}] 完成，成功备份 {count} 个实例。");
            if (showToast && count > 0) ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_112b647a0374e245", "已备份 {0} 个实例", (count)));
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback(reason + "失败", ex);
            LauncherLogService.AppendLine($"[{reason}] 失败：{ex.Message}");
            if (showToast) ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_841e1a6a9897217b", "实例备份失败，将继续关闭启动器。\n{0}", (ex.Message)));
        }
    }

    /// <summary>标题栏图标区域：单击弹出系统菜单（右键菜单里"移动/大小/最小化/最大化/
    /// 关闭"那一套），双击关闭窗口——都是 Windows 原生标题栏图标的通行交互，用户
    /// 换成自绘标题栏后不应该发现这两个手势消失了。</summary>
    private void TitleBarIcon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            SystemCommands.CloseWindow(this);
            return;
        }
        var screenPos = TitleBarIconImage.PointToScreen(new Point(0, TitleBarIconImage.ActualHeight));
        SystemCommands.ShowSystemMenu(this, screenPos);
    }

    /// <summary>先清理旧过渡并同步标题栏，WindowPresentationMotion 再等待真实恢复帧播放内容过渡。</summary>
    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizeRestoreIcon();
        if (DownloadQueuePopup != null) DownloadQueuePopup.IsOpen = false;
        _snapLayouts?.Close();
        ++_trayTransitionGeneration;
        _pendingTrayHide = false;
        if (IsVisible) _trayIcon?.Hide();
        if (!_windowCloseCommitted)
            UiAnimationHelper.Reset(RootWindowGrid, RootWindowMoveTransform, RootWindowScaleTransform);
    }

    /// <summary>
    /// 兼容旧版/补丁叠加后的 MainWindow.xaml：部分版本仍然绑定 SizeChanged="MainWindow_SizeChanged"。
    /// 这里只同步标题栏最大化/还原图标，不再根据窗口宽度修改三个系统按钮的 Margin、Visibility，
    /// 从根源避免按钮被拆开或在 854×480 窄窗口下消失。
    /// </summary>
    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMaximizeRestoreIcon();
    }

    /// <summary>最大化/还原图标的两个 Geometry 只在第一次用到时 FindResource 一次就缓存住。
    /// 该方法在 StateChanged 和（历史遗留的）SizeChanged 里都会被调用，而 FindResource
    /// 要顺着整棵逻辑树一路查到 App.xaml 那个上百 KB 的资源字典，放在尺寸变化路径上属于
    /// 纯浪费；缓存后每次调用就只是一次引用赋值。_lastMaximizeIconIsRestore 再挡掉
    /// "状态没变还反复赋值 Data"导致的多余重绘。</summary>
    private Geometry? _iconWinRestoreCache;
    private Geometry? _iconWinMaximizeCache;
    private bool? _lastMaximizeIconIsRestore;

    private void UpdateMaximizeRestoreIcon()
    {
        if (MaximizeRestoreIcon == null) return; // 构造函数里 InitializeComponent 之前可能还没生成

        var wantRestore = WindowState == WindowState.Maximized;
        if (_lastMaximizeIconIsRestore == wantRestore) return;
        _lastMaximizeIconIsRestore = wantRestore;

        if (wantRestore)
        {
            _iconWinRestoreCache ??= (Geometry)FindResource("IconWinRestore");
            MaximizeRestoreIcon.Data = _iconWinRestoreCache;
        }
        else
        {
            _iconWinMaximizeCache ??= (Geometry)FindResource("IconWinMaximize");
            MaximizeRestoreIcon.Data = _iconWinMaximizeCache;
        }
    }

    private async void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        string[] incoming;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            incoming = paths;
        }
        catch
        {
            // Virtual-file providers may fail while materializing their IDataObject.
            // Hover must not crash the async-void handler or keep an obsolete preview.
            ++_dragPreviewGeneration;
            _lastDragOverPaths = null;
            _lastDragOverKinds = null;
            DragHintLayer.Visibility = Visibility.Collapsed;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        DragHintLayer.Visibility = Visibility.Visible;

        List<DragDropInstallService.DropKind> kinds;
        if (_lastDragOverPaths != null && _lastDragOverPaths.SequenceEqual(incoming))
        {
            // 同一批路径仍在识别时不再排队，避免每次鼠标移动都打开压缩包。
            if (_lastDragOverKinds == null) return;
            kinds = _lastDragOverKinds;
        }
        else
        {
            var paths = incoming.ToArray();
            var generation = ++_dragPreviewGeneration;
            _lastDragOverPaths = paths;
            _lastDragOverKinds = null;
            DragHintTitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_c4b92e1138bbabc8", "正在识别拖入内容…");
            DragHintDetail.Text = XCL2.App.Services.Loc.F("Str_Legacy_49396998cd4f2838", "共 {0} 项，识别完成后会显示安装目标。", (paths.Length));
            try { kinds = await Task.Run(() => paths.Select(_dragDropService.Classify).ToList()); }
            catch (Exception ex)
            {
                if (generation != _dragPreviewGeneration || _isWindowClosed) return;
                DragHintTitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_423dda564203d9e0", "无法识别拖入内容");
                DragHintDetail.Text = XCL2.App.Services.Loc.T("Str_Legacy_e220c32ee9950224", "请检查文件是否仍然存在或可读。");
                ErrorPresenter.LogTechnicalDetail("[拖入预览] " + ex);
                return;
            }
            // DragLeave/Drop/另一批文件之后的旧结果不得重新显示拖入遮罩。
            if (generation != _dragPreviewGeneration || _isWindowClosed || Dispatcher.HasShutdownStarted) return;
            _lastDragOverKinds = kinds;
        }

        // 悬停时就把"会发生什么"说清楚，而不是等松手才知道装到哪去了。
        var target = ResolveDropTargetInstanceDir();
        var pluginCount = kinds.Count(k => k == DragDropInstallService.DropKind.Plugin);
        var onlyPlugins = pluginCount > 0 && pluginCount == kinds.Count;
        if (onlyPlugins)
        {
            DragHintTitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_26c90f8dbc917c09", "松手即可导入插件");
            DragHintDetail.Text = XCL2.App.Services.Loc.F("Str_Legacy_c26459f2086a5cc6", "{0}\n插件不需要先选择游戏实例。", (DescribeKinds(kinds)));
        }
        else if (target == null)
        {
            DragHintTitle.Text = Loc.T("Str_Cs_No_Game_Instance_Selected", "还没有选择游戏实例");
            DragHintDetail.Text = pluginCount > 0
                ? XCL2.App.Services.Loc.F("Str_Legacy_a03e291e8dbe3bcb", "{0} 个插件可以直接导入；其余内容需要先在「版本选择」里选一个游戏版本。", (pluginCount))
                : XCL2.App.Services.Loc.T("Str_Legacy_58e7e04fd681e6d6", "请先在「版本选择」里选一个版本，再把文件拖进来。");
        }
        else
        {
            DragHintTitle.Text = Loc.T("Str_Drop_Title", "松手即可安装");
            DragHintDetail.Text = XCL2.App.Services.Loc.F("Str_Legacy_f7271ba339c8f1db", "{0}\n游戏内容将安装到：{1}", (DescribeKinds(kinds)), (Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar))));
        }

        if (DragHintLayer.Visibility != Visibility.Visible)
            DragHintLayer.Visibility = Visibility.Visible;
    }

    private static string DescribeKinds(List<DragDropInstallService.DropKind> kinds)
    {
        var names = new List<string>();
        void Add(DragDropInstallService.DropKind k, string label)
        {
            var n = kinds.Count(x => x == k);
            if (n > 0) names.Add($"{n} 个{label}");
        }
        Add(DragDropInstallService.DropKind.Mod, "Mod");
        Add(DragDropInstallService.DropKind.ResourcePack, XCL2.App.Services.Loc.T("Str_Ui_Resource_Packs", "材质包"));
        Add(DragDropInstallService.DropKind.ShaderPack, XCL2.App.Services.Loc.T("Str_Ui_Shader_Packs", "光影包"));
        Add(DragDropInstallService.DropKind.DataPack, XCL2.App.Services.Loc.T("Str_Ui_Data_Packs", "数据包"));
        Add(DragDropInstallService.DropKind.World, XCL2.App.Services.Loc.T("Str_Legacy_67189659284ffca7", "存档"));
        Add(DragDropInstallService.DropKind.Modpack, XCL2.App.Services.Loc.T("Str_Ui_Modpacks", "整合包"));
        Add(DragDropInstallService.DropKind.BedrockContent, XCL2.App.Services.Loc.T("Str_Legacy_307eb904ad0c42f7", "基岩版内容"));
        Add(DragDropInstallService.DropKind.Plugin, XCL2.App.Services.Loc.T("Str_Legacy_99f485540239a877", "启动器插件"));
        Add(DragDropInstallService.DropKind.Unknown, XCL2.App.Services.Loc.T("Str_Legacy_ce87edfe0b57d965", "无法识别的文件"));
        return names.Count == 0 ? XCL2.App.Services.Loc.T("Str_Legacy_89fa13049778650c", "没有可安装的内容") : string.Join("、", names);
    }

    internal Task ImportDroppedModpackAsync(string modpackPath)
    {
        var cfg = ConfigService.Config;
        var folder = cfg.Folders.FirstOrDefault(f => f.Path == cfg.SelectedFolderPath)
                     ?? cfg.Folders.FirstOrDefault();
        return ImportDroppedModpackAsync(modpackPath, folder?.Path, cfg.ModpackDropCreatesNewInstance);
    }

    private async Task ImportDroppedModpackAsync(string modpackPath, string? folderPath, bool createsNewInstance)
    {
        var cfg = ConfigService.Config;
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            ToastService.ShowWarning(Loc.T("Str_Cs_No_Minecraft_Folder_Is_Configured_So_The", "还没有配置 .minecraft 文件夹，无法导入整合包。"));
            return;
        }

        var installer = new ModpackInstallService(cfg);
        var req = await Task.Run(() => installer.ReadRequirements(modpackPath));
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;

        // ---------- 走"从零新建实例"这条路 ----------
        if (createsNewInstance)
        {
            var suggested = ModpackInstallService.MakeUniqueInstanceName(
                folderPath,
                string.IsNullOrWhiteSpace(req.Name) ? Path.GetFileNameWithoutExtension(modpackPath) : req.Name!);

            var nameDialog = new NewInstanceNameDialog(suggested, req.McVersion, req.Loader, req.LoaderVersion);
            if (OverlayDialogService.ShowModal(nameDialog) != true) return;

            var instanceName = nameDialog.InstanceName;
            if (!await ImportPreviewDialog.ConfirmAsync(modpackPath,
                InstanceUxService.GetVersionDirectory(folderPath, instanceName), instanceName,
                ImportPreviewKind.ModpackArchive)) return;

            // Forge/NeoForge 的安装器必须用本地 Java 跑；Fabric/Quilt 不需要。
            // 这里提前解析一次，解析不到就传 null，由 InstallToNewInstanceAsync 在
            // 真正需要时抛一句人话出来（而不是跑到一半才失败）。
            string? javaExe = null;
            try { javaExe = new JavaService().FindJava(cfg.JavaPath, configService: ConfigService); }
            catch { }

            var progressDialog = new ProgressDialog(XCL2.App.Services.Loc.F("Str_Legacy_76fe706cf245fcd0", "正在从零安装整合包「{0}」...", (instanceName)));
            progressDialog.Show();
            try
            {
                var result = await installer.InstallToNewInstanceAsync(
                    modpackPath, folderPath, instanceName, javaExe, progressDialog.Progress);

                // 装完直接把新实例设为当前选中，用户点启动就能玩，不用自己再去版本列表找一遍。
                NotifyInstanceImported(folderPath, result.InstanceId);

                if (result.FailedFiles.Count > 0)
                {
                    // 有 mod 没下下来必须明说：静默失败会让用户拿到一个缺 mod 的实例，
                    // 进游戏才崩，最难排查。这属于"必须让用户读完"，用模态框而不是 Toast。
                    MessageBoxDialog.ShowInfo(
                        XCL2.App.Services.Loc.F("Str_Legacy_0b914a0a8046bb4e", "整合包已装成新实例「{0}」（{1} {2}），但有 {3} 个文件没能下载成功，需要手动补齐：\n\n{4}", (result.InstanceId), (result.McVersion), (result.Loader), (result.FailedFiles.Count), (string.Join("\n", result.FailedFiles.Take(10)))),
                        Loc.T("Str_Cs_Some_Modpack_Files_Failed_To_Download", "整合包部分文件未下载成功"));
                }
                else
                {
                    ToastService.ShowSuccess(
                        XCL2.App.Services.Loc.F("Str_Legacy_abb8c78464e58d5b", "已装成新实例「{0}」（{1}{2}），已切换为当前版本", (result.InstanceId), (result.McVersion), ((string.IsNullOrEmpty(result.Loader) ? "" : " " + result.Loader))));
                }
            }
            catch (Exception ex)
            {
                ErrorPresenter.ShowFriendlyError(
                    ex is InvalidOperationException ? ex.Message : XCL2.App.Services.Loc.T("Str_Legacy_7721d9000bd05895", "从零安装整合包失败，可能是网络问题或磁盘空间不足。"),
                    ex.ToString(), Loc.T("Str_Cs_Modpack_Installation_Failed", "安装整合包失败"));
            }
            finally
            {
                progressDialog.Close();
            }
            return;
        }

        // ---------- 退回旧行为：装进用户选的已有/新建目录（不下载本体和加载器）----------
        var folderService = new FolderService();
        List<GameVersion> existing;
        try { existing = await Task.Run(() => folderService.ScanVersions(folderPath)); }
        catch { existing = new List<GameVersion>(); }
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;

        var suggestedLegacy = Path.GetFileNameWithoutExtension(modpackPath);
        var dialog = new ModpackTargetVersionDialog(suggestedLegacy, existing);
        if (OverlayDialogService.ShowModal(dialog) != true) return;

        var targetDir = Path.Combine(folderPath, "versions", dialog.TargetVersionId);
        if (!await ImportPreviewDialog.ConfirmAsync(modpackPath, targetDir,
            dialog.TargetVersionId, ImportPreviewKind.ModpackArchive)) return;

        var pd = new ProgressDialog(XCL2.App.Services.Loc.F("Str_Legacy_4de06b773c6f71e8", "正在导入整合包 {0} ...", (Path.GetFileName(modpackPath))));
        pd.Show();
        try
        {
            var service = new ModpackService();
            if (ModpackService.IsMrpack(modpackPath))
            {
                var r = await service.ImportMrpackAsync(modpackPath, targetDir,
                    new Progress<string>(msg => pd.Progress.Report(new ProgressInfo(msg, 0, 1, ""))));
                NotifyInstanceImported(folderPath, dialog.TargetVersionId);

                if (r.FailedFiles.Count > 0)
                {
                    MessageBoxDialog.ShowInfo(
                        XCL2.App.Services.Loc.F("Str_Legacy_8407ad4c3d677465", "整合包已导入到「{0}」，但有 {1} 个文件下载失败，需要手动补齐：\n\n{2}", (dialog.TargetVersionId), (r.FailedFiles.Count), (string.Join("\n", r.FailedFiles.Take(10)))),
                        XCL2.App.Services.Loc.T("Str_Cs_Some_Modpack_Files_Failed_To_Download", "整合包部分文件未下载成功"));
                }
                else
                {
                    ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_2889704c9efb2275", "整合包已导入到「{0}」", (dialog.TargetVersionId)));
                }
            }
            else
            {
                await Task.Run(() => service.Import(modpackPath, targetDir));
                NotifyInstanceImported(folderPath, dialog.TargetVersionId);
                ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_2889704c9efb2275", "整合包已导入到「{0}」", (dialog.TargetVersionId)));
            }
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Importing_The_Modpack_Failed_The_File_Ma", "导入整合包失败，可能是文件损坏或磁盘空间不足。"),
                ex.ToString(), Loc.T("Str_Cs_Modpack_Import_Failed", "导入整合包失败"));
        }
        finally
        {
            pd.Close();
        }
    }

    private void MainWindow_DragLeave(object sender, DragEventArgs e)
    {
        DragHintLayer.Visibility = Visibility.Collapsed;
        ++_dragPreviewGeneration;
        _lastDragOverPaths = null;
        _lastDragOverKinds = null;
    }

    private bool IsOnServerManagerPage => MainContent.Content is ServerManagerPage;

    /// <summary>
    /// 按"当前页面 + 设置项"决定每个拖入文件的去向，必要时弹内嵌选择框问用户。
    /// 返回 null 表示用户取消了整个操作。
    /// </summary>
    private async Task<Dictionary<string, DragDropInstallService.DropKind>?> ResolveDropKindsAsync(string[] paths, bool onServerPage)
    {
        var cfg = ConfigService.Config;
        var overrides = new Dictionary<string, DragDropInstallService.DropKind>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();

            // ---------- .jar：按页面决定装给客户端还是服务端 ----------
            if (ext == ".jar")
            {
                var target = onServerPage ? cfg.ServerPageJarDropTarget : cfg.DefaultJarDropTarget;

                if (target == DropJarTarget.Ask)
                {
                    var dlg = new DropJarTargetDialog(path, onServerPage);
                    if (OverlayDialogService.ShowModal(dlg) != true) return null;
                    target = dlg.SelectedTarget;
                    if (dlg.Remember)
                    {
                        if (onServerPage) cfg.ServerPageJarDropTarget = target;
                        else cfg.DefaultJarDropTarget = target;
                        try { ConfigService.Save(); } catch { }
                    }
                }

                overrides[path] = target == DropJarTarget.Server
                    ? DragDropInstallService.DropKind.ServerJar
                    : DragDropInstallService.DropKind.Mod;
                continue;
            }

            // ---------- .zip 且内容认不出来：按设置决定问不问 ----------
            var ambiguousZip = await Task.Run(() => _dragDropService.IsAmbiguousZip(path));
            if (_isWindowClosed || Dispatcher.HasShutdownStarted) return null;
            if (ambiguousZip)
            {
                var def = cfg.ZipDropDefault;
                if (def == DropZipDefault.Ask)
                {
                    var preselect = DragDropInstallService.DropKind.Modpack;
                    var dlg = new DropTypeChoiceDialog(path, preselect);
                    if (OverlayDialogService.ShowModal(dlg) != true) return null;

                    overrides[path] = dlg.SelectedKind;
                    if (dlg.Remember)
                    {
                        cfg.ZipDropDefault = dlg.SelectedKind switch
                        {
                            DragDropInstallService.DropKind.ResourcePack => DropZipDefault.ResourcePack,
                            DragDropInstallService.DropKind.Modpack => DropZipDefault.Modpack,
                            _ => DropZipDefault.Ask,
                        };
                        try { ConfigService.Save(); } catch { }
                    }
                }
                else
                {
                    overrides[path] = def == DropZipDefault.ResourcePack
                        ? DragDropInstallService.DropKind.ResourcePack
                        : DragDropInstallService.DropKind.Modpack;
                }
            }
        }

        await Task.CompletedTask;
        return overrides;
    }

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        DragHintLayer.Visibility = Visibility.Collapsed;
        ++_dragPreviewGeneration;
        _lastDragOverPaths = null;
        _lastDragOverKinds = null;
        e.Handled = true;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            await HandleFileDropAsync(paths.ToArray());
        }
        catch (Exception ex)
        {
            if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
            ErrorPresenter.ShowFriendlyError(XCL2.App.Services.Loc.T("Str_Legacy_6489ce727ced7187", "无法读取拖入内容，请检查文件是否仍然存在或可访问。"), ex.ToString(), XCL2.App.Services.Loc.T("Str_Legacy_f52ca32856480a9a", "拖入失败"));
        }
    }

    private async Task HandleFileDropAsync(string[] incoming)
    {
        // 插件导入与“把内容装进某个 MC 实例”是两套独立流程。只识别用户本次直接拖入的
        // 插件文件，不递归扫描拖入文件夹里的 DLL/EXE，避免把游戏目录里的本地库误当插件。
        var dropped = incoming.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Capture the target before asynchronous classification so changing the selected instance
        // while a large archive is being inspected cannot redirect this drop to another instance.
        var dropTarget = ResolveDropTargetInstanceDir();
        var dropOnServerPage = IsOnServerManagerPage;
        var dropConfig = ConfigService.Config;
        var dropFolderPath = (dropConfig.Folders.FirstOrDefault(folder => folder.Path == dropConfig.SelectedFolderPath)
            ?? dropConfig.Folders.FirstOrDefault())?.Path;
        var dropCreatesNewInstance = dropConfig.ModpackDropCreatesNewInstance;
        var dropServer = ServerInstanceService.Instances.FirstOrDefault(instance => instance.IsDefault)
            ?? ServerInstanceService.Instances.FirstOrDefault();
        var dropServerDirectory = dropServer?.Directory;
        var dropServerName = dropServer?.DisplayName;
        ToastService.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_c4b92e1138bbabc8", "正在识别拖入内容…"));
        var pluginFiles = await Task.Run(() => dropped.Where(path => File.Exists(path) && _dragDropService.Classify(path) == DragDropInstallService.DropKind.Plugin).ToArray());
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
        if (pluginFiles.Length > 0) ImportPluginFiles(pluginFiles);

        var remainingRoots = dropped.Where(path => !pluginFiles.Contains(path, StringComparer.OrdinalIgnoreCase)).ToArray();
        var paths = await Task.Run(() => DragDropInstallService.Expand(remainingRoots)
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
        if (paths.Length == 0) return;

        // 先把"每个文件该怎么处理"定下来（可能会弹选择框），再动手装。
        var overrides = await ResolveDropKindsAsync(paths, dropOnServerPage);
        if (overrides == null) return;  // 用户取消

        // 服务端 jar 单独走服务端安装路径，不需要客户端实例目录。
        var serverJars = overrides.Where(kv => kv.Value == DragDropInstallService.DropKind.ServerJar)
                                  .Select(kv => kv.Key).ToList();
        if (serverJars.Count > 0)
        {
            await InstallJarsToServerAsync(serverJars, dropServerDirectory, dropServerName);
            foreach (var j in serverJars) overrides.Remove(j);
            if (overrides.Count == 0 && paths.Length == serverJars.Count) return;
        }

        var target = dropTarget;
        if (target == null)
        {
            ToastService.ShowWarning(Loc.T("Str_Drop_NoInstance", "请先在「版本选择」里选一个游戏版本，再拖入文件。"));
            return;
        }

        var remaining = paths.Where(p => !serverJars.Contains(p)).ToArray();
        if (remaining.Length == 0) return;
        if (!Directory.Exists(target))
        {
            ToastService.ShowWarning(XCL2.App.Services.Loc.T("Str_Legacy_e92740b4eb01321a", "拖入时选定的实例目录已不存在，本次安装已取消。"));
            return;
        }

        DragDropInstallService.DropResult result;
        try
        {
            var mods = await Task.Run(() => remaining.Where(p => (overrides.TryGetValue(p, out var forced) ? forced : _dragDropService.Classify(p))
                == DragDropInstallService.DropKind.Mod).ToArray());
            if (_isWindowClosed || Dispatcher.HasShutdownStarted) return;
            var plans = await ModInstallConfirmation.PrepareAsync(mods, Path.Combine(target, "mods"));
            if (plans == null) return;
            result = await Task.Run(() => _dragDropService.InstallMany(remaining, target, null, overrides, plans));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Drag_And_Drop_Install_Failed_The_Target_", "拖拽安装失败，可能是目标目录没有写入权限。"),
                ex.ToString(), Loc.T("Str_Cs_Drag_And_Drop_Install_Failed", "拖拽安装失败"));
            return;
        }

        // 文件已经落盘：如果用户正停在「模组管理」页，立刻刷新列表（整合包导入可能很久，
        // 所以先刷一次，下面整合包导完再刷一次）。
        if (result.Installed.Count > 0)
            (MainContent.Content as ModManagerPage)?.RefreshFromExternalChange();

        // 整合包：按设置决定"从零建新实例"还是"装进已有实例"。
        foreach (var modpack in result.Modpacks)
            await ImportDroppedModpackAsync(modpack, dropFolderPath, dropCreatesNewInstance);
        if (result.Modpacks.Count > 0)
            (MainContent.Content as ModManagerPage)?.RefreshFromExternalChange();

        // 基岩版内容（.mcworld/.mcpack/.mcaddon/.mctemplate）直接就地导入，
        // 不再只是提示用户自己去别处操作。基岩版没装时 ImportMany 会抛出带说明的异常。
        if (result.BedrockItems.Count > 0)
            await ImportDroppedBedrockAsync(result.BedrockItems);

        if (result.Installed.Count > 0)
        {
            ToastService.ShowSuccess(result.Installed.Count == 1
                ? XCL2.App.Services.Loc.F("Str_Legacy_4e7b24fb9fb4d189", "已安装：{0}", (result.Installed[0]))
                : XCL2.App.Services.Loc.F("Str_Legacy_f1e6d37ea11c1dd8", "已安装 {0} 个文件到当前实例", (result.Installed.Count)));
        }

        if (result.Skipped.Count > 0)
            ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_c0ba68a4e5ba5168", "有 {0} 个文件没有安装：{1}", (result.Skipped.Count), (string.Join("；", result.Skipped.Take(3)))));

        if (!result.AnythingHappened && result.Skipped.Count == 0)
            ToastService.ShowInfo(Loc.T("Str_Cs_Nothing_Installable_Was_Found_In_What_Yo", "拖进来的文件里没有可安装的内容。"));
    }

    private async Task ImportDroppedBedrockAsync(List<string> paths)
    {
        var service = new BedrockContentService();

        if (!BedrockContentService.IsBedrockDataPresent)
        {
            // 这属于"必须让用户读完并且要去做一件事"的情况，用模态框而不是 Toast。
            MessageBoxDialog.ShowInfo(
                XCL2.App.Services.Loc.T("Str_Legacy_8c75bcb2c3080ea7", "这台电脑上还没有安装 Minecraft for Windows（基岩版），无法导入基岩版内容。\n\n请先从 Microsoft Store 安装基岩版，并**至少启动一次**（首次启动才会创建数据目录），再来导入。"),
                Loc.T("Str_Cs_Bedrock_Edition_Isn_T_Installed", "还没有安装基岩版"));
            return;
        }

        var pd = new ProgressDialog(XCL2.App.Services.Loc.T("Str_Cs_Importing_Bedrock_Content", "正在导入基岩版内容 ..."));
        pd.Show();
        try
        {
            var r = await Task.Run(() => service.ImportMany(paths,
                new Progress<string>(msg => pd.Progress.Report(new ProgressInfo(msg, 0, 1, "")))));

            if (r.Installed.Count > 0)
            {
                ToastService.ShowSuccess(r.Installed.Count == 1
                    ? XCL2.App.Services.Loc.F("Str_Legacy_3c6f23272488e9f4", "已导入基岩版内容：{0}", (r.Installed[0]))
                    : XCL2.App.Services.Loc.F("Str_Legacy_811f4611c3648b74", "已导入 {0} 个基岩版内容，重启基岩版后生效", (r.Installed.Count)));
            }
            if (r.Failed.Count > 0)
                ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_62b5839c1e6cd289", "有 {0} 个没导入成功：{1}", (r.Failed.Count), (string.Join("；", r.Failed.Take(3)))));
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                ex is InvalidOperationException ? ex.Message : Loc.T("Str_Cs_Couldn_T_Import_The_Bedrock_Content", "导入基岩版内容失败。"),
                ex.ToString(), Loc.T("Str_Cs_Bedrock_Import_Failed", "导入基岩版内容失败"));
        }
        finally
        {
            pd.Close();
        }
    }

    private async Task InstallJarsToServerAsync(List<string> jarPaths, string? directory, string? displayName)
    {
        // The drop owns a directory snapshot. Never re-read a different default server after awaiting IO.
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            ToastService.ShowWarning(Loc.T("Str_Cs_No_Server_Exists_Yet_So_Server_Mods_Can_", "还没有创建服务器实例，无法安装服务端 Mod。请先到「服务端管理」新建一个。"));
            return;
        }

        var modsDir = Path.Combine(directory, "mods");
        var ok = 0;
        var failed = new List<string>();
        try
        {
            var plans = await ModInstallConfirmation.PrepareAsync(jarPaths, modsDir);
            if (plans == null) return;
            foreach (var plan in plans.Values)
            {
                try
                {
                    await Task.Run(() => ModInstallService.Install(plan));
                    ok++;
                }
                catch (Exception ex) { failed.Add($"{Path.GetFileName(plan.Source)}（{ex.Message}）"); }
            }
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(Loc.T("Str_Cs_Couldn_T_Install_The_Server_Mod_The_Serv", "安装服务端 Mod 失败，可能是服务器目录没有写入权限。"),
                ex.ToString(), Loc.T("Str_Cs_Server_Mod_Installation_Failed", "安装服务端 Mod 失败"));
            return;
        }

        if (ok > 0) ToastService.ShowSuccess(XCL2.App.Services.Loc.F("Str_Legacy_4fb9d192492a14b0", "已给服务器「{0}」安装 {1} 个 Mod", (displayName), (ok)));
        if (failed.Count > 0) ToastService.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_cec906c2b309952c", "有 {0} 个没装上：{1}", (failed.Count), (string.Join("；", failed.Take(3)))));
    }

}
