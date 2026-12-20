using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 首次启动向导：引导新手完成 Java 安装、游戏文件夹/语言设置、账户创建这三件"不做就完全没法开始游戏"
/// 的必要配置。默认在第一次打开启动器时自动弹出(见 MainWindow 构造函数)，跑完/跳过后不会再自动弹出，
/// 但可以在设置页里手动重新打开。
///
/// 支持两种走法：
/// 1) 手动模式：一步步"下一步"，每步都能自己调整(选文件夹路径、语言、离线用户名等)。
/// 2) 一键完成：点一下，后台按推荐配置自动跑完全部步骤(自动装 Java、用默认文件夹、
///    简体中文、自动生成一个离线账户)，全程不需要用户再做任何选择——服务小白用户。
/// </summary>
public partial class FirstRunWizardWindow : OverlayDialogControl
{
    private readonly MainWindow _owner;
    private readonly JavaService _javaService = new();

    private int _step = 1;
    private const int TotalSteps = 4;

    /// <summary>本次向导里自动/手动安装好的 Java 路径，供最终写回配置用。</summary>
    private string? _resolvedJavaPath;
    private bool _javaStepDone;
    private bool _accountStepDone;
    private bool _suppressModeEvent;
    /// <summary>是否已经执行过一次 Complete()。配合 Closing 事件兜底逻辑使用，
    /// 避免"用户点了 Skip/完成按钮触发 Complete() -> Close() -> 又触发 Closing"
    /// 时重复保存一次配置。</summary>
    private bool _completed;
    private PreviewStyleEditor? _previewStyleEditor;

    public FirstRunWizardWindow(MainWindow owner, bool includeNews = false)
    {
        _owner = owner;

        // 重要：必须在 InitializeComponent() 之前把 _suppressModeEvent 置为 true。
        // 原因：XAML 里 WizardSimpleModeRadio 写了 IsChecked="True"，该值会在
        // InitializeComponent() 解析/连接控件的过程中被应用，从而立即触发它绑定的
        // Checked="WizardMode_Changed" 事件——但这时 WPF 的 IStyleConnector 还没走到
        // 给 WizardAdvancedModeRadio 该字段赋值那一步（它在 XAML 里排在后面），
        // 导致 WizardMode_Changed 里访问 WizardAdvancedModeRadio.IsChecked 时该字段
        // 仍是 null，抛出 NullReferenceException（构造函数还没执行到任何一行就崩溃，
        // 表现为"打开向导窗口立即报错"）。
        // 把抑制标志提前到这里，InitializeComponent() 内部触发的这次事件会被直接
        // return 掉，等真正走到下面的回填逻辑时再按需要手动设置一次。
        _suppressModeEvent = true;
        InitializeComponent();
        OverlayViewportSizing.Observe(this, owner, ApplyResponsiveSize);

        OverlayClosed += (_, _) =>
        {
            if (!_completed)
            {
                // 注意：这里不能调用 Complete()，因为 Complete() 内部会调用 Close()——
                // 而当前正处于 Closing 事件回调中，窗口本身已经在关闭流程里，此时再次
                // 调用 Close()/Show()/ShowDialog() 或修改 Visibility 会被 WPF 直接拒绝，
                // 抛出 InvalidOperationException("在窗口关闭期间，无法...")。
                // 所以这里只做「标记完成 + 保存配置」，不再触发第二次 Close()。
                _completed = true;
                ApplyFolderAndLanguage();
                _owner.ConfigService.Config.FirstRunWizardCompleted = true;
                _owner.ConfigService.Save();
                _owner.RefreshSidebar();
            }
        };

        // 默认游戏文件夹：沿用已有配置里的默认文件夹（如果用户是"重新打开向导"），
        // 否则给一个新装机场景下最自然的默认位置——启动器所在目录下的 .minecraft。
        var cfg = _owner.ConfigService.Config;
        if (includeNews) AddWelcomeNews(cfg);
        var existingDefault = cfg.Folders.FirstOrDefault(f => f.IsDefault) ?? cfg.Folders.FirstOrDefault();
        FolderPathBox.Text = existingDefault?.Path
            ?? Path.Combine(AppContext.BaseDirectory, ".minecraft");

        SelectComboByTag(LanguageCombo, cfg.GameLanguage);
        _previewStyleEditor = new PreviewStyleEditor(cfg.PreviewStyle, cfg.PreviewStyleProfiles);
        PreviewStyleHost.Content = _previewStyleEditor;

        // 模式选择：回填现有配置（重新打开向导时应该看到上次选的状态，而不是每次都强制回到
        // "普通模式"该 XAML 默认值）。此时仍处于 _suppressModeEvent = true 状态，
        // 回填不会触发 WizardMode_Changed 里"立即写回配置"的逻辑，构造函数阶段没必要写一次
        // 没有变化的值。
        if (cfg.AdvancedMode) WizardAdvancedModeRadio.IsChecked = true;
        else WizardSimpleModeRadio.IsChecked = true;
        _suppressModeEvent = false;

        UpdateAccountStatusText();
        _ = DetectJavaAsync();
    }

