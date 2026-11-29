using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Diagnostics;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// 危险操作二次确认弹窗：关闭注册表功能 / 删除所有新增的启动器注册表项 / 清除本机痕迹
/// 三个操作共用。用户必须原样输入固定字符串 <see cref="RequiredCode"/>（"xztx127"）才能点
/// "确认执行"，纯粹起"确认你真的知道自己在做什么"的作用，不是真正的安全凭据。
/// </summary>
public partial class DangerousConfirmDialog : OverlayDialogControl
{
    public const string RequiredCode = "xztx127";

    private readonly string _requiredCode;
    private readonly DispatcherTimer _holdTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch _heldFor = new();
    private bool _holdAccepted;
    private bool _holdingWithMouse;
    private bool NeedsHold => ConfigService.Active?.Config is { Ux50HoldDangerousConfirm: true } cfg
        && (_requiredCode == RequiredCode ? cfg.Ux50HoldSystemOperations : cfg.Ux50HoldForceLaunch);

    /// <summary>确认通过时为 true，取消/校验未通过关闭时为 false。</summary>
    public bool Confirmed { get; private set; }

    public DangerousConfirmDialog(string title, string message) : this(title, message, RequiredCode) { }

    public DangerousConfirmDialog(string title, string message, string requiredCode)
    {
        InitializeComponent();
        if (Application.Current?.MainWindow is { } owner)
            OverlayViewportSizing.Observe(this, owner, available =>
            {
                Width = Math.Min(420, available.Width);
                MaxHeight = available.Height;
                ConfirmationBody.Margin = new Thickness(Width < 360 ? 12 : 20);
            });
        _requiredCode = requiredCode;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmCodeHintText.Text = XCL2.App.Services.Loc.F("Str_Legacy_0c460f3516045fc8", "请输入确认码 {0} 以继续：", (_requiredCode));
        Loaded += (_, _) => ConfirmCodeBox.Focus();
        if (NeedsHold) { OkBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_efc075b1dbe70951", "按住确认"); HoldHint.Visibility = Visibility.Visible; }
        _holdTimer.Tick += (_, _) =>
        {
            if (_holdingWithMouse ? !OkBtn.IsMouseOver || Mouse.LeftButton != MouseButtonState.Pressed : !OkBtn.IsKeyboardFocused || !Keyboard.IsKeyDown(Key.Space))
            { ResetHold(); return; }
            var progress = Math.Clamp(_heldFor.Elapsed.TotalMilliseconds / 1200, 0, 1);
            OkBtn.Content = XCL2.App.Services.Loc.F("Str_Legacy_078cc2892f839d5d", "按住 {0:P0}", (progress));
            if (progress < 1) return;
            _holdAccepted = true; _holdTimer.Stop();
            Ok_Click(OkBtn, new RoutedEventArgs());
        };
        OkBtn.PreviewMouseLeftButtonDown += (_, _) => BeginHold(true);
        OkBtn.PreviewMouseLeftButtonUp += (_, _) => ResetHold();
        OkBtn.MouseLeave += (_, _) => { if (_holdingWithMouse) ResetHold(); };
        OkBtn.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space && !e.IsRepeat) BeginHold(false); };
        OkBtn.PreviewKeyUp += (_, e) => { if (e.Key == Key.Space) ResetHold(); };
        OkBtn.LostKeyboardFocus += (_, _) => ResetHold();
        ConfirmCodeBox.TextChanged += (_, _) => ResetHold();
        Unloaded += (_, _) => ResetHold();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmCodeBox.Text.Trim() != _requiredCode)
        {
            ErrorText.Text = XCL2.App.Services.Loc.F("Str_Legacy_00fc68504a6cc1be", "确认码不正确，请原样输入 {0}。", (_requiredCode));
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (NeedsHold && !_holdAccepted)
        {
            ErrorText.Text = XCL2.App.Services.Loc.T("Str_Legacy_20490d4784227d4d", "确认码已通过。请按住按钮 1.2 秒，或聚焦按钮后按住空格键。");
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        _holdTimer.Stop();
        if (OkBtn.IsMouseCaptured) OkBtn.ReleaseMouseCapture();
        Confirmed = true;
        CloseWith(true);
    }

    private void BeginHold(bool mouse)
    {
        if (!NeedsHold || ConfirmCodeBox.Text.Trim() != _requiredCode) return;
        _holdAccepted = false; _holdingWithMouse = mouse; _heldFor.Restart(); _holdTimer.Start();
    }

    private void ResetHold()
    {
        _holdTimer.Stop(); _heldFor.Reset(); _holdAccepted = false;
        if (NeedsHold) OkBtn.Content = XCL2.App.Services.Loc.T("Str_Legacy_efc075b1dbe70951", "按住确认");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        CloseWith(false);
    }
}
