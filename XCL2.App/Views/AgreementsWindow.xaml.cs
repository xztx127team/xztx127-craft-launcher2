using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AgreementsWindow : OverlayDialogControl
{
    private enum WindowMode
    {
        /// <summary>完整四步流程（首次启动 / AcceptedAgreementVersion 落后时展示）。</summary>
        Full,
        /// <summary>只展示第 4 页《基本模式协议》，用于每次以基本模式启动时的确认。</summary>
        BasicModeOnly,
        /// <summary>只读浏览，用于设置页「阅读协议」，没有任何强制阅读/表态要求。</summary>
        ReadOnly,
    }

    private readonly MainWindow _owner;
    /// <summary>不再是 readonly：GoFullMode_Click 需要把《基本模式协议》页现场切回完整
    /// 四步流程（而不是关掉该弹窗再另开一个新的），期间要改写该字段。</summary>
    private WindowMode _mode;

    private int _step = 1;
    private const int TotalSteps = 3;
    private const int OpenSourceNoteThresholdSeconds = 3;
    private const string AgreeLabel = "同意并继续";
    private readonly AgreementReadDelay[] _read = { new(AgreementReadDelay.RequiredSeconds, TimeProvider.System), new(AgreementReadDelay.RequiredSeconds, TimeProvider.System) };
    private readonly DispatcherTimer _countdownTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _attached;
    private bool _layoutReady;
    private int _documentRevision;

    private void CheckEnd()
    {
        if (!_layoutReady || !_attached || !IsVisible || _step is not (1 or 2) ||
            DocScroll.ViewportHeight <= 0 || DocScroll.ExtentHeight <= 0) return;
        _read[_step - 1].ObserveDocument(DocScroll.ExtentHeight, DocScroll.ViewportHeight, DocScroll.VerticalOffset);
        UpdateAgreeState();
    }

    private void ResetScroll()
    {
        _layoutReady = false;
        var revision = ++_documentRevision;
        DocScroll.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            if (revision != _documentRevision || !_attached) return;
            _layoutReady = true;
            CheckEnd();
        }));
    }


    /// <summary>当前页进入时刻，用于第 3 页"是否满 3 秒"的判断。</summary>
    private DateTime _pageEnteredAt = DateTime.UtcNow;
    private bool _openNoteShown;

    /// <summary>人话版开关的当前状态，全局对所有页生效。</summary>
    private bool _plainLanguage;

    public AgreementsWindow(MainWindow owner) : this(owner, WindowMode.Full)
    {
    }

    /// <summary>只展示《基本模式协议》，用于每次以基本模式启动、尚未同意过该协议时弹出。</summary>
    public static AgreementsWindow CreateBasicModeOnly(MainWindow owner) => new(owner, WindowMode.BasicModeOnly);

    /// <summary>只读浏览完整三份协议，用于设置页「阅读协议」，没有任何表态/计时要求。</summary>
    public static AgreementsWindow CreateReadOnly(MainWindow owner) => new(owner, WindowMode.ReadOnly);

    private AgreementsWindow(MainWindow owner, WindowMode mode)
    {
        _owner = owner;
        _mode = mode;
        InitializeComponent();

        SetAgreementText(Page1Text, AgreementsText.UserAgreementText + "\n\n" +
            Loc.T("Str_Agreement_LawfulUse", "合法使用与责任：本启动器仅提供工具。请仅在您有权使用的设备、账号和服务上操作，并遵守适用法律、游戏许可及平台和服务器规则。使用者须对自己的行为和后果依法负责。开发者的责任限制仅在适用法律允许的范围内生效，依法不得限制的责任及用户的法定权利不受影响。"));
        SetAgreementText(Page2Text, AgreementsText.PrivacyAgreementText);
        SetAgreementText(Page3Text, AgreementsText.OpenSourceAgreementText);
        SetAgreementText(Page4Text, AgreementsText.BasicModeAgreementText);
        SetAgreementText(Page1PlainText, AgreementsText.UserAgreementPlainLanguage + "\n\n" +
            Loc.T("Str_Agreement_LawfulUse_Plain", "请只在有权限的设备、账号和服务上使用启动器，遵守法律和游戏规则。您要为自己的行为依法负责。法律赋予您的权利不受影响。"));
        SetAgreementText(Page2PlainText, AgreementsText.PrivacyAgreementPlainLanguage);
        SetAgreementText(Page3PlainText, AgreementsText.OpenSourceAgreementPlainLanguage);
        SetAgreementText(Page4PlainText, AgreementsText.BasicModeAgreementPlainLanguage);

        OverlayViewportSizing.Observe(this, owner, size => {
            Width = Math.Min(780, size.Width);
            Height = Math.Min(640, size.Height);
            HeaderSubtitle.Visibility = Height < 400 ? Visibility.Collapsed : Visibility.Visible;
        });
        DocScroll.ScrollChanged += (_, _) => CheckEnd();
        _countdownTimer.Tick += (_, _) => RefreshReading();
        IsVisibleChanged += (_, _) => RefreshReading();
        Loaded += (_, _) => {
            if (_attached) return;
            _attached = true;
            _owner.StateChanged += OwnerStateChanged;
            if (!_layoutReady) ResetScroll();
            else CheckEnd();
            RefreshReading();
        };
        Unloaded += (_, _) => DetachReading();
        OverlayClosed += (_, _) => DetachReading();

        ApplyModeChrome();

        if (_mode == WindowMode.BasicModeOnly)
        {
            GoToStep(4);
        }
        else
        {
            GoToStep(1);
        }
    }

    /// <summary>按打开模式调整标题文案、步骤指示条、以及哪些按钮可见。</summary>
    private void ApplyModeChrome()
    {
        switch (_mode)
        {
            case WindowMode.BasicModeOnly:
                HeaderTitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_3b9b75636c199e85", "基本模式协议");
                HeaderSubtitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_27e7d148856eab56", "你目前以「基本模式」使用 XCL2，本页是这一模式专属的简短协议（约 1000 字），不强制阅读，进入即可点击「同意」。");
                StepDots.Visibility = Visibility.Collapsed;
                GoBasicModeBtn.Visibility = Visibility.Collapsed;
                // 「去完整模式」：不想只看这份基本模式协议、想直接走完整四步流程的快捷入口，
                // 放在协议旁边（跟「同意」「不同意」同一行），见 GoFullMode_Click。
                GoFullModeBtn.Visibility = Visibility.Visible;
                DisagreeBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_a03fc75822906d10", "不同意（继续保持受限）");
                break;
            case WindowMode.ReadOnly:
                HeaderTitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_6553cc868a551676", "阅读协议");
                HeaderSubtitle.Text = XCL2.App.Services.Loc.T("Str_Legacy_c9031ea889439450", "只读浏览模式：可以前后翻页查看《用户协议》《隐私协议》《开源协议》全文，无需重新表态。");
                DisagreeBtn.Visibility = Visibility.Collapsed;
                // 「切换到基本模式」：只读浏览时如果用户看完发现不想接受完整协议，也能直接从这里
                // 一步切到基本模式，不用先关掉只读窗口、再去主界面走「不同意」三选一。
                // 复用 GoBasicModeBtn/GoBasicMode_Click 现成的「跳到第 4 页 + 同意即写入
                // RestrictedMode」逻辑（见 EnterBasicModeStep/BasicModeAgree_Click），
                // 这里只是不再把它折叠隐藏、换一个更贴切只读场景的文案。
                GoBasicModeBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_0221958afa549f1a", "切换到基本模式");
                StepDot4.Visibility = Visibility.Collapsed;
                break;
            default:
                break;
        }
    }

    // ---------- 人话版开关 ----------

    private void PlainLanguageToggle_Click(object sender, RoutedEventArgs e)
    {
        _plainLanguage = PlainLanguageToggle.IsChecked == true;
        ApplyPlainLanguageVisibility();
    }

    /// <summary>按当前页 + 人话版开关状态，切换"正式条文全文"与"人话总结"两块文本的显隐。
    /// 切换后滚动位置可能不再对应，统一滚回顶部，避免半截内容对不上。</summary>
    private void ApplyPlainLanguageVisibility()
    {
        Page1Text.Visibility = _plainLanguage ? Visibility.Collapsed : Visibility.Visible;
        Page1PlainText.Visibility = _plainLanguage ? Visibility.Visible : Visibility.Collapsed;
        Page2Text.Visibility = _plainLanguage ? Visibility.Collapsed : Visibility.Visible;
        Page2PlainText.Visibility = _plainLanguage ? Visibility.Visible : Visibility.Collapsed;
        Page3Text.Visibility = _plainLanguage ? Visibility.Collapsed : Visibility.Visible;
        Page3PlainText.Visibility = _plainLanguage ? Visibility.Visible : Visibility.Collapsed;
        Page4Text.Visibility = _plainLanguage ? Visibility.Collapsed : Visibility.Visible;
        Page4PlainText.Visibility = _plainLanguage ? Visibility.Visible : Visibility.Collapsed;
        ResetScroll();
    }

    // ---------- 步骤切换 ----------

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step <= 1) return;
        GoToStep(_step - 1);
    }

    private void GoToStep(int step)
    {
        _step = _mode == WindowMode.BasicModeOnly ? 4 : Math.Clamp(step, 1, TotalSteps);

        Page1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Page2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Page3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Page4Panel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;

        var accent = (System.Windows.Media.Brush)FindResource("AccentBrush");
        var dim = (Brush)FindResource("DividerBrush");
        StepDot1.Background = _step >= 1 ? accent : dim;
        StepDot2.Background = _step >= 2 ? accent : dim;
        StepDot3.Background = _step >= 3 ? accent : dim;
        StepDot4.Background = _step >= 4 ? accent : dim;

        BackBtn.IsEnabled = _mode == WindowMode.ReadOnly ? _step > 1 : _step > 1 && _step != 4;
        // ReadOnly 也要显示（文案已在 ApplyModeChrome 里换成"切换到基本模式"），否则只读模式
        // 一旦从第 1 页翻到第 2/3 页，这里会把它重新收起来。
        GoBasicModeBtn.Visibility = ((_mode == WindowMode.Full || _mode == WindowMode.ReadOnly) && _step is 1 or 2 or 3)
            ? Visibility.Visible : Visibility.Collapsed;

        // 进入下一页自动返回页面顶部（每份协议 10000+ 字，直接继承上一页的滚动位置
        // 会让用户以为内容没换）。
        ResetScroll();
        _pageEnteredAt = DateTime.UtcNow;

        RefreshReading();
    }

    // ---------- 同意 / 不同意 ----------

    private void Agree_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == WindowMode.ReadOnly)
        {
            if (_step < TotalSteps)
            {
                GoToStep(_step + 1);
                return;
            }
            // 只读模式最后一页：按钮文案已经变成「关闭」，直接收起窗口，不改动任何配置。
            CloseWith(true);
            return;
        }

        if (_mode == WindowMode.BasicModeOnly)
        {
            _owner.ConfigService.Config.BasicAgreementAccepted = true;
            _owner.ConfigService.Save();
            CloseWith(true);
            return;
        }

        RefreshReading();
        if (_step is 1 or 2 && !_read[_step - 1].CanAcceptDocument) return;
        if (_step < TotalSteps)
        {
            GoToStep(_step + 1);
            return;
        }

        // 第 3 页：停留不足 3 秒就点同意 → 揭示"用人话说"备注并滚动到底部，
        // 要求再点一次（确认看过备注）才真正通过。人话版开关已经打开时，本来就在看
        // 通俗总结，不需要再额外揭示这段备注。
        if (!_plainLanguage && !_openNoteShown
            && (DateTime.UtcNow - _pageEnteredAt) < TimeSpan.FromSeconds(OpenSourceNoteThresholdSeconds))
        {
            _openNoteShown = true;
            OpenSourceNote.Visibility = Visibility.Visible;
            DocScroll.ScrollToBottom();
            UpdateAgreeState();
            return;
        }

        _owner.ConfigService.Config.AgreementsAccepted = true;
        _owner.ConfigService.Config.AcceptedAgreementVersion = AgreementsText.AgreementsVersion;
        _owner.ConfigService.Config.RestrictedMode = false;
        _owner.ConfigService.Config.BasicAgreementAccepted = true;
        _owner.ConfigService.Save();
        CloseWith(true);
    }

    private void Disagree_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == WindowMode.BasicModeOnly)
        {
            // 基本模式协议本身可以不同意：继续保持受限状态，不阻塞使用，下次启动重新问一遍。
            CloseWith(true);
            return;
        }

        // 任意第 1~3 页点「不同意」：弹三选一——返回重新确认 / 使用基本模式 / 退出软件。
        var choice = MessageBoxDialog.ShowThreeChoice(
            XCL2.App.Services.Loc.T("Str_Legacy_b193d70df269bd36", "你选择了「不同意」协议，请选择接下来的操作：\n\n· 返回重新确认：关闭该提示，留在协议页继续阅读；\n· 使用基本模式：切换为基本模式（只能启动游戏、选择游戏文件夹，其余功能置灰）后继续使用，随时可以「重新阅读协议并同意」恢复全部功能；\n· 退出软件：直接关闭本软件。"),
            XCL2.App.Services.Loc.T("Str_Legacy_f9d64e69e68cb5d6", "不同意协议"),
            XCL2.App.Services.Loc.T("Str_Legacy_f9e6e191c6d71312", "返回重新确认"),
            XCL2.App.Services.Loc.T("Str_Legacy_44b1e80f17a16609", "退出软件"),
            XCL2.App.Services.Loc.T("Str_Legacy_f0d8b9bf77c47dbc", "使用基本模式"));

        switch (choice)
        {
            case XclMessageResult.Cancel: // 返回重新确认
                return;
            case XclMessageResult.No: // 退出软件
                Application.Current.Shutdown(0);
                return;
            case XclMessageResult.Yes: // 使用基本模式
                EnterBasicModeStep();
                return;
        }
    }

    private void GoBasicMode_Click(object sender, RoutedEventArgs e) => EnterBasicModeStep();

    /// <summary>「去完整模式」：只在 WindowMode.BasicModeOnly 下可见（见 ApplyModeChrome）。
    /// 不关掉该弹窗再另开一个新的，而是现场把 _mode 切回 Full 并把第 1~3 页的标题/步骤条/
    /// 按钮都恢复原样，从第 1 页开始走完整四步流程——Agree_Click/Disagree_Click 本来就是
    /// 按 _mode 分支处理的（XAML 里一直是它俩的 Click 事件，BasicModeOnly 场景下也没有被
    /// EnterBasicModeStep 换成 BasicModeAgree_Click 那一套，只有"从完整流程走到第 4 页"才会
    /// 换），所以这里改完 _mode 后不需要再重新接线按钮事件。</summary>
    private void GoFullMode_Click(object sender, RoutedEventArgs e)
    {
        _mode = WindowMode.Full;
        HeaderTitle.Text = XCL2.App.Services.Loc.T("Str_Home_Welcome", "欢迎使用 XCL2");
        HeaderSubtitle.SetResourceReference(TextBlock.TextProperty, "Str_Legacy_7fd11fbd59b4b024");
        StepDots.Visibility = Visibility.Visible;
        DisagreeBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_cc93a9770e4973ba", "不同意");
        GoFullModeBtn.Visibility = Visibility.Collapsed;
        GoToStep(1);
    }

    /// <summary>跳到第 4 页《基本模式协议》，并把这一页的按钮改为直接写入"基本模式"配置
    /// （不复用 Agree_Click/Disagree_Click 里针对第 1~3 页的语义，避免互相干扰）。</summary>
    private void EnterBasicModeStep()
    {
        _step = 4;
        RefreshReading();
        Page1Panel.Visibility = Visibility.Collapsed;
        Page2Panel.Visibility = Visibility.Collapsed;
        Page3Panel.Visibility = Visibility.Collapsed;
        Page4Panel.Visibility = Visibility.Visible;
        ResetScroll();
        _pageEnteredAt = DateTime.UtcNow;
        GoBasicModeBtn.Visibility = Visibility.Collapsed;
        BackBtn.IsEnabled = false;
        StepDots.Columns = 4;
        StepDot4.Visibility = Visibility.Visible;

        var accent = (System.Windows.Media.Brush)FindResource("AccentBrush");
        StepDot1.Background = accent; StepDot2.Background = accent; StepDot3.Background = accent; StepDot4.Background = accent;

        AgreeBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_5658f636078a726e", "同意，进入基本模式");
        AgreeBtn.IsEnabled = true;
        DisagreeBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_a17a7963595c3c00", "仍要退出软件");

        AgreeBtn.Click -= Agree_Click;
        AgreeBtn.Click += BasicModeAgree_Click;
        DisagreeBtn.Click -= Disagree_Click;
        DisagreeBtn.Click += BasicModeDisagree_Click;
    }

    private void BasicModeAgree_Click(object sender, RoutedEventArgs e)
    {
        _owner.ConfigService.Config.RestrictedMode = true;
        _owner.ConfigService.Config.BasicAgreementAccepted = true;
        // 完整协议仍未同意：AgreementsAccepted/AcceptedAgreementVersion 保持原值，
        // 下次用户主动「重新阅读协议并同意」时才会真正写入。
        _owner.ConfigService.Save();
        CloseWith(true);
    }

    private void BasicModeDisagree_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown(0);

    // ---------- 倒计时与按钮状态 ----------

    private void OwnerStateChanged(object? sender, EventArgs e) => RefreshReading();

    private void DetachReading()
    {
        _attached = false;
        _owner.StateChanged -= OwnerStateChanged;
        _countdownTimer.Stop();
        foreach (var timer in _read) timer.UpdateVisibility(false);
    }

    private void RefreshReading()
    {
        bool visible = _attached && IsVisible && _owner.WindowState != WindowState.Minimized
            && _mode == WindowMode.Full && _step is 1 or 2;
        for (int i = 0; i < _read.Length; i++)
            _read[i].UpdateVisibility(visible && i + 1 == _step);
        _countdownTimer.IsEnabled = visible && !_read[_step - 1].CanAccept;
        if (visible && _layoutReady) CheckEnd();
        else UpdateAgreeState();
    }

    /// <summary>按当前页的完成条件刷新按钮文案与可用状态。只读模式恒可用（浏览不需要表态）。</summary>
    private void UpdateAgreeState()
    {
        if (_mode == WindowMode.ReadOnly)
        {
            AgreeBtn.Content = _step < TotalSteps ? XCL2.App.Services.Loc.T("Str_Common_Next", "下一步") : XCL2.App.Services.Loc.T("Str_Common_Close", "关闭");
            AgreeBtn.IsEnabled = true;
            return;
        }

        if (_mode == WindowMode.BasicModeOnly || _step == 4)
        {
            AgreeBtn.IsEnabled = true;
            return;
        }

        if (_step == 1 || _step == 2)
        {
            var current = _read[_step - 1];
            var reached = current.ReachedEnd;
            AgreeBtn.Content = current.RemainingSeconds == 0
                ? reached ? AgreeLabel : Loc.T("Str_Legacy_95abc766b68637c4", "请先滚动阅读到页面最底部")
                : Loc.F("Str_Agreement_ReadSeconds", "阅读中（{0} 秒）", current.RemainingSeconds);
            AgreeBtn.IsEnabled = current.CanAcceptDocument;
            return;
        }

        // 第 3 页：默认即可点；揭示备注后要求再确认一次。
        if (_openNoteShown)
        {
            AgreeBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_3cc9213d699f55ba", "我已阅读并理解上面的说明，同意并继续");
            AgreeBtn.IsEnabled = true;
        }
        else
        {
            AgreeBtn.Content = AgreeLabel;
            AgreeBtn.IsEnabled = true;
        }
    }

    // ---------- 协议正文里的可点击链接 ----------

    private static readonly Regex AgreementUrlRegex = new(
        @"https?://[\w\-._~:/?#\[\]@!$&'()*+,;=%]+",
        RegexOptions.Compiled);

    private static readonly SolidColorBrush AgreementLinkBrush = new(Color.FromRgb(0x00, 0x78, 0xD4));

    /// <summary>把协议正文里的网址渲染成蓝色的可点击交互字体，点击用系统浏览器打开。
    /// 协议正文是纯文本常量，不能直接在 XAML 里写 Hyperlink，这里用正则把 URL 拆出来
    /// 逐个替换成 Hyperlink Run，其余文字保持原样。</summary>
    private static void SetAgreementText(TextBlock block, string text)
    {
        block.Inlines.Clear();

        var last = 0;
        foreach (Match match in AgreementUrlRegex.Matches(text))
        {
            if (match.Index > last)
                block.Inlines.Add(new Run(text.Substring(last, match.Index - last)));

            var url = match.Value;
            var link = new Hyperlink(new Run(url))
            {
                Foreground = AgreementLinkBrush,
                TextDecorations = TextDecorations.Underline,
                Cursor = Cursors.Hand,
            };
            link.RequestNavigate += (_, _) => OpenAgreementUrl(url);
            block.Inlines.Add(link);

            last = match.Index + match.Length;
        }

        if (last < text.Length)
            block.Inlines.Add(new Run(text.Substring(last)));
    }

    private static void OpenAgreementUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_0913454baf99ea95", "打开浏览器失败：\n{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Cs_Error", "错误"));
        }
    }
}