    private void AddWelcomeNews(AppConfig config)
    {
        var news = AnnouncementService.GetPending(config);
        if (news.Count == 0) return;
        NewsHost.Visibility = Visibility.Visible;
        var list = new StackPanel();
        foreach (var item in news)
        {
            var content = new StackPanel { Margin = new Thickness(16, 5, 8, 10) };
            content.Children.Add(new TextBlock { Text = item.Content, TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
            if (item.ActionKey == AnnouncementService.ActionEnableSimplifiedMode)
            {
                var action = new Button { Content = item.ActionLabel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,8,0,0) };
                action.Click += (_, _) => {
                    config.SimplifiedModeEnabled = true;
                    _owner.ConfigService.Save();
                    _owner.ApplySimplifiedModeChanged();
                    action.Content = "已开启简洁模式";
                    action.IsEnabled = false;
                };
                content.Children.Add(action);
            }
            list.Children.Add(new Expander { Header = new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap }, Content = content });
        }
        var read = new Button { Content = "全部标为已读", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,6,0,0) };
        read.Click += (_, _) => {
            AnnouncementService.MarkSeen(config, news);
            _owner.ConfigService.Save();
            NewsHost.Visibility = Visibility.Collapsed;
        };
        list.Children.Add(read);
        NewsHost.Children.Add(new Expander { Header = $"使用提示与公告  ·  {news.Count} 条未读", Content = list, IsExpanded = true });
    }

    private void ApplyResponsiveSize(Size available)
    {
        Width = Math.Min(720, available.Width);
        Height = Math.Min(560, available.Height);
        var compact = Width < 620 || Height < 480;
        var tiny = Height < 300;
        WizardLayout.Margin = new Thickness(compact ? 12 : 24);
        WizardHeading.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible;
        WizardIntroduction.Visibility = Height < 420 ? Visibility.Collapsed : Visibility.Visible;
        WizardHeading.Margin = new Thickness(0, 0, 0, compact ? 8 : 16);
        StepIndicators.Margin = new Thickness(0, 0, 0, compact ? 8 : 16);
        StepContentSurface.Padding = new Thickness(compact ? 12 : 24);
        WizardFooterScroll.Margin = new Thickness(0, compact ? 8 : 16, 0, 0);
        // Keep a real step-content viewport even at extreme app zoom. The footer itself can
        // scroll in the smallest sizes, so translated action labels never push it offscreen.
        WizardFooterScroll.MaxHeight = Math.Max(1, Math.Min(140, Height * .42));
        int columns = Width < 620 ? 2 : 4;
        for (int i = 0; i < WizardFooter.ColumnDefinitions.Count; i++)
            WizardFooter.ColumnDefinitions[i].Width = i < columns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        var actions = new[] { SkipBtn, OneClickBtn, BackBtn, NextBtn };
        for (int i = 0; i < actions.Length; i++)
        {
            Grid.SetRow(actions[i], i / columns);
            Grid.SetColumn(actions[i], i % columns);
            actions[i].Margin = new Thickness(0, i >= columns ? 6 : 0, i % columns < columns - 1 ? 8 : 0, 0);
        }
        ArrangeField(FolderPathBox, FolderBrowseButton, Width < 520);
        ArrangeField(OfflineNameBox, CreateOfflineButton, Width < 620);
    }

    private static void ArrangeField(TextBox field, Button action, bool stacked)
    {
        Grid.SetColumnSpan(field, stacked ? 2 : 1);
        Grid.SetColumn(action, stacked ? 0 : 1);
        Grid.SetRow(action, stacked ? 1 : 0);
        Grid.SetColumnSpan(action, stacked ? 2 : 1);
        action.HorizontalAlignment = stacked ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        action.Margin = stacked ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    private static void SelectComboByTag(ComboBox combo, string tagValue)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && Equals(item.Tag?.ToString(), tagValue))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void UpdateAccountStatusText()
    {
        var existing = _owner.ConfigService.GetSelectedAccount();
        AccountStatusText.Text = existing == null
            ? XCL2.App.Services.Loc.T("Str_Legacy_83adf5e59470735a", "当前还没有任何账户。")
            : XCL2.App.Services.Loc.F("Str_Legacy_1ad76929e4c9d32d", "当前已有账户：{0}，可以直接点「下一步」跳过这一步，或者创建一个新的离线账户替换它。", (existing.DisplayLabel));
        _accountStepDone = existing != null;
    }

    // ---------- 步骤 1：模式选择 ----------

    /// <summary>
    /// 用户在向导第一页切换普通/高手模式时立即写回配置并保存——不等向导走完，理由：
    /// 1) 用户中途点"跳过引导"也应该让这次选择生效，不能因为跳过就丢掉。
    /// 2) 高手模式下第一步 Java 检测文案不需要因为模式而改变，但以后如果这一页/后续步骤要
    ///    根据模式动态显示不同内容（比如高手模式显示更详细的 Java 探测细节），这里是唯一
    ///    需要改的地方。
    /// </summary>
    private void WizardMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressModeEvent) return;
        // 防御性判空：即使以后有改动导致该事件在 XAML 解析阶段被意外触发
        // （此时部分具名控件字段可能还没连接完），也不要让整个窗口崩溃。
        if (WizardAdvancedModeRadio == null) return;
        _owner.ConfigService.Config.AdvancedMode = WizardAdvancedModeRadio.IsChecked == true;
        _owner.ConfigService.Save();
    }

    // ---------- 步骤 1：检测/安装 Java ----------

    private async System.Threading.Tasks.Task DetectJavaAsync()
    {
        JavaStatusText.Text = Loc.T("Str_Ui_Detecting_Installed_Java", "正在检测本机 Java...");
        AutoInstallJavaBtn.IsEnabled = false;
        try
        {
            // 只是探测，不下载；找不到就提示用户点"一键安装"，这一步不阻塞用户往下走，
            // 因为高级用户可能想跳过、之后自己在设置页指定路径。
            var found = await System.Threading.Tasks.Task.Run(() =>
                _javaService.FindJava(_owner.ConfigService.Config.JavaPath, configService: _owner.ConfigService));

            if (found != null)
            {
                _resolvedJavaPath = found;
                _javaStepDone = true;
                JavaStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_d4bd83b18fc2e6a6", "已检测到可用的 Java：{0}\n可以直接点「下一步」继续。", (found));
            }
            else
            {
                JavaStatusText.Text = Loc.T("Str_Cs_No_Usable_Java_Was_Found_On_This_Pc_Use_", "本机没有检测到可用的 Java，建议点击下面的按钮一键安装（约 200MB，需要联网）。");
            }
        }
        catch (Exception ex)
        {
            JavaStatusText.Text = Loc.T("Str_Cs_Something_Went_Wrong_Detecting_Java_You_", "检测 Java 时出错，可以直接点「一键安装」重新安装一份：") + ex.Message;
        }
        finally
        {
            AutoInstallJavaBtn.IsEnabled = true;
        }
    }

    private async void AutoInstallJava_Click(object sender, RoutedEventArgs e)
    {
        AutoInstallJavaBtn.IsEnabled = false;
        JavaStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_dae34dda5257789c", "Java 下载已加入右上角下载列表。");
        try
        {
            var path = await JavaDownloadQueueService.DownloadRecommendedAsync(_javaService);
            _resolvedJavaPath = path;
            _javaStepDone = true;
            JavaStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_ad8663a6527c1546", "Java 安装完成：{0}", (path));
        }
        catch (OperationCanceledException)
        {
            JavaStatusText.Text = XCL2.App.Services.Loc.T("Str_Legacy_f8b98e1fe96d6031", "Java 下载已取消，可以稍后重新安装。");
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowWarning(Loc.T("Str_Cs_Java_Installation_Failed_N", "Java 安装失败：\n") + ex.Message + Loc.T("Str_Cs_N_Nyou_Can_Skip_This_For_Now_And_Try_Aga", "\n\n可以先跳过这一步，之后在「设置」页重试。"), Loc.T("Str_Cs_Installation_Failed", "安装失败"));
        }
        finally
        {
            AutoInstallJavaBtn.IsEnabled = true;
        }
    }

    // ---------- 步骤 2：文件夹 + 语言 ----------

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        // WPF 自带对话框没有"选文件夹"，用保存对话框变通选目录是常见做法之一，
        // 但为了避免用户误解，这里改用 OpenFolderDialog 风格的 FolderBrowserDialog 替代方案：
        // 直接允许用户手动输入/粘贴路径，同时也提供一个基于"新建文件"曲线选择目录的兜底。
        var dialog = new XCL2.App.Services.CompatibleFolderDialog
        {
            Title = XCL2.App.Services.Loc.T("Str_Legacy_bc4e0c76e3aa0139", "选择游戏文件夹"),
            InitialDirectory = Directory.Exists(FolderPathBox.Text) ? FolderPathBox.Text : AppContext.BaseDirectory
        };

        // 修复编译错误 CS1503：OpenFolderDialog/OpenFileDialog.ShowDialog(Window? owner)
        // 要的是一个真正的 Window，而该类现在继承 OverlayDialogControl（UserControl），
        // this 不再能隐式转成 Window——这是上一轮批量迁移脚本的又一处漏网：脚本只处理了
        // "new XxxWindow(...) { Owner = ... }" 这一种写法，没处理
        // "原生文件/文件夹选择框.ShowDialog(this)" 这种把 this 当 owner 传的用法。
        // 改用 Window.GetWindow(this)：顺着可视化树往上找，找到的正是承载该 Overlay
        // 弹窗的 MainWindow，效果跟以前"以自己为 owner"是一致的（原生对话框弹出时
        // 仍然正确地叠在主窗口之上、随主窗口一起最小化）。
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            FolderPathBox.Text = dialog.FolderName;
        }
    }

    // ---------- 步骤 3：账户 ----------

    private void CreateOffline_Click(object sender, RoutedEventArgs e)
    {
        var name = string.IsNullOrWhiteSpace(OfflineNameBox.Text) ? "Player" : OfflineNameBox.Text.Trim();
        var account = OfflineAuthService.CreateOfflineAccount(name);
        _owner.ConfigService.AddOrUpdateAccount(account);

        _accountStepDone = true;
        UpdateAccountStatusText();
        MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_7435785d9ccced22", "离线账户「{0}」创建成功，之后可以在「账户管理」页或启动游戏时选用它。", (name)), XCL2.App.Services.Loc.T("Str_Common_Finish", "完成"));
    }

    private void GotoMicrosoftLogin_Click(object sender, RoutedEventArgs e)
    {
        // 微软登录流程本身较长（设备码/网页跳转），不想在向导弹窗里登录的用户可以用该按钮
        // 直接关闭向导、跳转到主窗口的账户管理页，让用户在那边完整走完登录。
        ApplyFolderAndLanguage();
        Complete(markCompleted: false); // 先不标记"已完成"，等用户登录完自己回来重开向导或者直接开玩都行
        _owner.NavigateToAccounts();
    }

    private async void MicrosoftLoginBrowser_Click(object sender, RoutedEventArgs e)
    {
        AccountStatusText.Text = Loc.T("Str_Cs_Preparing_To_Sign_In_Please_Wait", "正在准备登录，请稍候...");

        MicrosoftAuthService auth;
        try
        {
            auth = new MicrosoftAuthService();
        }
        catch (AuthStepException ex)
        {
            AccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
            return;
        }

        var cts = new CancellationTokenSource();
        DeviceCodeWindow? popup = null;

        auth.UserCodeReady += (uri, code) =>
        {
            Dispatcher.Invoke(() =>
            {
                popup = new DeviceCodeWindow(uri, code, cts) ;
                popup.Show();
            });
        };
        auth.StatusChanged += status => Dispatcher.Invoke(() => popup?.SetStatus(status));

        try
        {
            var account = await auth.LoginInteractiveAsync(cts.Token);
            popup?.Dispatcher.Invoke(() => popup.Close());

            if (account == null)
            {
                AccountStatusText.Text = Loc.T("Str_Cs_Microsoft_Sign_In_Failed_Or_Was_Cancelle", "微软账户登录失败或已取消，请重试。");
                return;
            }
            _owner.ConfigService.AddOrUpdateAccount(account);
            _accountStepDone = true;
            UpdateAccountStatusText();
        }
        catch (OperationCanceledException)
        {
            popup?.Dispatcher.Invoke(() => popup.Close());
            AccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Cancelled", "登录已取消。");
        }
        catch (AuthStepException ex)
        {
            popup?.Dispatcher.Invoke(() => popup.Close());
            AccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
        }
        catch (Exception ex)
        {
            popup?.Dispatcher.Invoke(() => popup.Close());
            ErrorPresenter.LogTechnicalDetail($"微软账户登录(浏览器，新手向导内)出错: {ex}");
            AccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Failed_Check_Your_Connection_And", "登录出错，请检查网络连接后重试。");
        }
    }

    /// <summary>内嵌登录版本，照抄 LoginPage.AddMicrosoftEmbedded_Click。</summary>
    private void MicrosoftLoginEmbedded_Click(object sender, RoutedEventArgs e)
    {
        if (WebView2RuntimeDetector.PreferExternalBrowser)
        {
            ToastService.ShowInfo(WebView2RuntimeDetector.CompatibilityBrowserMessage);
            MicrosoftLoginBrowser_Click(sender, e);
            return;
        }
        MicrosoftLoginEmbeddedCore(sender, e);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async void MicrosoftLoginEmbeddedCore(object sender, RoutedEventArgs e)
    {
        if (!WebView2RuntimeDetector.IsAvailable())
        {
            if (MessageBoxDialog.ShowConfirm(
                Loc.T("Str_WebView2_DownloadPrompt", "本机未检测到 WebView2 运行时。是否直接下载微软官方在线安装程序？下载后请手动安装并重启启动器；也可以取消并使用浏览器登录。"),
                Loc.T("Str_WebView2_Missing", "未检测到 WebView2 运行时")))
            {
                var queued = WebView2RuntimeDownloadService.StartWithSavePicker();
                AccountStatusText.Text = queued
                    ? Loc.T("Str_WebView2_DownloadQueued", "WebView2 安装程序已加入下载管理。")
                    : Loc.T("Str_WebView2_DownloadCanceled", "已取消下载，可使用浏览器登录。");
            }
            return;
        }

        AccountStatusText.Text = Loc.T("Str_Cs_Opening_The_Embedded_Sign_In_Window", "正在打开内嵌登录窗口...");

        MicrosoftAuthService auth;
        string url, verifier;
        MicrosoftLoginWindow popup;
        try
        {
            auth = new MicrosoftAuthService();
            (url, verifier) = auth.BuildInteractiveAuthorizeUrl();
            popup = new MicrosoftLoginWindow(url) ;
        }
        catch (AuthStepException ex)
        {
            AccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
            return;
        }

        string code;
        try
        {
            popup.Show();
            code = await popup.WaitForCodeAsync();
        }
        catch (OperationCanceledException)
        {
            AccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Cancelled", "登录已取消。");
            return;
        }
        catch (AuthStepException ex)
        {
            AccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
            return;
        }

        try
        {
            var account = await auth.LoginWithAuthorizationCodeAsync(code, verifier);
            if (account == null)
            {
                AccountStatusText.Text = Loc.T("Str_Cs_Microsoft_Sign_In_Failed_Please_Try_Agai", "微软账户登录失败，请重试。");
                return;
            }
            _owner.ConfigService.AddOrUpdateAccount(account);
            _accountStepDone = true;
            UpdateAccountStatusText();
        }
        catch (AuthStepException ex)
        {
            AccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogTechnicalDetail($"微软账户登录(内嵌，新手向导内)出错: {ex}");
            AccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Failed_Check_Your_Connection_And", "登录出错，请检查网络连接后重试。");
        }
    }

    // ---------- 通用：步骤切换 ----------

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step >= TotalSteps)
        {
            FinishManualFlow();
            return;
        }
        GoToStep(_step + 1);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step <= 1) return;
        GoToStep(_step - 1);
    }

    private void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, TotalSteps);

        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;

        StepDot1.Background = _step >= 1 ? (System.Windows.Media.Brush)FindResource("AccentBrush") : System.Windows.Media.Brushes.LightGray;
        StepDot2.Background = _step >= 2 ? (System.Windows.Media.Brush)FindResource("AccentBrush") : System.Windows.Media.Brushes.LightGray;
        StepDot3.Background = _step >= 3 ? (System.Windows.Media.Brush)FindResource("AccentBrush") : System.Windows.Media.Brushes.LightGray;
        StepDot4.Background = _step >= 4 ? (System.Windows.Media.Brush)FindResource("AccentBrush") : System.Windows.Media.Brushes.LightGray;

        BackBtn.IsEnabled = _step > 1;
        NextBtn.Content = _step == TotalSteps ? Loc.T("Str_Common_Finish", "完成") : Loc.T("Str_Common_Next", "下一步");

        if (_step == 3) UpdateAccountStatusText();
        if (_step == 4) UpdateSummary();
        StepContentScroll.ScrollToHome();
    }

    private void UpdateSummary()
    {
        var cfg = _owner.ConfigService.Config;
        var acc = _owner.ConfigService.GetSelectedAccount();
        var mode = _owner.ConfigService.Config.AdvancedMode ? XCL2.App.Services.Loc.T("Str_Legacy_b7cd51edb88ca11d", "高手模式") : XCL2.App.Services.Loc.T("Str_Home_Toggle_NormalMode", "普通模式");
        SummaryText.Text =
            XCL2.App.Services.Loc.F("Str_Legacy_2545b48059617da1", "使用模式：{0}\nJava：{1}\n游戏文件夹：{2}\n语言：{3}\n账户：{4}", (mode), ((_javaStepDone ? (_resolvedJavaPath ?? "已就绪") : "未安装，可稍后在设置页补装")), (FolderPathBox.Text), ((LanguageCombo.SelectedItem as ComboBoxItem)?.Content), ((acc?.DisplayLabel ?? "未设置，可稍后在账户管理页添加")));
    }

    private void ApplyFolderAndLanguage()
    {
        var cfg = _owner.ConfigService.Config;
        if (_previewStyleEditor != null)
        {
            cfg.PreviewStyle = _previewStyleEditor.Draft;
            cfg.PreviewStyleProfiles = _previewStyleEditor.ExportProfiles(cfg.PreviewStyleProfiles);
        }
        var path = string.IsNullOrWhiteSpace(FolderPathBox.Text)
            ? Path.Combine(AppContext.BaseDirectory, ".minecraft")
            : FolderPathBox.Text.Trim();

        try { Directory.CreateDirectory(path); }
        catch { /* 目录创建失败不阻塞向导，用户后续在版本选择页仍可以重新指定文件夹 */ }

        var existing = cfg.Folders.FirstOrDefault(f => f.Path == path);
        if (existing == null)
        {
            existing = new GameFolder { Name = "默认文件夹", Path = path, IsDefault = cfg.Folders.Count == 0 };
            cfg.Folders.Add(existing);
        }
        cfg.SelectedFolderPath = existing.Path;

        if ((LanguageCombo.SelectedItem as ComboBoxItem)?.Tag is string lang) cfg.GameLanguage = lang;

        if (_javaStepDone && !string.IsNullOrEmpty(_resolvedJavaPath) && string.IsNullOrEmpty(cfg.JavaPath))
        {
            // 只有用户之前完全没手动指定过 Java 路径时才写回，避免覆盖用户已有的手动设置。
            cfg.JavaPath = _resolvedJavaPath;
        }

        _owner.ConfigService.Save();
    }

    private void FinishManualFlow()
    {
        ApplyFolderAndLanguage();
        Complete(markCompleted: true);
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        // 跳过也要保存已经填好的部分（比如用户可能已经点过"一键安装 Java"），
        // 不能因为点了跳过就把已经做的工作丢掉。
        ApplyFolderAndLanguage();
        Complete(markCompleted: true);
    }

    // ---------- 一键完成 ----------

    private async void OneClickComplete_Click(object sender, RoutedEventArgs e)
    {
        OneClickBtn.IsEnabled = false;
        NextBtn.IsEnabled = false;
        BackBtn.IsEnabled = false;
        AutoRunOverlay.Visibility = Visibility.Visible;

        try
        {
            // 1) Java：已经就绪就跳过下载，否则自动装推荐版本。
            AutoRunText.Text = Loc.T("Str_Cs_Checking_Your_Java_Setup", "正在检查 Java 环境...");
            AutoRunBar.Value = 5;
            if (!_javaStepDone)
            {
                var progress = new Progress<ProgressInfo>(info =>
                {
                    var pct = info.Total > 0 ? (double)info.Done / info.Total : 0;
                    AutoRunBar.Value = 5 + pct * 55; // Java 步骤占 5~60%
                    AutoRunText.Text = XCL2.App.Services.Loc.F("Str_Legacy_41e0b13fb8eb0d44", "正在安装 Java：{0}", (info.CurrentFile));
                });
                try
                {
                    _resolvedJavaPath = await JavaDownloadQueueService.DownloadRecommendedAsync(_javaService, progress);
                    _javaStepDone = true;
                }
                catch (Exception ex)
                {
                    // Java 安装失败不阻断整个一键流程：文件夹/语言/账户依然可以配好，
                    // 用户只是之后需要在设置页手动重试一次 Java 安装。
                    File.AppendAllText(Path.Combine(App.DataDir, "logs", "crash.log"),
                        $"[{DateTime.Now}] 新手引导一键安装 Java 失败: {ex}\n\n");
                }
            }

            // 2) 文件夹 + 语言：用当前表单里的值（默认值已经在构造函数里填好）。
            AutoRunText.Text = Loc.T("Str_Cs_Setting_Up_The_Game_Folder_And_Language", "正在设置游戏文件夹与语言...");
            AutoRunBar.Value = 65;
            ApplyFolderAndLanguage();

            // 3) 账户：如果还没有任何账户，自动创建一个离线账户，用户随时可以后续换成微软账户。
            AutoRunText.Text = Loc.T("Str_Cs_Creating_A_Default_Account", "正在创建默认账户...");
            AutoRunBar.Value = 85;
            if (!_accountStepDone)
            {
                var name = string.IsNullOrWhiteSpace(OfflineNameBox.Text) ? "Player" : OfflineNameBox.Text.Trim();
                var account = OfflineAuthService.CreateOfflineAccount(name);
                _owner.ConfigService.AddOrUpdateAccount(account);
                

                _accountStepDone = true;
            }

            AutoRunBar.Value = 100;
            AutoRunText.Text = Loc.T("Str_Cs_All_Done", "全部完成！");
            await System.Threading.Tasks.Task.Delay(500);

            GoToStep(TotalSteps);
            AutoRunOverlay.Visibility = Visibility.Collapsed;
            // Let the user review the final appearance choice before completing the wizard.
        }
        finally
        {
            OneClickBtn.IsEnabled = true;
            NextBtn.IsEnabled = true;
            BackBtn.IsEnabled = _step > 1;
        }
    }

    private void Complete(bool markCompleted)
    {
        // 幂等：Skip/一键完成里调用一次 Complete() -> Close() -> 触发上面订阅的 Closing
        // 事件 -> 检查 _completed 为 true 就直接跳过，不会重复保存/重复 Close()。
        if (_completed)
        {
            return;
        }
        _completed = true;

        if (markCompleted)
        {
            _owner.ConfigService.Config.FirstRunWizardCompleted = true;
            _owner.ConfigService.Save();
        }
        _owner.RefreshSidebar();
        CloseWith(null);
    }
}
