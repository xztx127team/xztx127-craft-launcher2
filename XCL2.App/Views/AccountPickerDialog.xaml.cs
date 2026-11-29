using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 启动游戏前的账户选择弹窗：修复"一键开始游戏只会自动选中默认账户，没法选"的问题——
/// 之前 MainWindow.LaunchInternalAsync 完全是静默调用 ConfigService.GetSelectedAccount()，
/// 有多个账户时用户完全没有机会在启动的该时间点临时切换成另一个账户，只能先跳转到
/// 「账户管理」页手动切换、切回主页再点启动，多绕一层。
///
/// 该弹窗现在由 MainWindow.LaunchInternalAsync 在"账户数量 &gt; 1"或者"唯一账户从未被
/// 显式选中过"时弹出（真正"完全没有账户"的情况仍然沿用旧行为——直接跳转账户管理页提示
/// 创建）。同时该弹窗现在也内置了"添加账户"（离线/浏览器登录/内嵌登录）三个入口，
/// 不再要求用户必须先取消该弹窗、跳去"账户管理"页添加完账户后再重新点一次启动。
///
/// 迁移记录：原来是独立 Window（AccountPickerWindow），现在改成 Overlay 弹窗。
/// </summary>
public partial class AccountPickerDialog : OverlayDialogControl
{
    private readonly ConfigService _configService;

    public Account? SelectedAccount { get; private set; }

    /// <summary>用户是否勾选了"记住这次选择，以后不再询问"。</summary>
    public bool RememberChoice { get; private set; }

    public AccountPickerDialog(ConfigService configService, IEnumerable<Account> accounts, string? currentlySelectedId)
    {
        _configService = configService;
        InitializeComponent();
        RefreshList(currentlySelectedId);
    }

    /// <summary>
    /// 供 MainWindow 调用的便捷重载：直接传 owner MainWindow，内部取 owner.ConfigService，
    /// 不需要调用方额外拆出 ConfigService 参数。目前唯一调用点见 MainWindow.LaunchInternalAsync。
    /// </summary>
    public AccountPickerDialog(MainWindow owner, IEnumerable<Account> accounts, string? currentlySelectedId)
        : this(owner.ConfigService, accounts, currentlySelectedId)
    {
    }

    private void RefreshList(string? currentlySelectedId)
    {
        var accounts = _configService.Accounts.ToList();
        AccountListBox.ItemsSource = accounts;

        Account? toSelect;
        if (!string.IsNullOrEmpty(currentlySelectedId))
        {
            toSelect = accounts.FirstOrDefault(a => a.Id == currentlySelectedId);
        }
        else
        {
            toSelect = _configService.GetMostRecentlyCreatedAccount();
        }
        AccountListBox.SelectedItem = toSelect;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => AcceptSelection();

    private void AccountListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e) => AcceptSelection();

    private void AcceptSelection()
    {
        if (AccountListBox.SelectedItem is not Account acc)
        {
            MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.T("Str_Legacy_bbeb05243583c129", "请先选中一个账户。"), Loc.T("Str_Status_Tip", "提示"));
            return;
        }
        SelectedAccount = acc;
        RememberChoice = RememberChoiceCheck.IsChecked == true;
        CloseWith(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CloseWith(false);
    }

    private void AddOffline_Click(object sender, RoutedEventArgs e)
    {
        var name = string.IsNullOrWhiteSpace(OfflineNameBox.Text) ? "Player" : OfflineNameBox.Text.Trim();
        var account = OfflineAuthService.CreateOfflineAccount(name);
        _configService.AddOrUpdateAccount(account);
        RefreshList(currentlySelectedId: account.Id);
        AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_b460151a68b6399f", "离线账户「{0}」已添加并选中，可直接点击「确定」使用。", (name));
    }

    private async void AddMicrosoft_Click(object sender, RoutedEventArgs e)
    {
        AddAccountStatusText.Text = Loc.T("Str_Cs_Preparing_To_Sign_In_Please_Wait", "正在准备登录，请稍候...");

        MicrosoftAuthService auth;
        try
        {
            auth = new MicrosoftAuthService();
        }
        catch (AuthStepException ex)
        {
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
            return;
        }

        var cts = new CancellationTokenSource();
        DeviceCodeWindow? popup = null;

        auth.UserCodeReady += (uri, code) =>
        {
            Dispatcher.Invoke(() =>
            {
                popup = new DeviceCodeWindow(uri, code, cts);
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
                AddAccountStatusText.Text = Loc.T("Str_Cs_Microsoft_Sign_In_Failed_Or_Was_Cancelle", "微软账户登录失败或已取消，请重试。");
                return;
            }
            _configService.AddOrUpdateAccount(account);
            RefreshList(currentlySelectedId: account.Id);
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_66cda26f6b08d076", "微软账户「{0}」登录成功并已选中，可直接点击「确定」使用。", (account.Username));
        }
        catch (OperationCanceledException)
        {
            popup?.Dispatcher.Invoke(() => popup.Close());
            AddAccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Cancelled", "登录已取消。");
        }
        catch (AuthStepException ex)
        {
            popup?.Dispatcher.Invoke(() => popup.Close());
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
        }
        catch (Exception ex)
        {
            popup?.Dispatcher.Invoke(() => popup.Close());
            ErrorPresenter.LogTechnicalDetail($"微软账户登录(浏览器，账户选择弹窗内)出错: {ex}");
            AddAccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Failed_Check_Your_Connection_And", "登录出错，请检查网络连接后重试。");
        }
    }

    private void AddMicrosoftEmbedded_Click(object sender, RoutedEventArgs e)
    {
        if (WebView2RuntimeDetector.PreferExternalBrowser)
        {
            ToastService.ShowInfo(WebView2RuntimeDetector.CompatibilityBrowserMessage);
            AddMicrosoft_Click(sender, e);
            return;
        }
        AddMicrosoftEmbeddedCore(sender, e);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async void AddMicrosoftEmbeddedCore(object sender, RoutedEventArgs e)
    {
        if (!WebView2RuntimeDetector.IsAvailable())
        {
            if (MessageBoxDialog.ShowConfirm(
                Loc.T("Str_WebView2_DownloadPrompt", "本机未检测到 WebView2 运行时。是否直接下载微软官方在线安装程序？下载后请手动安装并重启启动器；也可以取消并使用浏览器登录。"),
                Loc.T("Str_WebView2_Missing", "未检测到 WebView2 运行时")))
            {
                var queued = WebView2RuntimeDownloadService.StartWithSavePicker();
                AddAccountStatusText.Text = queued
                    ? Loc.T("Str_WebView2_DownloadQueued", "WebView2 安装程序已加入下载管理。")
                    : Loc.T("Str_WebView2_DownloadCanceled", "已取消下载，可使用浏览器登录。");
            }
            return;
        }

        AddAccountStatusText.Text = Loc.T("Str_Cs_Opening_The_Embedded_Sign_In_Window", "正在打开内嵌登录窗口...");

        MicrosoftAuthService auth;
        string url, verifier;
        MicrosoftLoginWindow popup;
        try
        {
            auth = new MicrosoftAuthService();
            (url, verifier) = auth.BuildInteractiveAuthorizeUrl();
            popup = new MicrosoftLoginWindow(url);
        }
        catch (AuthStepException ex)
        {
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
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
            AddAccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Cancelled", "登录已取消。");
            return;
        }
        catch (AuthStepException ex)
        {
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
            return;
        }

        try
        {
            var account = await auth.LoginWithAuthorizationCodeAsync(code, verifier);
            if (account == null)
            {
                AddAccountStatusText.Text = Loc.T("Str_Cs_Microsoft_Sign_In_Failed_Please_Try_Agai", "微软账户登录失败，请重试。");
                return;
            }
            _configService.AddOrUpdateAccount(account);
            RefreshList(currentlySelectedId: account.Id);
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_66cda26f6b08d076", "微软账户「{0}」登录成功并已选中，可直接点击「确定」使用。", (account.Username));
        }
        catch (AuthStepException ex)
        {
            AddAccountStatusText.Text = XCL2.App.Services.Loc.F("Str_Legacy_1355a731f6bef737", "登录在「{0}」这一步失败：{1}", (ex.Step), (ex.Message));
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogTechnicalDetail($"微软账户登录(内嵌，账户选择弹窗内)出错: {ex}");
            AddAccountStatusText.Text = Loc.T("Str_Cs_Sign_In_Failed_Check_Your_Connection_And", "登录出错，请检查网络连接后重试。");
        }
    }
}
